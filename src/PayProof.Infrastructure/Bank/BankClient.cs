using System.Net;
using System.Net.Http.Json;
using PayProof.Application.Payments;

namespace PayProof.Infrastructure.Bank;

/// <summary>
/// Talks to the bank and sorts every possible result into three groups: accepted, declined or
/// unknown. Anything that is not a clear answer is unknown.
/// </summary>
public sealed class BankClient(HttpClient http) : IBank
{
    private sealed record TransferRequest(decimal Amount, string Currency, string AccountToken, string Reference);
    private sealed record TransferResponse(string Status, string? BankReference, string? Reason);

    public async Task<BankAnswer> PayAsync(BankInstruction i, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "transfers")
        {
            Content = JsonContent.Create(new TransferRequest(i.Amount, i.Currency, i.AccountToken, i.Reference))
        };
        request.Headers.Add("Idempotency-Key", i.PaymentId.ToString());
        return await SendAsync(request, ct) ?? throw new BankUnavailableException("The bank answered 404 to a payment.");
    }

    public Task<BankAnswer?> FindAsync(Guid paymentId, CancellationToken ct) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, $"transfers/{paymentId}"), ct);

    private async Task<BankAnswer?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode) throw new BankUnavailableException($"The bank answered {(int)response.StatusCode}.");
            var body = await response.Content.ReadFromJsonAsync<TransferResponse>(ct);
            return body?.Status switch
            {
                "Accepted" => new(BankOutcome.Accepted, body.BankReference, null),
                "Declined" => new(BankOutcome.Declined, null, body.Reason),
                _ => throw new BankUnavailableException($"The bank sent an unreadable status: {body?.Status}")
            };
        }
        catch (HttpRequestException ex) { throw new BankUnavailableException("The connection to the bank failed.", ex); }
        catch (System.Text.Json.JsonException ex) { throw new BankUnavailableException("The bank sent an unreadable answer.", ex); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new BankUnavailableException("The bank did not answer in time.", ex); }
    }
}
