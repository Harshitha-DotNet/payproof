import { HttpClient, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, firstValueFrom, from, switchMap, throwError } from 'rxjs';
import { Role, Session } from './models';

/**
 * Keeps the short-lived access token in memory only. A script injected into the page cannot find
 * it in localStorage, and closing the tab forgets it. The refresh token is in an HttpOnly cookie
 * that this code can use but never read.
 */
@Injectable({ providedIn: 'root' })
export class Auth {
  private readonly http = inject(HttpClient);
  private readonly session = signal<Session | null>(null);
  private refreshing: Promise<boolean> | null = null;

  readonly user = computed(() => this.session()?.user ?? null);
  get token(): string | null { return this.session()?.accessToken ?? null; }

  has(...roles: Role[]): boolean {
    const role = this.user()?.role;
    return role !== undefined && roles.includes(role);
  }

  async login(email: string, password: string): Promise<void> {
    this.session.set(await firstValueFrom(this.http.post<Session>('/api/v1/auth/login', { email, password })));
  }

  async logout(): Promise<void> {
    try { await firstValueFrom(this.http.post('/api/v1/auth/logout', {})); } finally { this.session.set(null); }
  }

  /** Ten requests may fail at once when the token expires. They all wait for this one refresh. */
  refresh(): Promise<boolean> {
    return (this.refreshing ??= this.refreshInOneTab().finally(() => (this.refreshing = null)));
  }

  /**
   * The server treats a refresh token that is used twice as stolen. Two open tabs share one
   * cookie, so a browser-wide lock makes them take turns.
   */
  private async refreshInOneTab(): Promise<boolean> {
    const refresh = async () => {
      try {
        this.session.set(await firstValueFrom(this.http.post<Session>('/api/v1/auth/refresh', {})));
        return true;
      } catch {
        this.session.set(null);
        return false;
      }
    };
    return navigator.locks ? await navigator.locks.request('payproof-refresh', refresh) : await refresh();
  }
}

/** Adds the token to API calls. After a 401 it refreshes once and repeats the call. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const auth = inject(Auth);
  const router = inject(Router);
  if (!request.url.startsWith('/api/') || request.url.startsWith('/api/v1/auth/')) return next(request);

  const withToken = () => next(auth.token ? request.clone({ setHeaders: { Authorization: `Bearer ${auth.token}` } }) : request);
  return withToken().pipe(
    catchError((error: unknown) => {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401) return throwError(() => error);
      return from(auth.refresh()).pipe(
        switchMap((ok) => {
          if (ok) return withToken();
          void router.navigate(['/login']);
          return throwError(() => error);
        }),
      );
    }),
  );
};

/**
 * Hides pages a role cannot use. This is for convenience only: the API checks every request
 * itself, because anyone can change code that runs in their own browser.
 */
export const allow = (...roles: Role[]): CanActivateFn => async (_route, state) => {
  const auth = inject(Auth);
  const router = inject(Router);
  if (!auth.user() && !(await auth.refresh())) return router.createUrlTree(['/login'], { queryParams: { next: state.url } });
  return roles.length === 0 || auth.has(...roles) ? true : router.createUrlTree(['/']);
};
