# 2. Our own outbox and inbox

**Decision.** Messages are saved in SQL Server in the same transaction as the data, then sent to RabbitMQ by [OutboxDispatcher](../../src/PayProof.Infrastructure/Messaging/OutboxDispatcher.cs). Consumers remember what they handled in an inbox table.

**Why.** Saving data and publishing a message are two systems, so a crash between them loses one. The outbox makes them one write. MassTransit offers the same thing, but version 9 is commercial, and the mechanism is about 100 lines worth understanding.

**What it costs.** Delivery is *at least once*, so every handler must be safe to repeat. The dispatcher asks the database four times a second when idle. Sent rows are never deleted yet; a real deployment needs a clean-up job. For a larger team we would weigh a paid or maintained library again.
