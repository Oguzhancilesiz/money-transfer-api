namespace MoneyTransfer.Domain;

public enum RejectionReason
{
    DestinationNotFound,
    SameAccount,
    CurrencyMismatch,
    SourceAccountFrozen,
    DestinationAccountFrozen,
    PerTransferLimitExceeded,
    DailyLimitExceeded,
    InsufficientFunds,
    AlreadyReversed,
}

public sealed record TransferLimit(decimal PerTransfer, decimal Daily);

/// <summary>
/// The business rules, as a pure function. The caller must hold the locks on both accounts, otherwise the balance and
/// the daily total could change between this check and the posting.
/// </summary>
public static class TransferPolicy
{
    public static RejectionReason? Check(
        TransferOrder order, Account source, Account? destination, TransferLimit limit, decimal sentToday)
    {
        if (destination is null)
        {
            return RejectionReason.DestinationNotFound;
        }

        if (source.Id == destination.Id)
        {
            return RejectionReason.SameAccount;
        }

        if (source.Currency != order.Currency || destination.Currency != order.Currency)
        {
            return RejectionReason.CurrencyMismatch;
        }

        if (source.Status == AccountStatus.Frozen)
        {
            return RejectionReason.SourceAccountFrozen;
        }

        if (destination.Status == AccountStatus.Frozen)
        {
            return RejectionReason.DestinationAccountFrozen;
        }

        // Limits protect customers. Deposits and reversals are made by bank staff.
        if (order.Type == TransferType.Transfer)
        {
            if (order.Amount > limit.PerTransfer)
            {
                return RejectionReason.PerTransferLimitExceeded;
            }

            if (sentToday + order.Amount > limit.Daily)
            {
                return RejectionReason.DailyLimitExceeded;
            }
        }

        return source.CanCover(order.Amount) ? null : RejectionReason.InsufficientFunds;
    }
}