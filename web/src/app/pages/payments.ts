import { DatePipe, DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, explain } from '../core/api';
import { Auth } from '../core/auth';
import { PayableInvoice, PaymentRun } from '../core/models';
import { Updates } from '../core/updates';
import { Status } from '../shared/status';

const inDays = (days: number) => new Date(Date.now() + days * 86_400_000).toISOString().slice(0, 10);

@Component({
  selector: 'app-payments',
  imports: [RouterLink, DecimalPipe, DatePipe, Status],
  template: `
    <div class="page-head"><h1>Payments</h1></div>
    @if (auth.has('Treasury')) {
      <section class="sheet stack new">
        <div class="row filters">
          <label>Due on or before <input type="date" [value]="due()" #date (change)="due.set(date.value)" /></label>
          <label>Currency <select #money (change)="currency.set(money.value)">@for (c of ['USD', 'EUR', 'INR']; track c) { <option [selected]="c === currency()">{{ c }}</option> }</select></label>
        </div>
        @if (payable.hasValue() && payable.value().length) {
          <table>
            <thead><tr><th><span class="visually-hidden">Pay</span></th><th>Invoice</th><th>Supplier</th><th>Due</th><th class="num">Amount</th></tr></thead>
            <tbody>
              @for (i of payable.value(); track i.invoiceId) {
                <tr><td><input type="checkbox" [checked]="chosen().has(i.invoiceId)" (change)="toggle(i.invoiceId)" [attr.aria-label]="'Pay ' + i.invoiceNumber" /></td>
                  <td><a [routerLink]="['/invoices', i.invoiceId]">{{ i.invoiceNumber }}</a></td><td>{{ i.supplierName }}</td><td>{{ i.dueDate | date: 'd MMM y' }}</td>
                  <td class="num">{{ i.amount | number: '1.2-2' }} {{ i.currency }}</td></tr>
              }
            </tbody>
          </table>
        } @else { <p class="empty">No approved invoices are due by this date. Invoices you approved yourself are not listed.</p> }
        @if (problem()) { <p class="notice" role="alert">{{ problem() }}</p> }
        <div class="row"><button [disabled]="busy() || selected().length === 0" (click)="pay()">Pay {{ selected().length }} {{ selected().length === 1 ? 'invoice' : 'invoices' }}, {{ total() | number: '1.2-2' }} {{ currency() }}</button></div>
      </section>
    }
    <section class="sheet flush">
      <h2>Payment runs</h2>
      <table>
        <thead><tr><th>Run</th><th>Released by</th><th>When</th><th>Status</th><th class="num">Settled</th><th class="num">Total</th></tr></thead>
        <tbody>
          @for (r of runs.value(); track r.id) {
            <tr><td><a [routerLink]="['/payments', r.id]">Run {{ r.id }}</a></td><td>{{ r.createdBy }}</td><td>{{ r.createdAt | date: 'd MMM y, HH:mm' }}</td>
              <td><app-status [code]="r.status" /></td><td class="num">{{ r.settled }} of {{ r.paymentCount }}</td><td class="num">{{ r.totalAmount | number: '1.2-2' }} {{ r.currency }}</td></tr>
          } @empty { <tr><td colspan="6" class="empty">No payments have been released yet.</td></tr> }
        </tbody>
      </table>
    </section>
  `,
  styles: `.new { margin-bottom: 1.25rem; } .filters label { width: 12rem; } .flush h2 { padding: 1.25rem 1.25rem 0; } td:first-child { white-space: nowrap; }`,
})
export class PaymentsPage {
  protected readonly auth = inject(Auth);
  private readonly api = inject(Api);
  private readonly router = inject(Router);

  protected readonly due = signal(inDays(30));
  protected readonly currency = signal('USD');
  protected readonly chosen = signal<ReadonlySet<string>>(new Set());
  protected readonly busy = signal(false);
  protected readonly problem = signal('');
  // Returning undefined means "do not ask": an auditor may not see this list.
  protected readonly payable = httpResource<PayableInvoice[]>(() =>
    this.auth.has('Treasury') ? { url: '/api/v1/payment-runs/payable', params: { dueOnOrBefore: this.due(), currency: this.currency() } } : undefined);
  protected readonly runs = httpResource<PaymentRun[]>(() => '/api/v1/payment-runs', { defaultValue: [] });
  protected readonly selected = computed(() => (this.payable.hasValue() ? this.payable.value().filter((i) => this.chosen().has(i.invoiceId)) : []));
  // Add up in cents. In JavaScript 0.1 + 0.2 is not 0.3, and the server compares the total exactly.
  protected readonly total = computed(() => this.selected().reduce((sum, i) => sum + Math.round(i.amount * 100), 0) / 100);

  // One key per selection. Pressing Pay again after a lost connection repeats the SAME request, so it cannot pay twice.
  private idempotencyKey = crypto.randomUUID();

  constructor() {
    const updates = inject(Updates);
    updates.watch('payment-runs', () => this.runs.reload());
    updates.watch('invoices', () => this.payable.reload());
    effect(() => { this.selected(); untracked(() => (this.idempotencyKey = crypto.randomUUID())); });
  }

  protected toggle(id: string) {
    this.chosen.update((old) => { const next = new Set(old); if (!next.delete(id)) next.add(id); return next; });
  }

  protected async pay() {
    this.busy.set(true);
    this.problem.set('');
    try {
      const { runId } = await this.api.pay(this.selected().map((i) => i.invoiceId), this.total(), this.idempotencyKey);
      await this.router.navigate(['/payments', runId]);
    } catch (error) { this.problem.set(explain(error)); } finally { this.busy.set(false); }
  }
}
