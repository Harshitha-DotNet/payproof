using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace PayProof.Infrastructure.Messaging;

/// <summary>One shared connection per process. Channels are cheap; connections are not.</summary>
public sealed class RabbitConnection(string uri, ILogger<RabbitConnection> log) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public async Task<IConnection> GetAsync(CancellationToken ct)
    {
        if (_connection is not null) return _connection; // the client reconnects by itself after a drop
        await _gate.WaitAsync(ct);
        try
        {
            var factory = new ConnectionFactory { Uri = new Uri(uri), AutomaticRecoveryEnabled = true, NetworkRecoveryInterval = TimeSpan.FromSeconds(2) };
            while (_connection is null)
            {
                try { _connection = await factory.CreateConnectionAsync(ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("RabbitMQ is not reachable yet: {Reason}", ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                }
            }
            return _connection;
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
        _gate.Dispose();
    }
}
