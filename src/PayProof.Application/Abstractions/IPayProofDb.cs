using System.Data.Common;

namespace PayProof.Application.Abstractions;

/// <summary>
/// The database as the use cases see it. EF Core's DbSet is used directly instead of hiding it
/// behind repositories; docs/adr/0005 explains that trade-off.
/// </summary>
public interface IPayProofDb
{
    DbSet<User> Users { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Supplier> Suppliers { get; }
    DbSet<PurchaseOrder> PurchaseOrders { get; }
    DbSet<PurchaseOrderLine> PurchaseOrderLines { get; }
    DbSet<GoodsReceipt> GoodsReceipts { get; }
    DbSet<Invoice> Invoices { get; }
    DbSet<MatchException> MatchExceptions { get; }
    DbSet<Investigation> Investigations { get; }
    DbSet<PaymentRun> PaymentRuns { get; }
    DbSet<Payment> Payments { get; }
    DbSet<LedgerEntry> LedgerEntries { get; }
    DbSet<AuditEntry> AuditLog { get; }
    DbSet<OutboxMessage> Outbox { get; }
    DbSet<InboxMessage> Inbox { get; }
    DbSet<IdempotencyRecord> IdempotencyKeys { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>
    /// Runs the work in one transaction: saves and commits if it succeeds, rolls back if it
    /// returns a failed Result or throws. The work may run again after a transient SQL error,
    /// so it must not call anything outside the database.
    /// </summary>
    Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken ct);
}

/// <summary>Opens plain connections for the Dapper read queries.</summary>
public interface IReadConnection
{
    Task<DbConnection> OpenAsync(CancellationToken ct);
}
