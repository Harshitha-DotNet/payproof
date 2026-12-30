using PayProof.Application.Abstractions;
using PayProof.Application.Payments;

namespace PayProof.Worker;

/// <summary>Every few seconds, picks up payments that should have finished by now.</summary>
public sealed class PaymentReconciler(IServiceScopeFactory scopes, IConfiguration config, ILogger<PaymentReconciler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var every = TimeSpan.FromSeconds(config.GetValue("Reconciler:EverySeconds", 15));
        // Must be longer than the bank timeout, or we would chase payments that are still in progress.
        var olderThan = TimeSpan.FromSeconds(config.GetValue("Reconciler:OlderThanSeconds", 30));
        using var timer = new PeriodicTimer(every);
        while (await timer.WaitForNextTickAsync(ct).AsTask().ContinueWith(t => t.IsCompletedSuccessfully && t.Result, CancellationToken.None))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var found = await scope.ServiceProvider.GetRequiredService<ReconcilePayments>().RunOnceAsync(olderThan, ct);
                if (found > 0) log.LogInformation("Reconciled {Count} unfinished payments", found);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogError(ex, "Reconciliation failed; trying again at the next tick"); }
            catch (OperationCanceledException) { }
        }
    }
}

/// <summary>The worker acts for the system, not for a person.</summary>
public sealed class SystemUser : ICurrentUser
{
    public Guid Id => Guid.Empty;
    public string Name => "system";
}
