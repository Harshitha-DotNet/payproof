# Query lab

Measured on 500,000 invoices in SQL Server 2025, with data already in memory. Each time is the median of 15 runs.
Logical reads are 8 KB pages touched. They are the fairest number to compare, because they do not depend on the computer.
Open the `.sqlplan` files in `evidence/plans` with SSMS or the VS Code mssql extension to see the execution plans.

| Query | Version | Logical reads | Median time |
|---|---|---|---|
| 1. Work queue, first page | Without index | 18,879 | 35.3 ms |
|  | With `IX_Invoices_Queue` | 55 | 0.7 ms |
| 2. Paid invoices, page 1,000 | OFFSET paging | 50,398 | 27.4 ms |
|  | Keyset paging | 78 | 0.9 ms |
| 3. Open exceptions by amount | With a second filter on the invoice status | 1,759 | 49.3 ms |
|  | Without the second filter | 213 | 0.8 ms |
| 4. Unsent outbox messages | Without index | 11,480 | 27.4 ms |
|  | With `IX_Outbox_Unsent` | 62 | 0.6 ms |
