using System.Net;

using Microsoft.EntityFrameworkCore;

namespace MoneyTransfer.IntegrationTests;

public class ConcurrencyTests(BankFixture bank)
{
    [Fact]
    public async Task Parallel_transfers_never_spend_the_same_money_twice()
    {
        var sender = await bank.NewCustomerAsync(balance: 1_000);
        var receiver = await bank.NewCustomerAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => sender.SendAsync(receiver.Iban, 100)));

        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(40, responses.Count(r => r.StatusCode == HttpStatusCode.UnprocessableEntity));
        Assert.Equal(0, await sender.BalanceAsync());
        Assert.Equal(1_000, await receiver.BalanceAsync());
    }

    [Fact]
    public async Task Parallel_requests_with_the_same_key_move_the_money_once()
    {
        var sender = await bank.NewCustomerAsync(balance: 1_000);
        var receiver = await bank.NewCustomerAsync();
        var key = BankFixture.NewId();

        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => sender.SendAsync(receiver.Iban, 100, key)));
        var transfers = await Task.WhenAll(responses.Select(r => r.TransferAsync()));

        Assert.Single(transfers.Select(t => t.Id).Distinct());
        Assert.Single(responses, r => r.Headers.GetValues("Idempotency-Replayed").Single() == "false");
        Assert.Equal(900, await sender.BalanceAsync());
        Assert.Equal(100, await receiver.BalanceAsync());
    }

    [Fact]
    public async Task The_same_key_from_two_accounts_at_once_runs_only_one_transfer()
    {
        var first = await bank.NewCustomerAsync(balance: 1_000);
        var second = await bank.NewCustomerAsync(balance: 1_000);
        var receiver = await bank.NewCustomerAsync();

        // Both accounts now belong to the same customer, so the key is shared but the account locks are not.
        await bank.ExecuteSqlAsync(
            $"UPDATE Accounts SET CustomerId = (SELECT CustomerId FROM Accounts WHERE Id = {first.AccountId}) WHERE Id = {second.AccountId}");
        var secondAccount = second with { Client = first.Client };

        for (var round = 0; round < 10; round++)
        {
            var key = BankFixture.NewId();
            var responses = await Task.WhenAll(
                first.SendAsync(receiver.Iban, 1, key), secondAccount.SendAsync(receiver.Iban, 1, key));

            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            var refused = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.UnprocessableEntity);
            Assert.Equal("idempotency_key_reused", await refused.ErrorCodeAsync());
        }

        Assert.Equal(10, await receiver.BalanceAsync());
    }

    [Fact]
    public async Task Opposite_transfers_do_not_deadlock()
    {
        var a = await bank.NewCustomerAsync(balance: 10_000);
        var b = await bank.NewCustomerAsync(balance: 10_000);
        var deadlocksBefore = await CountDeadlocksAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(i => i % 2 == 0 ? a.SendAsync(b.Iban, 7) : b.SendAsync(a.Iban, 3)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(10_000 - 50 * 7 + 50 * 3, await a.BalanceAsync());
        Assert.Equal(10_000 + 50 * 7 - 50 * 3, await b.BalanceAsync());

        // Retries would hide a deadlock from the client, so ask SQL Server itself.
        Assert.Equal(deadlocksBefore, await CountDeadlocksAsync());
    }

    [Fact]
    public async Task Parallel_transfers_cannot_exceed_the_daily_limit()
    {
        var sender = await bank.NewCustomerAsync(balance: 500_000);
        var receiver = await bank.NewCustomerAsync();

        // Daily limit: 100,000. Six parallel transfers of 30,000 may only succeed three times.
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => sender.SendAsync(receiver.Iban, 30_000)));

        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(90_000, await receiver.BalanceAsync());
    }

    [Fact]
    public async Task After_a_storm_of_random_transfers_the_books_still_balance()
    {
        var customers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => bank.NewCustomerAsync(balance: 500)));
        var random = new Random(42);
        var orders = Enumerable.Range(0, 300).Select(_ => (
            From: customers[random.Next(5)], To: customers[random.Next(5)], Amount: random.Next(1, 30_000) / 100m)).ToList();

        var responses = await Task.WhenAll(orders.Select(o => o.From.SendAsync(o.To.Iban, o.Amount)));

        Assert.All(responses, r => Assert.True(
            r.StatusCode is HttpStatusCode.Created or HttpStatusCode.UnprocessableEntity, $"{r.StatusCode}"));
        var balances = await Task.WhenAll(customers.Select(c => c.BalanceAsync()));
        Assert.Equal(2_500, balances.Sum());
        Assert.All(balances, b => Assert.True(b >= 0));

        var report = await bank.ReconcileAsync();
        Assert.True(report.IsBalanced, string.Join(", ", report.AccountMismatches));
    }

    private Task<long> CountDeadlocksAsync() => bank.QueryAsync(db => db.Database.SqlQuery<long>(
        $"""
         SELECT cntr_value AS Value FROM sys.dm_os_performance_counters
         WHERE counter_name = 'Number of Deadlocks/sec' AND instance_name = '_Total'
         """).SingleAsync());
}