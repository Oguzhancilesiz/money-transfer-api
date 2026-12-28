using Microsoft.EntityFrameworkCore;

using MoneyTransfer.Domain;

namespace MoneyTransfer.Infrastructure;

public sealed class BankingDbContext(DbContextOptions<BankingDbContext> options) : DbContext(options)
{
    public const string IdempotencyIndex = "UX_Transfers_InitiatedBy_IdempotencyKey";

    /// <summary>Ids and keys are compared byte by byte: "Ayse" and "ayse" are two different users.</summary>
    private const string Exact = "Latin1_General_100_BIN2";

    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Transfer> Transfers => Set<Transfer>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(19, Money.Scale);
        configurationBuilder.Properties<AccountType>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AccountStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<TransferType>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<TransferStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RejectionReason>().HaveConversion<string>().HaveMaxLength(40);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.Property(a => a.Id).ValueGeneratedNever();
            account.Property(a => a.CustomerId).HasMaxLength(64).UseCollation(Exact);
            account.Property(a => a.Iban).HasMaxLength(Iban.Length).IsUnicode(false);
            account.Property(a => a.Currency).HasMaxLength(3).IsUnicode(false).IsFixedLength();
            account.HasIndex(a => a.Iban).IsUnique();
            account.HasIndex(a => a.CustomerId);

            // Last line of defence: even a bug in the code cannot overdraw a customer.
            account.ToTable(t => t.HasCheckConstraint(
                "CK_Accounts_Balance_NotNegative", "[Type] = 'BankCash' OR [Balance] >= 0"));

            account.HasData(BankCashAccounts.All.Select(a => new
            {
                a.Id,
                a.Iban,
                a.Currency,
                Type = AccountType.BankCash,
                Status = AccountStatus.Active,
                Balance = 0m,
                CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            }));
        });

        modelBuilder.Entity<Transfer>(transfer =>
        {
            // Rows arrive in time order, so they are stored in time order. A clustered random GUID would split pages.
            transfer.HasKey(t => t.Id).IsClustered(false);
            transfer.HasIndex(t => t.CreatedAt).IsClustered();

            transfer.Property(t => t.Id).ValueGeneratedNever();
            transfer.Property(t => t.InitiatedBy).HasMaxLength(64).UseCollation(Exact);
            transfer.Property(t => t.IdempotencyKey).HasMaxLength(64).IsUnicode(false).UseCollation(Exact);
            transfer.Property(t => t.RequestHash).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            transfer.Property(t => t.ToIban).HasMaxLength(Iban.Length).IsUnicode(false);
            transfer.Property(t => t.Currency).HasMaxLength(3).IsUnicode(false).IsFixedLength();
            transfer.Property(t => t.Description).HasMaxLength(140);

            transfer.HasIndex(t => new { t.InitiatedBy, t.IdempotencyKey }).IsUnique()
                .HasDatabaseName(IdempotencyIndex);

            // Covers the daily limit query.
            transfer.HasIndex(t => new { t.FromAccountId, t.CreatedAt })
                .IncludeProperties(t => new { t.Type, t.Status, t.Amount });

            // A transfer can be reversed once. Rejected attempts do not count.
            transfer.HasIndex(t => t.ReversesTransferId).IsUnique()
                .HasFilter("[ReversesTransferId] IS NOT NULL AND [Status] = 'Completed'");

            transfer.HasOne<Account>().WithMany().HasForeignKey(t => t.FromAccountId).OnDelete(DeleteBehavior.NoAction);
            transfer.HasOne<Account>().WithMany().HasForeignKey(t => t.ToAccountId).OnDelete(DeleteBehavior.NoAction);
            transfer.HasOne<Transfer>().WithMany().HasForeignKey(t => t.ReversesTransferId)
                .OnDelete(DeleteBehavior.NoAction);
            transfer.HasMany(t => t.Entries).WithOne().HasForeignKey(e => e.TransferId)
                .OnDelete(DeleteBehavior.NoAction);

            transfer.ToTable(t => t.HasCheckConstraint("CK_Transfers_Amount_Positive", "[Amount] > 0"));
        });

        modelBuilder.Entity<LedgerEntry>(entry =>
        {
            entry.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.NoAction);

            // Covers the statement page: newest entries of one account.
            entry.HasIndex(e => new { e.AccountId, e.Id });

            // The trigger is created in the migration. EF Core must know about it to generate compatible SQL.
            entry.ToTable(t => t.HasTrigger("TR_LedgerEntries_AppendOnly"));
        });
    }
}