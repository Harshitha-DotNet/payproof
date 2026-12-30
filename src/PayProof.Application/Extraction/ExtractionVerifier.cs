using System.Globalization;

namespace PayProof.Application.Extraction;

public sealed record KnownOrder(long SupplierId, long PurchaseOrderId, string Currency);
public sealed record VerifiedExtraction(IReadOnlyList<ExtractedField> Fields, InvoiceDetails? Details);

/// <summary>
/// Decides whether a draft can be used without a person looking at it. It never asks the model
/// how confident it is. It checks things that can be proved: the quoted text really is in the
/// PDF, the value really is in the quote, the sums add up, and the order exists.
/// </summary>
public static class ExtractionVerifier
{
    public static VerifiedExtraction Verify(InvoiceDraft draft, IReadOnlyList<string> pages, KnownOrder? order)
    {
        var fields = new List<ExtractedField>
        {
            CheckText("supplierTaxId", draft.SupplierTaxId, pages),
            CheckText("purchaseOrderNumber", draft.PurchaseOrderNumber, pages),
            CheckText("invoiceNumber", draft.InvoiceNumber, pages),
            CheckDate("invoiceDate", draft.InvoiceDate, pages),
            CheckDate("dueDate", draft.DueDate, pages),
            CheckText("currency", draft.Currency, pages),
            CheckAmount("taxAmount", draft.TaxAmount, pages),
            CheckAmount("totalAmount", draft.TotalAmount, pages)
        };

        if (order is null)
            fields.Add(new("order", null, null, null, false, "No purchase order matches this supplier and order number."));
        else if (!string.Equals(order.Currency, draft.Currency.Value?.Trim(), StringComparison.OrdinalIgnoreCase))
            fields.Add(new("order", null, null, null, false, $"The purchase order is in {order.Currency}."));

        var linesTotal = draft.Lines.Sum(l => l.Quantity * l.UnitPrice);
        var addsUp = draft.Lines.Count > 0
            && TryAmount(draft.TaxAmount.Value, out var tax) && TryAmount(draft.TotalAmount.Value, out var total)
            && Math.Abs(linesTotal + tax - total) <= 0.05m;
        var linesReadable = draft.Lines.All(l => l.Quantity > 0 && l.UnitPrice >= 0 && AppearsOn(l.Sku, pages) is not null);
        fields.Add(new("lines", $"{draft.Lines.Count} lines, {linesTotal:0.00}", null, null, addsUp && linesReadable,
            !linesReadable ? "A line could not be found in the document."
            : addsUp ? null : "The lines and tax do not add up to the total."));

        return new(fields, fields.All(f => f.Verified) ? ToDetails(draft, order!) : null);
    }

    private static InvoiceDetails ToDetails(InvoiceDraft d, KnownOrder order) => new(
        order.SupplierId, order.PurchaseOrderId, d.InvoiceNumber.Value!, ParseDate(d.InvoiceDate.Value)!.Value, ParseDate(d.DueDate.Value)!.Value,
        d.Currency.Value!, ParseAmount(d.TaxAmount.Value), ParseAmount(d.TotalAmount.Value),
        [.. d.Lines.Select(l => new InvoiceLineDetails(l.Sku, l.Description, l.Quantity, l.UnitPrice))]);

    private static ExtractedField CheckText(string name, DraftField field, IReadOnlyList<string> pages) =>
        Check(name, field, pages, (value, quote) => Squash(quote).Contains(Squash(value), StringComparison.Ordinal));

    private static ExtractedField CheckAmount(string name, DraftField field, IReadOnlyList<string> pages) =>
        Check(name, field, pages, (value, quote) => TryAmount(value, out var amount)
            && Digits(quote).Contains(Digits(amount.ToString("F2", CultureInfo.InvariantCulture)), StringComparison.Ordinal));

    private static ExtractedField CheckDate(string name, DraftField field, IReadOnlyList<string> pages) =>
        Check(name, field, pages, (value, quote) => ParseDate(value) is { } date
            && quote.Contains(date.Year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            && quote.Contains(date.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

    private static ExtractedField Check(string name, DraftField field, IReadOnlyList<string> pages, Func<string, string, bool> valueIsInQuote)
    {
        if (string.IsNullOrWhiteSpace(field.Value) || string.IsNullOrWhiteSpace(field.SourceText))
            return new(name, field.Value, field.SourceText, null, false, "Not found in the document.");
        var page = AppearsOn(field.SourceText, pages);
        if (page is null)
            return new(name, field.Value, field.SourceText, null, false, "The quoted text is not in the document.");
        return valueIsInQuote(field.Value, field.SourceText)
            ? new(name, field.Value, field.SourceText, page, true, null)
            : new(name, field.Value, field.SourceText, page, false, "The value does not match the quoted text.");
    }

    private static int? AppearsOn(string text, IReadOnlyList<string> pages)
    {
        var needle = Squash(text);
        if (needle.Length == 0) return null;
        for (var i = 0; i < pages.Count; i++)
            if (Squash(pages[i]).Contains(needle, StringComparison.Ordinal)) return i + 1;
        return null;
    }

    public static DateOnly? ParseDate(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static bool TryAmount(string? text, out decimal amount) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out amount) && amount >= 0;

    private static decimal ParseAmount(string? text) => TryAmount(text, out var a) ? a : 0;
    private static string Digits(string text) => new([.. text.Where(char.IsAsciiDigit)]);

    /// <summary>PDF text often has odd spacing, so compare without white space or case.</summary>
    public static string Squash(string text) => new([.. text.Where(c => !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant)]);
}
