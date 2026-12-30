using System.Text.Json;
using PayProof.Application.Extraction;

namespace PayProof.Application.Investigations;

public sealed record ContractPassage(string DocumentName, int Page, string Text);
public sealed record Citation(string DocumentName, int Page, string Quote);

/// <summary>What the investigator says. It is shown to a person and never acted on by code.</summary>
public sealed record InvestigationFinding(string Summary, string SuggestedAction, IReadOnlyList<Citation> Citations, bool InsufficientEvidence);

public sealed record InvestigationCase(long SupplierId, string SupplierName, long PurchaseOrderId, string InvoiceNumber,
    string RuleCode, string Expected, string Actual, decimal AmountAtRisk, string Currency);

public interface IContractLibrary
{
    /// <summary>Finds passages by meaning, only within this supplier's contracts.</summary>
    Task<IReadOnlyList<ContractPassage>> SearchAsync(long supplierId, string question, int count, CancellationToken ct);
    Task<bool> ContainsAsync(long supplierId, Citation citation, CancellationToken ct);
    Task<int> AddAsync(long supplierId, string documentName, IReadOnlyList<string> pages, CancellationToken ct);
}

public interface IExceptionInvestigator
{
    string Name { get; }
    Task<InvestigationFinding> InvestigateAsync(InvestigationCase work, CancellationToken ct);
}

public sealed record StartInvestigation(long ExceptionId) : ICommand<Result<long>>;
public sealed record RateInvestigation(long InvestigationId, bool Helpful) : ICommand<Result<bool>>;
public sealed record InvestigationView(long Id, string Status, InvestigationFinding? Finding, string? ProducedBy, bool? WasHelpful);
public sealed record GetInvestigation(long ExceptionId) : IRequest<Result<InvestigationView>>;

public sealed class InvestigationHandlers(IPayProofDb db, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<StartInvestigation, Result<long>>, IRequestHandler<RateInvestigation, Result<bool>>,
      IRequestHandler<GetInvestigation, Result<InvestigationView>>
{
    public async Task<Result<long>> Handle(StartInvestigation r, CancellationToken ct)
    {
        if (!await db.MatchExceptions.AnyAsync(e => e.Id == r.ExceptionId, ct)) return Error.NotFound("The exception");
        var now = clock.GetUtcNow().UtcDateTime;
        var investigation = new Investigation(r.ExceptionId, user.Id, now);
        db.Investigations.Add(investigation);
        await db.SaveChangesAsync(ct);
        db.Outbox.Send(new InvestigationRequested(investigation.Id), now);
        return investigation.Id;
    }

    public async Task<Result<bool>> Handle(RateInvestigation r, CancellationToken ct)
    {
        var investigation = await db.Investigations.SingleOrDefaultAsync(i => i.Id == r.InvestigationId, ct);
        if (investigation is null) return Error.NotFound("The investigation");
        investigation.Rate(r.Helpful);
        return r.Helpful;
    }

    public async Task<Result<InvestigationView>> Handle(GetInvestigation q, CancellationToken ct)
    {
        var i = await db.Investigations.AsNoTracking().Where(x => x.MatchExceptionId == q.ExceptionId)
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        return i is null
            ? Error.NotFound("An investigation for this exception")
            : new InvestigationView(i.Id, i.Status.ToString(),
                i.ResultJson is null ? null : JsonSerializer.Deserialize<InvestigationFinding>(i.ResultJson), i.ProducedBy, i.WasHelpful);
    }
}

/// <summary>Worker step: ask the investigator, then throw away anything it cannot prove.</summary>
public sealed class RunInvestigation(IPayProofDb db, IExceptionInvestigator investigator, IContractLibrary contracts, TimeProvider clock)
    : IMessageHandler<InvestigationRequested>
{
    public async Task HandleAsync(InvestigationRequested message, Delivery delivery, CancellationToken ct)
    {
        if (await db.Inbox.AlreadyHandledAsync(delivery, ct)) return;

        var work = await (from v in db.Investigations
                          join e in db.MatchExceptions on v.MatchExceptionId equals e.Id
                          join i in db.Invoices on e.InvoiceId equals i.Id
                          join s in db.Suppliers on i.SupplierId equals s.Id
                          where v.Id == message.InvestigationId
                          select new InvestigationCase(s.Id, s.Name, i.PurchaseOrderId!.Value, i.InvoiceNumber!,
                              e.RuleCode, e.Expected, e.Actual, e.AmountAtRisk, i.Currency!)).SingleAsync(ct);

        var finding = await KeepOnlyProvenAsync(await investigator.InvestigateAsync(work, ct), work.SupplierId, ct);

        await db.InTransactionAsync(async () =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            db.Inbox.Add(new InboxMessage(delivery, now));
            var investigation = await db.Investigations.SingleAsync(i => i.Id == message.InvestigationId, ct);
            investigation.Complete(JsonSerializer.Serialize(finding), investigator.Name);
            db.Outbox.Send(new DataChanged(DataChanged.Investigations, investigation.MatchExceptionId.ToString(), "Completed"), now);
            return Result.Success();
        }, ct);
    }

    private async Task<InvestigationFinding> KeepOnlyProvenAsync(InvestigationFinding finding, long supplierId, CancellationToken ct)
    {
        if (finding.InsufficientEvidence) return finding with { Citations = [] };
        foreach (var citation in finding.Citations)
            if (ExtractionVerifier.Squash(citation.Quote).Length < 10 || !await contracts.ContainsAsync(supplierId, citation, ct))
                return Unproven("The explanation was discarded because it quoted text that is not in the contract.");
        return finding.Citations.Count > 0 ? finding : Unproven("No contract text was found that explains this exception.");
    }

    private static InvestigationFinding Unproven(string why) => new(why, "Check the contract yourself or ask the supplier.", [], true);
}
