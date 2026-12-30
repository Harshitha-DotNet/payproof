using Microsoft.Extensions.Caching.Hybrid;

namespace PayProof.Application.Dashboard;

public sealed record StatusTotal
{
    public InvoiceStatus Status { get; init; }
    public string? Currency { get; init; }
    public int Count { get; init; }
    public decimal Amount { get; init; }
}

public sealed record RiskTotal
{
    public string RuleCode { get; init; } = "";
    public string Currency { get; init; } = "";
    public int Count { get; init; }
    public decimal Amount { get; init; }
}

public sealed record DashboardSummary(IReadOnlyList<StatusTotal> Totals, IReadOnlyList<RiskTotal> Risks, DateTime CalculatedAt);
public sealed record GetDashboard : IRequest<DashboardSummary>;

public sealed class GetDashboardHandler(IReadConnection connection, HybridCache cache, TimeProvider clock) : IRequestHandler<GetDashboard, DashboardSummary>
{
    public const string CacheKey = "dashboard:summary";

    // In memory for 10 seconds on each server, in Redis for 5 minutes. A DataChanged message
    // clears both early. Nothing that approves or pays an invoice ever reads from this cache.
    private static readonly HybridCacheEntryOptions Lifetimes = new()
    {
        LocalCacheExpiration = TimeSpan.FromSeconds(10),
        Expiration = TimeSpan.FromMinutes(5)
    };

    public async Task<DashboardSummary> Handle(GetDashboard q, CancellationToken ct) =>
        await cache.GetOrCreateAsync(CacheKey, async token => await LoadAsync(token), Lifetimes, cancellationToken: ct);

    private async Task<DashboardSummary> LoadAsync(CancellationToken ct)
    {
        await using var db = await connection.OpenAsync(ct);
        await using var sets = await db.QueryMultipleAsync(new CommandDefinition("""
            SELECT Status, Currency, COUNT(*) AS Count, ISNULL(SUM(TotalAmount), 0) AS Amount
            FROM invoicing.Invoices GROUP BY Status, Currency ORDER BY Status, Currency;

            SELECT e.RuleCode, i.Currency, COUNT(*) AS Count, SUM(e.AmountAtRisk) AS Amount
            FROM invoicing.MatchExceptions e JOIN invoicing.Invoices i ON i.Id = e.InvoiceId
            WHERE e.Status = 1
            GROUP BY e.RuleCode, i.Currency ORDER BY Amount DESC;
            """, cancellationToken: ct));
        return new((await sets.ReadAsync<StatusTotal>()).AsList(), (await sets.ReadAsync<RiskTotal>()).AsList(), clock.GetUtcNow().UtcDateTime);
    }
}
