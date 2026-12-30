namespace PayProof.Application.Matching;

/// <summary>
/// Claims received goods for an invoice. Two invoices can want the last 10 boxes at the same
/// moment. "Read, check, then write" would let both through, so the check and the change are
/// one UPDATE statement. SQL Server locks the row, and the loser changes zero rows.
/// </summary>
public sealed class QuantityReservations(IPayProofDb db)
{
    /// <summary>All or nothing. Items are taken in id order so two invoices cannot deadlock.</summary>
    public async Task<bool> TryReserveAsync(IReadOnlyList<(OrderedItem Item, decimal Quantity)> wanted, CancellationToken ct)
    {
        for (var i = 0; i < wanted.Count; i++)
        {
            var (item, quantity) = wanted[i];
            var changed = await db.PurchaseOrderLines
                .Where(l => l.Id == item.PurchaseOrderLineId && l.QtyInvoiced + quantity <= l.QtyReceived)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.QtyInvoiced, l => l.QtyInvoiced + quantity), ct);
            if (changed == 1) continue;

            foreach (var (taken, takenQuantity) in wanted.Take(i))
                await GiveBackAsync(taken.PurchaseOrderLineId, takenQuantity, ct);
            return false;
        }
        return true;
    }

    /// <summary>Call this before the invoice lines change, because it uses them to know what to give back.</summary>
    public async Task ReleaseAsync(Invoice invoice, CancellationToken ct)
    {
        if (!invoice.HoldsReservation) return;
        var items = await db.PurchaseOrderLines.AsNoTracking()
            .Where(l => l.PurchaseOrderId == invoice.PurchaseOrderId).OrderBy(l => l.Id).ToListAsync(ct);
        foreach (var item in items)
        {
            var quantity = invoice.Lines.Where(l => l.Sku == item.Sku).Sum(l => l.Quantity);
            if (quantity > 0) await GiveBackAsync(item.Id, quantity, ct);
        }
        invoice.ReservationReleased();
    }

    private Task<int> GiveBackAsync(long lineId, decimal quantity, CancellationToken ct) =>
        db.PurchaseOrderLines.Where(l => l.Id == lineId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.QtyInvoiced, l => l.QtyInvoiced - quantity), ct);
}
