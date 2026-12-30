using PayProof.Domain.Invoicing;

namespace PayProof.UnitTests;

public class ThreeWayMatcherTests
{
    private static readonly DateTime Now = new(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);

    private static readonly MatchInput Good = new("INV1", new(2027, 1, 10), TaxAmount: 10, TotalAmount: 110,
        Lines: [new("SKU-1", "Thing", 10, 10)],
        OrderedItems: [new(1, "SKU-1", UnitPrice: 10, QtyReceived: 10, QtyInvoiced: 0)],
        PriceTolerancePercent: 2, BankAccountChangedAt: null, OtherInvoicesFromSupplier: [], Now);

    private static string[] Failed(MatchInput input) => [.. ThreeWayMatcher.Evaluate(input).Where(r => !r.Passed).Select(r => r.RuleCode)];

    [Fact]
    public void A_correct_invoice_passes_every_rule() => Failed(Good).ShouldBeEmpty();

    [Theory]
    [InlineData(10.20, false)] // exactly 2% is allowed
    [InlineData(10.21, true)]
    public void Price_tolerance_has_an_exact_edge(decimal price, bool fails) =>
        Failed(Good with { Lines = [new("SKU-1", "Thing", 10, price)], TotalAmount = 10 * price + 10 }).Contains(RuleCodes.Price).ShouldBe(fails);

    [Fact]
    public void Price_risk_is_the_overcharge_not_the_whole_line()
    {
        var results = ThreeWayMatcher.Evaluate(Good with { Lines = [new("SKU-1", "Thing", 10, 12)], TotalAmount = 130 });
        results.Single(r => r.RuleCode == RuleCodes.Price).AmountAtRisk.ShouldBe(20);
    }

    [Fact]
    public void Quantities_already_invoiced_are_not_available() =>
        Failed(Good with { OrderedItems = [new(1, "SKU-1", 10, 10, QtyInvoiced: 1)] }).ShouldBe([RuleCodes.Quantity]);

    [Fact]
    public void Splitting_an_item_over_two_lines_does_not_hide_the_quantity() =>
        Failed(Good with { Lines = [new("SKU-1", "Thing", 6, 10), new("sku-1 ", "Thing", 6, 10)], TotalAmount = 130 }).ShouldBe([RuleCodes.Quantity]);

    [Fact]
    public void An_item_that_was_never_ordered_fails() =>
        Failed(Good with { Lines = [new("SKU-9", "Other", 10, 10)] }).ShouldBe([RuleCodes.UnorderedItem]);

    [Theory]
    [InlineData("INV2", 5, 110, true)]    // one character different, same amount
    [InlineData("INV1A", 30, 110, true)]  // the last day of the window
    [InlineData("INV2", 31, 110, false)]  // outside the window
    [InlineData("INV2", 5, 111, false)]   // different amount
    [InlineData("XYZ987", 5, 110, false)] // different number
    public void Similar_invoices_are_flagged(string number, int daysEarlier, decimal total, bool flagged) =>
        Failed(Good with { OtherInvoicesFromSupplier = [new(number, number, new DateOnly(2027, 1, 10).AddDays(-daysEarlier), total)] })
            .Contains(RuleCodes.Duplicate).ShouldBe(flagged);

    [Theory]
    [InlineData(29, true)]
    [InlineData(31, false)]
    public void A_recent_bank_change_is_flagged(int daysAgo, bool flagged) =>
        Failed(Good with { BankAccountChangedAt = Now.AddDays(-daysAgo) }).Contains(RuleCodes.BankChange).ShouldBe(flagged);

    [Theory]
    [InlineData(110.05, false)]
    [InlineData(110.06, true)]
    public void Totals_must_add_up_apart_from_rounding(decimal total, bool fails) =>
        Failed(Good with { TotalAmount = total }).Contains(RuleCodes.Arithmetic).ShouldBe(fails);
}
