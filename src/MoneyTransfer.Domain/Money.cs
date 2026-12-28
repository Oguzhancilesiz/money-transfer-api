namespace MoneyTransfer.Domain;

/// <summary>Amounts are always <see cref="decimal"/> with two decimal places. Binary floating point is never used.</summary>
public static class Money
{
    public const int Scale = 2;
    public const decimal MaxAmount = 999_999_999_999.99m;

    public static bool IsValidAmount(decimal amount) =>
        amount > 0 && amount <= MaxAmount && decimal.Round(amount, Scale) == amount;
}

public static class Currencies
{
    public static readonly IReadOnlyList<string> Supported = ["TRY", "USD", "EUR"];

    public static bool IsSupported(string? currency) => currency is not null && Supported.Contains(currency);
}