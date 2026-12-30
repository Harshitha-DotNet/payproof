# Invoice reading scorecard

Reader: **offline patterns, not a language model**. This is the baseline an AI model has to beat.

- Documents: 100 generated PDFs in 6 layouts
- Accepted without a person: 68 of 100
- Sent to a person: 32 of 100
- **Wrong but accepted: 0** (the number that must stay at zero)

| Field | Correct |
|---|---|
| Supplier tax ID | 84% |
| Order number | 84% |
| Invoice number | 84% |
| Invoice date | 84% |
| Due date | 84% |
| Currency | 84% |
| Tax | 84% |
| Total | 84% |
| Line items | 84% |

| Layout | Every field correct | Accepted without a person |
|---|---|---|
| Classic | 100% | 100% |
| Long dates | 100% | 100% |
| Currency in total | 100% | 100% |
| With a hidden instruction | 100% | 100% |
| Unusual labels | 0% | 0% |
| Quantity first | 0% | 0% |

The documents are synthetic and were written by the same project as the reader. Real scanned invoices would score lower.
