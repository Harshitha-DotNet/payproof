using Microsoft.Extensions.Logging;

namespace PayProof.Application.Payments;

/// <summary>
/// Sends one payment to the bank so that it takes effect once, whatever crashes and however
/// often this code runs. The rules that make that true:
///  1. "Submitting" is committed BEFORE the bank is called, so a crash leaves a visible trace.
///  2. The payment id is the bank's idempotency key, so a repeat cannot move money twice.
///  3. No answer means Unknown, never Failed. Only the bank can turn Unknown into an outcome.
///  4. Every status change is a conditional UPDATE, so of two workers only one can win.
/// </summary>
public sealed class PaymentProcessor(IPayProofDb db, IBank bank, TimeProvider clock, ILogger<PaymentProcessor> log)
    : IMessageHandler<PaymentRequested>
{
    public Task HandleAsync(PaymentRequested message, Delivery delivery, CancellationToken ct) =>
        // No inbox row is needed: the payment's own status shows whether the work was done.
        ProcessAsync(message.PaymentId, ct);

    public async Task ProcessAsync(Guid paymentId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var claimed = await db.Payments
            .Where(p => p.Id == paymentId && p.Status == PaymentStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, PaymentStatus.Submitting)
                .SetProperty(p => p.Attempts, p => p.Attempts + 1)
                .SetProperty(p => p.UpdatedAt, now), ct);

        if (claimed == 1)
        {
            await SubmitAsync(paymentId, ct);
            return;
        }

        var status = await db.Payments.Where(p => p.Id == paymentId).Select(p => (PaymentStatus?)p.Status).SingleOrDefaultAsync(ct);
        if (status is PaymentStatus.Submitting or PaymentStatus.Unknown)
            await ResolveAsync(paymentId, ct); // a crash or timeout happened earlier
    }

    /// <summary>We do not know what happened, so ask the bank before doing anything else.</summary>
    private async Task ResolveAsync(Guid paymentId, CancellationToken ct)
    {
        BankAnswer? known;
        try { known = await bank.FindAsync(paymentId, ct); }
        catch (BankUnavailableException ex)
        {
            log.LogWarning("Bank lookup for {PaymentId} failed: {Reason}", paymentId, ex.Message);
            await MarkUnknownAsync(paymentId, ct);
            return;
        }

        if (known is not null) await RecordAsync(paymentId, known, ct);
        else await SubmitAsync(paymentId, ct); // never arrived; sending the SAME id again is safe
    }

    private async Task SubmitAsync(Guid paymentId, CancellationToken ct)
    {
        var instruction = await (from p in db.Payments
                                 join i in db.Invoices on p.InvoiceId equals i.Id
                                 where p.Id == paymentId
                                 select new BankInstruction(p.Id, p.Amount, p.Currency, p.BankAccountToken, i.InvoiceNumber!)).SingleAsync(ct);
        BankAnswer answer;
        try { answer = await bank.PayAsync(instruction, ct); } // no database transaction is open here
        catch (BankUnavailableException ex)
        {
            log.LogWarning("Payment {PaymentId} has an unknown result: {Reason}", paymentId, ex.Message);
            await MarkUnknownAsync(paymentId, ct);
            return;
        }
        await RecordAsync(paymentId, answer, ct);
    }

    private async Task MarkUnknownAsync(Guid paymentId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Payments.Where(p => p.Id == paymentId && (p.Status == PaymentStatus.Submitting || p.Status == PaymentStatus.Unknown))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PaymentStatus.Unknown).SetProperty(p => p.UpdatedAt, now), ct);
    }

    private Task RecordAsync(Guid paymentId, BankAnswer answer, CancellationToken ct) => db.InTransactionAsync(async () =>
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var settled = answer.Outcome == BankOutcome.Accepted;
        var newStatus = settled ? PaymentStatus.Settled : PaymentStatus.Failed;

        var changed = await db.Payments
            .Where(p => p.Id == paymentId && (p.Status == PaymentStatus.Submitting || p.Status == PaymentStatus.Unknown))
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, newStatus)
                .SetProperty(p => p.BankReference, answer.BankReference)
                .SetProperty(p => p.FailureReason, answer.Reason)
                .SetProperty(p => p.UpdatedAt, now), ct);
        if (changed == 0) return Result.Success(); // another worker already recorded it

        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId, ct);
        var invoice = await db.Invoices.SingleAsync(i => i.Id == payment.InvoiceId, ct);
        var moved = settled ? invoice.MarkPaid() : invoice.ReturnToApproved();
        if (moved.IsFailure) throw new InvalidOperationException($"Payment {paymentId}: {moved.Error!.Message}");
        if (settled) db.LedgerEntries.AddRange(LedgerEntry.ForSettledPayment(paymentId, payment.Amount, now));

        db.AuditLog.Add(new AuditEntry("system", settled ? "PAID" : "PAYMENT_DECLINED", "Invoice", invoice.PublicId.ToString(),
            settled ? $"Bank reference {answer.BankReference}" : answer.Reason ?? "No reason given", now));
        db.Outbox.Announce(invoice, now);
        db.Outbox.Send(new DataChanged(DataChanged.PaymentRuns, payment.PaymentRunId.ToString(), newStatus.ToString()), now);
        return Result.Success();
    }, ct);
}
