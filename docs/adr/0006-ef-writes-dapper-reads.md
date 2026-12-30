# 6. EF Core for writes, Dapper for lists

**Decision.** Commands load entities with EF Core. The queue, the exceptions, the dashboard and the payment pages use SQL through Dapper. Both use the same tables.

**Why.** Writes need change tracking, row versions and the state machine. Lists need one exact SQL statement that can be put in front of an execution plan. This is CQRS in the small sense: separate code for reading and writing, not separate databases.

**What it costs.** Renaming a column means changing SQL text that the compiler does not check. The integration tests run every query.

**A lesson from measuring.** The exceptions list had the right index and SQL Server ignored it, because an extra filter made it expect few matching rows. See experiment 3 in the [query lab](../../evidence/query-lab.md).
