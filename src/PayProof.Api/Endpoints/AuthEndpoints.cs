using MediatR;
using PayProof.Api.Security;
using PayProof.Application.Auth;
using PayProof.Domain.Common;

namespace PayProof.Api.Endpoints;

public static class AuthEndpoints
{
    private const string Cookie = "payproof_refresh";
    public sealed record LoginRequest(string Email, string Password);
    public sealed record SessionResponse(string AccessToken, DateTime ExpiresAt, UserInfo User);

    public static void MapAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").AllowAnonymous().WithTags("Auth");

        auth.MapPost("/login", async (LoginRequest body, ISender sender, LoginLimiter limiter, HttpContext http) =>
        {
            if (!await limiter.AllowAsync(body.Email ?? "", http.Connection.RemoteIpAddress?.ToString()))
            {
                http.Response.Headers.RetryAfter = "60";
                return Results.Problem(title: "Too many attempts. Wait a minute and try again.", statusCode: StatusCodes.Status429TooManyRequests);
            }
            return Start(await sender.Send(new Login(body.Email ?? "", body.Password ?? "")), http);
        });

        auth.MapPost("/refresh", async (ISender sender, HttpContext http) =>
        {
            if (!FromOurSite(http.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var token = http.Request.Cookies[Cookie];
            return string.IsNullOrEmpty(token)
                ? Http.Problem(Error.Unauthorized("Please log in."))
                : Start(await sender.Send(new Refresh(token)), http);
        });

        auth.MapPost("/logout", async (ISender sender, HttpContext http) =>
        {
            if (!FromOurSite(http.Request)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (http.Request.Cookies[Cookie] is { Length: > 0 } token) await sender.Send(new Logout(token));
            http.Response.Cookies.Delete(Cookie, Options(null));
            return Results.NoContent();
        });
    }

    private static IResult Start(Result<Session> result, HttpContext http)
    {
        if (result.IsFailure) return Http.Problem(result.Error!);
        var s = result.Value;
        http.Response.Cookies.Append(Cookie, s.RefreshToken, Options(s.RefreshTokenExpiresAt));
        return Results.Ok(new SessionResponse(s.AccessToken, s.AccessTokenExpiresAt, s.User));
    }

    // HttpOnly: page scripts cannot read it. Strict: other sites cannot make the browser send it.
    // The narrow path means it travels only to these three endpoints. Browsers treat localhost as secure.
    private static CookieOptions Options(DateTime? expires) => new()
    {
        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/api/v1/auth", Expires = expires
    };

    /// <summary>A second defence against cross-site requests, for the only endpoints that trust a cookie.</summary>
    private static bool FromOurSite(HttpRequest request) =>
        !request.Headers.TryGetValue("Origin", out var origin)
        || (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase));
}
