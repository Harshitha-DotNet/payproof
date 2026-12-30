using System.Text.Json;

namespace PayProof.Application.Extraction;

/// <summary>Worker step 1: read the PDF, prove the result, then match it or ask a person.</summary>
public sealed class ExtractInvoice(IPayProofDb db, IFileStore files, IPdfText pdfText, IInvoiceReader reader, TimeProvider clock)
    : IMessageHandler<InvoiceUploaded>
{
    public async Task HandleAsync(InvoiceUploaded message, Delivery delivery, CancellationToken ct)
    {
        if (await db.Inbox.AlreadyHandledAsync(delivery, ct)) return;

        // The slow part (file and AI calls) happens before the transaction opens.
        var key = await db.Invoices.Where(i => i.Id == message.InvoiceId).Select(i => i.StorageKey).SingleAsync(ct);
        await using var pdf = await files.OpenAsync(key, ct);
        var pages = pdfText.ReadPages(pdf);
        var draft = await reader.ReadAsync(pages, ct);
        var order = await FindOrderAsync(draft, ct);
        var verified = ExtractionVerifier.Verify(draft, pages, order);

        await db.InTransactionAsync(async () =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            db.Inbox.Add(new InboxMessage(delivery, now));
            var invoice = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == message.InvoiceId, ct);
            if (invoice.Status != InvoiceStatus.Received) return Result.Success();

            invoice.RecordExtraction(JsonSerializer.Serialize(verified.Fields));
            string outcome;
            if (verified.Details is not { } details)
            {
                invoice.SendToReview();
                outcome = "Needs review: " + string.Join(", ", verified.Fields.Where(f => !f.Verified).Select(f => f.Name));
            }
            else if (await FindSameNumberAsync(details, ct) is { } original)
            {
                invoice.Reject($"Duplicate of invoice {details.InvoiceNumber}, already received ({original}).");
                outcome = "Rejected as an exact duplicate";
            }
            else
            {
                invoice.ApplyDetails(details, editedBy: null);
                db.Outbox.Send(new InvoiceReadyForMatch(invoice.Id), now);
                outcome = "Every field verified against the document";
            }

            db.Outbox.Announce(invoice, now);
            db.AuditLog.Add(new AuditEntry("system", "EXTRACTED", "Invoice", invoice.PublicId.ToString(), outcome, now));
            return Result.Success();
        }, ct);
    }

    private Task<Guid?> FindSameNumberAsync(InvoiceDetails details, CancellationToken ct)
    {
        var number = Invoice.Normalize(details.InvoiceNumber);
        return db.Invoices
            .Where(i => i.SupplierId == details.SupplierId && i.InvoiceNumberNorm == number && i.Status != InvoiceStatus.Rejected)
            .Select(i => (Guid?)i.PublicId).FirstOrDefaultAsync(ct);
    }

    private async Task<KnownOrder?> FindOrderAsync(InvoiceDraft draft, CancellationToken ct)
    {
        var taxId = draft.SupplierTaxId.Value?.Trim();
        var number = draft.PurchaseOrderNumber.Value?.Trim();
        return await (from p in db.PurchaseOrders
                      join s in db.Suppliers on p.SupplierId equals s.Id
                      where s.TaxId == taxId && p.Number == number
                      select new KnownOrder(s.Id, p.Id, p.Currency)).SingleOrDefaultAsync(ct);
    }
}
