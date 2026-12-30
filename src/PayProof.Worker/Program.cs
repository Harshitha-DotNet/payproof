using PayProof.Application;
using PayProof.Application.Messaging;
using PayProof.Infrastructure;
using PayProof.Infrastructure.Messaging;
using PayProof.Worker;

// The worker does everything slow or unreliable. Several copies can run side by side.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddApplication(builder.Configuration["MediatR:LicenseKey"]);
builder.Services.AddInfrastructure(builder.Configuration, "payproof-worker");
builder.Services.AddScoped<PayProof.Application.Abstractions.ICurrentUser, SystemUser>();

builder.Services.AddHostedService<OutboxDispatcher>();
builder.Services.AddHostedService<WorkConsumer<InvoiceUploaded>>();
builder.Services.AddHostedService<WorkConsumer<InvoiceReadyForMatch>>();
builder.Services.AddHostedService<WorkConsumer<PaymentRequested>>();
builder.Services.AddHostedService<WorkConsumer<InvestigationRequested>>();
builder.Services.AddHostedService<PaymentReconciler>();

builder.Build().Run();
