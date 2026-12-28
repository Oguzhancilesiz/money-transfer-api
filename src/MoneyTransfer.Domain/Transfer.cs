namespace MoneyTransfer.Domain;

public enum TransferType
{
    Transfer,
    Deposit,
    Reversal,
}

public enum TransferStatus
{
    Completed,
    Rejected,
}

/// <summary>
/// One attempt to move money. A business rejection (such as insufficient funds) is stored too: it is part of the
/// audit trail, and a retry with the same idempotency key gets the same answer.
/// </summary>
public sealed class Transfer
{
    private readonly List<LedgerEntry> _entries = [];

    private Transfer()
    {
    }

    public Guid Id { get; private set; }
    public TransferType Type { get; private set; }
    public TransferStatus Status { get; private set; }
    public RejectionReason? RejectionReason { get; private set; }
    public required string InitiatedBy { get; init; }
    public required string IdempotencyKey { get; init; }
    public required string RequestHash { get; init; }
    public Guid FromAccountId { get; private set; }
    public Guid? ToAccountId { get; private set; }
    public required string ToIban { get; init; }
    public decimal Amount { get; private set; }
    public required string Currency { get; init; }
    public string? Description { get; private set; }
    public Guid? ReversesTransferId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public IReadOnlyCollection<LedgerEntry> Entries => _entries;

    public static Transfer Post(TransferOrder order, Account source, Account destination, DateTimeOffset now)
    {
        if (!Money.IsValidAmount(order.Amount))
        {
            throw new ArgumentException("The amount must be positive with at most two decimals.", nameof(order));
        }

        if (source.Id == destination.Id || source.Currency != destination.Currency || source.Currency != order.Currency)
        {
            throw new InvalidOperationException("A transfer needs two different accounts in the same currency.");
        }

        var transfer = New(order, source.Id, destination.Id, TransferStatus.Completed, now);
        transfer.AddEntry(source, -order.Amount, now);
        transfer.AddEntry(destination, order.Amount, now);
        return transfer;
    }

    public static Transfer Reject(
        TransferOrder order, Guid sourceId, Guid? destinationId, RejectionReason reason, DateTimeOffset now)
    {
        var transfer = New(order, sourceId, destinationId, TransferStatus.Rejected, now);
        transfer.RejectionReason = reason;
        return transfer;
    }

    private static Transfer New(
        TransferOrder order, Guid sourceId, Guid? destinationId, TransferStatus status, DateTimeOffset now) => new()
        {
            Id = Guid.CreateVersion7(now),
            Type = order.Type,
            Status = status,
            InitiatedBy = order.InitiatedBy,
            IdempotencyKey = order.IdempotencyKey,
            RequestHash = order.ComputeHash(),
            FromAccountId = sourceId,
            ToAccountId = destinationId,
            ToIban = order.ToIban,
            Amount = order.Amount,
            Currency = order.Currency,
            Description = order.Description,
            ReversesTransferId = order.ReversesTransferId,
            CreatedAt = now,
        };

    private void AddEntry(Account account, decimal signedAmount, DateTimeOffset now)
    {
        account.Apply(signedAmount);
        _entries.Add(new LedgerEntry(Id, account.Id, signedAmount, account.Balance, now));
    }
}

/// <summary>One line of the append-only double-entry ledger. The entries of a transfer always add up to zero.</summary>
public sealed class LedgerEntry(
    Guid transferId, Guid accountId, decimal amount, decimal balanceAfter, DateTimeOffset createdAt)
{
    public long Id { get; private set; }
    public Guid TransferId { get; private set; } = transferId;
    public Guid AccountId { get; private set; } = accountId;

    /// <summary>Negative for money out, positive for money in.</summary>
    public decimal Amount { get; private set; } = amount;

    public decimal BalanceAfter { get; private set; } = balanceAfter;
    public DateTimeOffset CreatedAt { get; private set; } = createdAt;
}