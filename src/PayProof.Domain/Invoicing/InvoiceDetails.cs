namespace PayProof.Domain.Invoicing;

public sealed record InvoiceLineDetails(string Sku, string Description, decimal Quantity, decimal UnitPrice);

/// <summary>Everything we need to know from the paper invoice, after extraction or manual correction.</summary>
public sealed record InvoiceDetails(
    long SupplierId,
    long PurchaseOrderId,
    string InvoiceNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string Currency,
    decimal TaxAmount,
    decimal TotalAmount,
    IReadOnlyList<InvoiceLineDetails> Lines);
