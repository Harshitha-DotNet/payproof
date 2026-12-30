namespace PayProof.Application.Payments;

/// <summary>
/// The safety net. Any payment that has not finished after a while is processed again, whether
/// its message was lost, its worker died or the bank never answered.
/// </summary>
public sealed class ReconcilePayments(IPayProofDb db, PaymentProcessor processor, TimeProvider clock)
{
    public async Task<int> RunOnceAsync(TimeSpan olderThan, CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime - olderThan;
        var stuck = await db.Payments
            .Where(p => p.Status < PaymentStatus.Settled && p.UpdatedAt < cutoff)
            .OrderBy(p => p.UpdatedAt).Select(p => p.Id).Take(50).ToListAsync(ct);
        foreach (var id in stuck) await processor.ProcessAsync(id, ct);
        return stuck.Count;
    }
}
