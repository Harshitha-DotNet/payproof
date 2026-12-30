using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayProof.Application.Matching;
using PayProof.Application.Messaging;
using PayProof.Domain.Invoicing;

namespace PayProof.IntegrationTests;

public class InvoiceFlowTests(Stack stack)
{
    [Fact]
    public async Task The_same_file_twice_is_one_invoice()
    {
        var order = await stack.NewOrder();
        var clerk = await stack.LoginAs("clerk");
        var pdf = Tools.InvoicePdf.Render(Stack.Bill(order, "SAME-1", 1), 0);
        async Task<Guid> Send()
        {
            using var form = new MultipartFormDataContent { { new ByteArrayContent(pdf), "file", "a.pdf" } };
            return (await (await clerk.PostAsync("/api/v1/invoices", form)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("invoiceId").GetGuid();
        }
        (await Send()).ShouldBe(await Send());
    }

    [Fact]
    public async Task The_same_invoice_number_in_a_new_file_is_rejected()
    {
        var order = await stack.NewOrder();
        var clerk = await stack.LoginAs("clerk");
        await stack.WaitFor(clerk, await Stack.Upload(clerk, Stack.Bill(order, "DUP-001", 1)), "Matched");
        var again = await Stack.Upload(clerk, Stack.Bill(order, "DUP001", 2), layout: 1);
        var (invoice, _) = await stack.WaitFor(clerk, again, "Rejected");
        invoice.GetProperty("rejectedReason").GetString()!.ShouldContain("Duplicate");
    }

    [Fact]
    public async Task A_file_that_is_not_a_pdf_is_refused()
    {
        var clerk = await stack.LoginAs("clerk");
        using var form = new MultipartFormDataContent { { new ByteArrayContent("MZ not a pdf"u8.ToArray()), "file", "invoice.pdf" } };
        (await clerk.PostAsync("/api/v1/invoices", form)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_person_can_complete_what_the_reader_could_not()
    {
        var order = await stack.NewOrder();
        var clerk = await stack.LoginAs("clerk");
        var id = await Stack.Upload(clerk, Stack.Bill(order, "HAND-1", 3), layout: 4);
        var (_, etag) = await stack.WaitFor(clerk, id, "NeedsReview");
        var fields = new
        {
            supplierId = order.SupplierId, purchaseOrderNumber = order.Number, invoiceNumber = "HAND-1", invoiceDate = "2026-12-20", dueDate = "2027-01-19",
            currency = "USD", taxAmount = 0, totalAmount = 30, lines = new[] { new { sku = order.Sku, description = "Test item", quantity = 3, unitPrice = 10 } }
        };
        (await Stack.Send(clerk, HttpMethod.Put, $"/api/v1/invoices/{id}/fields", fields)).StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await Stack.Send(clerk, HttpMethod.Put, $"/api/v1/invoices/{id}/fields", fields, etag)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await stack.WaitFor(clerk, id, "Matched");
    }

    [Fact]
    public async Task Approval_checks_the_version_and_the_limit()
    {
        var order = await stack.NewOrder(received: 1000);
        var clerk = await stack.LoginAs("clerk");
        var id = await Stack.Upload(clerk, Stack.Bill(order, "LIMIT-1", 200)); // 2,000 is above the junior limit
        var (_, etag) = await stack.WaitFor(clerk, id, "Matched");

        var junior = await stack.LoginAs("junior");
        var refused = await Stack.Send(junior, HttpMethod.Post, $"/api/v1/invoices/{id}/approve", null, etag);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("OVER_LIMIT");

        var approver = await stack.LoginAs("approver");
        await clerk.PostAsync($"/api/v1/invoices/{id}/match", null); // the invoice changes after the approver opened it
        await stack.WaitFor(clerk, id, "Matched");
        (await Stack.Send(approver, HttpMethod.Post, $"/api/v1/invoices/{id}/approve", null, etag)).StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
    }

    [Fact]
    public async Task Two_approvers_at_once_cannot_both_approve()
    {
        var order = await stack.NewOrder();
        var clerk = await stack.LoginAs("clerk");
        var id = await Stack.Upload(clerk, Stack.Bill(order, "RACE-1", 1));
        var (_, etag) = await stack.WaitFor(clerk, id, "Matched");
        var people = new[] { await stack.LoginAs("approver"), await stack.LoginAs("junior") };
        var answers = await Task.WhenAll(people.Select(p => Stack.Send(p, HttpMethod.Post, $"/api/v1/invoices/{id}/approve", null, etag)));
        answers.Select(a => a.StatusCode).Order().ShouldBe([HttpStatusCode.OK, HttpStatusCode.PreconditionFailed]);
    }

    [Fact]
    public async Task A_price_exception_can_be_investigated_and_accepted()
    {
        var clerk = await stack.LoginAs("clerk");
        var approver = await stack.LoginAs("approver");
        // Uses the demo supplier, because it has a contract that allows a 5% increase.
        var bill = new Tools.PdfInvoice("Northwind Steel", "NWS-448812", "PO-1001", "NW-PRICE", new(2026, 12, 20), new(2027, 1, 19), "USD", 0,
            [new("STL-100", "Steel sheet 2 mm", 1, 124.80m)]);
        var id = await Stack.Upload(clerk, bill);
        var (invoice, _) = await stack.WaitFor(clerk, id, "Exception");
        var exception = invoice.GetProperty("exceptions").EnumerateArray().Single();
        exception.GetProperty("ruleCode").GetString().ShouldBe("PRICE");
        exception.GetProperty("amountAtRisk").GetDecimal().ShouldBe(4.80m);
        var exceptionId = exception.GetProperty("id").GetInt64();

        (await clerk.PostAsync($"/api/v1/exceptions/{exceptionId}/investigation", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        JsonElement finding = default;
        await Stack.Eventually(async () =>
        {
            var view = await clerk.GetFromJsonAsync<JsonElement>($"/api/v1/exceptions/{exceptionId}/investigation");
            finding = view.GetProperty("finding");
            return view.GetProperty("status").GetString() == "Completed";
        }, "the investigation finishes");
        finding.GetProperty("citations")[0].GetProperty("quote").GetString()!.ShouldContain("up to 5% per quarter");

        var accepted = await approver.PostAsJsonAsync($"/api/v1/exceptions/{exceptionId}/accept", new { reason = "Contract clause 3 allows it" });
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        await stack.WaitFor(clerk, id, "Matched");
    }

    [Fact]
    public async Task A_quantity_exception_needs_the_goods_not_a_signature()
    {
        var order = await stack.NewOrder(received: 5);
        var clerk = await stack.LoginAs("clerk");
        var id = await Stack.Upload(clerk, Stack.Bill(order, "QTY-1", 8));
        var (invoice, _) = await stack.WaitFor(clerk, id, "Exception");
        var exceptionId = invoice.GetProperty("exceptions")[0].GetProperty("id").GetInt64();

        var approver = await stack.LoginAs("approver");
        (await approver.PostAsJsonAsync($"/api/v1/exceptions/{exceptionId}/accept", new { reason = "please just pay" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var admin = await stack.LoginAs("admin");
        (await admin.PostAsJsonAsync($"/api/v1/purchase-orders/{order.Number}/receipts", new { sku = order.Sku, quantity = 3 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await clerk.PostAsync($"/api/v1/invoices/{id}/match", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await stack.WaitFor(clerk, id, "Matched");
    }

    [Fact]
    public async Task Rejecting_an_invoice_gives_its_goods_back()
    {
        var order = await stack.NewOrder(received: 10);
        var clerk = await stack.LoginAs("clerk");
        var id = await Stack.Upload(clerk, Stack.Bill(order, "BACK-1", 10));
        var (_, etag) = await stack.WaitFor(clerk, id, "Matched");
        (await Invoiced(order)).ShouldBe(10);
        var approver = await stack.LoginAs("approver");
        (await Stack.Send(approver, HttpMethod.Post, $"/api/v1/invoices/{id}/reject", new { reason = "Wrong company" }, etag)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Invoiced(order)).ShouldBe(0);
    }

    [Fact]
    public async Task Rejecting_an_invoice_closes_its_open_exceptions()
    {
        var order = await stack.NewOrder(received: 5);
        var clerk = await stack.LoginAs("clerk");
        var id = await Stack.Upload(clerk, Stack.Bill(order, "GONE-1", 8));
        var (_, etag) = await stack.WaitFor(clerk, id, "Exception");
        (await clerk.GetStringAsync("/api/v1/exceptions?limit=100")).ShouldContain(id.ToString());

        var approver = await stack.LoginAs("approver");
        (await Stack.Send(approver, HttpMethod.Post, $"/api/v1/invoices/{id}/reject", new { reason = "Not our order" }, etag)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await clerk.GetStringAsync("/api/v1/exceptions?limit=100")).ShouldNotContain(id.ToString());
    }

    [Fact]
    public async Task Fifty_invoices_competing_for_ten_items_get_exactly_ten()
    {
        var order = await stack.NewOrder(received: 10);
        var item = new OrderedItem(order.LineId, order.Sku, order.Price, 10, 0);
        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() =>
            stack.InDb(s => s.Get<QuantityReservations>().TryReserveAsync([(item, 1)], CancellationToken.None)))));
        results.Count(won => won).ShouldBe(10);
        (await Invoiced(order)).ShouldBe(10);
    }

    [Fact]
    public async Task Handling_the_same_message_twice_changes_nothing()
    {
        var order = await stack.NewOrder(received: 10);
        var clerk = await stack.LoginAs("clerk");
        var id = await Stack.Upload(clerk, Stack.Bill(order, "TWICE-1", 4));
        await stack.WaitFor(clerk, id, "Matched");
        await stack.InDb(async s =>
        {
            var invoiceId = await s.Db.Invoices.Where(i => i.PublicId == id).Select(i => i.Id).SingleAsync();
            var delivery = new Delivery(Guid.NewGuid(), nameof(InvoiceReadyForMatch));
            var handler = s.Get<IMessageHandler<InvoiceReadyForMatch>>();
            await handler.HandleAsync(new(invoiceId), delivery, default);
            await handler.HandleAsync(new(invoiceId), delivery, default);
        });
        (await Invoiced(order)).ShouldBe(4);
    }

    [Fact]
    public async Task The_audit_log_cannot_be_changed()
    {
        await stack.InDb(async s =>
        {
            (await Should.ThrowAsync<SqlException>(() => s.Db.Database.ExecuteSqlRawAsync("UPDATE platform.AuditLog SET Actor = 'someone else'"))).Message.ShouldContain("append-only");
            await Should.ThrowAsync<SqlException>(() => s.Db.Database.ExecuteSqlRawAsync("DELETE FROM platform.AuditLog"));
        });
    }

    [Fact]
    public async Task Paging_through_the_queue_shows_every_invoice_once()
    {
        var order = await stack.NewOrder();
        var clerk = await stack.LoginAs("clerk");
        var mine = await Task.WhenAll(Enumerable.Range(1, 5).Select(n => Stack.Upload(clerk, Stack.Bill(order, $"PAGE-{n * 1111}", n))));
        foreach (var id in mine) await stack.WaitFor(clerk, id, "Matched");

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await clerk.GetFromJsonAsync<JsonElement>($"/api/v1/invoices?status=Matched&limit=2&cursor={Uri.EscapeDataString(cursor ?? "")}");
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("publicId").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);
        seen.Distinct().Count().ShouldBe(seen.Count);
        mine.ShouldAllBe(id => seen.Contains(id));
    }

    private Task<decimal> Invoiced(TestOrder order) =>
        stack.InDb(s => s.Db.PurchaseOrderLines.Where(l => l.Id == order.LineId).Select(l => l.QtyInvoiced).SingleAsync());
}
