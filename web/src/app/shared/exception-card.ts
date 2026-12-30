import { DecimalPipe } from '@angular/common';
import { httpResource } from '@angular/common/http';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, explain } from '../core/api';
import { Auth } from '../core/auth';
import { Investigation, InvoiceException } from '../core/models';
import { Updates } from '../core/updates';
import { Status, label } from './status';

@Component({
  selector: 'app-exception-card',
  imports: [DecimalPipe, Status],
  template: `
    <section class="sheet" [attr.aria-label]="name() + ' exception'">
      <div class="row head"><h2>{{ name() }}</h2><app-status [code]="exception().status" /><span class="num risk">{{ exception().amountAtRisk | number: '1.2-2' }} {{ currency() }} at risk</span></div>
      <dl><dt>Expected</dt><dd>{{ exception().expected }}</dd><dt>Found</dt><dd>{{ exception().actual }}</dd>
        @if (exception().resolutionReason) { <dt>Accepted because</dt><dd>{{ exception().resolutionReason }}</dd> }</dl>

      @if (finding(); as f) {
        <div class="finding">
          <p><strong>{{ f.summary }}</strong></p>
          @for (c of f.citations; track $index) { <blockquote>{{ c.quote }}<footer>{{ c.documentName }}, page {{ c.page }}</footer></blockquote> }
          <p>{{ f.suggestedAction }}</p>
          <div class="row muted">Produced by {{ investigation.value()?.producedBy }}. It is advice, not a decision.
            @if (auth.has('Clerk', 'Approver') && investigation.value()?.wasHelpful === null) {
              <button class="quiet small" (click)="rate(true)">Helpful</button><button class="quiet small" (click)="rate(false)">Not helpful</button>
            }
          </div>
        </div>
      }
      @if (problem()) { <p class="notice" role="alert">{{ problem() }}</p> }

      @if (exception().status === 'Open') {
        @if (auth.has('Approver') && exception().canBeAccepted) {
          <label>Why is this acceptable? <input #reason (input)="reasonText.set(reason.value)" /></label>
        }
        <div class="row" style="margin-top: 0.75rem">
          @if (auth.has('Approver') && exception().canBeAccepted) { <button [disabled]="busy() || reasonText().trim().length < 5" (click)="accept()">Accept the difference</button> }
          @if (auth.has('Clerk', 'Approver') && !finding()) { <button class="quiet" [disabled]="busy() || waiting()" (click)="investigate()">{{ waiting() ? 'Reading the contract' : 'Explain with the contract' }}</button> }
        </div>
        @if (!exception().canBeAccepted) { <p class="muted" style="margin: 0.75rem 0 0">Nobody can waive this. Correct the invoice, wait for the goods, or reject it.</p> }
      }
    </section>
  `,
  styles: `
    .head { margin-bottom: 0.75rem; } .head h2 { margin: 0; } .risk { margin-left: auto; color: var(--amber); }
    dl { display: grid; grid-template-columns: auto 1fr; gap: 0.25rem 1rem; margin: 0 0 1rem; } dt { color: var(--muted); } dd { margin: 0; }
    .finding { background: var(--desk); border-radius: 6px; padding: 0.9rem 1rem; margin-bottom: 1rem; } .finding p:last-of-type { margin-bottom: 0.5rem; }
    blockquote { margin: 0 0 0.75rem; padding: 0.7rem 0.9rem; background: #fff; border-radius: 6px; } blockquote footer { color: var(--muted); font-size: 0.85rem; margin-top: 0.3rem; }
    .small { padding: 0.1rem 0.5rem; font-size: 0.85rem; }
  `,
})
export class ExceptionCard {
  protected readonly auth = inject(Auth);
  private readonly api = inject(Api);

  readonly exception = input.required<InvoiceException>();
  readonly currency = input('');
  readonly changed = output<void>();

  private readonly exceptionId = computed(() => this.exception().id);
  protected readonly name = computed(() => label(this.exception().ruleCode));
  protected readonly reasonText = signal('');
  protected readonly busy = signal(false);
  protected readonly problem = signal('');
  private readonly requested = signal(false);
  // A 404 only means that nobody has asked for an explanation yet.
  protected readonly investigation = httpResource<Investigation>(() => `/api/v1/exceptions/${this.exceptionId()}/investigation`);
  protected readonly finding = computed(() => (this.investigation.hasValue() ? this.investigation.value().finding : null));
  protected readonly waiting = computed(() => !this.finding() && (this.requested() || this.investigation.hasValue()));

  constructor() { inject(Updates).watch('investigations', () => this.investigation.reload(), this.exceptionId); }

  protected accept() { return this.run(async () => { await this.api.acceptException(this.exception().id, this.reasonText()); this.changed.emit(); }); }
  protected investigate() { return this.run(async () => { await this.api.investigate(this.exception().id); this.requested.set(true); }); }
  protected rate(helpful: boolean) { return this.run(async () => { await this.api.rateInvestigation(this.investigation.value()!.id, helpful); this.investigation.reload(); }); }

  private async run(action: () => Promise<unknown>) {
    this.busy.set(true);
    this.problem.set('');
    try { await action(); } catch (error) { this.problem.set(explain(error)); } finally { this.busy.set(false); }
  }
}
