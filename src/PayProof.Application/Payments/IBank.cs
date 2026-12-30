namespace PayProof.Application.Payments;

public sealed record BankInstruction(Guid PaymentId, decimal Amount, string Currency, string AccountToken, string Reference);

public enum BankOutcome { Accepted, Declined }
public sealed record BankAnswer(BankOutcome Outcome, string? BankReference, string? Reason);

/// <summary>
/// The answer is unknown: a timeout, a dropped connection or a server error. The money may or
/// may not have moved.
/// </summary>
public sealed class BankUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface IBank
{
    /// <summary>Safe to repeat: the bank treats the same PaymentId as the same payment.</summary>
    Task<BankAnswer> PayAsync(BankInstruction instruction, CancellationToken ct);

    /// <summary>Returns null when the bank has never seen this payment.</summary>
    Task<BankAnswer?> FindAsync(Guid paymentId, CancellationToken ct);
}
