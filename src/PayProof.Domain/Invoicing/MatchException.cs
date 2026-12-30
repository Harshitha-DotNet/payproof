using PayProof.Domain.Common;

namespace PayProof.Domain.Invoicing;

public enum MatchExceptionStatus : byte { Open = 1, Accepted = 2, Superseded = 3 }

/// <summary>One failed matching rule that a person must look at.</summary>
public sealed class MatchException
{
    private MatchException() { } // EF Core

    public MatchException(long invoiceId, RuleResult rule, DateTime now)
    {
        InvoiceId = invoiceId;
        RuleCode = rule.RuleCode;
        Expected = rule.Expected;
        Actual = rule.Actual;
        AmountAtRisk = rule.AmountAtRisk;
        Status = MatchExceptionStatus.Open;
        CreatedAt = now;
    }

    public long Id { get; private set; }
    public long InvoiceId { get; private set; }
    public string RuleCode { get; private set; } = "";
    public string Expected { get; private set; } = "";
    public string Actual { get; private set; } = "";
    public decimal AmountAtRisk { get; private set; }
    public MatchExceptionStatus Status { get; private set; }
    public Guid? ResolvedByUserId { get; private set; }
    public string? ResolutionReason { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public Result Accept(Guid userId, string reason)
    {
        if (Status != MatchExceptionStatus.Open)
            return Error.Conflict("ALREADY_RESOLVED", "This exception is no longer open.");
        if (!RuleCodes.CanBeAccepted(RuleCode))
            return Error.Conflict("CANNOT_ACCEPT", $"A {RuleCode} exception cannot be waived. Correct the invoice, wait for the goods, or reject it.");
        Status = MatchExceptionStatus.Accepted;
        ResolvedByUserId = userId;
        ResolutionReason = reason;
        return Result.Success();
    }

    /// <summary>A new match run replaced this finding, or the invoice was rejected.</summary>
    public void Supersede() => Status = MatchExceptionStatus.Superseded;
}
