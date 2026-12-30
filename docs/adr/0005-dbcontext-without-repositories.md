# 5. No repositories over EF Core

**Decision.** Command handlers use [`IPayProofDb`](../../src/PayProof.Application/Abstractions), which exposes `DbSet`s. There is no repository or unit-of-work class.

**Why.** `DbSet` is already a repository, and `DbContext` is already a unit of work. A wrapper would hide the features that matter most here, such as conditional `ExecuteUpdate`.

**What it costs.** The Application project references EF Core, which strict Clean Architecture forbids. The Domain project still references nothing, and a [test](../../tests/PayProof.UnitTests) enforces that. Handlers are tested against a real SQL Server instead of mocks, because the locking *is* the behaviour.
