# 1. One codebase and one database, two processes

**Decision.** PayProof is a modular monolith. The API and the worker are separate processes built from the same projects, and they share one SQL Server database. Each part of the business has its own folder and its own SQL schema.

**Why.** Scheduling a payment changes an invoice, a payment, the audit log and the outbox together. In one database that is one transaction. With microservices it would be a saga with compensating steps, which is more code and more ways to be wrong about money. The worker is separate because PDF, AI and bank calls are slow, and a crash there must not take the website down.

**What it costs.** Every part is released together, and a careless query can reach across schemas. If one part ever needs its own team or its own scale, its folder and schema are the line to cut along.
