using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PayProof.Application.Matching;
using PayProof.Infrastructure.Persistence;

namespace PayProof.Tools;

/// <summary>
/// Builds a separate database with 500,000 invoices, then runs each important query with and
/// without its index. Saves logical reads, median time and the real execution plans.
/// </summary>
public static partial class QueryLab
{
    private const int Invoices = 500_000;
    private const int Repeats = 15;

    private sealed record Experiment(string Name, string Slow, string SlowSql, string Fast, string FastSql, string? IndexToDrop, string? IndexToCreate);
    private sealed record Measurement(long LogicalReads, double MedianMs);

    [GeneratedRegex(@"(?<!lob )logical reads (\d+)")] private static partial Regex LogicalReads();

    public static async Task RunAsync(string connectionString, string folder)
    {
        var lab = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "PayProofQueryLab" }.ConnectionString;
        await using (var context = new PayProofDbContext(new DbContextOptionsBuilder<PayProofDbContext>().UseSqlServer(lab, o => o.UseCompatibilityLevel(170).CommandTimeout(300)).Options))
        {
            await context.Database.EnsureDeletedAsync();
            await context.Database.MigrateAsync();
        }

        await using var db = new SqlConnection(lab);
        await db.OpenAsync();
        Console.WriteLine($"Loading {Invoices:N0} invoices...");
        await db.ExecuteAsync(LoadSql, new { n = Invoices }, commandTimeout: 300);

        Directory.CreateDirectory(Path.Combine(folder, "plans"));
        var report = new StringBuilder($"""
            # Query lab

            Measured on {Invoices:N0} invoices in SQL Server 2025, with data already in memory. Each time is the median of {Repeats} runs.
            Logical reads are 8 KB pages touched. They are the fairest number to compare, because they do not depend on the computer.
            Open the `.sqlplan` files in `evidence/plans` with SSMS or the VS Code mssql extension to see the execution plans.

            | Query | Version | Logical reads | Median time |
            |---|---|---|---|

            """);

        foreach (var (experiment, number) in Experiments.Select((e, i) => (e, i + 1)))
        {
            if (experiment.IndexToDrop is not null) await db.ExecuteAsync(experiment.IndexToDrop, commandTimeout: 300);
            var slow = await MeasureAsync(db, experiment.SlowSql, Path.Combine(folder, "plans", $"{number}-before.sqlplan"));
            if (experiment.IndexToCreate is not null) await db.ExecuteAsync(experiment.IndexToCreate, commandTimeout: 300);
            var fast = await MeasureAsync(db, experiment.FastSql, Path.Combine(folder, "plans", $"{number}-after.sqlplan"));
            report.AppendLine(Row(experiment.Name, experiment.Slow, slow)).AppendLine(Row("", experiment.Fast, fast));
            Console.WriteLine($"{experiment.Name}: {slow.LogicalReads:N0} -> {fast.LogicalReads:N0} reads, {slow.MedianMs:0.0} -> {fast.MedianMs:0.0} ms");
        }
        await File.WriteAllTextAsync(Path.Combine(folder, "query-lab.md"), report.ToString());
        await db.ChangeDatabaseAsync("master");
        SqlConnection.ClearAllPools();
        await db.ExecuteAsync("ALTER DATABASE PayProofQueryLab SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE PayProofQueryLab;");
    }

    private static string Row(string name, string version, Measurement m) => string.Create(CultureInfo.InvariantCulture,
        $"| {name} | {version} | {m.LogicalReads:N0} | {m.MedianMs:0.0} ms |");

    private static async Task<Measurement> MeasureAsync(SqlConnection db, string sql, string planFile)
    {
        await db.ExecuteAsync(sql); // warm up: compile the plan and load the pages into memory

        var times = new List<double>();
        for (var i = 0; i < Repeats; i++)
        {
            var started = Stopwatch.GetTimestamp();
            await db.ExecuteAsync(sql);
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        long reads = 0;
        void Listen(object _, SqlInfoMessageEventArgs e) => reads += LogicalReads().Matches(e.Message).Sum(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
        db.InfoMessage += Listen;
        await db.ExecuteAsync("SET STATISTICS IO ON");
        await db.ExecuteAsync(sql);
        await db.ExecuteAsync("SET STATISTICS IO OFF; SET STATISTICS XML ON");
        db.InfoMessage -= Listen;

        await using (var command = new SqlCommand(sql, db))
        await using (var reader = await command.ExecuteReaderAsync(CommandBehavior.Default))
        {
            do
            {
                while (await reader.ReadAsync())
                    if (reader.FieldCount == 1 && reader.GetName(0).StartsWith("Microsoft SQL Server", StringComparison.Ordinal))
                        await File.WriteAllTextAsync(planFile, reader.GetString(0));
            } while (await reader.NextResultAsync());
        }
        await db.ExecuteAsync("SET STATISTICS XML OFF");
        times.Sort();
        return new(reads, times[times.Count / 2]);
    }

    private const string Columns = "i.Id, i.PublicId, i.Status, s.Name, i.InvoiceNumber, i.FileName, i.DueDate, i.TotalAmount, i.Currency FROM invoicing.Invoices i LEFT JOIN purchasing.Suppliers s ON s.Id = i.SupplierId";
    private const string QueueSql = $"SELECT TOP (25) {Columns} WHERE i.Status = 50 ORDER BY i.DueDate, i.Id";
    // The real query from the application, with its parameters declared as variables.
    private const string ExceptionsSql = "DECLARE @take int = 26, @rule varchar(30) = NULL, @amount decimal(18,4) = NULL, @id bigint = 0; " + ListOpenExceptionsHandler.Sql;
    private static readonly string ExceptionsWithExtraFilter = ExceptionsSql.Replace("e.Status = 1", "e.Status = 1 AND i.Status = 40", StringComparison.Ordinal);
    private const string OutboxSql = "SELECT TOP (50) * FROM platform.OutboxMessages WITH (READPAST) WHERE DispatchedAt IS NULL AND (LockedUntil IS NULL OR LockedUntil < SYSUTCDATETIME()) ORDER BY Id";

    private static readonly Experiment[] Experiments =
    [
        new("1. Work queue, first page", "Without index", QueueSql, "With `IX_Invoices_Queue`", QueueSql,
            "DROP INDEX IX_Invoices_Queue ON invoicing.Invoices",
            "CREATE INDEX IX_Invoices_Queue ON invoicing.Invoices (Status, DueDate, Id) INCLUDE (PublicId, SupplierId, InvoiceNumber, FileName, TotalAmount, Currency)"),
        new("2. Paid invoices, page 1,000", "OFFSET paging", $"SELECT {Columns} WHERE i.Status = 80 ORDER BY i.DueDate, i.Id OFFSET 24975 ROWS FETCH NEXT 25 ROWS ONLY",
            "Keyset paging", $"""
                DECLARE @due date, @id bigint;
                SELECT @due = DueDate, @id = Id FROM ##cursor;
                SELECT TOP (25) {Columns} WHERE i.Status = 80 AND i.DueDate >= @due AND (i.DueDate > @due OR i.Id > @id) ORDER BY i.DueDate, i.Id
                """,
            null, "SELECT DueDate, Id INTO ##cursor FROM invoicing.Invoices WHERE Status = 80 ORDER BY DueDate, Id OFFSET 24974 ROWS FETCH NEXT 1 ROW ONLY"),
        new("3. Open exceptions by amount", "With a second filter on the invoice status", ExceptionsWithExtraFilter, "Without the second filter", ExceptionsSql, null, null),
        new("4. Unsent outbox messages", "Without index", OutboxSql, "With `IX_Outbox_Unsent`", OutboxSql,
            "DROP INDEX IX_Outbox_Unsent ON platform.OutboxMessages",
            "CREATE INDEX IX_Outbox_Unsent ON platform.OutboxMessages (Id) INCLUDE (LockedUntil) WHERE DispatchedAt IS NULL")
    ];

    // Most invoices are old and paid; a few thousand are in progress, as in a real system.
    private const string LoadSql = """
        SET NOCOUNT ON;
        INSERT purchasing.Suppliers (Name, TaxId, PriceTolerancePercent, BankAccountToken)
        SELECT CONCAT('Supplier ', value), CONCAT('LAB-', value), 2, CONCAT('acct_', value) FROM GENERATE_SERIES(1, 500);

        INSERT invoicing.Invoices WITH (TABLOCK) (PublicId, Status, SupplierId, InvoiceNumber, InvoiceNumberNorm, InvoiceDate, DueDate, Currency,
            TaxAmount, TotalAmount, FileName, StorageKey, FileHash, UploadedByUserId, HoldsReservation, CreatedAt)
        SELECT NEWID(),
               CASE WHEN value % 100 < 96 THEN 80 WHEN value % 100 = 96 THEN 40 WHEN value % 100 = 97 THEN 50 WHEN value % 100 = 98 THEN 60 ELSE 90 END,
               1 + value % 500, CONCAT('INV-', value), CONCAT('INV', value),
               DATEADD(DAY, value % 900, '2024-06-01'), DATEADD(DAY, 30 + value % 900, '2024-06-01'), 'USD',
               0, 100 + (CAST(value AS bigint) * 7919 % 1000000) / 100.0, CONCAT('invoice-', value, '.pdf'), CONCAT(value, '.pdf'),
               HASHBYTES('SHA2_256', CAST(value AS varbinary(8))), NEWID(), 0, SYSUTCDATETIME()
        FROM GENERATE_SERIES(1, @n);

        INSERT invoicing.MatchExceptions (InvoiceId, RuleCode, Expected, Actual, AmountAtRisk, Status, CreatedAt)
        SELECT Id, CASE Id % 3 WHEN 0 THEN 'PRICE' WHEN 1 THEN 'QUANTITY' ELSE 'DUPLICATE' END, N'As ordered', N'Different',
               (Id * 104729 % 500000) / 100.0, CASE WHEN Status = 40 THEN 1 ELSE 2 END, SYSUTCDATETIME()
        FROM invoicing.Invoices WHERE Status = 40 OR Id % 5 = 0;

        INSERT platform.OutboxMessages (MessageId, Type, Payload, CreatedAt, DispatchedAt)
        SELECT NEWID(), 'DataChanged', N'{"Area":"invoices","Id":"x","Status":"Paid"}', SYSUTCDATETIME(), CASE WHEN value > @n - 20 THEN NULL ELSE SYSUTCDATETIME() END
        FROM GENERATE_SERIES(1, @n);
        UPDATE STATISTICS invoicing.Invoices; UPDATE STATISTICS invoicing.MatchExceptions; UPDATE STATISTICS platform.OutboxMessages;
        """;
}
