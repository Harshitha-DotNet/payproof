using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PayProof.Application.Extraction;
using PayProof.Infrastructure.Ai;

namespace PayProof.Tools;

/// <summary>
/// Measures the configured invoice reader on 100 generated PDFs whose correct values are known.
/// The most important number is the last one: values that were WRONG and still passed verification.
/// </summary>
public static class Scorecard
{
    private sealed record Outcome(int Layout, IReadOnlyDictionary<string, bool> Correct, bool AutoAccepted, bool WrongButAccepted);

    public static async Task RunAsync(IServiceProvider services, string output)
    {
        var options = services.GetRequiredService<AiOptions>();
        var reader = services.GetRequiredService<IInvoiceReader>();
        var pdfText = services.GetRequiredService<IPdfText>();
        var random = new Random(20270101); // fixed, so every run and every model sees the same documents
        var outcomes = new List<Outcome>();

        for (var i = 0; i < 100; i++)
        {
            var layout = i % InvoicePdf.Layouts.Length;
            var truth = Generate(random, i);
            var pages = pdfText.ReadPages(new MemoryStream(InvoicePdf.Render(truth, layout)));
            var draft = await reader.ReadAsync(pages, default);
            var verified = ExtractionVerifier.Verify(draft, pages, new KnownOrder(1, 1, truth.Currency));
            var correct = Compare(truth, draft);
            outcomes.Add(new(layout, correct, verified.Details is not null, verified.Details is not null && correct.Values.Contains(false)));
        }

        var report = Report(outcomes, options);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await File.WriteAllTextAsync(output, report);
        Console.WriteLine(report);
    }

    private static PdfInvoice Generate(Random r, int n)
    {
        var issued = new DateOnly(2026, 1, 1).AddDays(r.Next(360));
        var lines = Enumerable.Range(0, r.Next(1, 7)).Select(i => new PdfLine($"SKU-{1000 + n * 10 + i}",
            new[] { "Steel sheet 2 mm", "Office chair", "A4 paper, box", "Copper cable, 50 m", "Safety gloves (pair)" }[r.Next(5)],
            r.Next(1, 500), r.Next(100, 90_000) / 100m)).ToList();
        var tax = Math.Round(lines.Sum(l => l.Quantity * l.UnitPrice) * 0.18m, 2);
        return new($"Supplier {n}", $"TAX-{r.Next(100_000, 999_999)}", $"PO-{r.Next(1000, 9999)}", $"INV-{r.Next(10_000, 99_999)}",
            issued, issued.AddDays(30), new[] { "USD", "EUR", "INR" }[r.Next(3)], tax, lines);
    }

    private static Dictionary<string, bool> Compare(PdfInvoice t, InvoiceDraft d) => new()
    {
        ["Supplier tax ID"] = d.SupplierTaxId.Value == t.TaxId,
        ["Order number"] = d.PurchaseOrderNumber.Value == t.Order,
        ["Invoice number"] = d.InvoiceNumber.Value == t.Number,
        ["Invoice date"] = ExtractionVerifier.ParseDate(d.InvoiceDate.Value) == t.Issued,
        ["Due date"] = ExtractionVerifier.ParseDate(d.DueDate.Value) == t.Due,
        ["Currency"] = d.Currency.Value == t.Currency,
        ["Tax"] = ExtractionVerifier.TryAmount(d.TaxAmount.Value, out var tax) && tax == t.Tax,
        ["Total"] = ExtractionVerifier.TryAmount(d.TotalAmount.Value, out var total) && total == t.Total,
        ["Line items"] = d.Lines.Select(l => (l.Sku, l.Quantity, l.UnitPrice)).SequenceEqual(t.Lines.Select(l => (l.Sku, l.Quantity, l.UnitPrice)))
    };

    private static string Report(List<Outcome> all, AiOptions options)
    {
        var text = new StringBuilder();
        text.AppendLine("# Invoice reading scorecard").AppendLine();
        text.AppendLine(options.UsesModel
            ? $"Reader: language model `{options.ChatModel}`."
            : "Reader: **offline patterns, not a language model**. This is the baseline an AI model has to beat.").AppendLine();
        text.AppendLine($"- Documents: {all.Count} generated PDFs in {InvoicePdf.Layouts.Length} layouts");
        text.AppendLine($"- Accepted without a person: {all.Count(o => o.AutoAccepted)} of {all.Count}");
        text.AppendLine($"- Sent to a person: {all.Count(o => !o.AutoAccepted)} of {all.Count}");
        text.AppendLine($"- **Wrong but accepted: {all.Count(o => o.WrongButAccepted)}** (the number that must stay at zero)").AppendLine();
        text.AppendLine("| Field | Correct |").AppendLine("|---|---|");
        foreach (var field in all[0].Correct.Keys) text.AppendLine($"| {field} | {Percent(all.Count(o => o.Correct[field]), all.Count)} |");
        text.AppendLine().AppendLine("| Layout | Every field correct | Accepted without a person |").AppendLine("|---|---|---|");
        foreach (var group in all.GroupBy(o => o.Layout))
            text.AppendLine($"| {InvoicePdf.Layouts[group.Key]} | {Percent(group.Count(o => !o.Correct.Values.Contains(false)), group.Count())} | {Percent(group.Count(o => o.AutoAccepted), group.Count())} |");
        text.AppendLine().AppendLine("The documents are synthetic and were written by the same project as the reader. Real scanned invoices would score lower.");
        return text.ToString();
    }

    private static string Percent(int part, int whole) => (100.0 * part / whole).ToString("0", CultureInfo.InvariantCulture) + "%";
}
