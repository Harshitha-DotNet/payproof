using System.Text.Json.Serialization;
using Microsoft.AspNetCore.HttpOverrides;
using PayProof.Api.Endpoints;
using PayProof.Api.Realtime;
using PayProof.Api.Security;
using PayProof.Application;
using PayProof.Application.Abstractions;
using PayProof.Infrastructure;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddApplication(builder.Configuration["MediatR:LicenseKey"]);
services.AddInfrastructure(builder.Configuration, "payproof-api");
services.AddHttpContextAccessor();
services.AddScoped<ICurrentUser, HttpCurrentUser>();
services.AddPayProofSecurity(builder.Configuration);
services.AddPayProofRateLimits(builder.Configuration);
services.AddProblemDetails();
services.AddExceptionHandler<ExceptionToProblem>();
services.AddSignalR().AddJsonProtocol();
services.AddHostedService<EventListener>();
services.AddOpenApi();
services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Converters.Add(new UtcDateTimeConverter());
});
services.Configure<ForwardedHeadersOptions>(o =>
{
    // nginx is the only way in, and it overwrites X-Forwarded-For, so a caller cannot fake an address.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    if (builder.Configuration.GetValue("TrustProxy", false)) { o.KnownIPNetworks.Clear(); o.KnownProxies.Clear(); }
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseRateLimiter(); // after authentication, so limits can be counted per user
app.UseAuthorization();

app.MapGet("/health", () => "ok").AllowAnonymous().DisableRateLimiting();
app.MapOpenApi().AllowAnonymous();
app.MapScalarApiReference("/docs").AllowAnonymous();
app.MapHub<UpdatesHub>("/hubs/updates");

var api = app.MapGroup("/api/v1").RequireAuthorization();
api.MapAuth();
api.MapInvoices();
api.MapExceptions();
api.MapPayments();
api.MapPurchasing();
app.Run();

