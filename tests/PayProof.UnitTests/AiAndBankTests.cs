using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Moq;
using PayProof.Application.Investigations;
using PayProof.Application.Payments;
using PayProof.Infrastructure.Ai;
using PayProof.Infrastructure.Bank;

namespace PayProof.UnitTests;

public class AgentInvestigatorTests
{
    private static readonly InvestigationCase Case = new(7, "Acme", 1, "INV-1", "PRICE", "10", "12", 20, "USD");

    /// <summary>Plays a fixed conversation, so the agent's tool loop is tested without a real model.</summary>
    private sealed class ScriptedChat(params ChatMessage[] script) : IChatClient
    {
        private int _next;
        public List<IList<AITool>?> OfferedTools { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
        {
            OfferedTools.Add(options?.Tools);
            return Task.FromResult(new ChatResponse(script[_next++]));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task The_agent_searches_only_the_supplier_on_the_case()
    {
        var contracts = new Mock<IContractLibrary>();
        contracts.Setup(c => c.SearchAsync(7, "price increase", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ContractPassage("Contract", 2, "Prices may rise by 5%.")]);
        var chat = new ScriptedChat(
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("1", "search_contract", new Dictionary<string, object?> { ["question"] = "price increase" })]),
            new ChatMessage(ChatRole.Assistant, """{"summary":"Allowed","suggestedAction":"Accept","citations":[{"documentName":"Contract","page":2,"quote":"Prices may rise by 5%."}],"insufficientEvidence":false}"""));

        var finding = await new AgentInvestigator(chat, contracts.Object, null!, new AiOptions { ChatModel = "scripted" })
            .InvestigateAsync(Case, TestContext.Current.CancellationToken);

        finding.Citations.Single().Page.ShouldBe(2);
        contracts.Verify(c => c.SearchAsync(7, It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task The_agent_is_only_offered_tools_that_read()
    {
        var chat = new ScriptedChat(new ChatMessage(ChatRole.Assistant, """{"summary":"x","suggestedAction":"y","citations":[],"insufficientEvidence":true}"""));
        await new AgentInvestigator(chat, Mock.Of<IContractLibrary>(), null!, new AiOptions()).InvestigateAsync(Case, TestContext.Current.CancellationToken);
        chat.OfferedTools.Single()!.Select(t => t.Name).ShouldBe(["search_contract", "get_order", "get_deliveries"], ignoreOrder: true);
    }
}

public class BankClientTests
{
    private sealed class FakeHttp(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer());
    }

    private static BankClient Bank(Func<HttpResponseMessage> answer) => new(new HttpClient(new FakeHttp(answer)) { BaseAddress = new("http://bank/") });
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static readonly BankInstruction Pay = new(Guid.NewGuid(), 10, "USD", "acct", "INV-1");

    [Fact]
    public async Task Clear_answers_are_passed_on()
    {
        var ct = TestContext.Current.CancellationToken;
        (await Bank(() => Json("""{"status":"Accepted","bankReference":"B1"}""")).PayAsync(Pay, ct)).BankReference.ShouldBe("B1");
        (await Bank(() => Json("""{"status":"Declined","reason":"closed"}""")).PayAsync(Pay, ct)).Outcome.ShouldBe(BankOutcome.Declined);
        (await Bank(() => new(HttpStatusCode.NotFound)).FindAsync(Pay.PaymentId, ct)).ShouldBeNull();
    }

    public static readonly TheoryData<string> UnclearAnswers = ["server error", "not json", "strange status", "no connection", "timeout"];

    [Theory, MemberData(nameof(UnclearAnswers))]
    public async Task Anything_unclear_is_unknown_and_never_a_decline(string kind)
    {
        var bank = Bank(() => kind switch
        {
            "server error" => new(HttpStatusCode.InternalServerError),
            "not json" => Json("<html>"),
            "strange status" => Json("""{"status":"Processing"}"""),
            "no connection" => throw new HttpRequestException("reset"),
            _ => throw new TaskCanceledException("timeout")
        });
        await Should.ThrowAsync<BankUnavailableException>(() => bank.PayAsync(Pay, TestContext.Current.CancellationToken));
    }
}
