using System.Security.Cryptography;
using System.Text.Json;

namespace MoneyTransfer.Domain;

/// <summary>What the caller asked for, before any rule has been checked.</summary>
public sealed record TransferOrder
{
    public required TransferType Type { get; init; }
    public required string InitiatedBy { get; init; }
    public required string IdempotencyKey { get; init; }
    public required Guid FromAccountId { get; init; }
    public required string ToIban { get; init; }
    public required decimal Amount { get; init; }
    public required string Currency { get; init; }
    public string? Description { get; init; }
    public Guid? ReversesTransferId { get; init; }

    /// <summary>
    /// Fingerprint of the request. The same idempotency key with a different fingerprint is a client bug and is
    /// refused. JSON is used as the canonical form, so that no two different requests can produce the same text.
    /// </summary>
    public string ComputeHash()
    {
        // Dividing by 1.000... drops trailing zeros: 100 and 100.00 are the same amount.
        var amount = Amount / 1.0000000000000000000000000000m;
        var canonical = JsonSerializer.SerializeToUtf8Bytes(
            new { Type, FromAccountId, ToIban, amount, Currency, Description, ReversesTransferId });
        return Convert.ToHexString(SHA256.HashData(canonical));
    }
}