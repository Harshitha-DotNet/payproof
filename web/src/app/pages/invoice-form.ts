import { DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, computed, input, linkedSignal, output, signal } from '@angular/core';
import { FormField, applyEach, form, min, pattern, required, submit, validate } from '@angular/forms/signals';
import { InvoiceDetail, InvoiceFields, InvoiceLine, Supplier } from '../core/models';

/** The model behind the form. The supplier is text because a select element only holds text. */
type Draft = Omit<InvoiceFields, 'supplierId'> & { supplierId: string };
const emptyLine = (): InvoiceLine => ({ sku: '', description: '', quantity: 1, unitPrice: 0 });

/** Starts from the invoice, or from what the reader found if nobody has saved details yet. */
export function toDraft(i: InvoiceDetail, suppliers: Supplier[]): Draft {
  const found = (name: string) => i.extraction.find((f) => f.name === name)?.value ?? '';
  const supplierId = i.supplierId ?? suppliers.find((s) => s.taxId === found('supplierTaxId'))?.id;
  return {
    supplierId: supplierId?.toString() ?? '',
    purchaseOrderNumber: i.purchaseOrderNumber ?? found('purchaseOrderNumber'),
    invoiceNumber: i.invoiceNumber ?? found('invoiceNumber'),
    invoiceDate: i.invoiceDate ?? found('invoiceDate'),
    dueDate: i.dueDate ?? found('dueDate'),
    currency: i.currency ?? (found('currency') || 'USD'),
    taxAmount: i.taxAmount ?? (Number(found('taxAmount')) || 0),
    totalAmount: i.totalAmount ?? (Number(found('totalAmount')) || 0),
    lines: i.lines.length ? i.lines.map((l) => ({ ...l })) : [emptyLine()],
  };
}

@Component({
  selector: 'app-invoice-form',
  imports: [FormField, DecimalPipe],
  template: `
    <form (submit)="send($event)" class="stack" novalidate>
      <div class="pair">
        <label>Supplier
          <select [formField]="fields.supplierId"><option value="">Choose a supplier</option>
            @for (s of suppliers.value(); track s.id) { <option [value]="s.id.toString()">{{ s.name }}</option> }
          </select></label>
        <label>Purchase order <input [formField]="fields.purchaseOrderNumber" /></label>
        <label>Invoice number <input [formField]="fields.invoiceNumber" /></label>
        <label>Currency <input [formField]="fields.currency" /></label>
        <label>Invoice date <input type="date" [formField]="fields.invoiceDate" /></label>
        <label>Due date <input type="date" [formField]="fields.dueDate" /></label>
      </div>
      <fieldset>
        <legend>Items</legend>
        @for (line of fields.lines; track line) {
          <div class="line">
            <label>Item code <input [formField]="line.sku" /></label>
            <label>Description <input [formField]="line.description" /></label>
            <label>Quantity <input type="number" step="any" [formField]="line.quantity" /></label>
            <label>Price <input type="number" step="any" [formField]="line.unitPrice" /></label>
            <button type="button" class="quiet" [disabled]="model().lines.length === 1" (click)="removeLine($index)" [attr.aria-label]="'Remove item ' + ($index + 1)">Remove</button>
          </div>
        }
        <button type="button" class="quiet" (click)="addLine()">Add an item</button>
      </fieldset>
      <div class="pair">
        <label>Tax <input type="number" step="any" [formField]="fields.taxAmount" /></label>
        <label>Total <input type="number" step="any" [formField]="fields.totalAmount" /></label>
      </div>
      @if (difference() !== 0) { <p class="muted">Items and tax add up to {{ calculated() | number: '1.2-2' }}, which is {{ difference() | number: '1.2-2' }} different from the total.</p> }
      @if (tried() && fields().invalid()) {
        <ul class="notice" role="alert">@for (e of fields().errorSummary(); track $index) { <li>{{ e.message }}</li> }</ul>
      }
      <div class="row"><button [disabled]="busy()">Save and match</button></div>
    </form>
  `,
  styles: `
    .pair { display: grid; grid-template-columns: repeat(auto-fit, minmax(11rem, 1fr)); gap: 0.9rem; }
    fieldset { border: 0; padding: 0; margin: 0; display: grid; gap: 0.75rem; justify-items: start; min-width: 0; }
    legend { font-weight: 700; margin-bottom: 0.5rem; }
    .line { display: grid; grid-template-columns: 1fr 1.6fr 0.8fr 0.9fr auto; gap: 0.5rem; align-items: end; width: 100%; }
    ul.notice { margin: 0; padding-left: 2rem; }
    @media (max-width: 1100px) { .line { grid-template-columns: 1fr 1fr; padding-bottom: 0.75rem; border-bottom: 1px solid var(--line); } }
  `,
})
export class InvoiceForm {
  readonly invoice = input.required<InvoiceDetail>();
  readonly busy = input(false);
  readonly save = output<InvoiceFields>();

  protected readonly suppliers = httpResource<Supplier[]>(() => '/api/v1/suppliers', { defaultValue: [] });
  // A linkedSignal is a writable copy: it resets only when its source changes. The version is
  // the source, so a background refresh of the same version keeps what the person has typed.
  protected readonly model = linkedSignal<string, Draft>({
    source: computed(() => `${this.invoice().publicId}|${this.invoice().rowVersion}|${this.suppliers.value().length}`),
    computation: () => toDraft(this.invoice(), this.suppliers.value()),
  });
  protected readonly fields = form(this.model, (p) => {
    required(p.supplierId, { message: 'Choose a supplier.' });
    required(p.purchaseOrderNumber, { message: 'Enter the purchase order number.' });
    required(p.invoiceNumber, { message: 'Enter the invoice number.' });
    required(p.invoiceDate, { message: 'Enter the invoice date.' });
    required(p.dueDate, { message: 'Enter the due date.' });
    validate(p.dueDate, ({ value, valueOf }) => (value() && value() < valueOf(p.invoiceDate) ? { kind: 'order', message: 'The due date is before the invoice date.' } : null));
    pattern(p.currency, /^[A-Za-z]{3}$/, { message: 'Use a three-letter currency code, such as USD.' });
    min(p.taxAmount, 0, { message: 'Tax cannot be negative.' });
    min(p.totalAmount, 0.01, { message: 'Enter the total.' });
    applyEach(p.lines, (line) => {
      required(line.sku, { message: 'Every item needs a code.' });
      min(line.quantity, 0.0001, { message: 'Every quantity must be above zero.' });
      min(line.unitPrice, 0, { message: 'A price cannot be negative.' });
    });
  });
  protected readonly tried = signal(false);
  protected readonly calculated = computed(() => cents(this.model().lines.reduce((sum, l) => sum + l.quantity * l.unitPrice, this.model().taxAmount)));
  protected readonly difference = computed(() => cents(this.calculated() - this.model().totalAmount));

  protected addLine() { this.model.update((m) => ({ ...m, lines: [...m.lines, emptyLine()] })); }
  protected removeLine(index: number) { this.model.update((m) => ({ ...m, lines: m.lines.filter((_, i) => i !== index) })); }

  protected async send(event: Event) {
    event.preventDefault();
    this.tried.set(true);
    await submit(this.fields, async () => { this.save.emit({ ...this.model(), supplierId: Number(this.model().supplierId) }); });
  }
}

const cents = (n: number) => Math.round(n * 100) / 100;
