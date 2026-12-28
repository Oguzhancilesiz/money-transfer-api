using MoneyTransfer.Domain;

namespace MoneyTransfer.UnitTests;

public class TransferTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TransferLimit Limit = new(PerTransfer: 1_000, Daily: 1_500);

    private readonly Account _source = Account.OpenForCustomer("ayse", "TRY", Now);
    private readonly Account _destination = Account.OpenForCustomer("mehmet", "TRY", Now);

    public TransferTests() => Fund(_source, 2_000);

    [Fact]
    public void Posting_moves_the_money_and_writes_two_entries_that_add_up_to_zero()
    {
        var transfer = Transfer.Post(Order(250.75m), _source, _destination, Now);

        Assert.Equal(1_749.25m, _source.Balance);
        Assert.Equal(250.75m, _destination.Balance);
        Assert.Equal(2, transfer.Entries.Count);
        Assert.Equal(0, transfer.Entries.Sum(e => e.Amount));
        Assert.Equal(1_749.25m, transfer.Entries.Single(e => e.AccountId == _source.Id).BalanceAfter);
    }

    [Fact]
    public void Posting_more_than_the_balance_throws_and_changes_nothing()
    {
        Assert.Throws<InvalidOperationException>(() => Transfer.Post(Order(2_000.01m), _source, _destination, Now));

        Assert.Equal(2_000, _source.Balance);
        Assert.Equal(0, _destination.Balance);
    }

    [Fact]
    public void Rejecting_writes_no_ledger_entries()
    {
        var transfer = Transfer.Reject(Order(10), _source.Id, null, RejectionReason.DestinationNotFound, Now);

        Assert.Empty(transfer.Entries);
        Assert.Equal(TransferStatus.Rejected, transfer.Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.001)]
    public void Invalid_amounts_cannot_be_posted(double amount) =>
        Assert.Throws<ArgumentException>(() => Transfer.Post(Order((decimal)amount), _source, _destination, Now));

    [Theory]
    [InlineData(1_000, 0, null)]
    [InlineData(1_000.01, 0, RejectionReason.PerTransferLimitExceeded)]
    [InlineData(500, 1_000, null)]
    [InlineData(500.01, 1_000, RejectionReason.DailyLimitExceeded)]
    public void Limits_are_inclusive(double amount, double sentToday, RejectionReason? expected) =>
        Assert.Equal(expected, Check(Order((decimal)amount), _destination, (decimal)sentToday));

    [Fact]
    public void Limits_do_not_apply_to_reversals() =>
        Assert.Null(Check(Order(2_000) with { Type = TransferType.Reversal }, _destination));

    [Fact]
    public void Unknown_destination_is_rejected() =>
        Assert.Equal(RejectionReason.DestinationNotFound, Check(Order(1), null));

    [Fact]
    public void Same_account_is_rejected() => Assert.Equal(RejectionReason.SameAccount, Check(Order(1), _source));

    [Fact]
    public void Different_currencies_are_rejected() =>
        Assert.Equal(RejectionReason.CurrencyMismatch, Check(Order(1), Account.OpenForCustomer("john", "USD", Now)));

    [Fact]
    public void Insufficient_funds_are_rejected() =>
        Assert.Equal(RejectionReason.InsufficientFunds,
            TransferPolicy.Check(Order(1), _destination, _source, Limit, sentToday: 0));

    [Fact]
    public void Hash_ignores_trailing_zeros_but_not_the_amount()
    {
        Assert.Equal(Order(100m).ComputeHash(), Order(100.00m).ComputeHash());
        Assert.NotEqual(Order(100m).ComputeHash(), Order(100.01m).ComputeHash());
    }

    [Fact]
    public void Hash_changes_with_every_other_field()
    {
        var order = Order(100);
        string[] hashes =
        [
            order.ComputeHash(),
            (order with { Type = TransferType.Deposit }).ComputeHash(),
            (order with { FromAccountId = Guid.NewGuid() }).ComputeHash(),
            (order with { ToIban = Iban.Generate() }).ComputeHash(),
            (order with { Currency = "USD" }).ComputeHash(),
            (order with { Description = "rent" }).ComputeHash(),
            (order with { ReversesTransferId = Guid.NewGuid() }).ComputeHash(),
        ];

        Assert.Distinct(hashes);
    }

    private RejectionReason? Check(TransferOrder order, Account? destination, decimal sentToday = 0) =>
        TransferPolicy.Check(order, _source, destination, Limit, sentToday);

    private TransferOrder Order(decimal amount) => new()
    {
        Type = TransferType.Transfer,
        InitiatedBy = "ayse",
        IdempotencyKey = "key-00000001",
        FromAccountId = _source.Id,
        ToIban = _destination.Iban,
        Amount = amount,
        Currency = "TRY",
    };

    private static void Fund(Account account, decimal amount)
    {
        var lender = Account.OpenForCustomer("lender", "TRY", Now);
        typeof(Account).GetProperty(nameof(Account.Balance))!.SetValue(lender, amount);
        Transfer.Post(new TransferOrder
        {
            Type = TransferType.Deposit,
            InitiatedBy = "teller",
            IdempotencyKey = "fund-0000001",
            FromAccountId = lender.Id,
            ToIban = account.Iban,
            Amount = amount,
            Currency = "TRY",
        }, lender, account, Now);
    }
}