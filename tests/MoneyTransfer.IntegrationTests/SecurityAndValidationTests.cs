using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using MoneyTransfer.Api;
using MoneyTransfer.Api.Security;

namespace MoneyTransfer.IntegrationTests;

public class SecurityAndValidationTests(BankFixture bank)
{
    [Fact]
    public async Task Requests_without_a_valid_token_are_refused()
    {
        using var client = bank.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/accounts")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "forged.token.value");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/accounts")).StatusCode);
    }

    [Fact]
    public async Task Customers_cannot_see_or_use_the_accounts_of_others()
    {
        var victim = await bank.NewCustomerAsync(balance: 100);
        var attacker = await bank.NewCustomerAsync();
        var asAttacker = victim with { Client = attacker.Client };
        var transfer = await (await victim.SendAsync((await bank.NewCustomerAsync()).Iban, 10)).TransferAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await asAttacker.SendAsync(attacker.Iban, 1)).StatusCode);
        string[] urls =
        [
            $"/api/v1/accounts/{victim.AccountId}",
            $"/api/v1/accounts/{victim.AccountId}/statement",
            $"/api/v1/transfers/{transfer.Id}",
        ];
        foreach (var url in urls)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await attacker.Client.GetAsync(url)).StatusCode);
        }

        Assert.Equal(90, await victim.BalanceAsync());
    }

    [Fact]
    public async Task User_ids_are_case_sensitive()
    {
        var id = BankFixture.NewId();
        using var lower = await bank.SignInAsync(Roles.Customer, $"user-{id}");
        using var upper = await bank.SignInAsync(Roles.Customer, $"USER-{id}");
        await lower.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest("TRY"));

        Assert.Single((await lower.GetFromJsonAsync<List<AccountResponse>>("/api/v1/accounts", BankFixture.Json))!);
        Assert.Empty((await upper.GetFromJsonAsync<List<AccountResponse>>("/api/v1/accounts", BankFixture.Json))!);
    }

    [Fact]
    public async Task The_receiver_does_not_see_rejected_attempts()
    {
        var sender = await bank.NewCustomerAsync(balance: 10);
        var receiver = await bank.NewCustomerAsync();
        var completed = await (await sender.SendAsync(receiver.Iban, 5)).TransferAsync();
        var rejection = await (await sender.SendAsync(receiver.Iban, 50)).Content
            .ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var rejectedUrl = $"/api/v1/transfers/{rejection.GetProperty("transferId").GetGuid()}";

        Assert.Equal(HttpStatusCode.OK, (await receiver.Client.GetAsync($"/api/v1/transfers/{completed.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sender.Client.GetAsync(rejectedUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await receiver.Client.GetAsync(rejectedUrl)).StatusCode);
    }

    [Fact]
    public async Task Staff_operations_need_a_staff_role()
    {
        var customer = await bank.NewCustomerAsync();

        var deposit = await BankFixture.PostAsync(customer.Client, $"/api/v1/accounts/{customer.AccountId}/deposits",
            new DepositRequest(1_000_000, null), BankFixture.NewId());
        var audit = await customer.Client.GetAsync("/api/v1/reconciliation");

        Assert.Equal(HttpStatusCode.Forbidden, deposit.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, audit.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    [InlineData("has spaces in it")]
    public async Task A_usable_idempotency_key_is_mandatory(string? key)
    {
        var customer = await bank.NewCustomerAsync(balance: 10);

        var response = await BankFixture.PostAsync(customer.Client, "/api/v1/transfers",
            new TransferRequest(customer.AccountId, customer.Iban, 1, "TRY", null), key);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("idempotency_key_required", await response.ErrorCodeAsync());
    }

    [Theory]
    [InlineData("""{ "toIban": "TR330006100519786457841326", "amount": -5, "currency": "TRY" }""")]
    [InlineData("""{ "toIban": "TR330006100519786457841326", "amount": 1.005, "currency": "TRY" }""")]
    [InlineData("""{ "toIban": "TR340006100519786457841326", "amount": 5, "currency": "TRY" }""")]
    [InlineData("""{ "toIban": "TR330006100519786457841326", "amount": 5, "currency": "XXX" }""")]
    [InlineData("""{ "amount": 5, "currency": "TRY" }""")]
    [InlineData("""{ "toIban": "TR330006100519786457841326", "amount": 5, "currency": "TRY", "fromAccountId": null }""")]
    [InlineData("not json")]
    public async Task Malformed_requests_are_refused(string json)
    {
        using var client = await bank.SignInAsync(Roles.Customer);
        if (!json.Contains("fromAccountId", StringComparison.Ordinal))
        {
            json = json.Replace("{", $$"""{ "fromAccountId": "{{Guid.NewGuid()}}",""", StringComparison.Ordinal);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/transfers")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            Headers = { { "Idempotency-Key", BankFixture.NewId() } },
        };

        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Demo_page_and_health_endpoints_answer()
    {
        using var client = bank.Anonymous();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }
}