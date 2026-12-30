using System.Security.Cryptography;

namespace PayProof.Application.Invoices;

public sealed record UploadInvoice(string FileName, Stream Content) : ICommand<Result<UploadInvoiceResponse>>;
public sealed record UploadInvoiceResponse(Guid InvoiceId, string Status, bool AlreadyUploaded);

public sealed class UploadInvoiceHandler(IPayProofDb db, IFileStore files, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<UploadInvoice, Result<UploadInvoiceResponse>>
{
    public const int MaxBytes = 10 * 1024 * 1024;

    public async Task<Result<UploadInvoiceResponse>> Handle(UploadInvoice request, CancellationToken ct)
    {
        request.Content.Position = 0;
        var header = new byte[5];
        await request.Content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        if (!header.AsSpan().SequenceEqual("%PDF-"u8))
            return Error.Validation("NOT_A_PDF", "Only PDF files are accepted.");

        request.Content.Position = 0;
        var hash = await SHA256.HashDataAsync(request.Content, ct);
        var existing = await db.Invoices.AsNoTracking()
            .FirstOrDefaultAsync(i => i.FileHash == hash && i.Status != InvoiceStatus.Rejected, ct);
        if (existing is not null)
            return new UploadInvoiceResponse(existing.PublicId, existing.Status.ToString(), AlreadyUploaded: true);

        request.Content.Position = 0;
        var key = await files.SaveAsync(request.Content, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var invoice = Invoice.Receive(user.Id, Path.GetFileName(request.FileName), key, hash, now);
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(ct); // assigns invoice.Id; still inside the transaction

        db.Outbox.Send(new InvoiceUploaded(invoice.Id), now);
        db.Outbox.Announce(invoice, now);
        db.AuditLog.Add(new AuditEntry(user.Name, "UPLOADED", "Invoice", invoice.PublicId.ToString(), invoice.FileName, now));
        return new UploadInvoiceResponse(invoice.PublicId, invoice.Status.ToString(), AlreadyUploaded: false);
    }
}
