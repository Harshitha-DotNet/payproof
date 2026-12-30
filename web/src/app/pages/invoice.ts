import { DatePipe, DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { Api, explain } from '../core/api';
import { Auth } from '../core/auth';
import { InvoiceDetail, InvoiceFields } from '../core/models';
import { Updates } from '../core/updates';
import { ExceptionCard } from '../shared/exception-card';
import { Status, label } from '../shared/status';
import { InvoiceForm } from './invoice-form';

@Component({
  selector: 'app-invoice',
  imports: [DecimalPipe, DatePipe, Status, ExceptionCard, InvoiceForm],
  template: `
    @if (invoice.error()) { <p class="notice" role="alert">This invoice could not be loaded.</p> }
    @if (current(); as i) {
      <div class="page-head">
        <div class="row"><h1>{{ i.invoiceNumber ?? i.fileName }}</h1><app-status [code]="i.status" /></div>
        <div class="row">
          @if (auth.has('Clerk') && (i.status === 'Exception' || i.status === 'Matched')) {
            <button class="quiet" [disabled]="busy()" (click)="matchAgain(i)">Match again</button>
          }
          @if (auth.has('Clerk') && i.status === 'Exception' && !editing()) { <button class="quiet" (click)="editing.set(true)">Correct the details</button> }
          @if (auth.has('Approver') && i.status === 'Matched') {
            <button [disabled]="busy()" (click)="approve(i)">Approve</button>
          }
          @if (auth.has('Approver') && i.status === 'Approved') {
            <button class="quiet" [disabled]="busy()" (click)="approve(i)">Confirm approval again</button>
          }
        </div>
      </div>
      @if (problem()) { <p class="notice" role="alert">{{ problem() }}</p> }
      @if (i.rejectedReason) { <p class="notice">Rejected: {{ i.rejectedReason }}</p> }

      <div class="split">
        <div class="stack">
          @if (showForm()) {
            <section class="sheet">
              <h2>Check the details against the document</h2>
              @if (i.status === 'NeedsReview' && problems().length) {
                <ul class="problems">@for (f of problems(); track f.name) { <li><strong>{{ fieldName(f.name) }}</strong> {{ f.problem }}</li> }</ul>
              }
              <app-invoice-form [invoice]="i" [busy]="busy()" (save)="save(i, $event)" />
            </section>
          } @else {
            <section class="sheet">
              <dl>
                <div><dt>Supplier</dt><dd>{{ i.supplierName ?? 'Not known yet' }}</dd></div>
                <div><dt>Purchase order</dt><dd>{{ i.purchaseOrderNumber ?? 'Not known yet' }}</dd></div>
                <div><dt>Invoice date</dt><dd>{{ i.invoiceDate | date: 'd MMM y' }}</dd></div>
                <div><dt>Due</dt><dd>{{ i.dueDate | date: 'd MMM y' }}</dd></div>
              </dl>
              @if (i.lines.length) {
                <table>
                  <thead><tr><th>Item</th><th class="num">Quantity</th><th class="num">Price</th><th class="num">Amount</th></tr></thead>
                  <tbody>
                    @for (l of i.lines; track $index) {
                      <tr><td>{{ l.sku }}<br /><span class="muted">{{ l.description }}</span></td><td class="num">{{ l.quantity | number: '1.0-2' }}</td>
                        <td class="num">{{ l.unitPrice | number: '1.2-4' }}</td><td class="num">{{ l.quantity * l.unitPrice | number: '1.2-2' }}</td></tr>
                    }
                    <tr><td colspan="3">Tax</td><td class="num">{{ i.taxAmount | number: '1.2-2' }}</td></tr>
                    <tr class="total"><td colspan="3">Total</td><td class="num">{{ i.totalAmount | number: '1.2-2' }} {{ i.currency }}</td></tr>
                  </tbody>
                </table>
              }
            </section>
          }

          @for (e of i.exceptions; track e.id) { <app-exception-card [exception]="e" [currency]="i.currency ?? ''" (changed)="invoice.reload()" /> }

          @if (auth.has('Approver') && canReject(i)) {
            <section class="sheet">
              <h2>Reject this invoice</h2>
              <label>Reason <textarea rows="2" #reason (input)="reasonText.set(reason.value)"></textarea></label>
              <div class="row" style="margin-top: 0.75rem"><button class="danger" [disabled]="busy() || reasonText().trim().length < 5"
                (click)="reject(i)">Reject invoice</button></div>
            </section>
          }

          <section class="sheet">
            <h2>History</h2>
            <ol class="history">
              @for (h of i.history; track $index) {
                <li><span class="muted">{{ h.at | date: 'd MMM, HH:mm:ss' }}</span><span><strong>{{ action(h.action) }}</strong> by {{ h.actor }}<br /><span class="muted">{{ h.detail }}</span></span></li>
              }
            </ol>
          </section>
        </div>
        <div class="paper">
          @if (file(); as src) { <iframe [src]="src" title="The uploaded invoice"></iframe> } @else { <p class="empty">Loading the document</p> }
        </div>
      </div>
    }
  `,
  styles: `
    .split { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 1.25rem; align-items: start; }
    .paper { position: sticky; top: 1rem; background: #fff; border: 1px solid var(--line); border-radius: 8px; overflow: hidden; }
    iframe { width: 100%; height: calc(100vh - 3rem); min-height: 30rem; border: 0; display: block; }
    dl { display: grid; grid-template-columns: 1fr 1fr; gap: 0.75rem; margin: 0 0 1rem; }
    dt { color: var(--muted); font-size: 0.85rem; } dd { margin: 0; font-weight: 600; }
    th:first-child, td:first-child { padding-left: 0; } th:last-child, td:last-child { padding-right: 0; }
    .total td { font-weight: 700; }
    .problems { margin: 0 0 1rem; padding: 0.7rem 0.9rem 0.7rem 2rem; background: var(--amber-soft); color: var(--amber); border-radius: 6px; }
    .history { list-style: none; margin: 0; padding: 0; display: grid; gap: 0.75rem; }
    .history li { display: grid; grid-template-columns: 8.5rem 1fr; gap: 0.75rem; }
    @media (max-width: 900px) { .split { grid-template-columns: 1fr; } .paper { position: static; } iframe { height: 70vh; } }
  `,
})
export class InvoicePage {
  protected readonly auth = inject(Auth);
  private readonly api = inject(Api);
  private readonly sanitizer = inject(DomSanitizer);

  readonly id = input.required<string>(); // from the URL
  protected readonly invoice = httpResource<InvoiceDetail>(() => `/api/v1/invoices/${this.id()}`);
  protected readonly current = computed(() => (this.invoice.hasValue() ? this.invoice.value() : null));
  protected readonly busy = signal(false);
  protected readonly editing = signal(false);
  protected readonly problem = signal('');
  protected readonly reasonText = signal('');
  protected readonly file = signal<SafeResourceUrl | null>(null);
  protected readonly problems = computed(() => this.current()?.extraction.filter((f) => !f.verified) ?? []);
  protected readonly showForm = computed(() => this.auth.has('Clerk') && (this.current()?.status === 'NeedsReview' || (this.editing() && this.current()?.status === 'Exception')));

  constructor() {
    inject(Updates).watch('invoices', () => { if (!this.editing()) this.invoice.reload(); }, this.id);

    // The PDF needs the access token, which an iframe cannot send. So we download it and show the local copy.
    effect((onCleanup) => {
      let url = '';
      let left = false;
      onCleanup(() => { left = true; if (url) URL.revokeObjectURL(url); });
      this.file.set(null);
      this.api.invoiceFile(this.id()).then((blob) => {
        if (left) return;
        url = URL.createObjectURL(new Blob([blob], { type: 'application/pdf' }));
        this.file.set(this.sanitizer.bypassSecurityTrustResourceUrl(url + '#navpanes=0&view=FitH')); // safe: we made this blob URL ourselves
      }).catch(() => this.problem.set('The document could not be loaded.'));
    });
  }

  protected canReject(i: InvoiceDetail) { return ['NeedsReview', 'Exception', 'Matched'].includes(i.status); }
  protected fieldName(name: string) { const text = name.replace(/([A-Z])/g, ' $1').toLowerCase(); return text[0].toUpperCase() + text.slice(1) + ':'; }
  protected action(code: string) { const text = label(code).replaceAll('_', ' ').toLowerCase(); return text[0].toUpperCase() + text.slice(1); }

  protected matchAgain(i: InvoiceDetail) { return this.run(() => this.api.matchAgain(i.publicId)); }
  protected approve(i: InvoiceDetail) { return this.run(() => this.api.approve(i.publicId, i.rowVersion)); }
  protected reject(i: InvoiceDetail) { return this.run(() => this.api.reject(i.publicId, i.rowVersion, this.reasonText())); }

  protected save(i: InvoiceDetail, fields: InvoiceFields) {
    void this.run(async () => { await this.api.correct(i.publicId, i.rowVersion, fields); this.editing.set(false); });
  }

  private async run(action: () => Promise<unknown>) {
    this.busy.set(true);
    this.problem.set('');
    try { await action(); } catch (error) { this.problem.set(explain(error)); }
    finally { this.busy.set(false); this.invoice.reload(); } // after a failure too: the usual cause is that someone else changed it
  }
}
