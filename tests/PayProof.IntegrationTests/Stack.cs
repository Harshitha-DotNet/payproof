using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayProof.Domain.Identity;
using PayProof.Domain.Purchasing;
using PayProof.Infrastructure.Persistence;
using PayProof.IntegrationTests;
using PayProof.Tools;
using Testcontainers.MsSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(Stack))]

namespace PayProof.IntegrationTests;

/// <summary>
/// The whole system, started once for all tests: real SQL Server, Redis and RabbitMQ in
/// containers, the real API in this process, and the real worker and bank as child processes.
/// </summary>
public sealed class Stack : IAsyncLifetime
{
    public const string Password = "Test-password-1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly MsSqlContainer _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2025-latest").Build();
    private readonly RedisContainer _redis = new RedisBuilder("redis:8-alpine").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4-management-alpine").Build();
    private readonly string _files = Directory.CreateTempSubdirectory("payproof-files").FullName;
    private ChildProcess? _worker, _bank;
    private int _next = 1000;

    public WebApplicationFactory<PayProof.Api.Realtime.UpdatesHub> Api { get; private set; } = null!;
    public HttpClient BankAdmin { get; private set; } = null!;
    public Dictionary<string, string> Settings { get; } = [];
    public string WorkerOutput => _worker?.Output ?? "";

    public async ValueTask InitializeAsync()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        await Task.WhenAll(_sql.StartAsync(), _redis.StartAsync(), _rabbit.StartAsync());

        var bankUrl = $"http://127.0.0.1:{FreePort()}/";
        var sql = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_sql.GetConnectionString()) { InitialCatalog = "PayProofTests" };
        Settings["ConnectionStrings__Sql"] = sql.ConnectionString;
        Settings["ConnectionStrings__Redis"] = _redis.GetConnectionString();
        Settings["ConnectionStrings__Rabbit"] = _rabbit.GetConnectionString();
        Settings["Files__Root"] = _files;
        Settings["Bank__Url"] = bankUrl;
        Settings["Bank__TimeoutSeconds"] = "1";
        Settings["Reconciler__EverySeconds"] = "1";
        Settings["Reconciler__OlderThanSeconds"] = "3";
        Settings["Jwt__Key"] = "integration-test-signing-key-0123456789";
        Settings["RateLimits__GeneralPerMinute"] = "100000";
        Settings["RateLimits__UploadsPerMinute"] = "100000";
        Settings["RateLimits__LoginsPerMinute"] = "40";
        Settings["Logging__LogLevel__Default"] = "Warning";
        foreach (var (key, value) in Settings) Environment.SetEnvironmentVariable(key, value);

        Api = new WebApplicationFactory<PayProof.Api.Realtime.UpdatesHub>().WithWebHostBuilder(b => b.UseEnvironment("Testing"));
        await InDb(async db =>
        {
            await db.Database.MigrateAsync();
            await DemoData.SeedAsync(db.GetService(), Password);
        });

        _bank = new ChildProcess("PayProof.BankSim", new Dictionary<string, string> { ["Urls"] = bankUrl.TrimEnd('/') });
        BankAdmin = new HttpClient { BaseAddress = new(bankUrl) };
        await Eventually(async () => { try { return (await BankAdmin.GetAsync("health")).IsSuccessStatusCode; } catch (HttpRequestException) { return false; } }, "the bank starts");
        StartWorker();
    }

    public void StartWorker() => _worker = new ChildProcess("PayProof.Worker", Settings);
    public void KillWorker() => _worker!.Kill();

    public async Task<HttpClient> LoginAs(string role)
    {
        var client = Api.CreateClient(new() { BaseAddress = new("https://localhost") });
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = $"{role}@payproof.demo", password = Password });
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
        return client;
    }

    public async Task InDb(Func<Scoped, Task> work)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        await work(new Scoped(scope.ServiceProvider));
    }

    public async Task<T> InDb<T>(Func<Scoped, Task<T>> work)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        return await work(new Scoped(scope.ServiceProvider));
    }

    /// <summary>A new supplier with one order for one item, so tests never share goods.</summary>
    public async Task<TestOrder> NewOrder(decimal received = 100, decimal price = 10) => await InDb(async s =>
    {
        var n = Interlocked.Increment(ref _next);
        var supplier = new Supplier($"Supplier {n}", $"TST-{n:000000}", 2, $"acct_{n}");
        s.Db.Suppliers.Add(supplier);
        await s.Db.SaveChangesAsync();
        var order = new PurchaseOrder($"PO-T{n}", supplier.Id, "USD", new DateOnly(2026, 12, 1));
        var line = order.AddLine($"SKU-{n}", "Test item", price, received);
        s.Db.PurchaseOrders.Add(order);
        await s.Db.SaveChangesAsync();
        await s.Db.PurchaseOrderLines.Where(l => l.Id == line.Id).ExecuteUpdateAsync(x => x.SetProperty(l => l.QtyReceived, received));
        return new TestOrder(supplier.Id, supplier.TaxId, supplier.Name, order.Number, line.Id, line.Sku, price);
    });

    public static PdfInvoice Bill(TestOrder o, string number, decimal quantity, decimal? price = null) =>
        new(o.SupplierName, o.TaxId, o.Number, number, new(2026, 12, 20), new(2027, 1, 19), "USD", 0,
            [new(o.Sku, "Test item", quantity, price ?? o.Price)]);

    public static async Task<Guid> Upload(HttpClient clerk, PdfInvoice invoice, int layout = 0)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(InvoicePdf.Render(invoice, layout));
        file.Headers.ContentType = new("application/pdf");
        form.Add(file, "file", $"{invoice.Number}.pdf");
        var response = await clerk.PostAsync("/api/v1/invoices", form);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("invoiceId").GetGuid();
    }

    public async Task<(JsonElement Invoice, string ETag)> WaitFor(HttpClient client, Guid id, string status)
    {
        (JsonElement, string) result = default;
        var last = "";
        await Eventually(async () =>
        {
            var response = await client.GetAsync($"/api/v1/invoices/{id}");
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
            last = body.GetProperty("status").GetString()!;
            result = (body, response.Headers.ETag!.Tag);
            return last == status;
        }, $"invoice {id} becomes {status}", () => $"It is {last}. Worker output:\n{Tail(WorkerOutput)}");
        return result;
    }

    public async Task<Guid> ApprovedInvoice(TestOrder order, string number, decimal quantity = 1)
    {
        var clerk = await LoginAs("clerk");
        var approver = await LoginAs("approver");
        var id = await Upload(clerk, Bill(order, number, quantity));
        var (_, etag) = await WaitFor(clerk, id, "Matched");
        (await Send(approver, HttpMethod.Post, $"/api/v1/invoices/{id}/approve", null, etag)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return id;
    }

    public static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, object? body, string? etag = null, string? key = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        if (etag is not null) request.Headers.TryAddWithoutValidation("If-Match", etag);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    public static async Task Eventually(Func<Task<bool>> condition, string what, Func<string>? detail = null, int seconds = 45)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException($"Waited {seconds} seconds, but this did not happen: {what}. {detail?.Invoke()}");
    }

    private static string Tail(string text) => text.Length > 4000 ? text[^4000..] : text;

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        _worker?.Dispose();
        _bank?.Dispose();
        BankAdmin?.Dispose();
        if (Api is not null) await Api.DisposeAsync();
        await Task.WhenAll(_sql.DisposeAsync().AsTask(), _redis.DisposeAsync().AsTask(), _rabbit.DisposeAsync().AsTask());
        Directory.Delete(_files, recursive: true);
    }
}

public sealed record TestOrder(long SupplierId, string TaxId, string SupplierName, string Number, long LineId, string Sku, decimal Price);

public sealed class Scoped(IServiceProvider services)
{
    public PayProofDbContext Db { get; } = services.GetRequiredService<PayProofDbContext>();
    public Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade Database => Db.Database;
    public IServiceProvider GetService() => services;
    public T Get<T>() where T : notnull => services.GetRequiredService<T>();
}
