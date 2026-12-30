using MediatR;
using PayProof.Api.Security;
using PayProof.Application.Approvals;
using PayProof.Application.Dashboard;
using PayProof.Application.Invoices;
using PayProof.Application.Matching;
using PayProof.Domain.Invoicing;

namespace PayProof.Api.Endpoints;

public static class InvoiceEndpoints
{
    public sealed record RejectRequest(string Reason);
    public sealed record FieldsRequest(long SupplierId, string PurchaseOrderNumber, string InvoiceNumber, DateOnly InvoiceDate, DateOnly DueDate,
        string Currency, decimal TaxAmount, decimal TotalAmount, IReadOnlyList<CorrectedLine> Lines);

    public static void MapInvoices(this RouteGroupBuilder api)
    {
        api.MapGet("/dashboard/summary", (ISender sender, CancellationToken ct) => sender.Send(new GetDashboard(), ct)).WithTags("Dashboard");

        var invoices = api.MapGroup("/invoices").WithTags("Invoices");

        invoices.MapPost("/", async (IFormFile file, ISender sender, CancellationToken ct) =>
        {
            if (file.Length is 0 or > UploadInvoiceHandler.MaxBytes)
                return Results.Problem(title: "The file must be between 1 byte and 10 MB.", statusCode: StatusCodes.Status400BadRequest);
            await using var content = file.OpenReadStream();
            var result = await sender.Send(new UploadInvoice(file.FileName, content), ct);
            // 202: saved, but not finished. The worker reads it next.
            return result.ToHttp(r => Results.Accepted($"/api/v1/invoices/{r.InvoiceId}", r));
        }).RequireAuthorization(Policies.Upload).RequireRateLimiting(RateLimits.Upload)
          .DisableAntiforgery(); // safe: this endpoint needs the bearer token, which a foreign site cannot send

        invoices.MapGet("/", (InvoiceStatus? status, string? cursor, int? limit, ISender sender, CancellationToken ct) =>
            sender.Send(new ListInvoices(status, cursor, limit ?? 25), ct));

        invoices.MapGet("/{id:guid}", async (Guid id, ISender sender, HttpResponse response, CancellationToken ct) =>
            (await sender.Send(new GetInvoice(id), ct)).ToHttp(invoice =>
            {
                response.Headers.ETag = Http.ToETag(invoice.RowVersion);
                return Results.Ok(invoice);
            }));

        invoices.MapGet("/{id:guid}/file", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new GetInvoiceFile(id), ct)).ToHttp(file => Results.File(file, "application/pdf")));

        invoices.MapPut("/{id:guid}/fields", async (Guid id, FieldsRequest b, HttpRequest request, ISender sender, CancellationToken ct) =>
            request.TryGetVersion(out var version)
                ? (await sender.Send(new CorrectInvoice(id, version, b.SupplierId, b.PurchaseOrderNumber, b.InvoiceNumber, b.InvoiceDate, b.DueDate,
                    b.Currency, b.TaxAmount, b.TotalAmount, b.Lines), ct)).ToHttp(Status)
                : Http.VersionRequired()).RequireAuthorization(Policies.Upload);

        invoices.MapPost("/{id:guid}/match", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.Send(new RequestRematch(id), ct)).ToHttp(s => Results.Accepted($"/api/v1/invoices/{id}", new { status = s })))
            .RequireAuthorization(Policies.Upload);

        invoices.MapPost("/{id:guid}/approve", async (Guid id, HttpRequest request, ISender sender, CancellationToken ct) =>
            request.TryGetVersion(out var version)
                ? (await sender.Send(new ApproveInvoice(id, version), ct)).ToHttp(Status)
                : Http.VersionRequired()).RequireAuthorization(Policies.Approve);

        invoices.MapPost("/{id:guid}/reject", async (Guid id, RejectRequest body, HttpRequest request, ISender sender, CancellationToken ct) =>
            request.TryGetVersion(out var version)
                ? (await sender.Send(new RejectInvoice(id, version, body.Reason), ct)).ToHttp(Status)
                : Http.VersionRequired()).RequireAuthorization(Policies.Approve);
    }

    private static IResult Status(string status) => Results.Ok(new { status });
}
