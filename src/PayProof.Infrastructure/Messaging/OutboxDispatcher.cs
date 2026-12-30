using System.Text;
using Dapper;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PayProof.Application.Abstractions;
using PayProof.Application.Messaging;
using RabbitMQ.Client;

namespace PayProof.Infrastructure.Messaging;

/// <summary>
/// Moves messages from SQL Server to RabbitMQ: claim, publish, wait for the broker's receipt,
/// mark as sent. A crash after publishing but before marking sends the message twice. That is
/// expected ("at least once"), and it is why every handler is safe to repeat.
/// </summary>
public sealed class OutboxDispatcher(IReadConnection connections, RabbitConnection rabbit, ILogger<OutboxDispatcher> log) : BackgroundService
{
    private const int BatchSize = 50;

    // READPAST skips rows another dispatcher has locked, so several workers share the load.
    // LockedUntil is a lease: if this worker dies, the rows become free again after 30 seconds.
    private const string ClaimSql = """
        WITH next AS (
            SELECT TOP (@batch) *
            FROM platform.OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE DispatchedAt IS NULL AND (LockedUntil IS NULL OR LockedUntil < SYSUTCDATETIME())
            ORDER BY Id
        )
        UPDATE next SET LockedUntil = DATEADD(SECOND, 30, SYSUTCDATETIME())
        OUTPUT inserted.Id, inserted.MessageId, inserted.Type, inserted.Payload, inserted.TraceParent;
        """;

    private sealed record Row(long Id, Guid MessageId, string Type, string Payload, string? TraceParent);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        IChannel? channel = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (channel is not { IsOpen: true })
                {
                    if (channel is not null) await channel.DisposeAsync();
                    var connection = await rabbit.GetAsync(ct);
                    // With confirmation tracking on, BasicPublishAsync returns only after the broker has the message.
                    channel = await connection.CreateChannelAsync(new CreateChannelOptions(
                        publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);
                    await Topology.DeclareAsync(channel, ct);
                }
                if (await DispatchBatchAsync(channel, ct) == 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                log.LogError(ex, "Outbox dispatch failed; retrying in 2 seconds");
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        if (channel is not null) await channel.DisposeAsync();
    }

    private async Task<int> DispatchBatchAsync(IChannel channel, CancellationToken ct)
    {
        await using var db = await connections.OpenAsync(ct);
        var rows = (await db.QueryAsync<Row>(new CommandDefinition(ClaimSql, new { batch = BatchSize }, cancellationToken: ct)))
            .OrderBy(r => r.Id).ToList();
        if (rows.Count == 0) return 0;

        await Task.WhenAll(rows.Select(row => PublishAsync(channel, row, ct)));
        await db.ExecuteAsync(new CommandDefinition(
            "UPDATE platform.OutboxMessages SET DispatchedAt = SYSUTCDATETIME() WHERE Id IN @ids",
            new { ids = rows.Select(r => r.Id) }, cancellationToken: ct));
        return rows.Count;
    }

    private static async Task PublishAsync(IChannel channel, Row row, CancellationToken ct)
    {
        var properties = new BasicProperties
        {
            MessageId = row.MessageId.ToString(),
            Type = row.Type,
            Persistent = true,
            Headers = row.TraceParent is null ? null : new Dictionary<string, object?> { ["traceparent"] = row.TraceParent }
        };
        var isEvent = row.Type == nameof(DataChanged);
        await channel.BasicPublishAsync(
            exchange: isEvent ? Topology.EventsExchange : Topology.WorkExchange,
            routingKey: isEvent ? "" : row.Type,
            mandatory: !isEvent, // a work message with no queue is an error; news nobody listens to is not
            basicProperties: properties,
            body: Encoding.UTF8.GetBytes(row.Payload), cancellationToken: ct);
    }
}
