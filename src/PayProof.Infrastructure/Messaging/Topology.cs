using PayProof.Application.Messaging;
using RabbitMQ.Client;

namespace PayProof.Infrastructure.Messaging;

/// <summary>
/// payproof.work   (direct)  -> one durable queue per message type -> one worker gets each message
/// payproof.events (fanout)  -> one temporary queue per API server -> every server gets each message
/// payproof.dead   (queue)   <- messages that failed too many times, kept for a person to inspect
/// </summary>
public static class Topology
{
    public const string WorkExchange = "payproof.work";
    public const string EventsExchange = "payproof.events";
    public const string DeadExchange = "payproof.dead";
    public const string DeadQueue = "payproof.dead";
    public const int MaxDeliveries = 5;

    private static readonly Type[] WorkTypes =
        [typeof(InvoiceUploaded), typeof(InvoiceReadyForMatch), typeof(PaymentRequested), typeof(InvestigationRequested)];

    public static string QueueFor(string messageType) => $"payproof.{messageType}";

    /// <summary>Every process declares everything. Declaring something that already exists does nothing.</summary>
    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(WorkExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(EventsExchange, ExchangeType.Fanout, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(DeadExchange, ExchangeType.Fanout, durable: true, cancellationToken: ct);
        await channel.QueueDeclareAsync(DeadQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(DeadQueue, DeadExchange, "", cancellationToken: ct);

        foreach (var type in WorkTypes)
        {
            await channel.QueueDeclareAsync(QueueFor(type.Name), durable: true, exclusive: false, autoDelete: false,
                arguments: new Dictionary<string, object?>
                {
                    ["x-queue-type"] = "quorum",
                    ["x-delivery-limit"] = MaxDeliveries,
                    ["x-dead-letter-exchange"] = DeadExchange
                }, cancellationToken: ct);
            await channel.QueueBindAsync(QueueFor(type.Name), WorkExchange, type.Name, cancellationToken: ct);
        }
    }
}
