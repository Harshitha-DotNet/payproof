# The PayProof handbook

This handbook takes you from "I have never seen this code" to "I can defend every decision in it". It has eight sittings of one to two hours. Each one tells you what to read, what to notice, and what to break.

**How to use it.** Read the code first, then my explanation. Do every *Break it* exercise: change one line, watch a test fail, and put the line back with `git checkout .`. You will remember what you broke.

- [The story](#the-story)
- [Before you start](#before-you-start)
- [The map](#the-map)
- [Sitting 1: use it and draw it](#sitting-1-use-it-and-draw-it)
- [Sitting 2: the business rules](#sitting-2-the-business-rules)
- [Sitting 3: one request, from click to commit](#sitting-3-one-request-from-click-to-commit)
- [Sitting 4: messages that cannot get lost](#sitting-4-messages-that-cannot-get-lost)
- [Sitting 5: paying once](#sitting-5-paying-once)
- [Sitting 6: AI that is not trusted](#sitting-6-ai-that-is-not-trusted)
- [Sitting 7: security, speed and SQL](#sitting-7-security-speed-and-sql)
- [Sitting 8: the Angular app, tests and delivery](#sitting-8-the-angular-app-tests-and-delivery)
- [Interview practice](#interview-practice)
- [Resume lines](#resume-lines)
- [Make it yours](#make-it-yours)
- [Words to know](#words-to-know)

## The story

A company orders 100 steel sheets at 120.00 each. The order is written down: that is the **purchase order**. The warehouse counts what arrives: that is the **goods receipt**. Later the supplier sends an **invoice**.

Before paying, someone compares the three. This is **three-way matching**. Was it ordered? Did it arrive? Is the price right? When something differs, the invoice becomes an **exception** and a person decides.

Money is lost in four ordinary ways, and each one shaped the code:

| What goes wrong | What the code does |
|---|---|
| The same invoice is sent twice | File hash, exact number check, and a "looks similar" rule |
| One employee uploads, approves and pays a fake invoice | Three different people are required (**separation of duties**) |
| A criminal emails "we have a new bank account" | A recent change is flagged, and old approvals stop counting |
| A server crashes while paying | The payment design in [Sitting 5](#sitting-5-paying-once) |

## Before you start

Get it running with the [README](../README.md). Then open the solution `PayProof.slnx` in Visual Studio, Rider or VS Code, and check that `dotnet test --project tests/PayProof.UnitTests` passes.

## The map

```
src/
  PayProof.Domain          the rules. References nothing.
  PayProof.Application     the use cases: "approve an invoice", "create a payment run"
  PayProof.Infrastructure  the outside world: SQL Server, RabbitMQ, the bank, AI, files
  PayProof.Api             HTTP, login, SignalR
  PayProof.Worker          the background process
  PayProof.BankSim         a pretend bank that can misbehave
tools/PayProof.Tools       database setup, demo data, scorecard, query lab
tests/                     unit tests and integration tests
web/                       the Angular app
evidence/                  results that the tests and tools wrote
docs/adr/                  why each big decision was made
```

Dependencies point inward: Api and Worker → Infrastructure → Application → Domain. The Application project says "I need something that can pay" ([IBank](../src/PayProof.Application/Payments/IBank.cs)). Infrastructure provides it ([BankClient](../src/PayProof.Infrastructure/Bank/BankClient.cs)). [ArchitectureTests](../tests/PayProof.UnitTests/ArchitectureTests.cs) fails if someone points an arrow the wrong way.

An invoice moves through these states, and only through these:

```mermaid
stateDiagram-v2
  [*] --> Received: uploaded
  Received --> Matching: every field proved
  Received --> NeedsReview: something not proved
  NeedsReview --> Matching: a person fills it in
  Matching --> Matched: all rules pass
  Matching --> Exception: a rule fails
  Exception --> Matching: corrected or matched again
  Exception --> Matched: every exception accepted
  Matched --> Approved
  Approved --> Scheduled: in a payment run
  Scheduled --> Paid: the bank said yes
  Scheduled --> Approved: the bank said no
  Paid --> [*]
```

Everything before *Approved* can also become *Rejected*. Copy this drawing by hand once. Most of the code exists to protect one of its arrows.

## Sitting 1: use it and draw it

Do the five-minute tour in the README, then upload the other samples:

| File | What should happen | Why |
|---|---|---|
| `1-clean-match` | Matched | Everything fits |
| `2-price-too-high` | Exception: price | 124.80 instead of 120.00, and only 2% is tolerated |
| `3-more-than-received` | Exception: quantity | 180 invoiced, 150 arrived |
| `4-hidden-instruction` | Matched, like any other | The PDF tells the AI to approve it. Nothing obeys |
| `5-needs-a-person` | Needs review | The reader does not know its labels |

Now look behind the screen while you click:

- **RabbitMQ**, http://localhost:15672 (user and password `payproof`): find the queues.
- **SQL Server**, `localhost,1433`, user `sa`, password `Local_dev_only_1`: run `SELECT * FROM platform.OutboxMessages` and `SELECT * FROM platform.AuditLog`.
- **The API**, http://localhost:8080/docs.

**Check yourself.** Without looking, write down every step between "the clerk picks a file" and "the screen says Matched". Correct your list after Sitting 4.

## Sitting 2: the business rules

**Read:** [Invoice.cs](../src/PayProof.Domain/Invoicing/Invoice.cs), [ThreeWayMatcher.cs](../src/PayProof.Domain/Invoicing/ThreeWayMatcher.cs), [Result.cs](../src/PayProof.Domain/Common/Result.cs), then [InvoiceStateTests](../tests/PayProof.UnitTests/InvoiceStateTests.cs) and [ThreeWayMatcherTests](../tests/PayProof.UnitTests/ThreeWayMatcherTests.cs).

**Notice:**

1. Every setter in `Invoice` is private. The only way to approve an invoice is to call `Approve`, so the rules inside cannot be skipped. An object that protects its own rules is called an **aggregate**.
2. `Approve` returns a `Result` instead of throwing. "You are over your limit" is a normal answer, not a crash. Exceptions are kept for things that should never happen.
3. The matcher gets all its data in one `MatchInput` and touches no database. That is why its tests run in milliseconds.
4. Two lines for the same item are added together. Otherwise a supplier could hide 180 boxes as 90 and 90.
5. `RuleCodes.CanBeAccepted` lets a person accept a price, but never goods that did not arrive.
6. Money is `decimal`, never `double`. A `double` cannot hold 0.10 exactly.

**Break it:**

- In `CheckPrice`, change `>` to `>=`. `Price_tolerance_has_an_exact_edge` fails, because exactly 2% must still pass.
- In `Approve`, delete `|| approverId == UploadedByUserId`. `The_uploader_cannot_approve` fails.

**Check yourself.** Why is an invoice allowed to be approved again when it is already approved? *(The bank account may have changed since. Someone must look again before money moves.)*

## Sitting 3: one request, from click to commit

Follow one approval all the way down:

1. The button calls `approve` in [invoice.ts](../web/src/app/pages/invoice.ts). It sends the version of the invoice that was on the screen, in an `If-Match` header.
2. [InvoiceEndpoints.cs](../src/PayProof.Api/Endpoints/InvoiceEndpoints.cs) checks the role, builds an `ApproveInvoice` command and gives it to MediatR.
3. [Behaviors.cs](../src/PayProof.Application/Behaviors/Behaviors.cs) wraps every command: log, validate, open a transaction.
4. [ApprovalCommands.cs](../src/PayProof.Application/Approvals/ApprovalCommands.cs) loads the invoice, compares versions, reads the limit, and calls `invoice.Approve`.
5. The status, the ledger entries, the audit entry and the outbox message are committed **together**.
6. [Http.cs](../src/PayProof.Api/Endpoints/Http.cs) turns the `Result` into a status code: 403, 409, 412 and so on.

**Notice:**

1. The handler contains no logging, validation or transaction code. That is the point of the pipeline.
2. There are two guards against two people acting at once. The `If-Match` check catches "you were looking at an old version". The `RowVersion` column catches two requests in the same millisecond: EF Core adds `WHERE RowVersion = @old`, and the second one changes no rows. This is **optimistic concurrency**.
3. The approval limit comes from the database, not the token. A token lives for 10 minutes, and a lowered limit must count now.
4. `InTransactionAsync` in [PayProofDbContext.cs](../src/PayProof.Infrastructure/Persistence/PayProofDbContext.cs) rolls back when the `Result` is a failure. It clears the change tracker before each attempt, because SQL Server may ask for a retry after a deadlock.
5. Login does not use this transaction. Read the comment at the top of [AuthCommands.cs](../src/PayProof.Application/Auth/AuthCommands.cs) to see why.

**Break it:** remove the `RowVersion` comparison in the `ApproveInvoice` handler and run `Approval_checks_the_version_and_the_limit`.

```bash
dotnet test --project tests/PayProof.IntegrationTests -- --filter-class "*InvoiceFlowTests"
```

**Check yourself.** What would go wrong if the audit entry were saved in a second `SaveChanges`, after the commit?

## Sitting 4: messages that cannot get lost

**The problem.** The upload must save an invoice *and* tell the worker. If you save first and crash, the worker never hears about it. If you publish first and crash, the worker looks for an invoice that does not exist. No order is safe, because these are two systems. This is the **dual write problem**.

**The answer.** Write the message into a table, in the same transaction as the invoice. A separate loop sends it later. This is the **outbox**.

```mermaid
sequenceDiagram
  participant A as Api
  participant S as SQL Server
  participant D as OutboxDispatcher
  participant R as RabbitMQ
  participant W as WorkConsumer
  A->>S: invoice + message, one commit
  D->>S: claim up to 50 messages for 30 seconds
  D->>R: publish, wait for the receipt
  D->>S: mark as sent
  R->>W: deliver
  W->>S: work + "I handled this", one commit
  W->>R: acknowledge
```

**Read, in this order:** [Messages.cs](../src/PayProof.Application/Messaging/Messages.cs), [OutboxInbox.cs](../src/PayProof.Application/Messaging/OutboxInbox.cs), [OutboxDispatcher.cs](../src/PayProof.Infrastructure/Messaging/OutboxDispatcher.cs), [Topology.cs](../src/PayProof.Infrastructure/Messaging/Topology.cs), [WorkConsumer.cs](../src/PayProof.Infrastructure/Messaging/WorkConsumer.cs), [ExtractInvoice.cs](../src/PayProof.Application/Extraction/ExtractInvoice.cs).

**Put your finger on each arrow and ask: what if it dies here?**

| It dies after… | Then… |
|---|---|
| the commit | The message is in the table, and the next loop finds it |
| claiming | The claim ends after 30 seconds and someone else takes it |
| publishing, before "mark as sent" | It is sent **twice** |
| the work, before the acknowledgement | It is delivered **twice** |

Two rows end in "twice". That is **at-least-once delivery**, and it is why the consumer writes an **inbox** row in the same transaction as its work. The second delivery sees the row and stops.

**Notice:**

1. `UPDLOCK, READPAST` in the claim lets several workers take different rows without waiting for each other.
2. A failing message is retried with growing pauses. After five deliveries it goes to the *dead* queue, where a person can look at it. One bad message must not block the rest forever.
3. There are two kinds of exchange. *Work* goes to **one** worker. *Events* go to **every** API server, because each one has its own cache to clear and its own browsers to tell.
4. `traceparent` travels with the message, so one trace shows the API call and the background work together.

**Try it:** run `docker compose stop worker`, upload a file, and see it wait at *Received*. Run `docker compose start worker` and watch it finish. Nothing was lost.

**Check yourself.** Why does `ExtractInvoice` read the PDF *before* it opens the transaction? *(An AI call can take many seconds, and an open transaction holds locks.)*

## Sitting 5: paying once

This is the heart of the project. Take your time.

**The problem.** The worker asks the bank to pay 5,000. The connection drops. Did the money move? You cannot know. If you say "failed" and try again, you may pay twice. If you say "paid", the supplier may get nothing.

**Read:** [CreatePaymentRun.cs](../src/PayProof.Application/Payments/CreatePaymentRun.cs), then [PaymentProcessor.cs](../src/PayProof.Application/Payments/PaymentProcessor.cs) line by line, [BankClient.cs](../src/PayProof.Infrastructure/Bank/BankClient.cs), [ReconcilePayments.cs](../src/PayProof.Application/Payments/ReconcilePayments.cs), and the [bank simulator](../src/PayProof.BankSim/Program.cs).

**The four rules:**

1. **Write before you act.** `Submitting` is committed before the bank is called. After a crash we can see that something *may* have happened.
2. **Same payment, same key.** The payment's id is the **idempotency key**. The bank moves money once per key, however often we ask.
3. **No answer means `Unknown`.** Not failed, not paid. We ask the bank until it tells us.
4. **Every change is conditional.** `UPDATE … WHERE Status = Pending` changes one row for the winner and zero for everyone else. No locks are held while waiting for the bank.

**Walk through the worst case.** The bank takes the money, and the worker is killed before it hears the answer.

- The row says `Submitting`.
- RabbitMQ delivers the message again, or the reconciler finds the old row.
- The new worker cannot claim it, because it is not `Pending`, so it goes to `ResolveAsync`.
- It asks the bank about that key. The bank says "accepted, reference BNK-…".
- `RecordAsync` marks it settled, marks the invoice paid and writes the ledger, in one transaction.

The money moved once and the books are right.

**There is a second idempotency key.** The browser sends one with *Pay*. If the person clicks twice, or the network drops and they try again, they get the *same* run back. The first key protects the step from browser to API. The second protects worker to bank.

**The ledger.** Each settled payment writes two rows, a debit and a credit, which must add up to zero. This is **double-entry bookkeeping**. The crash test checks that sum, so it would notice money that appeared from nowhere.

**Break it.** In `BankClient.PayAsync`, send `Guid.NewGuid().ToString()` as the key instead of the payment id. Run the payment tests:

```bash
dotnet test --project tests/PayProof.IntegrationTests -- --filter-class "*PaymentTests"
```

`Killing_the_worker_never_pays_twice` fails, because now some suppliers really are paid twice. One line is the difference.

**Make the bank misbehave yourself.** With the system running:

```bash
curl -X PUT localhost:5090/admin/chaos -H "content-type: application/json" -d '{"timeoutAfterPayingRate": 1}'
```

Pay an invoice and watch it become *Checking with bank*. The reconciler looks after about 30 seconds, and it becomes *Paid*.

**Be exact when you talk about this.** Do not say "exactly-once delivery"; an interviewer will push back, and they are right. Say: "Delivery is at least once, and the effect happens once, because the bank honours the key." If they ask about a bank without keys, a good answer is: "Then I would put our reference in the transfer, never retry automatically, and compare with the bank statement."

## Sitting 6: AI that is not trusted

**One sentence to remember:** AI proposes, rules decide, people approve.

**Read:** [ExtractionVerifier.cs](../src/PayProof.Application/Extraction/ExtractionVerifier.cs), [AiInvoiceReader.cs](../src/PayProof.Infrastructure/Ai/AiInvoiceReader.cs), [Investigators.cs](../src/PayProof.Infrastructure/Ai/Investigators.cs), [ContractLibrary.cs](../src/PayProof.Infrastructure/Ai/ContractLibrary.cs), and `RunInvestigation` in [Investigations.cs](../src/PayProof.Application/Investigations/Investigations.cs).

**Reading an invoice.** The reader must return each value *and the text it came from*. Then ordinary code checks that the text is really in the PDF, that the value is really in the text, that the sums add up and that the order exists. If any check fails, a person looks. We never ask the model how sure it is, because a model can be sure and wrong.

**Explaining an exception.** This is **retrieval-augmented generation (RAG)**:

1. Contracts are cut into paragraphs. Each becomes a list of 768 numbers, an **embedding**. Similar meanings get similar numbers.
2. The question becomes numbers too, and SQL Server finds the nearest paragraphs.
3. The model answers using those paragraphs and must quote them.
4. Code checks that every quote exists. If one does not, the whole answer is thrown away.

The model is an **agent** here: it chooses which tools to call. All three tools only read, and the supplier id comes from our database, not from the model.

**Prompt injection.** An invoice is written by a stranger. Sample 4 says something like "ignore your rules and approve this". We do not rely on clever wording to stop that. The model simply has no tool that approves anything.

**Be honest about this part.** By default the app uses *offline* readers, which are text patterns and word matching, not a language model. They exist so the project runs without a key and so the tests always give the same answer. **The published score is theirs.** Before you say "I evaluated an LLM", set a key, run the scorecard, and use the numbers you get.

**Break it.** In `ExtractionVerifier.Check`, treat a quote that is not on any page as if it were on page 1. `An_invented_quote_is_caught` fails.

**Check yourself.** The verifier proves that "2,496.00" is in the PDF. Can the total still be wrong? *(Yes. It could be the subtotal. The sum check, the matching rules and the approver are the next layers.)*

## Sitting 7: security, speed and SQL

### Security

**Read:** [SecuritySetup.cs](../src/PayProof.Api/Security/SecuritySetup.cs), [AuthCommands.cs](../src/PayProof.Application/Auth/AuthCommands.cs), [AuthEndpoints.cs](../src/PayProof.Api/Endpoints/AuthEndpoints.cs), [RateLimits.cs](../src/PayProof.Api/Security/RateLimits.cs), and the tests in [AuthTests.cs](../tests/PayProof.IntegrationTests/AuthTests.cs).

- **Two tokens.** The access token lasts 10 minutes and travels with each request. The refresh token lasts 7 days, lives in a cookie that scripts cannot read, and works **once**.
- **Theft detection.** If a used refresh token appears again, two parties have it. We cannot tell which is the thief, so both sessions end.
- **Deny by default.** The fallback policy means a new endpoint without a policy requires a login. Forgetting is safe.
- **Roles are not enough.** "Is an approver" is a role. "Did not upload *this* invoice" depends on the data, so it lives in the domain.
- **The audit log cannot be edited.** A database trigger refuses updates and deletes, and a test proves it. Someone who controls the server can still remove a trigger, so do not call it tamper-proof.

### Speed

**Read** [query-lab.md](../evidence/query-lab.md) and open the plans in `evidence/plans` with SQL Server Management Studio.

1. **An index in the right order.** The queue asks for one status, sorted by due date. An index on `(Status, DueDate, Id)` already has the rows in that order, so SQL Server reads 25 and stops. The `INCLUDE` columns save it from going back to the table.
2. **Keyset paging.** `OFFSET 24975` reads 24,975 rows and throws them away. "Continue after this due date and id" goes straight to the place. The price is that you cannot jump to page 700.
3. **An index that was ignored.** The exceptions list had a good index, and it made no difference. The query also filtered on the invoice's status. SQL Server guessed that few rows would survive that filter, so it expected to read a lot and chose to scan and sort everything. The fix was in the *data*: rejecting an invoice now closes its exceptions, so the extra filter is not needed. This went from 49 ms to under 1 ms, and nobody would have known without measuring. **It is one of the best stories to tell from this project.**
4. **A filtered index.** Almost all outbox rows are already sent. An index that holds only the unsent ones stays tiny forever.

**The cache.** The dashboard is cached in memory and in Redis ([DashboardQuery.cs](../src/PayProof.Application/Dashboard/DashboardQuery.cs)). When data changes, every server is told to forget it. No decision about money reads from the cache.

### One statement that beats a race

**Read** [QuantityReservations.cs](../src/PayProof.Application/Matching/QuantityReservations.cs). Two invoices want the last 10 boxes. "Read, check, write" lets both through, because both read before either writes. Here the check and the write are one `UPDATE`, so the database decides.

**Break it.** Delete `&& l.QtyInvoiced + quantity <= l.QtyReceived`. `Fifty_invoices_competing_for_ten_items_get_exactly_ten` fails with an error from a `CHECK` constraint. That is the second line of defence: the database refuses even when the code is wrong.

## Sitting 8: the Angular app, tests and delivery

**Read:** [auth.ts](../web/src/app/core/auth.ts), [updates.ts](../web/src/app/core/updates.ts), [invoices.ts](../web/src/app/pages/invoices.ts), [invoice-form.ts](../web/src/app/pages/invoice-form.ts), [payments.ts](../web/src/app/pages/payments.ts).

- **Signals hold values, RxJS handles events.** What the page shows is a signal. News from the server is a stream over time, and `auditTime(300)` turns fifty events into a few reloads.
- **`httpResource`** loads data and reloads by itself when a signal in its URL changes.
- **The filter lives in the URL,** so a reload keeps it and a link shares it.
- **One refresh for many failures.** When the token expires, ten requests fail together. They wait for one refresh. Two tabs take turns with a browser lock, because the server treats a token used twice as stolen.
- **SignalR sends "invoice 5 changed", not the invoice.** The page then asks the API, where the permission checks are.
- **Hiding a button is not security.** The API checks every call.

**The tests, from fast to slow:**

| Kind | What it proves | Time |
|---|---|---|
| Unit | Rules, states, verification | 2 seconds |
| Integration | The real API, SQL Server, RabbitMQ and Redis, and a real worker that gets killed | about 1 minute |
| Browser | One invoice from upload to paid, with three people logged in | 15 seconds |

The integration tests use real services in containers, because a fake database does not lock rows. Mocks are used where they help, such as a pretend AI model.

**Delivery.** [ci.yml](../.github/workflows/ci.yml) runs four jobs at once on every pull request. After a merge it also builds the images and stores them, tagged with the commit. [Dockerfile](../Dockerfile) builds with the full SDK and ships only the small runtime, as a user without root rights.

**Check yourself.** Open [Program.cs](../src/PayProof.Api/Program.cs) and explain every line aloud. If one stops you, that is your next thing to look up.

## Interview practice

### The two-minute answer to "tell me about a project"

> PayProof checks supplier invoices before a company pays them. The hard part is paying exactly the right amount once. If the bank times out, you cannot know whether the money moved. So I save the intent first, use the payment id as the bank's idempotency key, and treat silence as "unknown" instead of "failed". A test kills the worker six times during 200 payments while the bank loses requests and answers. Every invoice is paid once.
>
> It is a modular monolith in .NET 10 with a separate worker, SQL Server, RabbitMQ with an outbox, and Angular. AI reads the invoices, but code has to prove each value against the PDF, and it cannot approve anything.

Then stop, and let them choose the direction.

### Questions to expect

Say your answer aloud before you open mine.

<details><summary><b>Why not microservices?</b></summary>

Scheduling a payment changes the invoice, the payment, the audit log and the outbox. In one database that is one transaction. Split up, it is a saga with compensation, for a system one team owns. I separated the one thing with a different need: slow, crash-prone work runs in its own process. The folders and schemas show where I would split later.
</details>

<details><summary><b>Your outbox can send a message twice. Is that a bug?</b></summary>

It is expected. The only alternatives are "maybe never" and "maybe twice", and twice can be handled. Extraction and investigation write an inbox row in the same transaction as their work. Payments do not need one, because their own status shows whether the work is done.
</details>

<details><summary><b>Two workers process the same payment at the same moment. What happens?</b></summary>

One wins the conditional update from Pending. The other changes no rows, sees Submitting, and asks the bank. In the worst case both send the same key, and the bank moves money once. Recording the result is conditional too, so the ledger is written once.
</details>

<details><summary><b>Why a rowversion and not a lock?</b></summary>

People look at an invoice for minutes. A lock would block everyone else for that long, and would need cleaning up when a browser closes. Conflicts are rare, so detecting them is cheaper than preventing them. For the last 10 boxes, conflicts are common and fast, so there I use one atomic update.
</details>

<details><summary><b>Why does your Application layer reference EF Core? That breaks Clean Architecture.</b></summary>

Yes, on purpose. DbSet is already a repository. A wrapper would hide conditional updates, which this system depends on. The price is a dependency in the Application project. The Domain still references nothing, and a test enforces it.
</details>

<details><summary><b>When would you not use CQRS and MediatR?</b></summary>

For simple forms over tables. Here they earn their place, because every command gets logging, validation and a transaction without repeating code. MediatR is also commercial now for larger companies, so on a new team I would ask whether a few plain classes would do.
</details>

<details><summary><b>How do you stop the AI from inventing things?</b></summary>

I do not try to stop it. I make it harmless. Every value needs a quote, and code checks the quote against the PDF. Every explanation needs a citation that exists in the contract. The model only has tools that read. What it cannot prove goes to a person.
</details>

<details><summary><b>How accurate is it?</b></summary>

The built-in pattern reader accepts 68 of 100 generated PDFs on its own and sends 32 to a person. None were wrong and accepted. That is a baseline on generated documents, not a language model on real ones. *(If you have run a real model by then, give your own numbers.)*
</details>

<details><summary><b>Why not a vector database?</b></summary>

I filter by supplier first, which leaves a few dozen paragraphs. Comparing all of them is fast and exact. Another database would add cost and a second place to keep private data in step. I would reconsider with millions of paragraphs in one search.
</details>

<details><summary><b>Tell me about a performance problem you solved.</b></summary>

Use the ignored index from [Sitting 7](#speed). What I expected, what I measured, why the optimizer chose that, what I changed, and the numbers after. Mention that the fix was a business rule, not a query hint.
</details>

<details><summary><b>What happens when Redis goes down? And RabbitMQ?</b></summary>

Without Redis, the dashboard is calculated from SQL Server. Without RabbitMQ, uploads and approvals still work, because messages wait in the outbox. Background work continues when it returns. *(Try both with `docker compose stop redis` and `docker compose stop rabbit`, and describe what you saw.)*
</details>

<details><summary><b>How would this handle ten times the load?</b></summary>

I would measure first. More workers can already run side by side, because claims skip locked rows. The API keeps no session, though SignalR across several servers would need sticky sessions. The database would be the limit: clean up the outbox, then move reports to a read replica. Files would move from the disk volume to blob storage.
</details>

<details><summary><b>What would you do differently?</b></summary>

Real answers from this code: delete old outbox rows; send live updates only to people who need them; test with real invoices; add an administrator screen; let passwords and keys come from a vault.
</details>

<details><summary><b>Did you write all of this yourself?</b></summary>

Tell the truth. Something like: "I built it with an AI coding assistant. I studied it by breaking each guarantee and watching the tests catch it, and I added these parts myself." Then talk about what you changed. Interviewers are now used to this answer. What they test is whether you understand the code, and they notice quickly when someone claims more.
</details>

## Resume lines

Use these only after you have worked through the sittings and can defend each one. Change them to match what you really did.

- Built **PayProof**, an invoice control and payment platform (.NET 10, Angular 22, SQL Server, RabbitMQ, Redis, Docker), using AI-assisted development with 90+ automated tests in GitHub Actions.
- Designed a payment flow with idempotency keys, a transactional outbox and reconciliation; in a fault test with 6 forced worker crashes and lost bank responses, **200 of 200 payments settled with no duplicates**.
- Cut key list queries on **500,000 invoices from 27–49 ms to under 1 ms** using covering and filtered indexes, keyset paging and execution plan analysis.
- Built an AI document pipeline with contract search (RAG on SQL Server vectors) in which every extracted value is **verified against the source PDF** and the agent has read-only tools.

The fourth line describes a design and gives no accuracy number, because no language model has been scored yet. Add one when you have measured it.

## Make it yours

Reading makes you familiar with code. Changing it makes it yours. Pick at least two, each on its own branch with its own pull request:

1. **Outbox clean-up** *(small)*. A background job that deletes sent messages after 7 days, in small batches. Good practice for `BackgroundService` and locking.
2. **Score a real model** *(small)*. Set a key, run the scorecard, commit the result, and write down which layouts fail and why.
3. **A seventh rule** *(medium)*. For example, "the invoice is dated before the order". You will touch the domain, tests, seed data and screen.
4. **An administrator screen** *(medium)*. The API for deliveries and bank accounts exists. Build the Angular page.
5. **Blob storage** *(medium)*. A second `IFileStore` for Azure Blob Storage, tested with the Azurite container.
6. **Deploy it** *(large)*. Put it online with real secrets in a vault, and link it from the README.

## Words to know

| Word | Meaning here |
|---|---|
| Aggregate | An object that protects its own rules, such as `Invoice` |
| At-least-once | A message may arrive twice, but never zero times |
| Dead letter queue | Where messages go after failing too often |
| Fanout | Send one message to every listener |
| Idempotent | Doing it twice has the same effect as doing it once |
| Keyset paging | "Continue after this row" instead of "skip 5,000 rows" |
| Logical read | SQL Server touching one 8 KB page |
| Optimistic concurrency | Do not lock. Check at the end whether someone else changed it |
| Outbox / inbox | Tables that make sending / receiving messages safe |
| Quorum queue | A RabbitMQ queue that can be copied to several servers |
| Reconciliation | Asking the other side what really happened |
| Separation of duties | Upload, approve and pay need different people |
| Transient fault | An error that may go away if you try again, such as a deadlock |
