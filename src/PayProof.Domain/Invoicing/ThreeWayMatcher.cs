namespace PayProof.Domain.Invoicing;

public static class RuleCodes
{
    public const string Price = "PRICE";
    public const string Quantity = "QUANTITY";
    public const string UnorderedItem = "UNORDERED_ITEM";
    public const string Duplicate = "DUPLICATE";
    public const string BankChange = "BANK_CHANGE";
    public const string Arithmetic = "ARITHMETIC";

    /// <summary>
    /// A person may accept a judgement call (a small price rise, a genuine second order).
    /// Nobody may accept paying for goods that never arrived or a total that does not add up.
    /// </summary>
    public static bool CanBeAccepted(string code) => code is Price or Duplicate or BankChange;
}

public sealed record RuleResult(string RuleCode, bool Passed, string Expected, string Actual, decimal AmountAtRisk);

public sealed record OrderedItem(long PurchaseOrderLineId, string Sku, decimal UnitPrice, decimal QtyReceived, decimal QtyInvoiced)
{
    public decimal QtyAvailable => QtyReceived - QtyInvoiced;
}

public sealed record PossibleDuplicate(string InvoiceNumber, string InvoiceNumberNorm, DateOnly InvoiceDate, decimal TotalAmount);

/// <summary>Everything the rules need, loaded up front so the rules themselves never touch a database.</summary>
public sealed record MatchInput(
    string InvoiceNumberNorm,
    DateOnly InvoiceDate,
    decimal TaxAmount,
    decimal TotalAmount,
    IReadOnlyList<InvoiceLineDetails> Lines,
    IReadOnlyList<OrderedItem> OrderedItems,
    decimal PriceTolerancePercent,
    DateTime? BankAccountChangedAt,
    IReadOnlyList<PossibleDuplicate> OtherInvoicesFromSupplier,
    DateTime Now);

/// <summary>
/// Compares invoice, purchase order and goods receipt. Pure code: same input, same answer.
/// No AI is involved in deciding whether an invoice matches.
/// </summary>
public static class ThreeWayMatcher
{
    public const int DuplicateWindowDays = 30;
    public const int BankChangeWindowDays = 30;
    private const decimal RoundingAllowance = 0.05m;

    public static IReadOnlyList<RuleResult> Evaluate(MatchInput input) =>
    [
        CheckUnorderedItems(input),
        CheckPrice(input),
        CheckQuantity(input),
        CheckDuplicate(input),
        CheckBankChange(input),
        CheckArithmetic(input)
    ];

    /// <summary>Quantities per ordered item. Two invoice lines for the same item are added together.</summary>
    public static IReadOnlyList<(OrderedItem Item, decimal Quantity)> QuantitiesByItem(
        IEnumerable<InvoiceLineDetails> lines, IReadOnlyList<OrderedItem> items) =>
        [.. from line in lines
            join item in items on Key(line.Sku) equals Key(item.Sku)
            group line.Quantity by item into g
            orderby g.Key.PurchaseOrderLineId
            select (g.Key, g.Sum())];

    private static RuleResult CheckUnorderedItems(MatchInput input)
    {
        var ordered = input.OrderedItems.Select(i => Key(i.Sku)).ToHashSet();
        var unknown = input.Lines.Where(l => !ordered.Contains(Key(l.Sku))).ToList();
        return new(RuleCodes.UnorderedItem, unknown.Count == 0,
            "Every item is on the purchase order",
            unknown.Count == 0 ? "All items found" : "Not ordered: " + string.Join(", ", unknown.Select(l => l.Sku)),
            unknown.Sum(l => l.Quantity * l.UnitPrice));
    }

    private static RuleResult CheckPrice(MatchInput input)
    {
        var tolerance = 1 + input.PriceTolerancePercent / 100m;
        var tooHigh = (from line in input.Lines
                       join item in input.OrderedItems on Key(line.Sku) equals Key(item.Sku)
                       where line.UnitPrice > item.UnitPrice * tolerance
                       select (line, item)).ToList();

        return new(RuleCodes.Price, tooHigh.Count == 0,
            tooHigh.Count == 0
                ? $"Within {input.PriceTolerancePercent:0.##}% of the order price"
                : string.Join("; ", tooHigh.Select(x => $"{x.item.Sku} at {x.item.UnitPrice:0.00##}")),
            tooHigh.Count == 0
                ? "All prices within tolerance"
                : string.Join("; ", tooHigh.Select(x => $"{x.line.Sku} at {x.line.UnitPrice:0.00##}")),
            tooHigh.Sum(x => (x.line.UnitPrice - x.item.UnitPrice) * x.line.Quantity));
    }

    private static RuleResult CheckQuantity(MatchInput input)
    {
        var over = QuantitiesByItem(input.Lines, input.OrderedItems).Where(x => x.Quantity > x.Item.QtyAvailable).ToList();
        return new(RuleCodes.Quantity, over.Count == 0,
            over.Count == 0
                ? "Not more than received and not yet invoiced"
                : string.Join("; ", over.Select(x => $"{x.Item.Sku}: {x.Item.QtyAvailable:0.##} available")),
            over.Count == 0
                ? "All quantities available"
                : string.Join("; ", over.Select(x => $"{x.Item.Sku}: {x.Quantity:0.##} invoiced")),
            over.Sum(x => (x.Quantity - x.Item.QtyAvailable) * x.Item.UnitPrice));
    }

    private static RuleResult CheckDuplicate(MatchInput input)
    {
        var twin = input.OtherInvoicesFromSupplier.FirstOrDefault(o =>
            o.TotalAmount == input.TotalAmount
            && Math.Abs(o.InvoiceDate.DayNumber - input.InvoiceDate.DayNumber) <= DuplicateWindowDays
            && EditDistance(o.InvoiceNumberNorm, input.InvoiceNumberNorm) <= 2);

        return new(RuleCodes.Duplicate, twin is null,
            "No similar invoice from this supplier",
            twin is null ? "None found" : $"Looks like {twin.InvoiceNumber} dated {twin.InvoiceDate:yyyy-MM-dd} for the same amount",
            twin is null ? 0 : input.TotalAmount);
    }

    private static RuleResult CheckBankChange(MatchInput input)
    {
        var recent = input.BankAccountChangedAt is { } changed && changed > input.Now.AddDays(-BankChangeWindowDays);
        return new(RuleCodes.BankChange, !recent,
            $"Bank account unchanged for {BankChangeWindowDays} days",
            recent ? $"Changed on {input.BankAccountChangedAt:yyyy-MM-dd}" : "No recent change",
            recent ? input.TotalAmount : 0);
    }

    private static RuleResult CheckArithmetic(MatchInput input)
    {
        var calculated = input.Lines.Sum(l => l.Quantity * l.UnitPrice) + input.TaxAmount;
        var difference = Math.Abs(calculated - input.TotalAmount);
        return new(RuleCodes.Arithmetic, difference <= RoundingAllowance,
            $"{calculated:0.00} (lines plus tax)",
            $"{input.TotalAmount:0.00} (invoice total)",
            difference <= RoundingAllowance ? 0 : difference);
    }

    private static string Key(string sku) => sku.Trim().ToUpperInvariant();

    /// <summary>Levenshtein distance: how many single-character edits turn one text into the other.</summary>
    internal static int EditDistance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var current = new int[b.Length + 1];
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            previous = current;
        }
        return previous[b.Length];
    }
}
