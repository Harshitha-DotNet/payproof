using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlTypes;
using Microsoft.EntityFrameworkCore;
using PayProof.Application.Abstractions;
using PayProof.Application.Messaging;
using PayProof.Domain.Common;
using PayProof.Domain.Identity;
using PayProof.Domain.Invoicing;
using PayProof.Domain.Payments;
using PayProof.Domain.Platform;
using PayProof.Domain.Purchasing;

namespace PayProof.Infrastructure.Persistence;

/// <summary>A piece of a contract and its embedding. It lives here, not in the domain, because it is only a search index.</summary>
public sealed class ContractChunk
{
    public long Id { get; set; }
    public long SupplierId { get; set; }
    public string DocumentName { get; set; } = "";
    public int PageNumber { get; set; }
    public string Text { get; set; } = "";
    public SqlVector<float> Embedding { get; set; }
}

public sealed class PayProofDbContext(DbContextOptions<PayProofDbContext> options) : DbContext(options), IPayProofDb
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<ContractChunk> ContractChunks => Set<ContractChunk>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<MatchException> MatchExceptions => Set<MatchException>();
    public DbSet<Investigation> Investigations => Set<Investigation>();
    public DbSet<PaymentRun> PaymentRuns => Set<PaymentRun>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<IdempotencyRecord> IdempotencyKeys => Set<IdempotencyRecord>();

    public Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken ct) =>
        // The strategy repeats the whole block after a transient fault such as a deadlock.
        Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            ChangeTracker.Clear(); // a repeat must not see entities from the failed attempt
            await using var transaction = await Database.BeginTransactionAsync(ct);
            var result = await work();
            if (result is Result { IsFailure: true })
            {
                await transaction.RollbackAsync(ct);
                ChangeTracker.Clear();
                return result;
            }
            await SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return result;
        });

    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        builder.Properties<decimal>().HavePrecision(19, 4); // money and quantities are never float

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>(e =>
        {
            e.ToTable("Users", "ident");
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.Role).HasMaxLength(20).IsUnicode(false);
            e.Property(x => x.PasswordHash).HasMaxLength(200).IsUnicode(false);
            e.HasIndex(x => x.Email).IsUnique();
        });
        model.Entity<RefreshToken>(e =>
        {
            e.ToTable("RefreshTokens", "ident");
            e.Property(x => x.TokenHash).HasColumnType("binary(32)");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.FamilyId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
        });

        model.Entity<Supplier>(e =>
        {
            e.ToTable("Suppliers", "purchasing");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.TaxId).HasMaxLength(32).IsUnicode(false);
            e.Property(x => x.BankAccountToken).HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x => x.TaxId).IsUnique();
        });
        model.Entity<PurchaseOrder>(e =>
        {
            e.ToTable("PurchaseOrders", "purchasing");
            e.Property(x => x.Number).HasMaxLength(64);
            e.Property(x => x.Currency).HasColumnType("char(3)");
            e.HasIndex(x => x.Number).IsUnique();
            e.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.PurchaseOrderId);
        });
        model.Entity<PurchaseOrderLine>(e =>
        {
            // The database refuses over-invoicing even if application code has a bug.
            e.ToTable("PurchaseOrderLines", "purchasing", t =>
                t.HasCheckConstraint("CK_PurchaseOrderLines_Invoiced", "QtyInvoiced >= 0 AND QtyInvoiced <= QtyReceived"));
            e.Property(x => x.Sku).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(400);
            e.HasIndex(x => new { x.PurchaseOrderId, x.Sku }).IsUnique();
        });
        model.Entity<GoodsReceipt>(e =>
        {
            e.ToTable("GoodsReceipts", "purchasing");
            e.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(x => x.PurchaseOrderLineId);
        });
        model.Entity<ContractChunk>(e =>
        {
            e.ToTable("ContractChunks", "purchasing");
            e.Property(x => x.DocumentName).HasMaxLength(200);
            e.Property(x => x.Embedding).HasColumnType("vector(768)");
            e.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId);
        });

        model.Entity<Invoice>(e =>
        {
            e.ToTable("Invoices", "invoicing");
            e.Property(x => x.InvoiceNumber).HasMaxLength(64);
            e.Property(x => x.InvoiceNumberNorm).HasMaxLength(64).IsUnicode(false);
            e.Property(x => x.Currency).HasColumnType("char(3)");
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.StorageKey).HasMaxLength(100).IsUnicode(false);
            e.Property(x => x.FileHash).HasColumnType("binary(32)");
            e.Property(x => x.RejectedReason).HasMaxLength(500);
            e.Property(x => x.CreatedAt).HasPrecision(3);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PurchaseOrder>().WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.InvoiceId);

            e.HasIndex(x => x.PublicId).IsUnique();
            // Rule: the same file is stored once.
            e.HasIndex(x => x.FileHash, "UX_Invoices_FileHash").IsUnique().HasFilter("[Status] <> 90");
            // Rule: a supplier cannot submit the same invoice number twice.
            e.HasIndex(x => new { x.SupplierId, x.InvoiceNumberNorm }, "UX_Invoices_Supplier_Number").IsUnique()
                .HasFilter("[SupplierId] IS NOT NULL AND [InvoiceNumberNorm] IS NOT NULL AND [Status] <> 90");
            // Query: ListInvoices, one status at a time, oldest due date first.
            e.HasIndex(x => new { x.Status, x.DueDate, x.Id }, "IX_Invoices_Queue")
                .IncludeProperties(x => new { x.PublicId, x.SupplierId, x.InvoiceNumber, x.FileName, x.TotalAmount, x.Currency });
        });
        model.Entity<InvoiceLine>(e =>
        {
            e.ToTable("InvoiceLines", "invoicing");
            e.Property(x => x.Sku).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(400);
            e.Ignore(x => x.LineTotal);
        });
        model.Entity<MatchException>(e =>
        {
            e.ToTable("MatchExceptions", "invoicing");
            e.Property(x => x.RuleCode).HasMaxLength(32).IsUnicode(false);
            e.Property(x => x.ResolutionReason).HasMaxLength(500);
            e.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
            // Query: ListOpenExceptions, largest amount at risk first.
            e.HasIndex(x => new { x.AmountAtRisk, x.Id }, "IX_MatchExceptions_Open").IsDescending(true, false)
                .IncludeProperties(x => new { x.InvoiceId, x.RuleCode }).HasFilter("[Status] = 1");
        });
        model.Entity<Investigation>(e =>
        {
            e.ToTable("Investigations", "invoicing");
            e.Property(x => x.ProducedBy).HasMaxLength(100);
            e.HasOne<MatchException>().WithMany().HasForeignKey(x => x.MatchExceptionId);
        });

        model.Entity<PaymentRun>(e =>
        {
            e.ToTable("PaymentRuns", "payments");
            e.Property(x => x.Currency).HasColumnType("char(3)");
        });
        model.Entity<Payment>(e =>
        {
            e.ToTable("Payments", "payments");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Currency).HasColumnType("char(3)");
            e.Property(x => x.BankAccountToken).HasMaxLength(64).IsUnicode(false);
            e.Property(x => x.BankReference).HasMaxLength(64).IsUnicode(false);
            e.Property(x => x.FailureReason).HasMaxLength(300);
            e.HasOne(x => x.Run).WithMany().HasForeignKey(x => x.PaymentRunId);
            e.HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            // Rule: an invoice has at most one payment that has not failed.
            e.HasIndex(x => x.InvoiceId, "UX_Payments_LiveInvoice").IsUnique().HasFilter("[Status] <> 5");
            // Query: ReconcilePayments, unfinished payments, oldest first.
            e.HasIndex(x => x.UpdatedAt, "IX_Payments_Unfinished").HasFilter("[Status] < 4");
        });
        model.Entity<LedgerEntry>(e =>
        {
            e.ToTable("LedgerEntries", "payments");
            e.Property(x => x.Account).HasMaxLength(32).IsUnicode(false);
            // Rule: one event is posted to an account once.
            e.HasIndex(x => new { x.SourceType, x.SourceId, x.Account }).IsUnique();
        });

        model.Entity<AuditEntry>(e =>
        {
            // The trigger is created in the migration. EF must know, or its INSERT syntax fails.
            e.ToTable("AuditLog", "platform", t => t.HasTrigger("TR_AuditLog_AppendOnly"));
            e.Property(x => x.Actor).HasMaxLength(100);
            e.Property(x => x.Action).HasMaxLength(40).IsUnicode(false);
            e.Property(x => x.EntityType).HasMaxLength(40).IsUnicode(false);
            e.Property(x => x.EntityId).HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x => new { x.EntityType, x.EntityId });
        });
        model.Entity<OutboxMessage>(e =>
        {
            e.ToTable("OutboxMessages", "platform");
            e.Property(x => x.Type).HasMaxLength(200).IsUnicode(false);
            e.Property(x => x.TraceParent).HasMaxLength(64).IsUnicode(false);
            // Query: OutboxDispatcher reads only rows that have not been sent.
            e.HasIndex(x => x.Id, "IX_Outbox_Unsent").IncludeProperties(x => x.LockedUntil).HasFilter("[DispatchedAt] IS NULL");
        });
        model.Entity<InboxMessage>(e =>
        {
            e.ToTable("InboxMessages", "platform");
            e.HasKey(x => new { x.MessageId, x.Consumer });
            e.Property(x => x.Consumer).HasMaxLength(100).IsUnicode(false);
        });
        model.Entity<IdempotencyRecord>(e =>
        {
            e.ToTable("IdempotencyKeys", "platform");
            e.HasKey(x => new { x.UserId, x.Key });
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.RequestHash).HasColumnType("binary(32)");
        });
    }
}

public sealed class ReadConnection(string connectionString) : IReadConnection
{
    public async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }
}
