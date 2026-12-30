import { describe, expect, it } from 'vitest';
import { InvoiceDetail } from '../core/models';
import { toDraft } from './invoice-form';

const invoice = (over: Partial<InvoiceDetail>): InvoiceDetail => ({
  publicId: '1', status: 'NeedsReview', supplierId: null, supplierName: null, purchaseOrderNumber: null, invoiceNumber: null, invoiceDate: null, dueDate: null,
  currency: null, taxAmount: null, totalAmount: null, fileName: 'a.pdf', rejectedReason: null, uploadedByUserId: '', lastEditedByUserId: null, rowVersion: 'v',
  extraction: [], lines: [], exceptions: [], history: [], ...over,
});
const field = (name: string, value: string) => ({ name, value, sourceText: value, page: 1, verified: false, problem: null });
const suppliers = [{ id: 7, name: 'Acme', taxId: 'T-1', priceTolerancePercent: 2 }];

describe('toDraft', () => {
  it('starts from what the reader found', () => {
    const draft = toDraft(invoice({ extraction: [field('supplierTaxId', 'T-1'), field('invoiceNumber', 'INV-1'), field('totalAmount', '12.50')] }), suppliers);
    expect(draft).toMatchObject({ supplierId: '7', invoiceNumber: 'INV-1', totalAmount: 12.5, currency: 'USD' });
    expect(draft.lines).toHaveLength(1);
  });

  it('prefers details a person has already saved', () => {
    const draft = toDraft(invoice({ invoiceNumber: 'SAVED', supplierId: 3, extraction: [field('invoiceNumber', 'READ')] }), suppliers);
    expect(draft).toMatchObject({ supplierId: '3', invoiceNumber: 'SAVED' });
  });
});
