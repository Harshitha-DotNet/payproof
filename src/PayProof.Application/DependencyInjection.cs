using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using PayProof.Application.Behaviors;
using PayProof.Application.Extraction;
using PayProof.Application.Investigations;
using PayProof.Application.Matching;
using PayProof.Application.Payments;

namespace PayProof.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, string? mediatRLicenceKey)
    {
        var assembly = typeof(DependencyInjection).Assembly;
        services.AddMediatR(cfg =>
        {
            cfg.LicenseKey = mediatRLicenceKey; // free community key: see README
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
            cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
        });
        services.AddValidatorsFromAssembly(assembly);
        services.AddSingleton(TimeProvider.System);

        services.AddScoped<QuantityReservations>();
        services.AddScoped<PaymentProcessor>();
        services.AddScoped<ReconcilePayments>();
        services.AddScoped<IMessageHandler<InvoiceUploaded>, ExtractInvoice>();
        services.AddScoped<IMessageHandler<InvoiceReadyForMatch>, MatchInvoice>();
        services.AddScoped<IMessageHandler<PaymentRequested>>(sp => sp.GetRequiredService<PaymentProcessor>());
        services.AddScoped<IMessageHandler<InvestigationRequested>, RunInvestigation>();
        return services;
    }
}
