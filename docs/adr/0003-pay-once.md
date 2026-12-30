# 3. Paying once

**Decision.** The payment id is the bank's idempotency key. We save `Submitting` before calling the bank. No answer means `Unknown`, never `Failed`. Only the bank can turn `Unknown` into a result, and a reconciler keeps asking.

**Why.** No database transaction can include the bank. After a timeout we cannot know whether money moved, and both guesses are expensive: "failed" pays twice, "paid" does not pay the supplier. Asking the bank with the same key is the only safe step.

**What it costs.** A payment can stay `Unknown` while the bank is down. The design relies on the bank honouring the key. This is not "exactly once delivery", which does not exist between two systems. It is at-least-once delivery with an effect that happens once.

**Proof.** [The crash test](../../evidence/crash-test.md).
