namespace PayProof.Application.Messaging;

/// <summary>Work for exactly one worker. Each type has its own queue.</summary>
public interface IWorkMessage;

public sealed record InvoiceUploaded(long InvoiceId) : IWorkMessage;
public sealed record InvoiceReadyForMatch(long InvoiceId) : IWorkMessage;
public sealed record PaymentRequested(Guid PaymentId) : IWorkMessage;
public sealed record InvestigationRequested(long InvestigationId) : IWorkMessage;

/// <summary>
/// News for every API server. Each server clears its own in-memory cache and tells its
/// connected browsers over SignalR.
/// </summary>
public sealed record DataChanged(string Area, string Id, string Status)
{
    public const string Invoices = "invoices";
    public const string PaymentRuns = "payment-runs";
    public const string Investigations = "investigations";
}

public sealed record Delivery(Guid MessageId, string Consumer);

public interface IMessageHandler<in T> where T : IWorkMessage
{
    /// <summary>May be called more than once for the same message, so it must be safe to repeat.</summary>
    Task HandleAsync(T message, Delivery delivery, CancellationToken ct);
}
