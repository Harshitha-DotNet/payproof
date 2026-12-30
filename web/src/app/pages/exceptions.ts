import { DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { OpenException } from '../core/models';
import { Updates } from '../core/updates';
import { Status, label } from '../shared/status';

@Component({
  selector: 'app-exceptions',
  imports: [RouterLink, DecimalPipe, Status],
  template: `
    <div class="page-head"><h1>Exceptions</h1><span class="muted">Largest amount at risk first</span></div>
    <nav class="row filters" aria-label="Filter by rule">
      <a routerLink="/exceptions" [class.on]="!rule()">All</a>
      @for (r of rules; track r) { <a routerLink="/exceptions" [queryParams]="{ rule: r }" [class.on]="rule() === r">{{ label(r) }}</a> }
    </nav>
    <div class="sheet flush">
      @if (page.error()) { <p class="empty" role="alert">The list could not be loaded. Reload the page to try again.</p> }
      @if (page.hasValue()) {
        <table>
          <thead><tr><th>Invoice</th><th>Supplier</th><th>Rule</th><th>Expected</th><th>Found</th><th class="num">At risk</th></tr></thead>
          <tbody>
            @for (e of page.value().items; track e.id) {
              <tr>
                <td><a [routerLink]="['/invoices', e.invoiceId]">{{ e.invoiceNumber }}</a></td><td>{{ e.supplierName }}</td>
                <td><app-status [code]="e.ruleCode" /></td><td>{{ e.expected }}</td><td>{{ e.actual }}</td>
                <td class="num">{{ e.amountAtRisk | number: '1.2-2' }} {{ e.currency }}</td>
              </tr>
            } @empty { <tr><td colspan="6" class="empty">Nothing is waiting for a decision.</td></tr> }
          </tbody>
        </table>
      }
    </div>
  `,
  styles: `
    .filters { margin-bottom: 0.75rem; gap: 0.25rem; }
    .filters a { padding: 0.35rem 0.7rem; border-radius: 6px; text-decoration: none; color: var(--muted); }
    .filters a.on { background: #fff; color: var(--green); font-weight: 600; box-shadow: 0 0 0 1px var(--line); }
  `,
})
export class ExceptionsPage {
  readonly rule = input<string>();
  protected readonly label = label;
  protected readonly rules = ['PRICE', 'QUANTITY', 'DUPLICATE', 'BANK_CHANGE', 'UNORDERED_ITEM', 'ARITHMETIC'];
  protected readonly page = httpResource<{ items: OpenException[] }>(() => ({
    url: '/api/v1/exceptions', params: { limit: 100, ...(this.rule() ? { rule: this.rule()! } : {}) },
  }));

  constructor() { inject(Updates).watch('invoices', () => this.page.reload()); }
}
