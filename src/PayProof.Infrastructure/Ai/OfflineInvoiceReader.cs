using System.Globalization;
using System.Text.RegularExpressions;
using PayProof.Application.Extraction;

namespace PayProof.Infrastructure.Ai;

/// <summary>
/// Reads invoices with patterns so the project runs without an AI key. It knows common English
/// labels and one line-item shape. Anything unusual fails verification and goes to a person,
/// which is exactly what should happen to a weak reader.
/// </summary>
public sealed partial class OfflineInvoiceReader : IInvoiceReader
{
    [GeneratedRegex(@"\b(?:Tax ID|VAT No\.?|GSTIN)\s*:?\s*([A-Z0-9-]{6,})")] private static partial Regex TaxId();
    [GeneratedRegex(@"\b(?:PO Number|Purchase Order|PO)\s*(?:No\.?|#)?\s*:?\s*(PO-[A-Z0-9-]+)")] private static partial Regex Order();
    [GeneratedRegex(@"\bInvoice\s*(?:Number|No\.?|#)\s*:?\s*([A-Z0-9][A-Z0-9/-]+)")] private static partial Regex Number();
    [GeneratedRegex(@"\b(?:Invoice Date|Date of issue|Issued)\s*:?\s*(\d{4}-\d{2}-\d{2}|\d{1,2} [A-Z][a-z]{2} \d{4})")] private static partial Regex Issued();
    [GeneratedRegex(@"\b(?:Due Date|Payment due|Pay by)\s*:?\s*(\d{4}-\d{2}-\d{2}|\d{1,2} [A-Z][a-z]{2} \d{4})")] private static partial Regex Due();
    [GeneratedRegex(@"\b(?:Currency)\s*:?\s*([A-Z]{3})\b|\b(?:Total Due|Grand Total|Amount Due)\s*\(?([A-Z]{3})\b")] private static partial Regex CurrencyCode();
    [GeneratedRegex(@"\b(?:Tax|VAT|GST)\b(?: \([\d.]+%\))?\s*:?\s*(?:[A-Z]{3} )?([\d,]+\.\d{2})\s*$", RegexOptions.Multiline)] private static partial Regex Tax();
    [GeneratedRegex(@"\b(?:Total Due|Grand Total|Amount Due)\s*(?:\([A-Z]{3}\))?\s*:?\s*(?:[A-Z]{3} )?([\d,]+\.\d{2})")] private static partial Regex Total();
    [GeneratedRegex(@"^([A-Z]{2,5}-\d{2,6}) (.+?) (\d+(?:\.\d+)?) ([\d,]+\.\d{2,4}) ([\d,]+\.\d{2})$", RegexOptions.Multiline)] private static partial Regex Line();

    public Task<InvoiceDraft> ReadAsync(IReadOnlyList<string> pages, CancellationToken ct)
    {
        var text = string.Join('\n', pages);
        var lines = Line().Matches(text).Select(m => new DraftLine(m.Groups[1].Value, m.Groups[2].Value, Number(m.Groups[3].Value), Number(m.Groups[4].Value)));
        return Task.FromResult(new InvoiceDraft(
            Find(TaxId(), text), Find(Order(), text), Find(Number(), text), Find(Issued(), text, IsoDate), Find(Due(), text, IsoDate),
            Find(CurrencyCode(), text), Find(Tax(), text, v => v.Replace(",", "")), Find(Total(), text, v => v.Replace(",", "")), [.. lines]));
    }

    private static DraftField Find(Regex pattern, string text, Func<string, string>? clean = null)
    {
        var match = pattern.Match(text);
        if (!match.Success) return new(null, null);
        var value = match.Groups.Values.Skip(1).First(g => g.Success).Value;
        return new(clean is null ? value : clean(value), match.Value);
    }

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    private static string IsoDate(string text) =>
        DateOnly.TryParseExact(text, ["yyyy-MM-dd", "d MMM yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : text;
}
