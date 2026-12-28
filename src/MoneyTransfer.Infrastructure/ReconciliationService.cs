using Microsoft.EntityFrameworkCore;

using MoneyTransfer.Domain;

namespace MoneyTransfer.Infrastructure;

public sealed record BalanceMismatch(Guid AccountId, decimal Balance, decimal LedgerTotal);

public sealed record CurrencyTotal(string Currency, decimal Total);

public sealed record ReconciliationReport(
    bool IsBalanced,
    IReadOnlyList<BalanceMismatch> AccountMismatches,
    IReadOnlyList<Guid> UnbalancedTransfers,
    IReadOnlyList<CurrencyTotal> CurrencyTotals);

/// <summary>
/// Proves the books are right: every balance equals the sum of its ledger entries, every completed transfer has two
/// entries that add up to zero, and so does each currency.
/// </summary>
public sealed class ReconciliationService(BankingDbContext db)
{
    public async Task<ReconciliationReport> RunAsync(CancellationToken ct)
    {
        // Each query is one statement, so with READ_COMMITTED_SNAPSHOT it sees one consistent moment in time and
        // does not block running transfers.
        var mismatches = await db.Accounts
            .Select(a => new
            {
                a.Id,
                a.Balance,
                Total = db.LedgerEntries.Where(e => e.AccountId == a.Id).Sum(e => (decimal?)e.Amount) ?? 0,
            })
            .Where(x => x.Balance != x.Total)
            .Select(x => new BalanceMismatch(x.Id, x.Balance, x.Total))
            .ToListAsync(ct);

        var unbalanced = await db.Transfers
            .Where(t => t.Status == TransferStatus.Completed
                ? t.Entries.Count != 2 || t.Entries.Sum(e => e.Amount) != 0
                : t.Entries.Count != 0)
            .Select(t => t.Id)
            .ToListAsync(ct);

        var totals = await db.LedgerEntries
            .Join(db.Accounts, e => e.AccountId, a => a.Id, (e, a) => new { a.Currency, e.Amount })
            .GroupBy(x => x.Currency)
            .Select(g => new CurrencyTotal(g.Key, g.Sum(x => x.Amount)))
            .ToListAsync(ct);

        var isBalanced = mismatches.Count == 0 && unbalanced.Count == 0 && totals.All(t => t.Total == 0);
        return new ReconciliationReport(isBalanced, mismatches, unbalanced, totals);
    }
}