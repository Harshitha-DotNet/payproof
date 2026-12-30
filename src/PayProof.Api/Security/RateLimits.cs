using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using StackExchange.Redis;

namespace PayProof.Api.Security;

public static class RateLimits
{
    public const string Upload = "upload";
    public const string Investigate = "investigate";

    public static void AddPayProofRateLimits(this IServiceCollection services, IConfiguration config)
    {
        var general = config.GetValue("RateLimits:GeneralPerMinute", 100);
        var uploads = config.GetValue("RateLimits:UploadsPerMinute", 20);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return ValueTask.CompletedTask;
            };
            // These counters live in this server's memory. With three servers the real limit is three
            // times higher. That is fine for general traffic, but not for login: see LoginLimiter.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => Window(Caller(http), general, TimeSpan.FromMinutes(1)));
            o.AddPolicy(Upload, http => Window("upload:" + Caller(http), uploads, TimeSpan.FromMinutes(1)));
            o.AddPolicy(Investigate, http => Window("ai:" + Caller(http), 10, TimeSpan.FromHours(1)));
        });
        services.AddSingleton<LoginLimiter>();
    }

    private static string Caller(HttpContext http) =>
        http.User.FindFirst("sub")?.Value ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static RateLimitPartition<string> Window(string key, int limit, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new() { PermitLimit = limit, Window = window });
}

/// <summary>Counts failed and successful logins in Redis, so all API servers share one count.</summary>
public sealed class LoginLimiter(IConnectionMultiplexer redis, IConfiguration config, ILogger<LoginLimiter> log)
{
    private readonly int _limit = config.GetValue("RateLimits:LoginsPerMinute", 5);

    // One script, so the count and its expiry are set together. Two separate commands could leave
    // a counter without an expiry after a crash and lock someone out for good.
    private const string Script = """
        local n = redis.call('INCR', KEYS[1])
        if n == 1 then redis.call('EXPIRE', KEYS[1], 60) end
        return n
        """;

    public async Task<bool> AllowAsync(string email, string? address)
    {
        try
        {
            var db = redis.GetDatabase();
            var byAccount = (long)await db.ScriptEvaluateAsync(Script, [$"login:email:{email.Trim().ToLowerInvariant()}"]);
            var byAddress = (long)await db.ScriptEvaluateAsync(Script, [$"login:ip:{address}"]);
            return byAccount <= _limit && byAddress <= _limit * 4; // an office shares one address
        }
        catch (RedisException ex)
        {
            // A deliberate choice: if Redis is down, people can still log in, and the general limit still applies.
            log.LogError(ex, "Login limiter unavailable");
            return true;
        }
    }
}
