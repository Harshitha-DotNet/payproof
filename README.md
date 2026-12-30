# PayProof

PayProof checks supplier invoices before a company pays them. It reads each PDF, compares it with the purchase order and the goods that arrived, stops anything that does not fit, and pays every approved invoice once, even when a server dies halfway through.

.NET 10, Angular 22, SQL Server 2025, RabbitMQ, Redis, Docker.

![An invoice with a price exception, next to the contract clause that explains it](docs/images/invoice.png)

## What has been measured

| Question | Result | Evidence |
|---|---|---|
| Can a crash cause a double payment? | 200 payments, the worker killed 6 times, about 10% of bank requests lost and 10% of answers lost: **200 paid, 0 paid twice** | [crash-test.md](evidence/crash-test.md) |
| Can 50 invoices claim the same 10 items? | Exactly 10 succeed | [InvoiceFlowTests.cs](tests/PayProof.IntegrationTests/InvoiceFlowTests.cs) |
| Do the lists stay fast with 500,000 invoices? | Work queue 35.3 ms to 0.7 ms; deep paging 27.4 ms to 0.9 ms | [query-lab.md](evidence/query-lab.md) |
| Is a wrongly read invoice ever accepted? | 0 of 100 generated PDFs; 32 were sent to a person | [ai-scorecard.md](evidence/ai-scorecard.md) |

The reading score is for the built-in pattern reader, **not for a language model**. See [Known limits](#known-limits).

## Run it

You need Docker with about 4 GB of memory for it. No accounts or keys.

```bash
docker compose up --build
```

Open http://localhost:8080 in Chrome, Edge or Firefox (Safari refuses secure cookies on plain localhost). The first start takes a few minutes. The API reference is at http://localhost:8080/docs.

Every demo account has the password `PayProof-demo-1`.

| Account | Can do |
|---|---|
| `clerk@payproof.demo` | Upload and correct invoices |
| `approver@payproof.demo` | Accept exceptions, approve and reject |
| `junior@payproof.demo` | Approve, with a low limit |
| `treasury@payproof.demo` | Release payments |
| `auditor@payproof.demo` | Look at payments |
| `admin@payproof.demo` | Record deliveries and change bank accounts, through the API |

**A five-minute tour.** Log in as the clerk and upload the five files in [`samples`](samples). Open `NW-2042`, whose price is too high, and press *Explain with the contract*. In a private window, log in as the approver, accept the difference and approve. In a third window, log in as treasury and pay it. The clerk's screen changes to *Paid* without a reload.

`docker compose down -v` removes everything, including the data.

## How it fits together

```mermaid
flowchart LR
  Browser[Angular app] -->|HTTPS| Nginx --> Api
  Browser <-.->|SignalR: what changed| Api
  Api -->|one transaction:<br/>data + outbox| Sql[(SQL Server)]
  Api --> Redis[(Redis)]
  Worker -->|reads the outbox| Sql
  Worker <-->|work and events| Rabbit[[RabbitMQ]]
  Rabbit -->|events| Api
  Worker -->|payment id = idempotency key| Bank[Bank simulator]
  Worker -.->|optional| AI[AI provider]
```

The API answers quickly and does nothing slow. The worker reads PDFs, matches, investigates and pays. They share one codebase and one database ([why](docs/adr/0001-modular-monolith.md)).

## Where to look first

- **[docs/HANDBOOK.md](docs/HANDBOOK.md) explains the whole codebase step by step.**
- [PaymentProcessor.cs](src/PayProof.Application/Payments/PaymentProcessor.cs): paying once.
- [Invoice.cs](src/PayProof.Domain/Invoicing/Invoice.cs) and [ThreeWayMatcher.cs](src/PayProof.Domain/Invoicing/ThreeWayMatcher.cs): the business rules, with no framework in them.
- [ExtractionVerifier.cs](src/PayProof.Application/Extraction/ExtractionVerifier.cs): why AI output is never trusted.
- [PaymentTests.cs](tests/PayProof.IntegrationTests/PaymentTests.cs): the test that kills the worker.
- [docs/adr](docs/adr): eight decisions, and what each one costs.

## Work on it

You need the .NET 10 SDK and Node 24.

```bash
docker compose up -d sql redis rabbit
dotnet run --project tools/PayProof.Tools -- setup

# each in its own terminal
dotnet run --project src/PayProof.BankSim
DOTNET_ENVIRONMENT=Development dotnet run --project src/PayProof.Worker
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/PayProof.Api
cd web && npm ci && npm start        # http://localhost:4200
```

In PowerShell, set the variable first: `$env:ASPNETCORE_ENVIRONMENT = "Development"`.

```bash
dotnet test --project tests/PayProof.UnitTests          # about 2 seconds
dotnet test --project tests/PayProof.IntegrationTests   # about 1 minute, needs Docker
cd web && npm run lint && npm test
cd web && npm run e2e                                   # needs a fresh docker compose up
```

**Use a real AI model:** copy `.env.example` to `.env` and fill in the AI lines. Then `dotnet run --project tools/PayProof.Tools -- scorecard` scores the model on the same 100 PDFs. For that command, set the values as `Ai__Provider`, `Ai__ApiKey` and so on.

**See traces:** set `OTEL_EXPORTER_OTLP_ENDPOINT=http://traces:18889` in `.env`, run `docker compose --profile traces up`, and open http://localhost:18888.

## Known limits

- **No language model has been scored yet.** The AI code is written and tested against a fake model. The published score belongs to the pattern reader, and the PDFs are generated, not real.
- Scanned invoices (pictures) are not read. They go to a person.
- Paying once depends on the bank honouring the idempotency key. A bank without one would need a different design.
- Uploaded files are on a shared disk volume. Several machines would need blob storage behind `IFileStore`.
- There is one tenant, no currency conversion, and no screen for administrators.
- The passwords in `docker-compose.yml` are for a local demo. A deployment must override them.

## Licences

This code is under the [MIT licence](LICENSE). MediatR and QuestPDF are free under community terms for individuals and small companies; larger companies must buy a licence.
