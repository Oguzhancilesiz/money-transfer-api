namespace MoneyTransfer.Domain;

public enum AccountType
{
    Customer,

    /// <summary>The bank's own cash account. It is the other side of deposits, so its balance is normally negative.</summary>
    BankCash,
}

public enum AccountStatus
{
    Active,
    Frozen,
}

public sealed class Account
{
    private Account()
    {
    }

    public Guid Id { get; private set; }
    public string? CustomerId { get; private set; }
    public required string Iban { get; init; }
    public required string Currency { get; init; }
    public AccountType Type { get; private set; }
    public AccountStatus Status { get; private set; }
    public decimal Balance { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static Account OpenForCustomer(string customerId, string currency, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        if (!Currencies.IsSupported(currency))
        {
            throw new ArgumentException($"Unsupported currency '{currency}'.", nameof(currency));
        }

        return new Account
        {
            Id = Guid.CreateVersion7(now),
            CustomerId = customerId,
            Iban = Domain.Iban.Generate(),
            Currency = currency,
            Type = AccountType.Customer,
            Status = AccountStatus.Active,
            CreatedAt = now,
        };
    }

    public bool CanCover(decimal amount) => Type == AccountType.BankCash || Balance >= amount;

    /// <summary>Balances only change through <see cref="Transfer.Post"/>, which also writes the ledger.</summary>
    internal void Apply(decimal signedAmount)
    {
        if (signedAmount < 0 && !CanCover(-signedAmount))
        {
            throw new InvalidOperationException("The account balance does not cover this amount.");
        }

        Balance += signedAmount;
    }
}