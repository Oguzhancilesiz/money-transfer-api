using System.Net;
using System.Net.Http.Json;

using Microsoft.Data.SqlClient;

using MoneyTransfer.Api;
using MoneyTransfer.Api.Security;
using MoneyTransfer.Domain;
using MoneyTransfer.Infrastructure;

namespace MoneyTransfer.IntegrationTests;

public class TransferTests(BankFixture bank)
{
    [Fact]
    public async Task Transfer_shows_up_in_both_statements()
    {
        var sender = await bank.NewCustomerAsync(balance: 500);
        var receiver = await bank.NewCustomerAsync();

        var transfer = await (await sender.SendAsync(receiver.Iban, 120.50m)).TransferAsync();

        var sent = (await StatementAsync(sender)).Lines[0];
        var received = Assert.Single((await StatementAsync(receiver)).Lines);
        Assert.Equal((transfer.Id, -120.50m, 379.50m), (sent.TransferId, sent.Amount, sent.BalanceAfter));
        Assert.Equal((transfer.Id, 120.50m, 120.50m), (received.TransferId, received.Amount, received.BalanceAfter));
    }

    [Fact]
    public async Task Statement_pages_do_not_overlap_or_skip()
    {
        var sender = await bank.NewCustomerAsync(balance: 100);
        var receiver = await bank.NewCustomerAsync();
        for (var i = 1; i <= 5; i++)
        {
            (await sender.SendAsync(receiver.Iban, i)).EnsureSuccessStatusCode();
        }

        var first = await StatementAsync(receiver, "?limit=2");
        var second = await StatementAsync(receiver, $"?limit=2&before={first.NextCursor}");
        var third = await StatementAsync(receiver, $"?limit=2&before={second.NextCursor}");

        Assert.Equal([5m, 4, 3, 2, 1], first.Lines.Concat(second.Lines).Concat(third.Lines).Select(l => l.Amount));
        Assert.Null(third.NextCursor);
    }

    [Fact]
    public async Task Retry_with_the_same_key_returns_the_first_result()
    {
        var sender = await bank.NewCustomerAsync(balance: 500);
        var receiver = await bank.NewCustomerAsync();
        var key = BankFixture.NewId();

        var first = await (await sender.SendAsync(receiver.Iban, 100, key)).TransferAsync();
        var second = await (await sender.SendAsync(receiver.Iban, 100, key)).TransferAsync();

        Assert.Equal(first, second);
        Assert.Equal(400, await sender.BalanceAsync());
    }

    [Fact]
    public async Task Same_key_with_a_different_amount_is_refused()
    {
        var sender = await bank.NewCustomerAsync(balance: 500);
        var receiver = await bank.NewCustomerAsync();
        var key = BankFixture.NewId();
        await sender.SendAsync(receiver.Iban, 100, key);

        var response = await sender.SendAsync(receiver.Iban, 200, key);

        Assert.Equal("idempotency_key_reused", await response.ErrorCodeAsync());
        Assert.Equal(400, await sender.BalanceAsync());
    }

    [Fact]
    public async Task A_rejection_is_final_for_its_key_even_if_money_arrives_later()
    {
        var sender = await bank.NewCustomerAsync(balance: 50);
        var receiver = await bank.NewCustomerAsync();
        var key = BankFixture.NewId();
        Assert.Equal("insufficient_funds", await (await sender.SendAsync(receiver.Iban, 100, key)).ErrorCodeAsync());
        await DepositAsync(sender, 1_000);

        Assert.Equal("insufficient_funds", await (await sender.SendAsync(receiver.Iban, 100, key)).ErrorCodeAsync());
        Assert.Equal(1_050, await sender.BalanceAsync());

        (await sender.SendAsync(receiver.Iban, 100)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Rejections_have_a_stable_code()
    {
        var sender = await bank.NewCustomerAsync(balance: 60_000);
        var dollars = await bank.NewCustomerAsync(currency: "USD");
        var receiver = await bank.NewCustomerAsync();
        var bankCash = BankCashAccounts.All.Single(a => a.Currency == "TRY").Iban;

        Assert.Equal("destination_not_found", await (await sender.SendAsync(Iban.Generate(), 1)).ErrorCodeAsync());
        Assert.Equal("destination_not_found", await (await sender.SendAsync(bankCash, 1)).ErrorCodeAsync());
        Assert.Equal("same_account", await (await sender.SendAsync(sender.Iban, 1)).ErrorCodeAsync());
        Assert.Equal("currency_mismatch", await (await sender.SendAsync(dollars.Iban, 1)).ErrorCodeAsync());
        Assert.Equal("per_transfer_limit_exceeded",
            await (await sender.SendAsync(receiver.Iban, 50_000.01m)).ErrorCodeAsync());
    }

    [Fact]
    public async Task Frozen_accounts_cannot_send_or_receive()
    {
        var frozen = await bank.NewCustomerAsync(balance: 100);
        var other = await bank.NewCustomerAsync(balance: 100);
        using var teller = await bank.SignInAsync(Roles.Teller);
        var url = $"/api/v1/accounts/{frozen.AccountId}/status";
        var response = await teller.PutAsJsonAsync(url, new { status = "Frozen" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        Assert.Equal("source_account_frozen", await (await frozen.SendAsync(other.Iban, 1)).ErrorCodeAsync());
        Assert.Equal("destination_account_frozen", await (await other.SendAsync(frozen.Iban, 1)).ErrorCodeAsync());

        await teller.PutAsJsonAsync(url, new { status = "Active" });
        (await frozen.SendAsync(other.Iban, 1)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Reversal_sends_the_money_back_once()
    {
        var sender = await bank.NewCustomerAsync(balance: 500);
        var receiver = await bank.NewCustomerAsync();
        var transfer = await (await sender.SendAsync(receiver.Iban, 200)).TransferAsync();
        using var teller = await bank.SignInAsync(Roles.Teller);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => BankFixture.PostAsync(
            teller, $"/api/v1/transfers/{transfer.Id}/reversal", new ReversalRequest("Wrong IBAN"), BankFixture.NewId())));

        var succeeded = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(transfer.Id, (await succeeded.TransferAsync()).ReversesTransferId);
        foreach (var refused in responses.Where(r => r != succeeded))
        {
            Assert.Equal("already_reversed", await refused.ErrorCodeAsync());
        }

        Assert.Equal(500, await sender.BalanceAsync());
        Assert.Equal(0, await receiver.BalanceAsync());
    }

    [Fact]
    public async Task Reversal_is_rejected_when_the_receiver_has_spent_the_money()
    {
        var sender = await bank.NewCustomerAsync(balance: 500);
        var receiver = await bank.NewCustomerAsync();
        var transfer = await (await sender.SendAsync(receiver.Iban, 200)).TransferAsync();
        (await receiver.SendAsync(sender.Iban, 150)).EnsureSuccessStatusCode();
        using var teller = await bank.SignInAsync(Roles.Teller);

        var response = await BankFixture.PostAsync(
            teller, $"/api/v1/transfers/{transfer.Id}/reversal", new ReversalRequest("Wrong IBAN"), BankFixture.NewId());

        Assert.Equal("insufficient_funds", await response.ErrorCodeAsync());
    }

    [Fact]
    public async Task A_deposit_can_be_reversed()
    {
        var customer = await bank.NewCustomerAsync();
        var deposit = await DepositAsync(customer, 300);
        using var teller = await bank.SignInAsync(Roles.Teller);

        var response = await BankFixture.PostAsync(
            teller, $"/api/v1/transfers/{deposit.Id}/reversal", new ReversalRequest("Miscounted"), BankFixture.NewId());

        await response.TransferAsync();
        Assert.Equal(0, await customer.BalanceAsync());
    }

    [Fact]
    public async Task The_database_itself_refuses_to_change_history_or_overdraw()
    {
        var customer = await bank.NewCustomerAsync(balance: 100);

        var update = await Assert.ThrowsAsync<SqlException>(() => bank.ExecuteSqlAsync(
            $"UPDATE LedgerEntries SET Amount = 1000000 WHERE AccountId = {customer.AccountId}"));
        var delete = await Assert.ThrowsAsync<SqlException>(() => bank.ExecuteSqlAsync(
            $"DELETE FROM LedgerEntries WHERE AccountId = {customer.AccountId}"));
        var overdraw = await Assert.ThrowsAsync<SqlException>(() => bank.ExecuteSqlAsync(
            $"UPDATE Accounts SET Balance = -1 WHERE Id = {customer.AccountId}"));

        Assert.Contains("append-only", update.Message, StringComparison.Ordinal);
        Assert.Contains("append-only", delete.Message, StringComparison.Ordinal);
        Assert.Contains("CK_Accounts_Balance_NotNegative", overdraw.Message, StringComparison.Ordinal);
    }

    private static async Task<StatementResponse> StatementAsync(Customer customer, string query = "") =>
        (await customer.Client.GetFromJsonAsync<StatementResponse>(
            $"/api/v1/accounts/{customer.AccountId}/statement{query}", BankFixture.Json))!;

    private async Task<TransferResponse> DepositAsync(Customer customer, decimal amount)
    {
        using var teller = await bank.SignInAsync(Roles.Teller);
        var response = await BankFixture.PostAsync(teller, $"/api/v1/accounts/{customer.AccountId}/deposits",
            new DepositRequest(amount, "Cash"), BankFixture.NewId());
        return await response.TransferAsync();
    }
}