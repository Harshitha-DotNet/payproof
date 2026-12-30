namespace PayProof.Domain.Payments;

public enum LedgerSource : byte { InvoiceApproved = 1, PaymentSettled = 2 }

public static class LedgerAccounts
{
    public const string Expense = "EXPENSE";
    public const string AccountsPayable = "ACCOUNTS_PAYABLE";
    public const string Cash = "CASH";
}

/// <summary>
/// Double-entry bookkeeping: every event writes one debit and one equal credit, so the
/// table must always sum to zero. (SourceType, SourceId, Account) is unique, so the same
/// event cannot be posted twice.
/// </summary>
public sealed class LedgerEntry
{
    private LedgerEntry() { } // EF Core

    private LedgerEntry(LedgerSource source, Guid sourceId, string account, decimal debit, decimal credit, DateTime now)
    {
        SourceType = source;
        SourceId = sourceId;
        Account = account;
        Debit = debit;
        Credit = credit;
        PostedAt = now;
    }

    public long Id { get; private set; }
    public LedgerSource SourceType { get; private set; }
    public Guid SourceId { get; private set; }
    public string Account { get; private set; } = "";
    public decimal Debit { get; private set; }
    public decimal Credit { get; private set; }
    public DateTime PostedAt { get; private set; }

    /// <summary>We now owe the supplier money.</summary>
    public static LedgerEntry[] ForApprovedInvoice(Guid invoiceId, decimal amount, DateTime now) =>
    [
        new(LedgerSource.InvoiceApproved, invoiceId, LedgerAccounts.Expense, amount, 0, now),
        new(LedgerSource.InvoiceApproved, invoiceId, LedgerAccounts.AccountsPayable, 0, amount, now)
    ];

    /// <summary>We no longer owe it, and our cash went down.</summary>
    public static LedgerEntry[] ForSettledPayment(Guid paymentId, decimal amount, DateTime now) =>
    [
        new(LedgerSource.PaymentSettled, paymentId, LedgerAccounts.AccountsPayable, amount, 0, now),
        new(LedgerSource.PaymentSettled, paymentId, LedgerAccounts.Cash, 0, amount, now)
    ];
}
