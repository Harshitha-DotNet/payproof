using FluentValidation;
using PayProof.Application.Matching;

namespace PayProof.Application.Invoices;

public sealed record CorrectedLine(string Sku, string Description, decimal Quantity, decimal UnitPrice);

public sealed record CorrectInvoice(
    Guid InvoiceId, byte[] ExpectedVersion, long SupplierId, string PurchaseOrderNumber, string InvoiceNumber,
    DateOnly InvoiceDate, DateOnly DueDate, string Currency, decimal TaxAmount, decimal TotalAmount,
    IReadOnlyList<CorrectedLine> Lines) : ICommand<Result<string>>;

public sealed class CorrectInvoiceValidator : AbstractValidator<CorrectInvoice>
{
    public CorrectInvoiceValidator()
    {
        RuleFor(x => x.PurchaseOrderNumber).NotEmpty().MaximumLength(64);
        RuleFor(x => x.InvoiceNumber).NotEmpty().MaximumLength(64)
            .Must(n => Invoice.Normalize(n ?? "").Length > 0).WithMessage("The invoice number needs at least one letter or digit.");
        RuleFor(x => x.Currency).Length(3);
        RuleFor(x => x.DueDate).GreaterThanOrEqualTo(x => x.InvoiceDate);
        RuleFor(x => x.TaxAmount).GreaterThanOrEqualTo(0);
        RuleFor(x => x.TotalAmount).GreaterThan(0);
        RuleFor(x => x.Lines).NotEmpty().Must(l => l is null || l.Count <= 200).WithMessage("An invoice can have at most 200 lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.Sku).NotEmpty().MaximumLength(64);
            line.RuleFor(l => l.Description).NotNull().MaximumLength(400);
            line.RuleFor(l => l.Quantity).GreaterThan(0);
            line.RuleFor(l => l.UnitPrice).GreaterThanOrEqualTo(0);
        });
    }
}

public sealed class CorrectInvoiceHandler(IPayProofDb db, QuantityReservations reservations, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<CorrectInvoice, Result<string>>
{
    public async Task<Result<string>> Handle(CorrectInvoice r, CancellationToken ct)
    {
        var invoice = await db.Invoices.Include(i => i.Lines).SingleOrDefaultAsync(i => i.PublicId == r.InvoiceId, ct);
        if (invoice is null) return Error.NotFound("The invoice");
        if (!invoice.RowVersion.AsSpan().SequenceEqual(r.ExpectedVersion)) return Error.Stale();

        var order = await db.PurchaseOrders.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Number == r.PurchaseOrderNumber && p.SupplierId == r.SupplierId, ct);
        if (order is null)
            return Error.Validation("UNKNOWN_ORDER", $"This supplier has no purchase order {r.PurchaseOrderNumber}.");
        if (!string.Equals(order.Currency, r.Currency, StringComparison.OrdinalIgnoreCase))
            return Error.Validation("CURRENCY", $"The purchase order is in {order.Currency}.");

        var number = Invoice.Normalize(r.InvoiceNumber);
        if (await db.Invoices.AnyAsync(i => i.SupplierId == r.SupplierId && i.InvoiceNumberNorm == number
                && i.Id != invoice.Id && i.Status != InvoiceStatus.Rejected, ct))
            return Error.Conflict("DUPLICATE", $"This supplier has already sent invoice {r.InvoiceNumber}.");

        await reservations.ReleaseAsync(invoice, ct); // the old quantities no longer apply
        var applied = invoice.ApplyDetails(new InvoiceDetails(r.SupplierId, order.Id, r.InvoiceNumber, r.InvoiceDate, r.DueDate,
            r.Currency, r.TaxAmount, r.TotalAmount,
            [.. r.Lines.Select(l => new InvoiceLineDetails(l.Sku, l.Description, l.Quantity, l.UnitPrice))]), user.Id);
        if (applied.IsFailure) return applied.Error!;

        var now = clock.GetUtcNow().UtcDateTime;
        db.Outbox.Send(new InvoiceReadyForMatch(invoice.Id), now);
        db.Outbox.Announce(invoice, now);
        db.AuditLog.Add(new AuditEntry(user.Name, "CORRECTED", "Invoice", invoice.PublicId.ToString(),
            $"{r.InvoiceNumber}, total {r.TotalAmount:0.00} {r.Currency}, {r.Lines.Count} lines", now));
        return invoice.Status.ToString();
    }
}
