using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PayProof.Application;
using PayProof.Infrastructure;
using PayProof.Infrastructure.Persistence;
using PayProof.Tools;

QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var command = args.FirstOrDefault();
var config = new ConfigurationBuilder()
    .AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:Sql"] = "Server=localhost,1433;Database=PayProof;User Id=sa;Password=Local_dev_only_1;TrustServerCertificate=True",
        ["ConnectionStrings:Redis"] = "localhost:6379",
        ["ConnectionStrings:Rabbit"] = "amqp://payproof:payproof@localhost:5672"
    })
    .AddEnvironmentVariables().Build();

switch (command)
{
    case "migrate":
    case "setup": // migrate and add demo data; used by docker compose
    {
        await using var services = Services();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayProofDbContext>();
        await db.Database.MigrateAsync();
        Console.WriteLine("Database is up to date.");
        if (command == "setup") await DemoData.SeedAsync(scope.ServiceProvider, config["Seed:Password"] ?? "PayProof-demo-1");
        return 0;
    }
    case "samples":
        SampleFiles.Write(args.ElementAtOrDefault(1) ?? "samples");
        return 0;
    case "scorecard":
    {
        await using var services = Services();
        await Scorecard.RunAsync(services, args.ElementAtOrDefault(1) ?? "evidence/ai-scorecard.md");
        return 0;
    }
    case "query-lab":
        await QueryLab.RunAsync(config["ConnectionStrings:Sql"]!, args.ElementAtOrDefault(1) ?? "evidence");
        return 0;
    default:
        Console.WriteLine("""
            Usage: dotnet run --project tools/PayProof.Tools -- <command>
              migrate             create or update the database
              setup               migrate, then add demo users, suppliers, orders and contracts
              samples   [folder]  write the sample invoice PDFs
              scorecard [file]    measure invoice reading on 100 labelled PDFs
              query-lab [folder]  measure key queries on 500,000 invoices, with and without their indexes
            """);
        return 1;
}

ServiceProvider Services()
{
    var services = new ServiceCollection().AddLogging();
    services.AddApplication(config["MediatR:LicenseKey"]);
    services.AddInfrastructure(config, "payproof-tools");
    return services.BuildServiceProvider();
}
