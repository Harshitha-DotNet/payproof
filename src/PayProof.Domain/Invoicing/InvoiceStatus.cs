namespace PayProof.Domain.Invoicing;

/// <summary>Stored as tinyint. Gaps leave room for new steps. 90 is used in SQL filtered indexes.</summary>
public enum InvoiceStatus : byte
{
    Received = 10,
    NeedsReview = 20,
    Matching = 30,
    Exception = 40,
    Matched = 50,
    Approved = 60,
    Scheduled = 70,
    Paid = 80,
    Rejected = 90
}
