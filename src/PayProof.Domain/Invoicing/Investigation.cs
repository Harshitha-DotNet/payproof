namespace PayProof.Domain.Invoicing;

public enum InvestigationStatus : byte { Pending = 1, Completed = 2 }

/// <summary>An AI explanation of one exception. It is advice only and never changes the invoice.</summary>
public sealed class Investigation
{
    private Investigation() { } // EF Core

    public Investigation(long matchExceptionId, Guid requestedBy, DateTime now)
    {
        MatchExceptionId = matchExceptionId;
        RequestedByUserId = requestedBy;
        CreatedAt = now;
        Status = InvestigationStatus.Pending;
    }

    public long Id { get; private set; }
    public long MatchExceptionId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public InvestigationStatus Status { get; private set; }
    public string? ResultJson { get; private set; }
    public string? ProducedBy { get; private set; }
    public bool? WasHelpful { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public void Complete(string resultJson, string producedBy)
    {
        ResultJson = resultJson;
        ProducedBy = producedBy;
        Status = InvestigationStatus.Completed;
    }

    public void Rate(bool helpful) => WasHelpful = helpful;
}
