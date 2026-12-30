import { DatePipe, DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, computed, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Dashboard } from '../core/models';
import { Updates } from '../core/updates';
import { Status, label } from '../shared/status';

@Component({
  selector: 'app-overview',
  imports: [RouterLink, DecimalPipe, DatePipe, Status],
  template: `
    <div class="page-head"><h1>Overview</h1>
      @if (data.hasValue()) { <span class="muted">Calculated at {{ data.value().calculatedAt | date: 'HH:mm:ss' }}</span> }
    </div>
    @if (data.error()) { <p class="notice" role="alert">The overview could not be loaded.</p> }
    @if (data.hasValue()) {
      <div class="grid">
        <section class="sheet flush" aria-labelledby="stages">
          <h2 id="stages">Where invoices are</h2>
          <table>
            <thead><tr><th>Stage</th><th class="num">Invoices</th><th class="num">Amount</th></tr></thead>
            <tbody>
              @for (t of data.value().totals; track t.status + t.currency) {
                <tr>
                  <td><a routerLink="/invoices" [queryParams]="{ status: t.status }"><app-status [code]="t.status" /></a></td>
                  <td class="num">{{ t.count }}</td>
                  <td class="num">{{ t.currency ? (t.amount | number: '1.2-2') + ' ' + t.currency : 'not read yet' }}</td>
                </tr>
              } @empty { <tr><td colspan="3" class="empty">No invoices yet. A clerk can upload the first one.</td></tr> }
            </tbody>
          </table>
        </section>
        <section class="sheet" aria-labelledby="risk">
          <h2 id="risk">Money at risk in open exceptions</h2>
          @for (r of bars(); track r.key) {
            <a class="bar" routerLink="/exceptions" [queryParams]="{ rule: r.ruleCode }">
              <span class="bar-label">{{ r.name }} <span class="muted">({{ r.count }})</span></span>
              <span class="num">{{ r.amount | number: '1.2-2' }} {{ r.currency }}</span>
              <span class="track"><span [style.width.%]="r.width"></span></span>
            </a>
          } @empty { <p class="empty">Nothing is waiting for a decision.</p> }
        </section>
      </div>
    }
  `,
  styles: `
    .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 26rem), 1fr)); gap: 1.25rem; align-items: start; }
    .flush h2 { padding: 1.25rem 1.25rem 0; }
    td a { text-decoration: none; }
    .bar { display: grid; grid-template-columns: 1fr auto; gap: 0.25rem 1rem; padding: 0.6rem 0; color: inherit; text-decoration: none; }
    .bar:hover .bar-label { text-decoration: underline; }
    .track { grid-column: 1 / -1; background: var(--desk); height: 0.6rem; border-radius: 3px; overflow: hidden; }
    .track span { display: block; height: 100%; background: #c77a12; }
  `,
})
export class OverviewPage {
  protected readonly data = httpResource<Dashboard>(() => '/api/v1/dashboard/summary');
  protected readonly bars = computed(() => {
    const risks = this.data.hasValue() ? this.data.value().risks : [];
    const largest = Math.max(...risks.map((r) => r.amount), 1);
    return risks.map((r) => ({ ...r, key: r.ruleCode + r.currency, name: label(r.ruleCode), width: Math.max((100 * r.amount) / largest, 1) }));
  });

  constructor() { inject(Updates).watch('invoices', () => this.data.reload()); }
}
