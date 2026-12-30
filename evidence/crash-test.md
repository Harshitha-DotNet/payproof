# Crash test result

| Measure | Value |
|---|---|
| Payments in the run | 200 |
| Worker processes killed with SIGKILL | 6 |
| Half-finished payments found right after each kill, added up | 57 |
| Bank requests lost before the bank saw them | about 10% |
| Bank answers lost after the money moved | about 10% |
| Payment requests the bank received | 232 |
| Invoices paid | 200 |
| **Invoices paid more than once** | **0** |
| Ledger debits minus credits | 0.00 |

Written by `Killing_the_worker_never_pays_twice` in `tests/PayProof.IntegrationTests/PaymentTests.cs`.
