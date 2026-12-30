using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PayProof.Application.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PayProof.Infrastructure.Messaging;

public static class Tracing
{
    public static readonly ActivitySource Source = new("PayProof.Messaging");
}

/// <summary>
/// Takes messages of one type and gives each to its handler. The message is acknowledged only
/// after the handler has committed, so a crash makes RabbitMQ deliver it again.
/// </summary>
public sealed class WorkConsumer<T>(RabbitConnection rabbit, IServiceScopeFactory scopes, ILogger<WorkConsumer<T>> log)
    : BackgroundService where T : IWorkMessage
{
    private const ushort Parallelism = 8;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var connection = await rabbit.GetAsync(ct);
        await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: false, publisherConfirmationTrackingEnabled: false,
            consumerDispatchConcurrency: Parallelism), ct);
        await Topology.DeclareAsync(channel, ct);
        await channel.BasicQosAsync(0, prefetchCount: Parallelism, global: false, ct);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, args) => HandleAsync(channel, args, ct);
        await channel.BasicConsumeAsync(Topology.QueueFor(typeof(T).Name), autoAck: false, consumer, ct);
        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs args, CancellationToken ct)
    {
        // Continue the trace that began in the API, so one trace shows the whole journey.
        var parent = args.BasicProperties.Headers?.TryGetValue("traceparent", out var raw) == true && raw is byte[] bytes
            ? Encoding.UTF8.GetString(bytes) : null;
        using var activity = Tracing.Source.StartActivity($"handle {typeof(T).Name}", ActivityKind.Consumer, parent);

        try
        {
            var message = JsonSerializer.Deserialize<T>(args.Body.Span)!;
            var delivery = new Delivery(Guid.Parse(args.BasicProperties.MessageId!), typeof(T).Name);
            await using (var scope = scopes.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IMessageHandler<T>>().HandleAsync(message, delivery, ct);
            await channel.BasicAckAsync(args.DeliveryTag, multiple: false, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down: no acknowledgement, so RabbitMQ gives the message to another worker.
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            var earlier = args.BasicProperties.Headers?.TryGetValue("x-delivery-count", out var n) == true ? Convert.ToInt32(n) : 0;
            log.LogError(ex, "{Message} failed on delivery {Delivery}", typeof(T).Name, earlier + 1);
            // Wait 1, 2, 4, 8 seconds, then return it. After MaxDeliveries RabbitMQ moves it to the dead queue.
            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, Math.Min(earlier, 3))), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!ct.IsCancellationRequested) await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
        }
    }
}
