using PayProof.Domain.Common;
using PayProof.Domain.Invoicing;

namespace PayProof.UnitTests;

public class InvoiceStateTests
{
    private static readonly Guid Clerk = Guid.NewGuid(), Approver = Guid.NewGuid(), Treasury = Guid.NewGuid();
    private static readonly DateTime Now = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Invoice New() => Invoice.Receive(Clerk, "a.pdf", "key", new byte[32], Now);

    private static InvoiceDetails Details(decimal total = 100) => new(1, 1, "INV-1", new(2027, 1, 1), new(2027, 1, 31), "usd", 0, total,
        [new("SKU-1", "Thing", 1, total)]);

    private static Invoice Matched(decimal total = 100)
    {
        var invoice = New();
        invoice.ApplyDetails(Details(total), editedBy: null).IsSuccess.ShouldBeTrue();
        invoice.RecordMatch(allRulesPassed: true, holdsReservation: true).IsSuccess.ShouldBeTrue();
        return invoice;
    }

    [Fact]
    public void The_normal_path_ends_in_Paid()
    {
        var invoice = Matched();
        invoice.Approve(Approver, 1000, Now).IsSuccess.ShouldBeTrue();
        invoice.Schedule(Treasury).IsSuccess.ShouldBeTrue();
        invoice.MarkPaid().IsSuccess.ShouldBeTrue();
        invoice.Status.ShouldBe(InvoiceStatus.Paid);
    }

    [Fact]
    public void Steps_cannot_be_skipped()
    {
        var invoice = New();
        invoice.Approve(Approver, 1000, Now).Error!.Code.ShouldBe("ILLEGAL_STATE");
        invoice.Schedule(Treasury).IsFailure.ShouldBeTrue();
        invoice.MarkPaid().IsFailure.ShouldBeTrue();
        invoice.Status.ShouldBe(InvoiceStatus.Received);
    }

    [Fact]
    public void The_uploader_cannot_approve() =>
        Matched().Approve(Clerk, 1000, Now).Error!.Code.ShouldBe("SEPARATION_OF_DUTIES");

    [Fact]
    public void The_last_editor_cannot_approve()
    {
        var editor = Guid.NewGuid();
        var invoice = New();
        invoice.ApplyDetails(Details(), editor);
        invoice.RecordMatch(true, true);
        invoice.Approve(editor, 1000, Now).Error!.Code.ShouldBe("SEPARATION_OF_DUTIES");
    }

    [Theory]
    [InlineData(1000, true)]
    [InlineData(1000.01, false)]
    public void The_limit_includes_the_exact_amount(decimal total, bool allowed) =>
        Matched(total).Approve(Approver, 1000, Now).IsSuccess.ShouldBe(allowed);

    [Fact]
    public void The_approver_cannot_release_the_payment()
    {
        var invoice = Matched();
        invoice.Approve(Approver, 1000, Now);
        invoice.Schedule(Approver).Error!.Kind.ShouldBe(ErrorKind.Forbidden);
        invoice.Status.ShouldBe(InvoiceStatus.Approved);
    }

    [Fact]
    public void A_declined_payment_can_be_scheduled_again()
    {
        var invoice = Matched();
        invoice.Approve(Approver, 1000, Now);
        invoice.Schedule(Treasury);
        invoice.ReturnToApproved().IsSuccess.ShouldBeTrue();
        invoice.Schedule(Treasury).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_approved_invoice_cannot_be_rejected_or_edited()
    {
        var invoice = Matched();
        invoice.Approve(Approver, 1000, Now);
        invoice.Reject("changed my mind").IsFailure.ShouldBeTrue();
        invoice.ApplyDetails(Details(), Clerk).IsFailure.ShouldBeTrue();
    }

    [Theory]
    [InlineData("INV-001 23", "INV00123")]
    [InlineData("inv/00123", "INV00123")]
    public void Invoice_numbers_are_compared_without_punctuation(string typed, string expected) =>
        Invoice.Normalize(typed).ShouldBe(expected);

    [Theory]
    [InlineData(RuleCodes.Price, true)]
    [InlineData(RuleCodes.BankChange, true)]
    [InlineData(RuleCodes.Quantity, false)]
    [InlineData(RuleCodes.Arithmetic, false)]
    public void Only_judgement_calls_can_be_accepted(string rule, bool allowed) =>
        new MatchException(1, new RuleResult(rule, false, "a", "b", 1), Now).Accept(Approver, "good reason").IsSuccess.ShouldBe(allowed);
}
