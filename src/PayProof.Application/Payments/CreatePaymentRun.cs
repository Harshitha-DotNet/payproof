using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;

namespace PayProof.Application.Payments;

public sealed record PayableInvoice
{
    public Guid InvoiceId { get; init; }
    public string InvoiceNumber { get; init; } = "";
    public string SupplierName { get; init; } = "";
    public DateOnly DueDate { get; init; }
    public decimal Amount { get; init; }
    public string Currency { get; init; } = "";
}

public sealed record ListPayableInvoices(DateOnly DueOnOrBefore, string Currency) : IRequest<IReadOnlyList<PayableInvoice>>;

public sealed class ListPayableInvoicesHandler(IReadConnection connection, ICurrentUser user)
    : IRequestHandler<ListPayableInvoices, IReadOnlyList<PayableInvoice>>
{
    public async Task<IReadOnlyList<PayableInvoice>> Handle(ListPayableInvoices q, CancellationToken ct)
    {
        await using var db = await connection.OpenAsync(ct);
        return (await db.QueryAsync<PayableInvoice>(new CommandDefinition("""
            SELECT TOP (500) i.PublicId AS InvoiceId, i.InvoiceNumber, s.Name AS SupplierName, i.DueDate, i.TotalAmount AS Amount, i.Currency
            FROM invoicing.Invoices i
            JOIN purchasing.Suppliers s ON s.Id = i.SupplierId
            WHERE i.Status = 60 AND i.DueDate <= @due AND i.Currency = @currency AND i.ApprovedByUserId <> @me
            ORDER BY i.DueDate, i.Id
            """, new { due = q.DueOnOrBefore, currency = q.Currency, me = user.Id }, cancellationToken: ct))).AsList();
    }
}

public sealed record CreatePaymentRun(string IdempotencyKey, IReadOnlyList<Guid> InvoiceIds, decimal ExpectedTotal)
    : ICommand<Result<PaymentRunCreated>>;

public sealed record PaymentRunCreated(long RunId, int Count, decimal Total, string Currency);

public sealed class CreatePaymentRunValidator : AbstractValidator<CreatePaymentRun>
{
    public CreatePaymentRunValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty().MaximumLength(100);
        RuleFor(x => x.InvoiceIds).NotEmpty()
            .Must(ids => ids is null || ids.Count <= 500).WithMessage("A run can hold at most 500 invoices.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count).WithMessage("An invoice is listed twice.");
        RuleFor(x => x.ExpectedTotal).GreaterThan(0);
    }
}

/// <summary>
/// Saves the whole run in one transaction and returns. No bank call happens here: the worker
/// does that later, driven by the outbox messages written in this same transaction.
/// </summary>
public sealed class CreatePaymentRunHandler(IPayProofDb db, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<CreatePaymentRun, Result<PaymentRunCreated>>
{
    public async Task<Result<PaymentRunCreated>> Handle(CreatePaymentRun r, CancellationToken ct)
    {
        var requestHash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { r.InvoiceIds, r.ExpectedTotal }));
        var earlier = await db.IdempotencyKeys.AsNoTracking()
            .SingleOrDefaultAsync(k => k.UserId == user.Id && k.Key == r.IdempotencyKey, ct);
        if (earlier is not null)
            return earlier.RequestHash.AsSpan().SequenceEqual(requestHash)
                ? JsonSerializer.Deserialize<PaymentRunCreated>(earlier.ResponseJson)!
                : Error.Conflict("KEY_REUSED", "This Idempotency-Key was already used for a different request.");

        var invoices = await db.Invoices.Where(i => r.InvoiceIds.Contains(i.PublicId)).ToListAsync(ct);
        if (invoices.Count != r.InvoiceIds.Count) return Error.NotFound("One of the invoices");
        var currency = invoices[0].Currency!;
        if (invoices.Any(i => i.Currency != currency))
            return Error.Validation("MIXED_CURRENCY", "All invoices in a run must use the same currency.");
        var total = invoices.Sum(i => i.TotalAmount!.Value);
        if (total != r.ExpectedTotal)
            return Error.Conflict("TOTAL_CHANGED", $"The total is now {total:0.00} {currency}. Review the list again.");

        var supplierIds = invoices.Select(i => i.SupplierId).Distinct().ToList();
        var suppliers = await db.Suppliers.AsNoTracking().Where(s => supplierIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);

        foreach (var invoice in invoices)
        {
            // The approver checked the old account. Do not send money to one nobody has reviewed.
            var supplier = suppliers[invoice.SupplierId!.Value];
            if (supplier.BankAccountChangedAt > invoice.ApprovedAt)
                return Error.Conflict("BANK_CHANGED", $"{supplier.Name} changed its bank account after invoice {invoice.InvoiceNumber} was approved. An approver must confirm it again.");

            var scheduled = invoice.Schedule(user.Id);
            if (scheduled.IsFailure) return scheduled.Error!;
        }

        var now = clock.GetUtcNow().UtcDateTime;

        var run = new PaymentRun(user.Id, currency, total, invoices.Count, now);
        db.PaymentRuns.Add(run);
        foreach (var invoice in invoices)
        {
            var payment = new Payment(run, invoice.Id, invoice.TotalAmount!.Value, currency, suppliers[invoice.SupplierId!.Value].BankAccountToken, now);
            db.Payments.Add(payment);
            db.Outbox.Send(new PaymentRequested(payment.Id), now);
            db.AuditLog.Add(new AuditEntry(user.Name, "SCHEDULED", "Invoice", invoice.PublicId.ToString(), $"Payment {payment.Id}", now));
        }
        await db.SaveChangesAsync(ct); // assigns run.Id; still inside the transaction

        var response = new PaymentRunCreated(run.Id, invoices.Count, total, currency);
        db.IdempotencyKeys.Add(new IdempotencyRecord(user.Id, r.IdempotencyKey, requestHash, JsonSerializer.Serialize(response), now));
        db.Outbox.Send(new DataChanged(DataChanged.PaymentRuns, run.Id.ToString(), "Created"), now);
        return response;
    }
}
