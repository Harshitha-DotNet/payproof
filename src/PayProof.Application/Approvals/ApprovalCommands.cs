using FluentValidation;
using PayProof.Application.Matching;

namespace PayProof.Application.Approvals;

/// <summary>ExpectedVersion is the row version the approver saw. They approve what they read, not what changed since.</summary>
public sealed record ApproveInvoice(Guid InvoiceId, byte[] ExpectedVersion) : ICommand<Result<string>>;
public sealed record RejectInvoice(Guid InvoiceId, byte[] ExpectedVersion, string Reason) : ICommand<Result<string>>;

public sealed class RejectInvoiceValidator : AbstractValidator<RejectInvoice>
{
    public RejectInvoiceValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(500);
}

public sealed class ApprovalHandlers(IPayProofDb db, QuantityReservations reservations, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<ApproveInvoice, Result<string>>, IRequestHandler<RejectInvoice, Result<string>>
{
    public async Task<Result<string>> Handle(ApproveInvoice request, CancellationToken ct)
    {
        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.PublicId == request.InvoiceId, ct);
        if (invoice is null) return Error.NotFound("The invoice");
        if (!invoice.RowVersion.AsSpan().SequenceEqual(request.ExpectedVersion)) return Error.Stale();

        // The limit comes from the database, not the token, so lowering it takes effect at once.
        var limit = await db.Users.Where(u => u.Id == user.Id).Select(u => u.ApprovalLimit).SingleAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var confirmingAgain = invoice.Status == InvoiceStatus.Approved;
        var approved = invoice.Approve(user.Id, limit, now);
        if (approved.IsFailure) return approved.Error!;

        if (!confirmingAgain) db.LedgerEntries.AddRange(LedgerEntry.ForApprovedInvoice(invoice.PublicId, invoice.TotalAmount!.Value, now));
        db.Outbox.Announce(invoice, now);
        db.AuditLog.Add(new AuditEntry(user.Name, "APPROVED", "Invoice", invoice.PublicId.ToString(),
            $"{invoice.TotalAmount:0.00} {invoice.Currency}", now));
        return invoice.Status.ToString();
    }

    public async Task<Result<string>> Handle(RejectInvoice request, CancellationToken ct)
    {
        var invoice = await db.Invoices.Include(i => i.Lines).SingleOrDefaultAsync(i => i.PublicId == request.InvoiceId, ct);
        if (invoice is null) return Error.NotFound("The invoice");
        if (!invoice.RowVersion.AsSpan().SequenceEqual(request.ExpectedVersion)) return Error.Stale();

        var rejected = invoice.Reject(request.Reason);
        if (rejected.IsFailure) return rejected.Error!;
        await reservations.ReleaseAsync(invoice, ct);
        // Nobody has to decide these any more, so they must leave the list of open exceptions.
        foreach (var open in await db.MatchExceptions.Where(e => e.InvoiceId == invoice.Id && e.Status == MatchExceptionStatus.Open).ToListAsync(ct))
            open.Supersede();

        var now = clock.GetUtcNow().UtcDateTime;
        db.Outbox.Announce(invoice, now);
        db.AuditLog.Add(new AuditEntry(user.Name, "REJECTED", "Invoice", invoice.PublicId.ToString(), request.Reason, now));
        return invoice.Status.ToString();
    }
}
