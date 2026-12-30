using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PayProof.Domain.Identity;
using PayProof.Domain.Invoicing;
using PayProof.Domain.Payments;

// One test at a time: they share one worker, and one of them kills it. A message the dead worker had
// claimed waits 30 seconds for its lease to end, which would make an unrelated test time out.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace PayProof.IntegrationTests;

public class PaymentTests(Stack stack, ITestOutputHelper output)
{
    [Fact]
    public async Task An_invoice_travels_from_upload_to_paid()
    {
        var order = await stack.NewOrder();
        var id = await stack.ApprovedInvoice(order, "FLOW-1", quantity: 5);
        var treasury = await stack.LoginAs("treasury");

        var created = await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", new { invoiceIds = new[] { id }, expectedTotal = 50 }, key: "flow-1");
        created.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var (invoice, _) = await stack.WaitFor(treasury, id, "Paid");

        invoice.GetProperty("history").EnumerateArray().Select(h => h.GetProperty("action").GetString())
            .ShouldBe(["UPLOADED", "EXTRACTED", "MATCHED", "APPROVED", "SCHEDULED", "PAID"]);
        var runId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runId").GetInt64();
        var run = await treasury.GetFromJsonAsync<JsonElement>($"/api/v1/payment-runs/{runId}");
        run.GetProperty("run").GetProperty("status").GetString().ShouldBe("Completed");
    }

    [Fact]
    public async Task Pressing_pay_ten_times_creates_one_run()
    {
        var id = await stack.ApprovedInvoice(await stack.NewOrder(), "ONCE-1");
        var treasury = await stack.LoginAs("treasury");
        var body = new { invoiceIds = new[] { id }, expectedTotal = 10 };
        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", body, key: "once")));
        answers.ShouldAllBe(a => a.StatusCode == HttpStatusCode.Accepted || a.StatusCode == HttpStatusCode.Conflict || a.StatusCode == HttpStatusCode.PreconditionFailed);
        answers.ShouldContain(a => a.StatusCode == HttpStatusCode.Accepted);

        // A retry afterwards gets the original answer; the same key with other content is refused.
        var retry = await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", body, key: "once");
        retry.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", new { invoiceIds = new[] { id }, expectedTotal = 11 }, key: "once"))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await stack.WaitFor(treasury, id, "Paid");
        (await stack.InDb(s => (from p in s.Db.Payments join i in s.Db.Invoices on p.InvoiceId equals i.Id where i.PublicId == id select p).CountAsync())).ShouldBe(1);
    }

    [Fact]
    public async Task A_total_that_changed_stops_the_run()
    {
        var id = await stack.ApprovedInvoice(await stack.NewOrder(), "TOTAL-1");
        var treasury = await stack.LoginAs("treasury");
        var answer = await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", new { invoiceIds = new[] { id }, expectedTotal = 9 }, key: "total-1");
        answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await answer.Content.ReadAsStringAsync()).ShouldContain("TOTAL_CHANGED");
    }

    [Fact]
    public async Task A_new_bank_account_needs_a_new_approval()
    {
        var order = await stack.NewOrder();
        var id = await stack.ApprovedInvoice(order, "FRAUD-1");
        var admin = await stack.LoginAs("admin");
        (await admin.PutAsJsonAsync($"/api/v1/suppliers/{order.SupplierId}/bank-account", new { newAccountToken = "acct_other" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var treasury = await stack.LoginAs("treasury");
        var body = new { invoiceIds = new[] { id }, expectedTotal = 10 };
        var refused = await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", body, key: "fraud-1");
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("BANK_CHANGED");

        var approver = await stack.LoginAs("approver");
        var (_, etag) = await stack.WaitFor(approver, id, "Approved");
        (await Stack.Send(approver, HttpMethod.Post, $"/api/v1/invoices/{id}/approve", null, etag)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", body, key: "fraud-2")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await stack.WaitFor(treasury, id, "Paid");
    }

    [Fact]
    public async Task A_declined_payment_returns_the_invoice_and_can_be_paid_later()
    {
        var id = await stack.ApprovedInvoice(await stack.NewOrder(), "DECLINE-1");
        var treasury = await stack.LoginAs("treasury");
        var body = new { invoiceIds = new[] { id }, expectedTotal = 10 };
        try
        {
            await stack.BankAdmin.PutAsJsonAsync("admin/chaos", new { delayMs = 0, declineRate = 1.0 });
            await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", body, key: "decline-1");
            await Stack.Eventually(() => stack.InDb(s => s.Db.AuditLog.AnyAsync(a => a.EntityId == id.ToString() && a.Action == "PAYMENT_DECLINED")), "the decline is recorded");
        }
        finally { await stack.BankAdmin.PutAsJsonAsync("admin/chaos", new { delayMs = 0 }); }

        await stack.WaitFor(treasury, id, "Approved");
        (await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", body, key: "decline-2")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await stack.WaitFor(treasury, id, "Paid");
    }

    /// <summary>
    /// The most important test in the project. 200 payments, a bank that loses requests and stops
    /// answering after taking the money, and a worker that is killed again and again.
    /// </summary>
    [Fact]
    public async Task Killing_the_worker_never_pays_twice()
    {
        const int count = 200;
        const int kills = 6;
        var ids = await ApprovedInvoicesWithoutTheQueue(count);
        var treasury = await stack.LoginAs("treasury");
        await stack.BankAdmin.PutAsJsonAsync("admin/chaos", new { delayMs = 150, lostRequestRate = 0.10, timeoutAfterPayingRate = 0.10 });
        var random = new Random(7);
        var requestsAtStart = await Requests();
        try
        {
            var run = await Stack.Send(treasury, HttpMethod.Post, "/api/v1/payment-runs", new { invoiceIds = ids, expectedTotal = count * 10 }, key: "crash");
            run.StatusCode.ShouldBe(HttpStatusCode.Accepted, await run.Content.ReadAsStringAsync());

            var inFlight = 0;
            for (var i = 0; i < kills; i++)
            {
                // Wait until this worker has started paying, then stop it at a random moment.
                var before = await Requests();
                await Stack.Eventually(async () => await Requests() > before, "the worker pays something");
                await Task.Delay(random.Next(50, 600));
                stack.KillWorker();
                inFlight += await stack.InDb(s => s.Db.Payments.CountAsync(p => p.Status == PaymentStatus.Submitting));
                stack.StartWorker();
            }

            await Stack.Eventually(() => stack.InDb(async s => !await s.Db.Payments.AnyAsync(p => p.Status < PaymentStatus.Settled)),
                "every payment finishes", seconds: 90);

            var invoiceNumbers = await stack.InDb(s => s.Db.Invoices.Where(i => ids.Contains(i.PublicId)).Select(i => i.InvoiceNumber!).ToListAsync());
            var bank = await stack.BankAdmin.GetFromJsonAsync<JsonElement>("admin/movements");
            var paid = bank.GetProperty("movements").EnumerateArray().Select(m => m.GetProperty("reference").GetString()!)
                .Where(invoiceNumbers.Contains).GroupBy(n => n).ToDictionary(g => g.Key, g => g.Count());

            paid.Count.ShouldBe(count);                 // everyone was paid
            paid.Values.ShouldAllBe(times => times == 1); // nobody was paid twice
            (await stack.InDb(s => s.Db.Invoices.CountAsync(i => ids.Contains(i.PublicId) && i.Status == InvoiceStatus.Paid))).ShouldBe(count);
            var (debit, credit) = await stack.InDb(async s => (await s.Db.LedgerEntries.SumAsync(l => l.Debit), await s.Db.LedgerEntries.SumAsync(l => l.Credit)));
            debit.ShouldBe(credit);                     // the books balance

            var report = $"""
                # Crash test result

                | Measure | Value |
                |---|---|
                | Payments in the run | {count} |
                | Worker processes killed with SIGKILL | {kills} |
                | Half-finished payments found right after each kill, added up | {inFlight} |
                | Bank requests lost before the bank saw them | about 10% |
                | Bank answers lost after the money moved | about 10% |
                | Payment requests the bank received | {bank.GetProperty("requests").GetInt32() - requestsAtStart} |
                | Invoices paid | {paid.Count} |
                | **Invoices paid more than once** | **{paid.Values.Count(t => t > 1)}** |
                | Ledger debits minus credits | {debit - credit:0.00} |

                Written by `Killing_the_worker_never_pays_twice` in `tests/PayProof.IntegrationTests/PaymentTests.cs`.
                """;
            output.WriteLine(report);
            if (Environment.GetEnvironmentVariable("EVIDENCE_DIR") is { Length: > 0 } folder)
                await File.WriteAllTextAsync(Path.Combine(folder, "crash-test.md"), report + "\n", TestContext.Current.CancellationToken);
        }
        finally { await stack.BankAdmin.PutAsJsonAsync("admin/chaos", new { delayMs = 0 }); }
    }

    private async Task<int> Requests() => (await stack.BankAdmin.GetFromJsonAsync<JsonElement>("admin/movements")).GetProperty("requests").GetInt32();

    /// <summary>Creates approved invoices directly. Reading 200 PDFs is not what this test is about.</summary>
    private async Task<List<Guid>> ApprovedInvoicesWithoutTheQueue(int count)
    {
        var order = await stack.NewOrder(received: count);
        return await stack.InDb(async s =>
        {
            var orderId = await s.Db.PurchaseOrders.Where(p => p.Number == order.Number).Select(p => p.Id).SingleAsync();
            var clerk = await s.Db.Users.SingleAsync(u => u.Role == Roles.Clerk);
            var approver = await s.Db.Users.SingleAsync(u => u.Email == "approver@payproof.demo");
            var now = DateTime.UtcNow;
            var invoices = Enumerable.Range(0, count).Select(n =>
            {
                var invoice = Invoice.Receive(clerk.Id, $"crash-{n}.pdf", "none", Guid.NewGuid().ToByteArray().Concat(new byte[16]).ToArray(), now);
                invoice.ApplyDetails(new(order.SupplierId, orderId, $"CRASH-{n:000}", new(2026, 12, 20), new(2027, 1, 19), "USD", 0, 10,
                    [new(order.Sku, "Test item", 1, 10)]), null);
                invoice.RecordMatch(true, false);
                invoice.Approve(approver.Id, 1000, now);
                s.Db.LedgerEntries.AddRange(LedgerEntry.ForApprovedInvoice(invoice.PublicId, 10, now));
                return invoice;
            }).ToList();
            s.Db.Invoices.AddRange(invoices);
            await s.Db.SaveChangesAsync();
            return invoices.Select(i => i.PublicId).ToList();
        });
    }
}
