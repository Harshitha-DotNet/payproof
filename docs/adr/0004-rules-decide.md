# 4. AI proposes, rules decide, people approve

**Decision.** A model may read an invoice and may explain an exception. It cannot match, approve or pay. A value is used only if [ExtractionVerifier](../../src/PayProof.Application/Extraction/ExtractionVerifier.cs) can prove it: the quoted text is in the PDF, the value is in the quote, and the sums add up. The investigator only gets tools that read.

**Why.** A model can be wrong with full confidence, and an invoice is written by an outsider who may put instructions in it. [Sample 4](../../samples/4-hidden-instruction.pdf) does. If the model has no power, there is nothing to steal by tricking it.

**What it costs.** Some correct readings go to a person because they cannot be proved. The checks also cannot catch every error. A real number quoted from the wrong place on the page can pass them, so the matching rules and the approver still matter.
