using FluentValidation;

namespace PayProof.Application.Matching;

public sealed record RequestRematch(Guid InvoiceId) : ICommand<Result<string>>;
public sealed record AcceptException(long ExceptionId, string Reason) : ICommand<Result<string>>;

public sealed class AcceptExceptionValidator : AbstractValidator<AcceptException>
{
    public AcceptExceptionValidator() => RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(500);
}

public sealed class ExceptionCommandHandlers(IPayProofDb db, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<RequestRematch, Result<string>>, IRequestHandler<AcceptException, Result<string>>
{
    public async Task<Result<string>> Handle(RequestRematch request, CancellationToken ct)
    {
        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.PublicId == request.InvoiceId, ct);
        if (invoice is null) return Error.NotFound("The invoice");
        var result = invoice.RequestRematch();
        if (result.IsFailure) return result.Error!;

        var now = clock.GetUtcNow().UtcDateTime;
        db.Outbox.Send(new InvoiceReadyForMatch(invoice.Id), now);
        db.Outbox.Announce(invoice, now);
        db.AuditLog.Add(new AuditEntry(user.Name, "REMATCH", "Invoice", invoice.PublicId.ToString(), "Match requested again", now));
        return invoice.Status.ToString();
    }

    public async Task<Result<string>> Handle(AcceptException request, CancellationToken ct)
    {
        var exception = await db.MatchExceptions.SingleOrDefaultAsync(e => e.Id == request.ExceptionId, ct);
        if (exception is null) return Error.NotFound("The exception");
        var invoice = await db.Invoices.SingleAsync(i => i.Id == exception.InvoiceId, ct);
        if (invoice.LastEditedByUserId == user.Id || invoice.UploadedByUserId == user.Id)
            return Error.Forbidden("SEPARATION_OF_DUTIES", "You uploaded or edited this invoice, so someone else must accept its exceptions.");

        var accepted = exception.Accept(user.Id, request.Reason);
        if (accepted.IsFailure) return accepted.Error!;

        var othersOpen = await db.MatchExceptions.AnyAsync(e => e.InvoiceId == invoice.Id
            && e.Id != exception.Id && e.Status == MatchExceptionStatus.Open, ct);
        if (!othersOpen)
        {
            var cleared = invoice.AllExceptionsAccepted();
            if (cleared.IsFailure) return cleared.Error!;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        db.Outbox.Announce(invoice, now);
        db.AuditLog.Add(new AuditEntry(user.Name, "EXCEPTION_ACCEPTED", "Invoice", invoice.PublicId.ToString(),
            $"{exception.RuleCode}: {request.Reason}", now));
        return invoice.Status.ToString();
    }
}
