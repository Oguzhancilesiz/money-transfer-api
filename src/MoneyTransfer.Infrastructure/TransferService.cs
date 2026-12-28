using System.Data;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using MoneyTransfer.Domain;

namespace MoneyTransfer.Infrastructure;

/// <param name="Transfer">The stored result.</param>
/// <param name="Replayed">True when the key was already used and nothing was executed this time.</param>
public sealed record TransferResult(Transfer Transfer, bool Replayed);

/// <summary>The idempotency key was already used for a different request.</summary>
public sealed class IdempotencyKeyReusedException()
    : Exception("This idempotency key was already used for a different request.");

/// <summary>
/// The only place where money moves. Each order runs in one database transaction:
/// lock both accounts, check the rules, write the transfer and its ledger entries, update the balances.
/// </summary>
public sealed partial class TransferService(
    BankingDbContext db,
    TimeProvider clock,
    IOptions<TransferLimitOptions> limits,
    ILogger<TransferService> logger)
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    public async Task<TransferResult> ExecuteAsync(TransferOrder order, CancellationToken ct)
    {
        // The strategy retries transient errors such as a lost connection or a deadlock. That is safe even when the
        // connection drops during COMMIT and nobody knows if it succeeded: the retry finds the idempotency key.
        var result = await db.Database.CreateExecutionStrategy()
            .ExecuteAsync(token => ExecuteOnceAsync(order, token), ct);

        LogResult(result.Transfer.Id, result.Transfer.Type, result.Transfer.Status, result.Transfer.RejectionReason,
            result.Replayed);
        return result;
    }

    private async Task<TransferResult> ExecuteOnceAsync(TransferOrder order, CancellationToken ct)
    {
        db.ChangeTracker.Clear();

        if (await FindReplayAsync(order, ct) is { } earlier)
        {
            return earlier;
        }

        // Bank cash accounts are not reachable by IBAN, only by staff operations.
        var destinationId = await db.Accounts
            .Where(a => a.Iban == order.ToIban && (a.Type == AccountType.Customer || order.Type == TransferType.Reversal))
            .Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var locked = await LockAccountsAsync(order.FromAccountId, destinationId, ct);

        // A request with the same key may have finished while this one waited for the locks.
        if (await FindReplayAsync(order, ct) is { } concurrent)
        {
            return concurrent;
        }

        var source = locked[order.FromAccountId];
        var destination = destinationId is { } id ? locked[id] : null;
        var now = clock.GetUtcNow();
        var rejection = await CheckAsync(order, source, destination, now, ct);

        var transfer = rejection is { } reason
            ? Transfer.Reject(order, source.Id, destinationId, reason, now)
            : Transfer.Post(order, source, destination!, now);

        db.Transfers.Add(transfer);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsDuplicateIdempotencyKey(ex))
        {
            // Same key, different source account: the locks did not serialise the two requests, the unique index did.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await FindReplayAsync(order, ct) ?? throw new InvalidOperationException("Lost idempotency record.", ex);
        }

        await transaction.CommitAsync(ct);
        return new TransferResult(transfer, Replayed: false);
    }

    /// <summary>
    /// Takes update locks in a fixed order. Without the fixed order, A→B and B→A at the same time would each hold
    /// one account and wait for the other: a deadlock.
    /// </summary>
    private async Task<Dictionary<Guid, Account>> LockAccountsAsync(Guid sourceId, Guid? destinationId, CancellationToken ct)
    {
        var ids = new HashSet<Guid> { sourceId };
        if (destinationId is { } id)
        {
            ids.Add(id);
        }

        var accounts = new Dictionary<Guid, Account>();
        foreach (var accountId in ids.Order())
        {
            var rows = await db.Accounts
                .FromSql($"SELECT * FROM Accounts WITH (UPDLOCK, ROWLOCK) WHERE Id = {accountId}")
                .ToListAsync(ct);
            accounts.Add(accountId, rows.Single());
        }

        return accounts;
    }

    private async Task<RejectionReason?> CheckAsync(
        TransferOrder order, Account source, Account? destination, DateTimeOffset now, CancellationToken ct)
    {
        if (order.ReversesTransferId is { } originalId && await db.Transfers.AnyAsync(
                t => t.ReversesTransferId == originalId && t.Status == TransferStatus.Completed, ct))
        {
            return RejectionReason.AlreadyReversed;
        }

        var startOfDay = limits.Value.StartOfDay(now);
        var sentToday = order.Type != TransferType.Transfer
            ? 0
            : await db.Transfers
                .Where(t => t.FromAccountId == source.Id
                    && t.CreatedAt >= startOfDay
                    && t.Type == TransferType.Transfer
                    && t.Status == TransferStatus.Completed)
                .SumAsync(t => t.Amount, ct);

        return TransferPolicy.Check(order, source, destination, limits.Value.Currencies[order.Currency], sentToday);
    }

    private async Task<TransferResult?> FindReplayAsync(TransferOrder order, CancellationToken ct)
    {
        var existing = await db.Transfers.AsNoTracking().SingleOrDefaultAsync(
            t => t.InitiatedBy == order.InitiatedBy && t.IdempotencyKey == order.IdempotencyKey, ct);

        if (existing is null)
        {
            return null;
        }

        return existing.RequestHash == order.ComputeHash()
            ? new TransferResult(existing, Replayed: true)
            : throw new IdempotencyKeyReusedException();
    }

    private static bool IsDuplicateIdempotencyKey(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: UniqueIndexViolation or UniqueConstraintViolation } sql
        && sql.Message.Contains(BankingDbContext.IdempotencyIndex, StringComparison.Ordinal);

    // Only ids are logged. IBANs, amounts and customer data stay out of the logs.
    [LoggerMessage(Level = LogLevel.Information,
        Message = "Transfer {TransferId} ({Type}) {Status}, reason {Reason}, replayed {Replayed}")]
    private partial void LogResult(
        Guid transferId, TransferType type, TransferStatus status, RejectionReason? reason, bool replayed);
}