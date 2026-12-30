using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Hybrid;
using PayProof.Application.Dashboard;
using PayProof.Application.Messaging;
using PayProof.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PayProof.Api.Realtime;

/// <summary>Browsers connect here and only listen. A message says WHAT changed; the screen then asks the API for the data.</summary>
[Authorize]
public sealed class UpdatesHub : Hub;

/// <summary>
/// Every API server has its own temporary queue on the events exchange, so every server hears
/// every change. HybridCache cannot clear the memory of OTHER servers by itself; this is how we do it.
/// </summary>
public sealed class EventListener(RabbitConnection rabbit, HybridCache cache, IHubContext<UpdatesHub> hub, ILogger<EventListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        IConnection connection;
        try { connection = await rabbit.GetAsync(ct); } catch (OperationCanceledException) { return; }
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        await Topology.DeclareAsync(channel, ct);
        var queue = await channel.QueueDeclareAsync(queue: "", durable: false, exclusive: true, autoDelete: true, cancellationToken: ct);
        await channel.QueueBindAsync(queue.QueueName, Topology.EventsExchange, "", cancellationToken: ct);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, args) =>
        {
            try
            {
                var change = JsonSerializer.Deserialize<DataChanged>(args.Body.Span)!;
                if (change.Area == DataChanged.Invoices) await cache.RemoveAsync(GetDashboardHandler.CacheKey, ct);
                await hub.Clients.All.SendAsync("changed", change, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Losing a screen refresh is harmless, so it is logged and not retried.
                log.LogWarning(ex, "Could not pass on an update");
            }
        };
        await channel.BasicConsumeAsync(queue.QueueName, autoAck: true, consumer, ct);
        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
