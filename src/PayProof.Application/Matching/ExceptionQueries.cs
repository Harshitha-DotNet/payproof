namespace PayProof.Application.Matching;

public sealed record ExceptionListItem
{
    public long Id { get; init; }
    public Guid InvoiceId { get; init; }
    public string? InvoiceNumber { get; init; }
    public string? SupplierName { get; init; }
    public string RuleCode { get; init; } = "";
    public string Expected { get; init; } = "";
    public string Actual { get; init; } = "";
    public decimal AmountAtRisk { get; init; }
    public string? Currency { get; init; }
}

public sealed record ExceptionPage(IReadOnlyList<ExceptionListItem> Items, decimal? NextAmount, long? NextId);
public sealed record ListOpenExceptions(string? Rule, decimal? AfterAmount, long? AfterId, int Limit) : IRequest<ExceptionPage>;

public sealed class ListOpenExceptionsHandler(IReadConnection connection) : IRequestHandler<ListOpenExceptions, ExceptionPage>
{
    // Do not filter on the invoice's status as well. SQL Server would guess that few rows survive the
    // join, ignore the index and sort everything. See experiment 3 in evidence/query-lab.md.
    public const string Sql = """
        SELECT TOP (@take) e.Id, i.PublicId AS InvoiceId, i.InvoiceNumber, s.Name AS SupplierName,
                           e.RuleCode, e.Expected, e.Actual, e.AmountAtRisk, i.Currency
        FROM invoicing.MatchExceptions e
        JOIN invoicing.Invoices i ON i.Id = e.InvoiceId
        LEFT JOIN purchasing.Suppliers s ON s.Id = i.SupplierId
        WHERE e.Status = 1
          AND (@rule IS NULL OR e.RuleCode = @rule)
          AND (@amount IS NULL OR e.AmountAtRisk < @amount OR (e.AmountAtRisk = @amount AND e.Id > @id))
        ORDER BY e.AmountAtRisk DESC, e.Id
        """;

    public async Task<ExceptionPage> Handle(ListOpenExceptions q, CancellationToken ct)
    {
        var take = Math.Clamp(q.Limit, 1, 100);
        await using var db = await connection.OpenAsync(ct);
        var rows = (await db.QueryAsync<ExceptionListItem>(new CommandDefinition(Sql,
            new { take = take + 1, rule = q.Rule, amount = q.AfterAmount, id = q.AfterId ?? 0 }, cancellationToken: ct))).AsList();
        if (rows.Count <= take) return new(rows, null, null);
        var items = rows.GetRange(0, take);
        return new(items, items[^1].AmountAtRisk, items[^1].Id);
    }
}
