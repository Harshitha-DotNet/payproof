using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using PayProof.Application.Abstractions;
using PayProof.Domain.Identity;
using PayProof.Infrastructure.Auth;

namespace PayProof.Api.Security;

public static class Policies
{
    public const string Upload = nameof(Upload);
    public const string Approve = nameof(Approve);
    public const string Pay = nameof(Pay);
    public const string ViewPayments = nameof(ViewPayments);
    public const string Investigate = nameof(Investigate);
    public const string Administer = nameof(Administer);
}

public static class SecuritySetup
{
    public static void AddPayProofSecurity(this IServiceCollection services, IConfiguration config)
    {
        var jwt = config.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
        var key = jwt.SigningKey(); // fails at startup if the key is missing or too short
        services.AddSingleton(jwt);
        services.AddSingleton<IAccessTokens, AccessTokens>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false; // keep the short names "sub", "name" and "role"
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = jwt.Issuer,
                ValidAudience = jwt.Audience,
                IssuerSigningKey = key,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = "name",
                RoleClaimType = "role"
            };
            o.Events = new JwtBearerEvents
            {
                // Browsers cannot set headers on a WebSocket, so SignalR sends the token in the URL. Only allowed for the hub.
                OnMessageReceived = context =>
                {
                    if (context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        context.Token = context.Request.Query["access_token"];
                    return Task.CompletedTask;
                }
            };
        });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()) // forgetting a policy locks the door
            .AddPolicy(Policies.Upload, p => p.RequireRole(Roles.Clerk))
            .AddPolicy(Policies.Approve, p => p.RequireRole(Roles.Approver))
            .AddPolicy(Policies.Pay, p => p.RequireRole(Roles.Treasury))
            .AddPolicy(Policies.ViewPayments, p => p.RequireRole(Roles.Treasury, Roles.Auditor))
            .AddPolicy(Policies.Investigate, p => p.RequireRole(Roles.Clerk, Roles.Approver))
            .AddPolicy(Policies.Administer, p => p.RequireRole(Roles.Admin));
    }
}

public sealed class HttpCurrentUser(IHttpContextAccessor http) : ICurrentUser
{
    private ClaimsPrincipal User => http.HttpContext!.User;
    public Guid Id => Guid.Parse(User.FindFirstValue("sub")!);
    public string Name => User.FindFirstValue("name")!;
}
