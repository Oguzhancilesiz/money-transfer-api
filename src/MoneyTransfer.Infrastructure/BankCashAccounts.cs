using MoneyTransfer.Domain;

namespace MoneyTransfer.Infrastructure;

/// <summary>The bank's own cash accounts, one per currency. They are created by the first migration.</summary>
public static class BankCashAccounts
{
    public sealed record BankCashAccount(Guid Id, string Iban, string Currency);

    public static readonly IReadOnlyList<BankCashAccount> All =
    [
        New("00000000-0000-0000-0000-000000000001", "0000000000000001", "TRY"),
        New("00000000-0000-0000-0000-000000000002", "0000000000000002", "USD"),
        New("00000000-0000-0000-0000-000000000003", "0000000000000003", "EUR"),
    ];

    public static Guid IdFor(string currency) => All.Single(a => a.Currency == currency).Id;

    private static BankCashAccount New(string id, string accountNumber, string currency) =>
        new(Guid.Parse(id), Iban.Create(Iban.BankCode, accountNumber), currency);
}