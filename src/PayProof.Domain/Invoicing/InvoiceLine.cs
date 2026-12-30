namespace PayProof.Domain.Invoicing;

public sealed class InvoiceLine
{
    private InvoiceLine() { } // EF Core

    internal InvoiceLine(InvoiceLineDetails details)
    {
        Sku = details.Sku.Trim().ToUpperInvariant();
        Description = details.Description.Trim();
        Quantity = details.Quantity;
        UnitPrice = details.UnitPrice;
    }

    public long Id { get; private set; }
    public long InvoiceId { get; private set; }
    public string Sku { get; private set; } = "";
    public string Description { get; private set; } = "";
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal LineTotal => Quantity * UnitPrice;
}
