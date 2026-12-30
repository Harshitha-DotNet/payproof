using PayProof.Domain.Common;

namespace PayProof.Domain.Invoicing;

/// <summary>
/// The invoice and its state machine. Every status change happens through a method here,
/// so an illegal move (for example Received to Paid) cannot be written by accident.
///
/// Received -> NeedsReview -> Matching -> Matched   -> Approved -> Scheduled -> Paid
///         \________________/         \-> Exception -/                \-> Approved (bank declined)
/// Anything before Approved can also move to Rejected.
/// </summary>
public sealed class Invoice
{
    private readonly List<InvoiceLine> _lines = [];

    private Invoice() { } // EF Core

    public static Invoice Receive(Guid uploadedBy, string fileName, string storageKey, byte[] fileHash, DateTime now) => new()
    {
        PublicId = Guid.CreateVersion7(),
        UploadedByUserId = uploadedBy,
        FileName = fileName,
        StorageKey = storageKey,
        FileHash = fileHash,
        CreatedAt = now,
        Status = InvoiceStatus.Received
    };

    public long Id { get; private set; }
    public Guid PublicId { get; private set; }
    public InvoiceStatus Status { get; private set; }

    public long? SupplierId { get; private set; }
    public long? PurchaseOrderId { get; private set; }
    public string? InvoiceNumber { get; private set; }
    public string? InvoiceNumberNorm { get; private set; }
    public DateOnly? InvoiceDate { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public string? Currency { get; private set; }
    public decimal? TaxAmount { get; private set; }
    public decimal? TotalAmount { get; private set; }
    public IReadOnlyList<InvoiceLine> Lines => _lines;

    public string FileName { get; private set; } = "";
    public string StorageKey { get; private set; } = "";
    public byte[] FileHash { get; private set; } = [];
    public string? ExtractionJson { get; private set; }

    public Guid UploadedByUserId { get; private set; }
    public Guid? LastEditedByUserId { get; private set; }
    public Guid? ApprovedByUserId { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public string? RejectedReason { get; private set; }

    /// <summary>True while this invoice holds a claim on received goods (see QuantityReservations).</summary>
    public bool HoldsReservation { get; private set; }

    public DateTime CreatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public Result RecordExtraction(string extractionJson)
    {
        if (Status != InvoiceStatus.Received) return Illegal("extract");
        ExtractionJson = extractionJson;
        return Result.Success();
    }

    public Result SendToReview()
    {
        if (Status != InvoiceStatus.Received) return Illegal("send to review");
        Status = InvoiceStatus.NeedsReview;
        return Result.Success();
    }

    /// <summary>Fills in the details and queues the invoice for matching. editedBy is null when a machine did it.</summary>
    public Result ApplyDetails(InvoiceDetails details, Guid? editedBy)
    {
        if (Status is not (InvoiceStatus.Received or InvoiceStatus.NeedsReview or InvoiceStatus.Exception))
            return Illegal("edit");

        SupplierId = details.SupplierId;
        PurchaseOrderId = details.PurchaseOrderId;
        InvoiceNumber = details.InvoiceNumber.Trim();
        InvoiceNumberNorm = Normalize(details.InvoiceNumber);
        InvoiceDate = details.InvoiceDate;
        DueDate = details.DueDate;
        Currency = details.Currency.Trim().ToUpperInvariant();
        TaxAmount = details.TaxAmount;
        TotalAmount = details.TotalAmount;
        _lines.Clear();
        _lines.AddRange(details.Lines.Select(l => new InvoiceLine(l)));
        if (editedBy is not null) LastEditedByUserId = editedBy;
        Status = InvoiceStatus.Matching;
        return Result.Success();
    }

    /// <summary>Runs the match again without changing the details, for example after more goods arrive.</summary>
    public Result RequestRematch()
    {
        if (Status is not (InvoiceStatus.Exception or InvoiceStatus.Matched)) return Illegal("match again");
        Status = InvoiceStatus.Matching;
        return Result.Success();
    }

    public Result RecordMatch(bool allRulesPassed, bool holdsReservation)
    {
        if (Status != InvoiceStatus.Matching) return Illegal("record a match for");
        HoldsReservation = holdsReservation;
        Status = allRulesPassed ? InvoiceStatus.Matched : InvoiceStatus.Exception;
        return Result.Success();
    }

    public Result AllExceptionsAccepted()
    {
        if (Status != InvoiceStatus.Exception) return Illegal("clear exceptions on");
        Status = InvoiceStatus.Matched;
        return Result.Success();
    }

    public Result Approve(Guid approverId, decimal approvalLimit, DateTime now)
    {
        // Approving twice is allowed: if the supplier's bank account changes after approval, a
        // person must look again before the money can leave (see CreatePaymentRun).
        if (Status is not (InvoiceStatus.Matched or InvoiceStatus.Approved)) return Illegal("approve");
        if (approverId == LastEditedByUserId || approverId == UploadedByUserId)
            return Error.Forbidden("SEPARATION_OF_DUTIES", "You uploaded or edited this invoice, so someone else must approve it.");
        if (TotalAmount > approvalLimit)
            return Error.Forbidden("OVER_LIMIT", $"This invoice is above your approval limit of {approvalLimit:N2}.");

        ApprovedByUserId = approverId;
        ApprovedAt = now;
        Status = InvoiceStatus.Approved;
        return Result.Success();
    }

    public Result Reject(string reason)
    {
        if (Status is InvoiceStatus.Approved or InvoiceStatus.Scheduled or InvoiceStatus.Paid or InvoiceStatus.Rejected)
            return Illegal("reject");
        RejectedReason = reason;
        Status = InvoiceStatus.Rejected;
        return Result.Success();
    }

    public Result Schedule(Guid treasuryUserId)
    {
        if (Status != InvoiceStatus.Approved) return Illegal("schedule");
        if (treasuryUserId == ApprovedByUserId)
            return Error.Forbidden("SEPARATION_OF_DUTIES", $"You approved invoice {InvoiceNumber}, so someone else must release its payment.");
        Status = InvoiceStatus.Scheduled;
        return Result.Success();
    }

    public Result MarkPaid()
    {
        if (Status != InvoiceStatus.Scheduled) return Illegal("mark as paid");
        Status = InvoiceStatus.Paid;
        return Result.Success();
    }

    /// <summary>The bank said a clear "no", so the invoice can be put in a later payment run.</summary>
    public Result ReturnToApproved()
    {
        if (Status != InvoiceStatus.Scheduled) return Illegal("return");
        Status = InvoiceStatus.Approved;
        return Result.Success();
    }

    public void ReservationReleased() => HoldsReservation = false;

    /// <summary>"INV-001 23" and "inv00123" are the same number to a fraudster, so compare them that way.</summary>
    public static string Normalize(string invoiceNumber) =>
        new([.. invoiceNumber.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant)]);

    private Error Illegal(string action) =>
        Error.Conflict("ILLEGAL_STATE", $"Cannot {action} an invoice that is {Status}.");
}
