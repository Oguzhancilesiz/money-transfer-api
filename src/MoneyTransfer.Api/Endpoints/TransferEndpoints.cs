using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using MoneyTransfer.Api.Security;
using MoneyTransfer.Domain;
using MoneyTransfer.Infrastructure;

namespace MoneyTransfer.Api.Endpoints;

public static class TransferEndpoints
{
    private const string ReplayedHeader = "Idempotency-Replayed";

    public static void MapTransferEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/transfers", CreateAsync)
            .WithTags("Transfers")
            .WithSummary("Send money to an IBAN")
            .RequireAuthorization(Roles.Customer)
            .AddEndpointFilter<IdempotencyKeyFilter>();

        app.MapGet("/transfers/{id:guid}", GetAsync)
            .WithName("GetTransfer")
            .WithTags("Transfers")
            .WithSummary("Get one transfer")
            .RequireAuthorization();

        app.MapPost("/accounts/{id:guid}/deposits", DepositAsync)
            .WithTags("Bank staff")
            .WithSummary("Cash deposit at the counter")
            .RequireAuthorization(Roles.Teller)
            .AddEndpointFilter<IdempotencyKeyFilter>();

        app.MapPost("/transfers/{id:guid}/reversal", ReverseAsync)
            .WithTags("Bank staff")
            .WithSummary("Send the money of a transfer back")
            .RequireAuthorization(Roles.Teller)
            .AddEndpointFilter<IdempotencyKeyFilter>();
    }

    private static async Task<Results<CreatedAtRoute<TransferResponse>, ProblemHttpResult>> CreateAsync(
        TransferRequest request,
        [FromHeader(Name = IdempotencyKeyFilter.Header)] string? idempotencyKey,
        HttpContext http,
        BankingDbContext db,
        TransferService transfers,
        CancellationToken ct)
    {
        var customerId = http.User.Identity!.Name!;
        var isOwner = await db.Accounts.AnyAsync(a => a.Id == request.FromAccountId && a.CustomerId == customerId, ct);
        if (!isOwner)
        {
            return Problems.NotFound("account");
        }

        return await ExecuteAsync(http, transfers, new TransferOrder
        {
            Type = TransferType.Transfer,
            InitiatedBy = customerId,
            IdempotencyKey = idempotencyKey!,
            FromAccountId = request.FromAccountId!.Value,
            ToIban = Iban.Normalize(request.ToIban),
            Amount = request.Amount,
            Currency = request.Currency,
            Description = request.Description,
        }, ct);
    }

    private static async Task<Results<CreatedAtRoute<TransferResponse>, ProblemHttpResult>> DepositAsync(
        Guid id,
        DepositRequest request,
        [FromHeader(Name = IdempotencyKeyFilter.Header)] string? idempotencyKey,
        HttpContext http,
        BankingDbContext db,
        TransferService transfers,
        CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == id && a.Type == AccountType.Customer, ct);
        if (account is null)
        {
            return Problems.NotFound("account");
        }

        return await ExecuteAsync(http, transfers, new TransferOrder
        {
            Type = TransferType.Deposit,
            InitiatedBy = http.User.Identity!.Name!,
            IdempotencyKey = idempotencyKey!,
            FromAccountId = BankCashAccounts.IdFor(account.Currency),
            ToIban = account.Iban,
            Amount = request.Amount,
            Currency = account.Currency,
            Description = request.Description,
        }, ct);
    }

    private static async Task<Results<CreatedAtRoute<TransferResponse>, ProblemHttpResult>> ReverseAsync(
        Guid id,
        ReversalRequest request,
        [FromHeader(Name = IdempotencyKeyFilter.Header)] string? idempotencyKey,
        HttpContext http,
        BankingDbContext db,
        TransferService transfers,
        CancellationToken ct)
    {
        var original = await db.Transfers.AsNoTracking().SingleOrDefaultAsync(
            t => t.Id == id && t.Status == TransferStatus.Completed && t.Type != TransferType.Reversal, ct);
        if (original is null)
        {
            return Problems.NotFound("transfer");
        }

        var originalSourceIban = await db.Accounts
            .Where(a => a.Id == original.FromAccountId).Select(a => a.Iban).SingleAsync(ct);

        return await ExecuteAsync(http, transfers, new TransferOrder
        {
            Type = TransferType.Reversal,
            InitiatedBy = http.User.Identity!.Name!,
            IdempotencyKey = idempotencyKey!,
            FromAccountId = original.ToAccountId!.Value,
            ToIban = originalSourceIban,
            Amount = original.Amount,
            Currency = original.Currency,
            Description = request.Reason,
            ReversesTransferId = original.Id,
        }, ct);
    }

    private static async Task<Results<Ok<TransferResponse>, ProblemHttpResult>> GetAsync(
        Guid id, HttpContext http, BankingDbContext db, CancellationToken ct)
    {
        var userId = http.User.Identity!.Name;
        var isStaff = http.User.IsInRole(Roles.Teller) || http.User.IsInRole(Roles.Auditor);

        // The receiver sees completed transfers only, not the sender's failed attempts.
        var transfer = await db.Transfers.AsNoTracking().SingleOrDefaultAsync(
            t => t.Id == id
                && (isStaff
                    || db.Accounts.Any(a => a.Id == t.FromAccountId && a.CustomerId == userId)
                    || t.Status == TransferStatus.Completed
                        && db.Accounts.Any(a => a.Id == t.ToAccountId && a.CustomerId == userId)),
            ct);
        return transfer is null ? Problems.NotFound("transfer") : TypedResults.Ok(TransferResponse.From(transfer));
    }

    private static async Task<Results<CreatedAtRoute<TransferResponse>, ProblemHttpResult>> ExecuteAsync(
        HttpContext http, TransferService transfers, TransferOrder order, CancellationToken ct)
    {
        TransferResult result;
        try
        {
            result = await transfers.ExecuteAsync(order, ct);
        }
        catch (IdempotencyKeyReusedException ex)
        {
            return Problems.Create(StatusCodes.Status422UnprocessableEntity, "idempotency_key_reused", ex.Message);
        }

        // A replay returns the same answer as the first call. The header lets the client tell them apart.
        http.Response.Headers[ReplayedHeader] = result.Replayed ? "true" : "false";

        return result.Transfer.Status == TransferStatus.Rejected
            ? Problems.Rejected(result.Transfer)
            : TypedResults.CreatedAtRoute(
                TransferResponse.From(result.Transfer), "GetTransfer", new { id = result.Transfer.Id });
    }
}