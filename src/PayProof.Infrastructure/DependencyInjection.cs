using Microsoft.Extensions.Caching.StackExchangeRedis;
using StackExchange.Redis;
using System.ClientModel;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenAI;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PayProof.Application.Abstractions;
using PayProof.Application.Extraction;
using PayProof.Application.Investigations;
using PayProof.Application.Payments;
using PayProof.Infrastructure.Ai;
using PayProof.Infrastructure.Auth;
using PayProof.Infrastructure.Bank;
using PayProof.Infrastructure.Files;
using PayProof.Infrastructure.Messaging;
using PayProof.Infrastructure.Persistence;

namespace PayProof.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config, string serviceName)
    {
        var sql = Required(config, "ConnectionStrings:Sql");
        SqlMapper.AddTypeHandler(new DateOnlyHandler());
        services.AddDbContext<PayProofDbContext>(o => o.UseSqlServer(sql, s => s.EnableRetryOnFailure(5).UseCompatibilityLevel(170)));
        services.AddScoped<IPayProofDb>(sp => sp.GetRequiredService<PayProofDbContext>());
        services.AddSingleton<IReadConnection>(new ReadConnection(sql));

        // One connection for the cache and the login limiter. Redis only makes things faster, so when it
        // is down we give up at once and carry on without it, instead of making people wait.
        var redis = ConfigurationOptions.Parse(Required(config, "ConnectionStrings:Redis"));
        redis.AbortOnConnectFail = false;
        redis.BacklogPolicy = BacklogPolicy.FailFast;
        redis.ConnectTimeout = redis.AsyncTimeout = redis.SyncTimeout = 1000;
        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redis));
        services.AddStackExchangeRedisCache(_ => { });
        services.AddOptions<RedisCacheOptions>().Configure<IConnectionMultiplexer>((o, shared) => o.ConnectionMultiplexerFactory = () => Task.FromResult(shared));
        services.AddHybridCache();
        services.AddSingleton(sp => new RabbitConnection(Required(config, "ConnectionStrings:Rabbit"), sp.GetRequiredService<ILogger<RabbitConnection>>()));

        services.AddSingleton<IFileStore>(new LocalFileStore(config["Files:Root"] ?? "data/files"));
        services.AddSingleton<IPdfText, PdfText>();
        services.AddSingleton<IPasswords, Passwords>();
        services.AddHttpClient<IBank, BankClient>(http =>
        {
            http.BaseAddress = new Uri(config["Bank:Url"] ?? "http://localhost:5090/");
            http.Timeout = TimeSpan.FromSeconds(config.GetValue("Bank:TimeoutSeconds", 5));
        });

        AddAi(services, config);
        AddTelemetry(services, config, serviceName);
        return services;
    }

    private static void AddAi(IServiceCollection services, IConfiguration config)
    {
        var ai = config.GetSection("Ai").Get<AiOptions>() ?? new AiOptions();
        services.AddSingleton(ai);
        services.AddScoped<IContractLibrary, ContractLibrary>();
        if (!ai.UsesModel)
        {
            services.AddSingleton<IInvoiceReader, OfflineInvoiceReader>();
            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, OfflineEmbeddings>();
            services.AddScoped<IExceptionInvestigator, OfflineInvestigator>();
            return;
        }

        var clientOptions = new OpenAIClientOptions();
        if (!string.IsNullOrEmpty(ai.Endpoint)) clientOptions.Endpoint = new Uri(ai.Endpoint);
        var client = new OpenAIClient(new ApiKeyCredential(Required(config, "Ai:ApiKey")), clientOptions);
        services.AddSingleton(client.GetChatClient(Required(config, "Ai:ChatModel")).AsIChatClient());
        services.AddSingleton(client.GetEmbeddingClient(Required(config, "Ai:EmbeddingModel")).AsIEmbeddingGenerator(AiOptions.EmbeddingSize));
        services.AddSingleton<IInvoiceReader, AiInvoiceReader>();
        services.AddScoped<IExceptionInvestigator, AgentInvestigator>();
    }

    private static void AddTelemetry(IServiceCollection services, IConfiguration config, string serviceName)
    {
        if (string.IsNullOrEmpty(config["OTEL_EXPORTER_OTLP_ENDPOINT"])) return;
        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(t => t.AddSource(Tracing.Source.Name).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter())
            .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeMetrics().AddOtlpExporter());
    }

    private static MeterProviderBuilder AddRuntimeMetrics(this MeterProviderBuilder metrics) => metrics.AddMeter("System.Runtime");

    public static string Required(IConfiguration config, string key) =>
        config[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Missing setting: {key}");
}
