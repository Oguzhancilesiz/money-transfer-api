using MoneyTransfer.Domain;

namespace MoneyTransfer.Infrastructure;

public sealed class TransferLimitOptions
{
    public const string Section = "TransferLimits";

    /// <summary>The daily limit resets at midnight in this time zone.</summary>
    public string TimeZone { get; init; } = "Europe/Istanbul";

    /// <summary>Limits per currency code.</summary>
    public Dictionary<string, TransferLimit> Currencies { get; init; } = [];

    public bool IsComplete() =>
        TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out _)
        && Domain.Currencies.Supported.All(c =>
            Currencies.TryGetValue(c, out var limit) && limit.PerTransfer > 0 && limit.Daily >= limit.PerTransfer);

    public DateTimeOffset StartOfDay(DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        var midnight = TimeZoneInfo.ConvertTime(now, zone).Date;
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }
}