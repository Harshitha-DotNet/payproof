using System.Collections.Concurrent;

// A pretend bank with the bad habits of a real one. It can be told to decline, to time out
// BEFORE taking the money, or to take the money and THEN time out (the dangerous case).

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
var transfers = new ConcurrentDictionary<Guid, Lazy<Transfer>>();
var movements = new ConcurrentQueue<Movement>();
var chaos = builder.Configuration.GetSection("Chaos").Get<Chaos>() ?? new Chaos();
var requests = 0;

app.MapGet("/health", () => "ok");

app.MapPost("/transfers", async (TransferRequest body, HttpRequest request) =>
{
    if (!Guid.TryParse(request.Headers["Idempotency-Key"], out var key)) return Results.BadRequest("Idempotency-Key is required");
    Interlocked.Increment(ref requests);
    await Task.Delay(chaos.DelayMs);
    var dice = Random.Shared.NextDouble();

    if (dice < chaos.LostRequestRate)
        return Results.StatusCode(503); // the bank never saw it

    // The idempotency promise: one key moves money at most once, however many requests carry it.
    var transfer = transfers.GetOrAdd(key, _ => new(() =>
    {
        if (Random.Shared.NextDouble() < chaos.DeclineRate) return new Transfer("Declined", null, "Account cannot receive transfers");
        movements.Enqueue(new Movement(key, body.Reference, body.Amount));
        return new Transfer("Accepted", $"BNK-{Guid.NewGuid():N}"[..16].ToUpperInvariant(), null);
    })).Value;

    if (dice > 1 - chaos.TimeoutAfterPayingRate)
        await Task.Delay(TimeSpan.FromSeconds(30)); // the money has moved, but the answer never arrives
    return Results.Ok(transfer);
});

app.MapGet("/transfers/{key:guid}", (Guid key) =>
    transfers.TryGetValue(key, out var transfer) ? Results.Ok(transfer.Value) : Results.NotFound());

// For tests and demos: what really happened, and how badly the bank should behave.
app.MapGet("/admin/movements", () => new { Requests = requests, Movements = movements });
app.MapPut("/admin/chaos", (Chaos next) => chaos = next);

app.Run();

internal sealed record TransferRequest(decimal Amount, string Currency, string AccountToken, string Reference);
internal sealed record Transfer(string Status, string? BankReference, string? Reason);
internal sealed record Movement(Guid PaymentId, string Reference, decimal Amount);
internal sealed record Chaos
{
    public int DelayMs { get; init; } = 50;
    public double LostRequestRate { get; init; }
    public double TimeoutAfterPayingRate { get; init; }
    public double DeclineRate { get; init; }
}
