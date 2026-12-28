using System.ComponentModel.DataAnnotations;

using MoneyTransfer.Domain;

namespace MoneyTransfer.Api;

public sealed record OpenAccountRequest([property: Required, SupportedCurrency] string Currency);

public sealed record DepositRequest([property: ValidAmount] decimal Amount, [property: StringLength(140)] string? Description);

public sealed record TransferRequest(
    [property: Required] Guid? FromAccountId,
    [property: Required, ValidIban] string ToIban,
    [property: ValidAmount] decimal Amount,
    [property: Required, SupportedCurrency] string Currency,
    [property: StringLength(140)] string? Description);

public sealed record ReversalRequest([property: Required, StringLength(140, MinimumLength = 3)] string Reason);

public sealed record AccountStatusRequest([property: Required, EnumDataType(typeof(AccountStatus))] AccountStatus? Status);

public sealed record AccountResponse(
    Guid Id, string Iban, string Currency, decimal Balance, AccountStatus Status, DateTimeOffset CreatedAt)
{
    public static AccountResponse From(Account a) => new(a.Id, a.Iban, a.Currency, a.Balance, a.Status, a.CreatedAt);
}

public sealed record TransferResponse(
    Guid Id,
    TransferType Type,
    TransferStatus Status,
    RejectionReason? RejectionReason,
    Guid FromAccountId,
    string ToIban,
    decimal Amount,
    string Currency,
    string? Description,
    Guid? ReversesTransferId,
    DateTimeOffset CreatedAt)
{
    public static TransferResponse From(Transfer t) => new(
        t.Id, t.Type, t.Status, t.RejectionReason, t.FromAccountId, t.ToIban, t.Amount, t.Currency, t.Description,
        t.ReversesTransferId, t.CreatedAt);
}

public sealed record StatementLine(
    long EntryId,
    Guid TransferId,
    TransferType Type,
    decimal Amount,
    decimal BalanceAfter,
    string? Description,
    DateTimeOffset CreatedAt);

/// <param name="Lines">Newest first.</param>
/// <param name="NextCursor">Send as <c>before</c> to get the next page. Null on the last page.</param>
public sealed record StatementResponse(IReadOnlyList<StatementLine> Lines, long? NextCursor);

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class ValidAmountAttribute() : ValidationAttribute("The amount must be positive with at most two decimals.")
{
    public override bool IsValid(object? value) => value is decimal amount && Money.IsValidAmount(amount);
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class ValidIbanAttribute() : ValidationAttribute("This is not a valid Turkish IBAN.")
{
    public override bool IsValid(object? value) => value is null || value is string s && Iban.IsValid(Iban.Normalize(s));
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class SupportedCurrencyAttribute() : ValidationAttribute("The currency must be TRY, USD or EUR.")
{
    public override bool IsValid(object? value) => value is null || Currencies.IsSupported(value as string);
}