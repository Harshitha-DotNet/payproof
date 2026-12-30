using MediatR;
using PayProof.Api.Security;
using PayProof.Application.Investigations;
using PayProof.Application.Matching;
using PayProof.Application.Payments;
using PayProof.Application.Purchasing;

namespace PayProof.Api.Endpoints;

public static class ExceptionEndpoints
{
    public sealed record AcceptRequest(string Reason);
    public sealed record FeedbackRequest(bool Helpful);

    public static void MapExceptions(this RouteGroupBuilder api)
    {
        var exceptions = api.MapGroup("/exceptions").WithTags("Exceptions");

        exceptions.MapGet("/", (string? rule, decimal? afterAmount, long? afterId, int? limit, ISender sender, CancellationToken ct) =>
            sender.Send(new ListOpenExceptions(rule, afterAmount, afterId, limit ?? 25), ct));

        exceptions.MapPost("/{id:long}/accept", async (long id, AcceptRequest body, ISender sender, CancellationToken ct) =>
            (await sender.Send(new AcceptException(id, body.Reason), ct)).ToHttp(s => Results.Ok(new { invoiceStatus = s })))
            .RequireAuthorization(Policies.Approve);

        exceptions.MapPost("/{id:long}/investigation", async (long id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new StartInvestigation(id), ct)).ToHttp(v => Results.Accepted($"/api/v1/exceptions/{id}/investigation", new { investigationId = v })))
            .RequireAuthorization(Policies.Investigate).RequireRateLimiting(RateLimits.Investigate);

        exceptions.MapGet("/{id:long}/investigation", async (long id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetInvestigation(id), ct)).ToHttp());

        api.MapPost("/investigations/{id:long}/feedback", async (long id, FeedbackRequest body, ISender sender, CancellationToken ct) =>
            (await sender.Send(new RateInvestigation(id, body.Helpful), ct)).ToHttp(_ => Results.NoContent()))
            .RequireAuthorization(Policies.Investigate).WithTags("Exceptions");
    }
}

public static class PaymentEndpoints
{
    public sealed record CreateRunRequest(IReadOnlyList<Guid> InvoiceIds, decimal ExpectedTotal);

    public static void MapPayments(this RouteGroupBuilder api)
    {
        var runs = api.MapGroup("/payment-runs").WithTags("Payments");

        runs.MapGet("/payable", (DateOnly dueOnOrBefore, string currency, ISender sender, CancellationToken ct) =>
            sender.Send(new ListPayableInvoices(dueOnOrBefore, currency), ct)).RequireAuthorization(Policies.Pay);

        runs.MapPost("/", async (CreateRunRequest body, HttpRequest request, ISender sender, CancellationToken ct) =>
            (await sender.Send(new CreatePaymentRun(request.Headers["Idempotency-Key"].ToString(), body.InvoiceIds, body.ExpectedTotal), ct))
            .ToHttp(r => Results.Accepted($"/api/v1/payment-runs/{r.RunId}", r))).RequireAuthorization(Policies.Pay);

        runs.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new ListPaymentRuns(), ct)).RequireAuthorization(Policies.ViewPayments);

        runs.MapGet("/{id:long}", async (long id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetPaymentRun(id), ct)).ToHttp()).RequireAuthorization(Policies.ViewPayments);
    }
}

public static class PurchasingEndpoints
{
    public sealed record ReceiptRequest(string Sku, decimal Quantity);
    public sealed record BankAccountRequest(string NewAccountToken);

    public static void MapPurchasing(this RouteGroupBuilder api)
    {
        api.MapGet("/suppliers", (ISender sender, CancellationToken ct) => sender.Send(new ListSuppliers(), ct)).WithTags("Purchasing");

        api.MapGet("/purchase-orders/{number}", async (string number, ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetPurchaseOrder(number), ct)).ToHttp()).WithTags("Purchasing");

        api.MapPost("/purchase-orders/{number}/receipts", async (string number, ReceiptRequest body, ISender sender, CancellationToken ct) =>
            (await sender.Send(new ReceiveGoods(number, body.Sku, body.Quantity), ct)).ToHttp(s => Results.Ok(new { status = s })))
            .RequireAuthorization(Policies.Administer).WithTags("Purchasing");

        api.MapPut("/suppliers/{id:long}/bank-account", async (long id, BankAccountRequest body, ISender sender, CancellationToken ct) =>
            (await sender.Send(new ChangeSupplierBankAccount(id, body.NewAccountToken), ct)).ToHttp(s => Results.Ok(new { status = s })))
            .RequireAuthorization(Policies.Administer).WithTags("Purchasing");
    }
}
