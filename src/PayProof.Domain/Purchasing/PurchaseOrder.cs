namespace PayProof.Domain.Purchasing;

public sealed class PurchaseOrder
{
    private readonly List<PurchaseOrderLine> _lines = [];

    private PurchaseOrder() { } // EF Core

    public PurchaseOrder(string number, long supplierId, string currency, DateOnly orderedOn)
    {
        Number = number;
        SupplierId = supplierId;
        Currency = currency;
        OrderedOn = orderedOn;
    }

    public long Id { get; private set; }
    public string Number { get; private set; } = "";
    public long SupplierId { get; private set; }
    public string Currency { get; private set; } = "";
    public DateOnly OrderedOn { get; private set; }
    public IReadOnlyList<PurchaseOrderLine> Lines => _lines;

    public PurchaseOrderLine AddLine(string sku, string description, decimal unitPrice, decimal qtyOrdered)
    {
        var line = new PurchaseOrderLine(sku, description, unitPrice, qtyOrdered);
        _lines.Add(line);
        return line;
    }
}

/// <summary>
/// QtyInvoiced is contested: many invoices can claim the same goods at once.
/// It is only ever changed by the atomic UPDATE in QuantityReservations.
/// </summary>
public sealed class PurchaseOrderLine
{
    private PurchaseOrderLine() { } // EF Core

    internal PurchaseOrderLine(string sku, string description, decimal unitPrice, decimal qtyOrdered)
    {
        Sku = sku;
        Description = description;
        UnitPrice = unitPrice;
        QtyOrdered = qtyOrdered;
    }

    public long Id { get; private set; }
    public long PurchaseOrderId { get; private set; }
    public string Sku { get; private set; } = "";
    public string Description { get; private set; } = "";
    public decimal UnitPrice { get; private set; }
    public decimal QtyOrdered { get; private set; }
    public decimal QtyReceived { get; private set; }
    public decimal QtyInvoiced { get; private set; }
}

/// <summary>A delivery that arrived at the warehouse.</summary>
public sealed class GoodsReceipt
{
    private GoodsReceipt() { } // EF Core

    public GoodsReceipt(long purchaseOrderLineId, decimal quantity, DateTime receivedAt)
    {
        PurchaseOrderLineId = purchaseOrderLineId;
        Quantity = quantity;
        ReceivedAt = receivedAt;
    }

    public long Id { get; private set; }
    public long PurchaseOrderLineId { get; private set; }
    public decimal Quantity { get; private set; }
    public DateTime ReceivedAt { get; private set; }
}
