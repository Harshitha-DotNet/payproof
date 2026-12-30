namespace PayProof.Domain.Payments;

/// <summary>
/// Pending -> Submitting -> Settled | Failed
///                      \-> Unknown -> Settled | Failed
/// Unknown means "the bank did not answer", which is NOT the same as Failed.
/// </summary>
public enum PaymentStatus : byte { Pending = 1, Submitting = 2, Unknown = 3, Settled = 4, Failed = 5 }

/// <summary>
/// One instruction to the bank. The Id doubles as the bank's idempotency key, so sending
/// the same payment again can never move money twice.
/// Status changes are made with conditional UPDATEs in PaymentProcessor, because two
/// workers may handle the same payment at the same moment.
/// </summary>
public sealed class Payment
{
    private Payment() { } // EF Core

    public Payment(PaymentRun run, long invoiceId, decimal amount, string currency, string bankAccountToken, DateTime now)
    {
        Id = Guid.CreateVersion7();
        Run = run;
        InvoiceId = invoiceId;
        Amount = amount;
        Currency = currency;
        BankAccountToken = bankAccountToken;
        Status = PaymentStatus.Pending;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public long PaymentRunId { get; private set; }
    public PaymentRun Run { get; private set; } = null!;
    public long InvoiceId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";
    public string BankAccountToken { get; private set; } = "";
    public PaymentStatus Status { get; private set; }
    public string? BankReference { get; private set; }
    public string? FailureReason { get; private set; }
    public int Attempts { get; private set; }
    public DateTime UpdatedAt { get; private set; }
}

/// <summary>
/// A group of payments released together. It has no status column: progress is always counted
/// from its payments, so it can never disagree with them.
/// </summary>
public sealed class PaymentRun
{
    private PaymentRun() { } // EF Core

    public PaymentRun(Guid createdBy, string currency, decimal totalAmount, int paymentCount, DateTime now)
    {
        CreatedByUserId = createdBy;
        Currency = currency;
        TotalAmount = totalAmount;
        PaymentCount = paymentCount;
        CreatedAt = now;
    }

    public long Id { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public string Currency { get; private set; } = "";
    public decimal TotalAmount { get; private set; }
    public int PaymentCount { get; private set; }
    public DateTime CreatedAt { get; private set; }
}
