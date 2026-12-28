using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using MoneyTransfer.Api;
using MoneyTransfer.Api.Endpoints;
using MoneyTransfer.Api.Security;
using MoneyTransfer.Infrastructure;

using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(MoneyTransfer.IntegrationTests.BankFixture))]

namespace MoneyTransfer.IntegrationTests;

/// <summary>
/// The real API in front of a real SQL Server in Docker. In-memory databases have no locks, so they cannot prove
/// anything about concurrent money movements.
/// </summary>
public sealed class BankFixture : IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly MsSqlContainer _database = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
    private WebApplicationFactory<Program>? _app;

    public async ValueTask InitializeAsync()
    {
        await _database.StartAsync();
        var connectionString = _database.GetConnectionString().Replace("Database=master", "Database=Banking", StringComparison.Ordinal);

        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.UseSetting("ConnectionStrings:Banking", connectionString);
            host.UseSetting("Database:MigrateOnStartup", "true");
            host.UseSetting("RateLimit:RequestsPerMinute", "100000");
            host.UseSetting("Logging:LogLevel:Default", "Warning");
        });
        _app.CreateClient().Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        await _database.DisposeAsync();
    }

    public HttpClient Anonymous() => _app!.CreateClient();

    public async Task<HttpClient> SignInAsync(string role, string? userId = null)
    {
        var client = _app!.CreateClient();
        var response = await client.PostAsJsonAsync("/dev/token", new DevTokenRequest(userId ?? NewId(), role));
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<DevTokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    public async Task<Customer> NewCustomerAsync(decimal balance = 0, string currency = "TRY")
    {
        var client = await SignInAsync(Roles.Customer);
        var response = await client.PostAsJsonAsync("/api/v1/accounts", new OpenAccountRequest(currency));
        response.EnsureSuccessStatusCode();
        var account = (await response.Content.ReadFromJsonAsync<AccountResponse>(Json))!;

        if (balance > 0)
        {
            using var teller = await SignInAsync(Roles.Teller);
            using var deposit = await PostAsync(
                teller, $"/api/v1/accounts/{account.Id}/deposits", new DepositRequest(balance, null), NewId());
            deposit.EnsureSuccessStatusCode();
        }

        return new Customer(client, account.Id, account.Iban);
    }

    public async Task<ReconciliationReport> ReconcileAsync()
    {
        using var auditor = await SignInAsync(Roles.Auditor);
        return (await auditor.GetFromJsonAsync<ReconciliationReport>("/api/v1/reconciliation", Json))!;
    }

    public async Task<T> QueryAsync<T>(Func<BankingDbContext, Task<T>> query)
    {
        await using var scope = _app!.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<BankingDbContext>());
    }

    public Task<int> ExecuteSqlAsync(FormattableString sql) => QueryAsync(db => db.Database.ExecuteSqlAsync(sql));

    public static string NewId() => Guid.NewGuid().ToString();

    public static Task<HttpResponseMessage> PostAsync<T>(HttpClient client, string url, T body, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: Json) };
        if (key is not null)
        {
            request.Headers.Add(IdempotencyKeyFilter.Header, key);
        }

        return client.SendAsync(request);
    }
}

public sealed record Customer(HttpClient Client, Guid AccountId, string Iban)
{
    public Task<HttpResponseMessage> SendAsync(string toIban, decimal amount, string? key = null, string currency = "TRY") =>
        BankFixture.PostAsync(Client, "/api/v1/transfers",
            new TransferRequest(AccountId, toIban, amount, currency, null), key ?? BankFixture.NewId());

    public async Task<decimal> BalanceAsync() =>
        (await Client.GetFromJsonAsync<AccountResponse>($"/api/v1/accounts/{AccountId}", BankFixture.Json))!.Balance;
}

public static class ResponseExtensions
{
    public static async Task<TransferResponse> TransferAsync(this HttpResponseMessage response)
    {
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TransferResponse>(BankFixture.Json))!;
    }

    public static async Task<string?> ErrorCodeAsync(this HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        return problem.GetProperty("code").GetString();
    }
}