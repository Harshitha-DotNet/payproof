import { Component, inject, input, signal } from '@angular/core';
import { FormField, email, form, required, submit } from '@angular/forms/signals';
import { Router } from '@angular/router';
import { explain } from '../core/api';
import { Auth } from '../core/auth';

@Component({
  selector: 'app-login',
  imports: [FormField],
  template: `
    <main>
      <section>
        <h1>PayProof</h1>
        <p class="muted">Every invoice checked before the money leaves.</p>
        <form (submit)="login($event)" class="stack" novalidate>
          <label>Email <input type="email" autocomplete="username" [formField]="fields.email" /></label>
          <label>Password <input type="password" autocomplete="current-password" [formField]="fields.password" /></label>
          @if (problem()) { <p class="notice" role="alert">{{ problem() }}</p> }
          <button [disabled]="fields().submitting()">Log in</button>
        </form>
        @if (isLocal) {
          <div class="demo">
            <p class="muted">Demo accounts. The password is in the README.</p>
            <div class="row">
              @for (name of demo; track name) { <button type="button" class="quiet" (click)="use(name)">{{ name }}</button> }
            </div>
          </div>
        }
      </section>
    </main>
  `,
  styles: `
    main { min-height: 100vh; display: grid; place-items: center; padding: 1.5rem; background: var(--green); }
    section { background: #fff; padding: 2.25rem; border-radius: 10px; width: min(27rem, 100%); }
    h1 { font-size: 2rem; margin-bottom: 0.25rem; }
    form { margin-top: 1.25rem; }
    .demo { margin-top: 1.75rem; padding-top: 1.25rem; border-top: 1px solid var(--line); }
    .demo button { font-size: 0.85rem; padding: 0.25rem 0.6rem; }
    .notice { margin: 0; }
  `,
})
export class LoginPage {
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);

  readonly next = input<string>(); // from ?next=/invoices/...
  protected readonly isLocal = ['localhost', '127.0.0.1'].includes(location.hostname);
  protected readonly demo = ['clerk', 'approver', 'junior', 'treasury', 'auditor', 'admin'];
  protected readonly problem = signal('');
  private readonly model = signal({ email: '', password: '' });
  protected readonly fields = form(this.model, (path) => {
    required(path.email);
    email(path.email);
    required(path.password);
  });

  protected use(name: string) { this.model.update((m) => ({ ...m, email: `${name}@payproof.demo` })); }

  protected async login(event: Event) {
    event.preventDefault();
    this.problem.set(this.fields().invalid() ? 'Enter your email and password.' : '');
    await submit(this.fields, async () => {
      try {
        await this.auth.login(this.model().email, this.model().password);
        // Only paths inside this app, so a crafted link cannot send someone to another site.
        const next = this.next();
        await this.router.navigateByUrl(next?.startsWith('/') && !next.startsWith('//') ? next : '/');
      } catch (error) {
        this.problem.set(explain(error));
      }
    });
  }
}
