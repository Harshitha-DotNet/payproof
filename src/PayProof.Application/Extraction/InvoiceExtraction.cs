namespace PayProof.Application.Extraction;

/// <summary>A value the reader found, and the exact text it copied the value from.</summary>
public sealed record DraftField(string? Value, string? SourceText);

public sealed record DraftLine(string Sku, string Description, decimal Quantity, decimal UnitPrice);

/// <summary>What a reader (AI or offline) believes the invoice says. Nothing here is trusted yet.</summary>
public sealed record InvoiceDraft(
    DraftField SupplierTaxId,
    DraftField PurchaseOrderNumber,
    DraftField InvoiceNumber,
    DraftField InvoiceDate,
    DraftField DueDate,
    DraftField Currency,
    DraftField TaxAmount,
    DraftField TotalAmount,
    IReadOnlyList<DraftLine> Lines);

public interface IPdfText
{
    IReadOnlyList<string> ReadPages(Stream pdf);
}

/// <summary>Reads an invoice. The implementation is an AI model or the offline reader, chosen by configuration.</summary>
public interface IInvoiceReader
{
    Task<InvoiceDraft> ReadAsync(IReadOnlyList<string> pages, CancellationToken ct);
}

/// <summary>One line in the review screen: the value, where it came from and whether it was proved.</summary>
public sealed record ExtractedField(string Name, string? Value, string? SourceText, int? Page, bool Verified, string? Problem);
