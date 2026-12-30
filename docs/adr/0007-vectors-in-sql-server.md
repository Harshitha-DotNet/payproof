# 7. Contract search in SQL Server, without a vector index

**Decision.** Contract paragraphs and their vectors are stored in a `vector(768)` column. A search filters by supplier first, then compares every remaining paragraph exactly.

**Why.** One supplier has a few dozen paragraphs, so an exact comparison is fast and never misses. A separate vector database would be one more system to run, secure and keep in step. The supplier filter is also a privacy rule: one supplier's terms must never appear in another's case.

**What it costs.** Searching across millions of paragraphs would need an approximate index or another product. Vectors from different models cannot be mixed, so changing the embedding model means creating all vectors again.
