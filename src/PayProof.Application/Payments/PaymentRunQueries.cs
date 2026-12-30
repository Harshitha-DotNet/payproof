namespace PayProof.Application.Payments;

public sealed record PaymentRunListItem
{
    public long Id { get; init; }
    public string CreatedBy { get; init; } = "";
    public string Currency { get; init; } = "";
    public decimal TotalAmount { get; init; }
    public int PaymentCount { get; init; }
    public DateTime CreatedAt { get; init; }
    public int Settled { get; init; }
    public int Failed { get; init; }
    public int Unknown { get; init; }

    /// <summary>Worked out from the payments every time, so it can never disagree with them.</summary>
    public string Status => Settled + Failed == PaymentCount ? (Failed == 0 ? "Completed" : "CompletedWithFailures") : "InProgress";
}

public sealed record PaymentItem
{
    public Guid Id { get; init; }
    public Guid InvoiceId { get; init; }
    public string InvoiceNumber { get; init; } = "";
    public string SupplierName { get; init; } = "";
    public decimal Amount { get; init; }
    public PaymentStatus Status { get; init; }
    public string? BankReference { get; init; }
    public string? FailureReason { get; init; }
}

public sealed record PaymentRunDetail(PaymentRunListItem Run, IReadOnlyList<PaymentItem> Payments);
public sealed record ListPaymentRuns : IRequest<IReadOnlyList<PaymentRunListItem>>;
public sealed record GetPaymentRun(long Id) : IRequest<Result<PaymentRunDetail>>;

public sealed class PaymentRunQueries(IReadConnection connection)
    : IRequestHandler<ListPaymentRuns, IReadOnlyList<PaymentRunListItem>>, IRequestHandler<GetPaymentRun, Result<PaymentRunDetail>>
{
    private const string RunSql = """
        SELECT TOP (50) r.Id, u.DisplayName AS CreatedBy, r.Currency, r.TotalAmount, r.PaymentCount, r.CreatedAt,
               c.Settled, c.Failed, c.Unknown
        FROM payments.PaymentRuns r
        JOIN ident.Users u ON u.Id = r.CreatedByUserId
        CROSS APPLY (SELECT COUNT(CASE WHEN p.Status = 4 THEN 1 END) AS Settled,
                            COUNT(CASE WHEN p.Status = 5 THEN 1 END) AS Failed,
                            COUNT(CASE WHEN p.Status = 3 THEN 1 END) AS Unknown
                     FROM payments.Payments p WHERE p.PaymentRunId = r.Id) c
        WHERE @id IS NULL OR r.Id = @id
        ORDER BY r.Id DESC
        """;

    public async Task<IReadOnlyList<PaymentRunListItem>> Handle(ListPaymentRuns q, CancellationToken ct)
    {
        await using var db = await connection.OpenAsync(ct);
        return (await db.QueryAsync<PaymentRunListItem>(new CommandDefinition(RunSql, new { id = (long?)null }, cancellationToken: ct))).AsList();
    }

    public async Task<Result<PaymentRunDetail>> Handle(GetPaymentRun q, CancellationToken ct)
    {
        await using var db = await connection.OpenAsync(ct);
        var run = await db.QuerySingleOrDefaultAsync<PaymentRunListItem>(new CommandDefinition(RunSql, new { id = (long?)q.Id }, cancellationToken: ct));
        if (run is null) return Error.NotFound("The payment run");
        var payments = await db.QueryAsync<PaymentItem>(new CommandDefinition("""
            SELECT p.Id, i.PublicId AS InvoiceId, i.InvoiceNumber, s.Name AS SupplierName, p.Amount, p.Status, p.BankReference, p.FailureReason
            FROM payments.Payments p
            JOIN invoicing.Invoices i ON i.Id = p.InvoiceId
            JOIN purchasing.Suppliers s ON s.Id = i.SupplierId
            WHERE p.PaymentRunId = @id
            ORDER BY i.Id
            """, new { id = q.Id }, cancellationToken: ct));
        return new PaymentRunDetail(run, payments.AsList());
    }
}
