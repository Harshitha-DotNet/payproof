using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace PayProof.IntegrationTests;

public class AuthTests(Stack stack)
{
    // Cookies are handled by hand here, because a thief would do the same.
    private HttpClient Client() => stack.Api.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("https://localhost"), HandleCookies = false });

    private static async Task<string> Login(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "auditor@payproof.demo", password = Stack.Password });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return CookieFrom(response);
    }

    private static string CookieFrom(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

    private static Task<HttpResponseMessage> Refresh(HttpClient client, string cookie, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", cookie);
        if (origin is not null) request.Headers.Add("Origin", origin);
        return client.SendAsync(request);
    }

    [Fact]
    public async Task The_refresh_cookie_is_locked_down()
    {
        var response = await Client().PostAsJsonAsync("/api/v1/auth/login", new { email = "auditor@payproof.demo", password = Stack.Password });
        var cookie = response.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        cookie.ShouldContain("httponly");
        cookie.ShouldContain("secure");
        cookie.ShouldContain("samesite=strict");
        cookie.ShouldContain("path=/api/v1/auth");
    }

    [Fact]
    public async Task A_stolen_refresh_token_ends_every_session_in_its_family()
    {
        var client = Client();
        var first = await Login(client);
        var refreshed = await Refresh(client, first);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = CookieFrom(refreshed);

        (await Refresh(client, first)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);  // the old token comes back
        (await Refresh(client, second)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // so the new one stops working too
    }

    [Fact]
    public async Task Of_many_simultaneous_refreshes_exactly_one_wins()
    {
        var client = Client();
        var cookie = await Login(client);
        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Refresh(client, cookie)));
        answers.Count(a => a.StatusCode == HttpStatusCode.OK).ShouldBe(1);
    }

    [Fact]
    public async Task Another_website_cannot_use_the_cookie()
    {
        var client = Client();
        var cookie = await Login(client);
        (await Refresh(client, cookie, "https://evil.example")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Refresh(client, cookie, "https://localhost")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refresh_tokens_are_not_stored_in_plain_text()
    {
        var token = (await Login(Client())).Split('=')[1];
        var hashes = await stack.InDb(s => s.Db.RefreshTokens.Select(t => t.TokenHash).ToListAsync());
        hashes.ShouldNotContain(h => Convert.ToHexString(h) == token);
    }

    [Fact]
    public async Task Repeated_logins_for_one_account_are_slowed_down()
    {
        var client = Client();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 41; i++)
            codes.Add((await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@payproof.demo", password = "wrong" })).StatusCode);
        codes[0].ShouldBe(HttpStatusCode.Unauthorized);
        codes[^1].ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData("approver", "PUT", "/api/v1/invoices/00000000-0000-0000-0000-000000000001/fields")]
    [InlineData("clerk", "POST", "/api/v1/invoices/00000000-0000-0000-0000-000000000001/approve")]
    [InlineData("treasury", "POST", "/api/v1/invoices/00000000-0000-0000-0000-000000000001/approve")]
    [InlineData("approver", "POST", "/api/v1/payment-runs")]
    [InlineData("clerk", "GET", "/api/v1/payment-runs")]
    [InlineData("auditor", "POST", "/api/v1/payment-runs")]
    [InlineData("clerk", "POST", "/api/v1/purchase-orders/PO-1002/receipts")]
    [InlineData("admin", "POST", "/api/v1/exceptions/1/accept")]
    public async Task Each_role_is_kept_out_of_the_others_work(string role, string method, string url)
    {
        var client = await stack.LoginAs(role);
        (await Stack.Send(client, new HttpMethod(method), url, new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Stack.Send(Client(), new HttpMethod(method), url, new { })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Only_a_clerk_can_upload()
    {
        var approver = await stack.LoginAs("approver");
        using var form = new MultipartFormDataContent { { new ByteArrayContent("%PDF-"u8.ToArray()), "file", "a.pdf" } };
        (await approver.PostAsync("/api/v1/invoices", form)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
