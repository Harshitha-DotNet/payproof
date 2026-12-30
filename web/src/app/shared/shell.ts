import { Component, inject } from '@angular/core';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Auth } from '../core/auth';

@Component({
  selector: 'app-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <header>
      <a class="brand" routerLink="/">PayProof</a>
      <nav aria-label="Main">
        <a routerLink="/" routerLinkActive="on" [routerLinkActiveOptions]="{ exact: true }">Overview</a>
        <a routerLink="/invoices" routerLinkActive="on">Invoices</a>
        <a routerLink="/exceptions" routerLinkActive="on">Exceptions</a>
        @if (auth.has('Treasury', 'Auditor')) { <a routerLink="/payments" routerLinkActive="on">Payments</a> }
      </nav>
      @if (auth.user(); as user) {
        <div class="who"><span>{{ user.displayName }}</span><button (click)="logout()">Log out</button></div>
      }
    </header>
    <main><router-outlet /></main>
  `,
  styles: `
    header { background: var(--green); color: #fff; display: flex; align-items: center; gap: 0.5rem 2rem; padding: 0.6rem 1.5rem; flex-wrap: wrap; }
    .brand { font-weight: 800; font-size: 1.15rem; color: #fff; text-decoration: none; }
    nav { display: flex; gap: 0.25rem; flex: 1; flex-wrap: wrap; }
    nav a { color: #d5e7e0; text-decoration: none; padding: 0.4rem 0.75rem; border-radius: 6px; }
    nav a:hover { color: #fff; }
    nav a.on { background: #ffffff24; color: #fff; font-weight: 600; }
    .who { display: flex; gap: 0.8rem; align-items: center; font-size: 0.92rem; }
    .who button { border-color: #ffffff66; padding: 0.25rem 0.7rem; }
    main { max-width: 1280px; margin: 0 auto; padding: 1.75rem 1.5rem 4rem; }
    @media (max-width: 600px) { main { padding: 1.25rem 1rem 3rem; } header { padding: 0.6rem 1rem; } }
  `,
})
export class Shell {
  protected readonly auth = inject(Auth);
  private readonly router = inject(Router);

  protected async logout() {
    await this.auth.logout();
    await this.router.navigate(['/login']);
  }
}
