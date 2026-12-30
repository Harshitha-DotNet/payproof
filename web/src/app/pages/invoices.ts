import { DatePipe, DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, computed, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, explain } from '../core/api';
import { Auth } from '../core/auth';
import { InvoiceListItem, Page, invoiceStatuses } from '../core/models';
import { Updates } from '../core/updates';
import { Status, label } from '../shared/status';

@Component({
  selector: 'app-invoices',
  imports: [RouterLink, DecimalPipe, DatePipe, Status],
  template: `
    <div class="page-head">
      <h1>Invoices</h1>
      @if (auth.has('Clerk')) {
        <label class="button" [class.busy]="uploading()">{{ uploading() ? 'Uploading' : 'Upload invoices' }}
          <input class="visually-hidden" type="file" accept="application/pdf" multiple [disabled]="uploading()" (change)="upload($event)" />
        </label>
      }
    </div>
    @if (problem()) { <p class="notice" role="alert">{{ problem() }}</p> }

    <nav class="tabs" aria-label="Filter by status">
      <a routerLink="/invoices" [class.on]="!status()">Newest</a>
      @for (s of statuses; track s) { <a routerLink="/invoices" [queryParams]="{ status: s }" [class.on]="status() === s">{{ label(s) }}</a> }
    </nav>

    <div class="sheet flush">
      @if (page.error()) { <p class="empty" role="alert">The list could not be loaded. Reload the page to try again.</p> }
      @else if (page.hasValue()) {
        <table>
          <thead><tr><th>Invoice</th><th>Supplier</th><th>Status</th><th>Due</th><th class="num">Total</th></tr></thead>
          <tbody>
            @for (i of page.value().items; track i.publicId) {
              <tr>
                <td><a [routerLink]="['/invoices', i.publicId]">{{ i.invoiceNumber ?? i.fileName }}</a></td>
                <td>{{ i.supplierName ?? '' }}</td>
                <td><app-status [code]="i.status" /></td>
                <td>{{ i.dueDate | date: 'd MMM y' }}</td>
                <td class="num">@if (i.totalAmount !== null) { {{ i.totalAmount | number: '1.2-2' }} {{ i.currency }} }</td>
              </tr>
            } @empty { <tr><td colspan="5" class="empty">No invoices here.</td></tr> }
          </tbody>
        </table>
      } @else { <p class="empty">Loading invoices</p> }
    </div>
    <div class="row pager">
      @if (cursor()) { <button class="quiet" (click)="back()">Back</button> }
      @if (nextCursor(); as next) { <a class="button" routerLink="/invoices" [queryParams]="{ status: status(), cursor: next }">Next page</a> }
    </div>
  `,
  styles: `
    .tabs { display: flex; gap: 0.25rem; overflow-x: auto; margin-bottom: 0.75rem; }
    .tabs a { padding: 0.35rem 0.7rem; border-radius: 6px; text-decoration: none; white-space: nowrap; color: var(--muted); }
    .tabs a.on { background: #fff; color: var(--green); font-weight: 600; box-shadow: 0 0 0 1px var(--line); }
    label.button { color: #fff; font-size: 1rem; }
    label.button:focus-within { outline: 3px solid #e0a100; outline-offset: 2px; }
    .busy { opacity: 0.6; }
    .pager { justify-content: flex-end; margin-top: 1rem; }
  `,
})
export class InvoicesPage {
  protected readonly auth = inject(Auth);
  private readonly api = inject(Api);
  private readonly router = inject(Router);

  // The filter lives in the URL, so it survives a reload and can be shared as a link.
  readonly status = input<string>();
  readonly cursor = input<string>();

  protected readonly statuses = invoiceStatuses;
  protected readonly label = label;
  protected readonly uploading = signal(false);
  protected readonly problem = signal('');
  protected readonly page = httpResource<Page<InvoiceListItem>>(() => ({
    url: '/api/v1/invoices',
    params: { limit: 25, ...(this.status() ? { status: this.status()! } : {}), ...(this.cursor() ? { cursor: this.cursor()! } : {}) },
  }));
  protected readonly nextCursor = computed(() => (this.page.hasValue() ? this.page.value().nextCursor : null));

  constructor() { inject(Updates).watch('invoices', () => this.page.reload()); }

  protected back() { history.back(); }

  protected async upload(event: Event) {
    const picker = event.target as HTMLInputElement;
    const files = [...(picker.files ?? [])];
    this.uploading.set(true);
    this.problem.set('');
    const failures: string[] = [];
    let last = '';
    for (const file of files) {
      try { last = (await this.api.upload(file)).invoiceId; } catch (error) { failures.push(`${file.name}: ${explain(error)}`); }
    }
    this.uploading.set(false);
    picker.value = ''; // so the same file can be chosen again
    this.problem.set(failures.join(' '));
    if (files.length === 1 && last) await this.router.navigate(['/invoices', last]);
    else this.page.reload();
  }
}
