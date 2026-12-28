using System.ComponentModel.DataAnnotations;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

using MoneyTransfer.Api.Security;
using MoneyTransfer.Domain;
using MoneyTransfer.Infrastructure;

namespace MoneyTransfer.Api.Endpoints;

public static partial class AccountEndpoints
{
    public static void MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var customer = app.MapGroup("/accounts").WithTags("Accounts").RequireAuthorization(Roles.Customer);
        customer.MapPost("/", OpenAsync).WithSummary("Open an account");
        customer.MapGet("/", ListAsync).WithSummary("List my accounts");
        customer.MapGet("/{id:guid}", GetAsync).WithName("GetAccount").WithSummary("Get one account with its balance");
        customer.MapGet("/{id:guid}/statement", StatementAsync).WithSummary("Transaction history, newest first");

        app.MapPut("/accounts/{id:guid}/status", SetStatusAsync)
            .WithTags("Bank staff")
            .WithSummary("Freeze or unfreeze an account")
            .RequireAuthorization(Roles.Teller);
    }

    private static async Task<CreatedAtRoute<AccountResponse>> OpenAsync(
        OpenAccountRequest request, HttpContext http, BankingDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var account = Account.OpenForCustomer(http.User.Identity!.Name!, request.Currency, clock.GetUtcNow());
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return TypedResults.CreatedAtRoute(AccountResponse.From(account), "GetAccount", new { id = account.Id });
    }

    private static async Task<Ok<List<AccountResponse>>> ListAsync(
        HttpContext http, BankingDbContext db, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.CustomerId == http.User.Identity!.Name)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);
        return TypedResults.Ok(accounts.ConvertAll(AccountResponse.From));
    }

    private static async Task<Results<Ok<AccountResponse>, ProblemHttpResult>> GetAsync(
        Guid id, HttpContext http, BankingDbContext db, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == id && a.CustomerId == http.User.Identity!.Name, ct);
        return account is null ? Problems.NotFound("account") : TypedResults.Ok(AccountResponse.From(account));
    }

    private static async Task<Results<Ok<StatementResponse>, ProblemHttpResult>> StatementAsync(
        Guid id,
        HttpContext http,
        BankingDbContext db,
        CancellationToken ct,
        long? before = null,
        [Range(1, 100)] int limit = 20)
    {
        if (!await db.Accounts.AnyAsync(a => a.Id == id && a.CustomerId == http.User.Identity!.Name, ct))
        {
            return Problems.NotFound("account");
        }

        // Keyset pagination: page 1000 costs the same as page 1, and new entries do not shift the pages.
        var lines = await db.LedgerEntries
            .Where(e => e.AccountId == id && (before == null || e.Id < before))
            .OrderByDescending(e => e.Id)
            .Take(limit + 1)
            .Join(db.Transfers, e => e.TransferId, t => t.Id, (e, t) => new { Entry = e, Transfer = t })
            .OrderByDescending(x => x.Entry.Id)
            .Select(x => new StatementLine(
                x.Entry.Id, x.Transfer.Id, x.Transfer.Type, x.Entry.Amount, x.Entry.BalanceAfter,
                x.Transfer.Description, x.Entry.CreatedAt))
            .ToListAsync(ct);

        var page = lines.Take(limit).ToList();
        return TypedResults.Ok(new StatementResponse(page, lines.Count > limit ? page[^1].EntryId : null));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> SetStatusAsync(
        Guid id,
        AccountStatusRequest request,
        HttpContext http,
        BankingDbContext db,
        ILogger<Account> logger,
        CancellationToken ct)
    {
        var updated = await db.Accounts
            .Where(a => a.Id == id && a.Type == AccountType.Customer)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Status, request.Status!.Value), ct);
        if (updated == 0)
        {
            return Problems.NotFound("account");
        }

        LogStatusChanged(logger, id, request.Status!.Value, http.User.Identity!.Name!);
        return TypedResults.NoContent();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId} set to {Status} by {StaffId}")]
    private static partial void LogStatusChanged(ILogger logger, Guid accountId, AccountStatus status, string staffId);
}