import { Component, computed, input } from '@angular/core';

const labels: Record<string, string> = {
  NeedsReview: 'Needs review', InProgress: 'In progress', CompletedWithFailures: 'Completed with failures', Unknown: 'Checking with bank',
  PRICE: 'Price', QUANTITY: 'Quantity', UNORDERED_ITEM: 'Item not ordered', DUPLICATE: 'Possible duplicate', BANK_CHANGE: 'Bank account changed', ARITHMETIC: 'Sums do not add up',
};
const tones: Record<string, string> = {
  Matched: 'good', Approved: 'good', Paid: 'good', Settled: 'good', Completed: 'good', Accepted: 'good',
  NeedsReview: 'warn', Exception: 'warn', Unknown: 'warn', CompletedWithFailures: 'warn',
  Rejected: 'bad', Failed: 'bad',
};

export const label = (code: string) => labels[code] ?? code;

@Component({
  selector: 'app-status',
  template: `<span [class]="tone()">{{ text() }}</span>`,
  styles: `
    span { display: inline-block; padding: 0.1rem 0.55rem; border-radius: 4px; font-size: 0.82rem; font-weight: 600; white-space: nowrap; background: var(--blue-soft); color: var(--blue); }
    .good { background: var(--green-soft); color: var(--green); }
    .warn { background: var(--amber-soft); color: var(--amber); }
    .bad { background: var(--red-soft); color: var(--red); }
  `,
})
export class Status {
  readonly code = input.required<string>();
  protected readonly text = computed(() => label(this.code()));
  protected readonly tone = computed(() => tones[this.code()] ?? '');
}
