using System.Globalization;
using System.Text;
using System.Text.Json;
using PayProof.Application.Extraction;

namespace PayProof.Application.Invoices;

// Reads use Dapper and hand-written SQL. Each query returns exactly the columns the screen needs.

public sealed record InvoiceListItem
{
    public long Id { get; init; }
    public Guid PublicId { get; init; }
    public InvoiceStatus Status { get; init; }
    public string? SupplierName { get; init; }
    public string? InvoiceNumber { get; init; }
    public string FileName { get; init; } = "";
    public DateOnly? DueDate { get; init; }
    public decimal? TotalAmount { get; init; }
    public string? Currency { get; init; }
}

public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record ListInvoices(InvoiceStatus? Status, string? Cursor, int Limit) : IRequest<Page<InvoiceListItem>>;

public sealed class ListInvoicesHandler(IReadConnection connection) : IRequestHandler<ListInvoices, Page<InvoiceListItem>>
{
    private const string Columns = """
        SELECT TOP (@take) i.Id, i.PublicId, i.Status, s.Name AS SupplierName, i.InvoiceNumber, i.FileName,
                           i.DueDate, i.TotalAmount, i.Currency
        FROM invoicing.Invoices i
        LEFT JOIN purchasing.Suppliers s ON s.Id = i.SupplierId
        """;

    /// <summary>
    /// Keyset paging: the cursor remembers the last row seen, and the index jumps straight to it.
    /// OFFSET paging would read and throw away every earlier row, so page 1,000 would be slow.
    /// </summary>
    public async Task<Page<InvoiceListItem>> Handle(ListInvoices q, CancellationToken ct)
    {
        var take = Math.Clamp(q.Limit, 1, 100);
        var cursor = Cursor.Decode(q.Cursor);
        var sql = (q.Status, cursor) switch
        {
            (null, null) => $"{Columns} ORDER BY i.Id DESC",
            (null, _) => $"{Columns} WHERE i.Id < @id ORDER BY i.Id DESC",
            (_, null) => $"{Columns} WHERE i.Status = @status ORDER BY i.DueDate, i.Id",
            // NULL due dates sort first in SQL Server, so they need their own condition.
            (_, { DueDate: null }) => $"{Columns} WHERE i.Status = @status AND ((i.DueDate IS NULL AND i.Id > @id) OR i.DueDate IS NOT NULL) ORDER BY i.DueDate, i.Id",
            _ => $"{Columns} WHERE i.Status = @status AND i.DueDate >= @due AND (i.DueDate > @due OR i.Id > @id) ORDER BY i.DueDate, i.Id"
        };

        await using var db = await connection.OpenAsync(ct);
        var rows = (await db.QueryAsync<InvoiceListItem>(new CommandDefinition(sql,
            new { take = take + 1, status = (byte?)q.Status, due = cursor?.DueDate, id = cursor?.Id }, cancellationToken: ct))).AsList();

        var hasMore = rows.Count > take;
        var items = hasMore ? rows.GetRange(0, take) : rows;
        return new(items, hasMore ? new Cursor(items[^1].DueDate, items[^1].Id).Encode() : null);
    }
}

public sealed record Cursor(DateOnly? DueDate, long Id)
{
    public string Encode() => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{DueDate:yyyy-MM-dd}|{Id}"));

    /// <summary>A damaged cursor simply means "start from the first page".</summary>
    public static Cursor? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var bytes = new byte[text.Length];
        if (!Convert.TryFromBase64String(text, bytes, out var length)) return null;
        var parts = Encoding.UTF8.GetString(bytes, 0, length).Split('|');
        if (parts.Length != 2 || !long.TryParse(parts[1], CultureInfo.InvariantCulture, out var id)) return null;
        return new(DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", out var due) ? due : null, id);
    }
}

public sealed record InvoiceLineItem
{
    public string Sku { get; init; } = "";
    public string Description { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
}

public sealed record InvoiceExceptionItem
{
    public long Id { get; init; }
    public string RuleCode { get; init; } = "";
    public string Expected { get; init; } = "";
    public string Actual { get; init; } = "";
    public decimal AmountAtRisk { get; init; }
    public MatchExceptionStatus Status { get; init; }
    public string? ResolutionReason { get; init; }
    public bool CanBeAccepted => RuleCodes.CanBeAccepted(RuleCode);
}

public sealed record AuditItem
{
    public string Actor { get; init; } = "";
    public string Action { get; init; } = "";
    public string Detail { get; init; } = "";
    public DateTime At { get; init; }
}

public sealed record InvoiceDetail
{
    public Guid PublicId { get; init; }
    public InvoiceStatus Status { get; init; }
    public long? SupplierId { get; init; }
    public string? SupplierName { get; init; }
    public string? PurchaseOrderNumber { get; init; }
    public string? InvoiceNumber { get; init; }
    public DateOnly? InvoiceDate { get; init; }
    public DateOnly? DueDate { get; init; }
    public string? Currency { get; init; }
    public decimal? TaxAmount { get; init; }
    public decimal? TotalAmount { get; init; }
    public string FileName { get; init; } = "";
    public string? RejectedReason { get; init; }
    public Guid UploadedByUserId { get; init; }
    public Guid? LastEditedByUserId { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public IReadOnlyList<ExtractedField> Extraction { get; init; } = [];
    public IReadOnlyList<InvoiceLineItem> Lines { get; init; } = [];
    public IReadOnlyList<InvoiceExceptionItem> Exceptions { get; init; } = [];
    public IReadOnlyList<AuditItem> History { get; init; } = [];
}

public sealed record GetInvoice(Guid PublicId) : IRequest<Result<InvoiceDetail>>;

public sealed class GetInvoiceHandler(IReadConnection connection) : IRequestHandler<GetInvoice, Result<InvoiceDetail>>
{
    // Four result sets in one round trip to the server.
    private const string Sql = """
        DECLARE @id bigint = (SELECT Id FROM invoicing.Invoices WHERE PublicId = @publicId);

        SELECT i.PublicId, i.Status, i.SupplierId, s.Name AS SupplierName, p.Number AS PurchaseOrderNumber, i.InvoiceNumber,
               i.InvoiceDate, i.DueDate, i.Currency, i.TaxAmount, i.TotalAmount, i.FileName, i.RejectedReason,
               i.UploadedByUserId, i.LastEditedByUserId, i.RowVersion
        FROM invoicing.Invoices i
        LEFT JOIN purchasing.Suppliers s ON s.Id = i.SupplierId
        LEFT JOIN purchasing.PurchaseOrders p ON p.Id = i.PurchaseOrderId
        WHERE i.Id = @id;

        SELECT ExtractionJson FROM invoicing.Invoices WHERE Id = @id;

        SELECT Sku, Description, Quantity, UnitPrice FROM invoicing.InvoiceLines WHERE InvoiceId = @id ORDER BY Id;

        SELECT Id, RuleCode, Expected, Actual, AmountAtRisk, Status, ResolutionReason
        FROM invoicing.MatchExceptions WHERE InvoiceId = @id AND Status <> 3 ORDER BY Id;

        SELECT Actor, Action, Detail, At FROM platform.AuditLog
        WHERE EntityType = 'Invoice' AND EntityId = @entityId ORDER BY Id;
        """;

    public async Task<Result<InvoiceDetail>> Handle(GetInvoice q, CancellationToken ct)
    {
        await using var db = await connection.OpenAsync(ct);
        await using var sets = await db.QueryMultipleAsync(new CommandDefinition(Sql,
            new { publicId = q.PublicId, entityId = q.PublicId.ToString() }, cancellationToken: ct));

        var invoice = await sets.ReadSingleOrDefaultAsync<InvoiceDetail>();
        if (invoice is null) return Error.NotFound("The invoice");
        var extraction = await sets.ReadSingleOrDefaultAsync<string?>();
        return invoice with
        {
            Extraction = extraction is null ? [] : JsonSerializer.Deserialize<List<ExtractedField>>(extraction)!,
            Lines = (await sets.ReadAsync<InvoiceLineItem>()).AsList(),
            Exceptions = (await sets.ReadAsync<InvoiceExceptionItem>()).AsList(),
            History = (await sets.ReadAsync<AuditItem>()).AsList()
        };
    }
}

public sealed record GetInvoiceFile(Guid PublicId) : IRequest<Result<Stream>>;

public sealed class GetInvoiceFileHandler(IPayProofDb db, IFileStore files) : IRequestHandler<GetInvoiceFile, Result<Stream>>
{
    public async Task<Result<Stream>> Handle(GetInvoiceFile q, CancellationToken ct)
    {
        var key = await db.Invoices.Where(i => i.PublicId == q.PublicId).Select(i => i.StorageKey).SingleOrDefaultAsync(ct);
        return key is null ? Error.NotFound("The invoice") : await files.OpenAsync(key, ct);
    }
}
