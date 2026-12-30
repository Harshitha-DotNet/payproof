namespace PayProof.Application.Matching;

/// <summary>Worker step 2: run the rules, claim the goods and record what failed.</summary>
public sealed class MatchInvoice(IPayProofDb db, QuantityReservations reservations, TimeProvider clock)
    : IMessageHandler<InvoiceReadyForMatch>
{
    public async Task HandleAsync(InvoiceReadyForMatch message, Delivery delivery, CancellationToken ct)
    {
        if (await db.Inbox.AlreadyHandledAsync(delivery, ct)) return;

        await db.InTransactionAsync(async () =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            db.Inbox.Add(new InboxMessage(delivery, now));
            var invoice = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == message.InvoiceId, ct);
            if (invoice.Status != InvoiceStatus.Matching) return Result.Success();

            await reservations.ReleaseAsync(invoice, ct); // a re-match must not count its own goods against itself
            var input = await LoadInputAsync(invoice, now, ct);
            var results = ThreeWayMatcher.Evaluate(input).ToList();

            var quantityOk = results.Single(r => r.RuleCode == RuleCodes.Quantity).Passed;
            var reserved = quantityOk && await reservations.TryReserveAsync(
                ThreeWayMatcher.QuantitiesByItem(input.Lines, input.OrderedItems), ct);
            if (quantityOk && !reserved)
            {
                // Another invoice claimed the goods after we read the quantities.
                results.RemoveAll(r => r.RuleCode == RuleCodes.Quantity);
                results.Add(new(RuleCodes.Quantity, false, "Goods not yet invoiced",
                    "Another invoice has just claimed these goods", invoice.TotalAmount ?? 0));
            }

            foreach (var old in await db.MatchExceptions
                         .Where(e => e.InvoiceId == invoice.Id && e.Status != MatchExceptionStatus.Superseded).ToListAsync(ct))
                old.Supersede();
            var failed = results.Where(r => !r.Passed).ToList();
            db.MatchExceptions.AddRange(failed.Select(r => new MatchException(invoice.Id, r, now)));

            invoice.RecordMatch(allRulesPassed: failed.Count == 0, holdsReservation: reserved);
            db.Outbox.Announce(invoice, now);
            db.AuditLog.Add(new AuditEntry("system", "MATCHED", "Invoice", invoice.PublicId.ToString(),
                failed.Count == 0 ? "All rules passed" : "Failed: " + string.Join(", ", failed.Select(f => f.RuleCode)), now));
            return Result.Success();
        }, ct);
    }

    private async Task<MatchInput> LoadInputAsync(Invoice invoice, DateTime now, CancellationToken ct)
    {
        var supplier = await db.Suppliers.AsNoTracking().SingleAsync(s => s.Id == invoice.SupplierId, ct);
        var items = await db.PurchaseOrderLines.AsNoTracking()
            .Where(l => l.PurchaseOrderId == invoice.PurchaseOrderId)
            .Select(l => new OrderedItem(l.Id, l.Sku, l.UnitPrice, l.QtyReceived, l.QtyInvoiced)).ToListAsync(ct);

        var from = invoice.InvoiceDate!.Value.AddDays(-ThreeWayMatcher.DuplicateWindowDays);
        var to = invoice.InvoiceDate.Value.AddDays(ThreeWayMatcher.DuplicateWindowDays);
        var others = await db.Invoices.AsNoTracking()
            .Where(i => i.SupplierId == invoice.SupplierId && i.Id != invoice.Id && i.Status != InvoiceStatus.Rejected
                && i.TotalAmount == invoice.TotalAmount && i.InvoiceDate >= from && i.InvoiceDate <= to)
            .Select(i => new PossibleDuplicate(i.InvoiceNumber!, i.InvoiceNumberNorm!, i.InvoiceDate!.Value, i.TotalAmount!.Value))
            .Take(50).ToListAsync(ct);

        return new MatchInput(invoice.InvoiceNumberNorm!, invoice.InvoiceDate.Value, invoice.TaxAmount ?? 0, invoice.TotalAmount ?? 0,
            [.. invoice.Lines.Select(l => new InvoiceLineDetails(l.Sku, l.Description, l.Quantity, l.UnitPrice))],
            items, supplier.PriceTolerancePercent, supplier.BankAccountChangedAt, others, now);
    }
}
