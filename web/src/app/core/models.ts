// The shapes the API returns. They mirror the C# records with the same names.

export type Role = 'Clerk' | 'Approver' | 'Treasury' | 'Auditor' | 'Admin';
export interface User { id: string; email: string; displayName: string; role: Role; approvalLimit: number }
export interface Session { accessToken: string; expiresAt: string; user: User }

export const invoiceStatuses = ['NeedsReview', 'Exception', 'Matched', 'Approved', 'Scheduled', 'Paid', 'Rejected', 'Received', 'Matching'] as const;
export type InvoiceStatus = (typeof invoiceStatuses)[number];

export interface InvoiceListItem {
  publicId: string; status: InvoiceStatus; supplierName: string | null; invoiceNumber: string | null;
  fileName: string; dueDate: string | null; totalAmount: number | null; currency: string | null;
}
export interface Page<T> { items: T[]; nextCursor: string | null }

export interface InvoiceLine { sku: string; description: string; quantity: number; unitPrice: number }
export interface ExtractedField { name: string; value: string | null; sourceText: string | null; page: number | null; verified: boolean; problem: string | null }
export interface InvoiceException {
  id: number; ruleCode: string; expected: string; actual: string; amountAtRisk: number;
  status: 'Open' | 'Accepted'; resolutionReason: string | null; canBeAccepted: boolean;
}
export interface HistoryItem { actor: string; action: string; detail: string; at: string }
export interface InvoiceDetail {
  publicId: string; status: InvoiceStatus; supplierId: number | null; supplierName: string | null; purchaseOrderNumber: string | null;
  invoiceNumber: string | null; invoiceDate: string | null; dueDate: string | null; currency: string | null;
  taxAmount: number | null; totalAmount: number | null; fileName: string; rejectedReason: string | null;
  uploadedByUserId: string; lastEditedByUserId: string | null; rowVersion: string;
  extraction: ExtractedField[]; lines: InvoiceLine[]; exceptions: InvoiceException[]; history: HistoryItem[];
}
export interface InvoiceFields {
  supplierId: number; purchaseOrderNumber: string; invoiceNumber: string; invoiceDate: string; dueDate: string;
  currency: string; taxAmount: number; totalAmount: number; lines: InvoiceLine[];
}

export interface OpenException {
  id: number; invoiceId: string; invoiceNumber: string | null; supplierName: string | null; ruleCode: string;
  expected: string; actual: string; amountAtRisk: number; currency: string | null;
}
export interface Investigation {
  id: number; status: 'Pending' | 'Completed'; producedBy: string | null; wasHelpful: boolean | null;
  finding: { summary: string; suggestedAction: string; insufficientEvidence: boolean; citations: { documentName: string; page: number; quote: string }[] } | null;
}

export interface PayableInvoice { invoiceId: string; invoiceNumber: string; supplierName: string; dueDate: string; amount: number; currency: string }
export interface PaymentRun {
  id: number; createdBy: string; currency: string; totalAmount: number; paymentCount: number; createdAt: string;
  settled: number; failed: number; unknown: number; status: 'InProgress' | 'Completed' | 'CompletedWithFailures';
}
export interface Payment {
  id: string; invoiceId: string; invoiceNumber: string; supplierName: string; amount: number;
  status: 'Pending' | 'Submitting' | 'Unknown' | 'Settled' | 'Failed'; bankReference: string | null; failureReason: string | null;
}
export interface PaymentRunDetail { run: PaymentRun; payments: Payment[] }

export interface Dashboard {
  totals: { status: InvoiceStatus; currency: string | null; count: number; amount: number }[];
  risks: { ruleCode: string; currency: string; count: number; amount: number }[];
  calculatedAt: string;
}
export interface Supplier { id: number; name: string; taxId: string; priceTolerancePercent: number }
