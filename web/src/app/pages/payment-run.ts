import { DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { PaymentRunDetail } from '../core/models';
import { Updates } from '../core/updates';
import { Status } from '../shared/status';

@Component({
  selector: 'app-payment-run',
  imports: [DecimalPipe, RouterLink, Status],
  template: `
    @if (detail.error()) { <p class="notice" role="alert">This payment run could not be loaded.</p> }
    @if (detail.hasValue()) {
      @let run = detail.value().run;
      <div class="page-head"><div class="row"><h1>Payment run {{ run.id }}</h1><app-status [code]="run.status" /></div><span class="num">{{ run.totalAmount | number: '1.2-2' }} {{ run.currency }}</span></div>
      <progress [value]="run.settled + run.failed" [max]="run.paymentCount" aria-label="Finished payments"></progress>
      <p class="muted" role="status">{{ run.settled }} of {{ run.paymentCount }} settled{{ run.failed ? ', ' + run.failed + ' declined' : '' }}{{ run.unknown ? ', ' + run.unknown + ' being checked with the bank' : '' }}</p>
      <div class="sheet flush">
        <table>
          <thead><tr><th>Invoice</th><th>Supplier</th><th>Status</th><th>Bank reference</th><th class="num">Amount</th></tr></thead>
          <tbody>
            @for (p of detail.value().payments; track p.id) {
              <tr><td><a [routerLink]="['/invoices', p.invoiceId]">{{ p.invoiceNumber }}</a></td><td>{{ p.supplierName }}</td><td><app-status [code]="p.status" /></td>
                <td>{{ p.bankReference ?? p.failureReason ?? '' }}</td><td class="num">{{ p.amount | number: '1.2-2' }}</td></tr>
            }
          </tbody>
        </table>
      </div>
    }
  `,
  styles: `progress { width: 100%; height: 0.7rem; accent-color: var(--green); }`,
})
export class PaymentRunPage {
  readonly id = input.required<string>();
  protected readonly detail = httpResource<PaymentRunDetail>(() => `/api/v1/payment-runs/${this.id()}`);
  constructor() { inject(Updates).watch('payment-runs', () => this.detail.reload(), this.id); }
}
