using System.Diagnostics;
using System.Text.Json;

namespace PayProof.Application.Messaging;

/// <summary>A message waiting in SQL Server until the dispatcher has given it to RabbitMQ.</summary>
public sealed class OutboxMessage
{
    private OutboxMessage() { } // EF Core

    public static OutboxMessage For(object message, DateTime now) => new()
    {
        MessageId = Guid.CreateVersion7(),
        Type = message.GetType().Name,
        Payload = JsonSerializer.Serialize(message, message.GetType()),
        TraceParent = Activity.Current?.Id,
        CreatedAt = now
    };

    public long Id { get; private set; }
    public Guid MessageId { get; private set; }
    public string Type { get; private set; } = "";
    public string Payload { get; private set; } = "";
    public string? TraceParent { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? LockedUntil { get; private set; }
    public DateTime? DispatchedAt { get; private set; }
}

/// <summary>Remembers which messages a consumer has finished. (MessageId, Consumer) is the primary key.</summary>
public sealed class InboxMessage
{
    private InboxMessage() { } // EF Core

    public InboxMessage(Delivery delivery, DateTime now)
    {
        MessageId = delivery.MessageId;
        Consumer = delivery.Consumer;
        HandledAt = now;
    }

    public Guid MessageId { get; private set; }
    public string Consumer { get; private set; } = "";
    public DateTime HandledAt { get; private set; }
}

public sealed class IdempotencyRecord
{
    private IdempotencyRecord() { } // EF Core

    public IdempotencyRecord(Guid userId, string key, byte[] requestHash, string responseJson, DateTime now)
    {
        UserId = userId;
        Key = key;
        RequestHash = requestHash;
        ResponseJson = responseJson;
        CreatedAt = now;
    }

    public Guid UserId { get; private set; }
    public string Key { get; private set; } = "";
    public byte[] RequestHash { get; private set; } = [];
    public string ResponseJson { get; private set; } = "";
    public DateTime CreatedAt { get; private set; }
}

public static class MessagingExtensions
{
    /// <summary>
    /// Saves the message in the current transaction. If the transaction rolls back, the message
    /// disappears with it; if it commits, the message will be sent, even after a crash.
    /// </summary>
    public static void Send(this DbSet<OutboxMessage> outbox, object message, DateTime now) =>
        outbox.Add(OutboxMessage.For(message, now));

    public static void Announce(this DbSet<OutboxMessage> outbox, Invoice invoice, DateTime now) =>
        outbox.Send(new DataChanged(DataChanged.Invoices, invoice.PublicId.ToString(), invoice.Status.ToString()), now);

    public static Task<bool> AlreadyHandledAsync(this DbSet<InboxMessage> inbox, Delivery d, CancellationToken ct) =>
        inbox.AnyAsync(m => m.MessageId == d.MessageId && m.Consumer == d.Consumer, ct);
}
