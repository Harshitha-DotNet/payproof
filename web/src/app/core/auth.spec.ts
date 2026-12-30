import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { beforeEach, describe, expect, it } from 'vitest';
import { Auth, authInterceptor } from './auth';

const session = (token: string) => ({ accessToken: token, expiresAt: '', user: { id: '1', email: 'a@b.c', displayName: 'A', role: 'Clerk', approvalLimit: 0 } });
const unauthorized = { status: 401, statusText: 'Unauthorized' };
const settle = () => new Promise((resolve) => setTimeout(resolve, 5));

describe('authInterceptor', () => {
  let http: HttpClient;
  let server: HttpTestingController;

  beforeEach(async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'login', children: [] }]), provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting()] });
    http = TestBed.inject(HttpClient);
    server = TestBed.inject(HttpTestingController);
    const login = TestBed.inject(Auth).login('a@b.c', 'x');
    server.expectOne('/api/v1/auth/login').flush(session('old'));
    await login;
  });

  it('refreshes once when several calls fail together, then repeats them with the new token', async () => {
    const calls = Promise.all([firstValueFrom(http.get('/api/v1/a')), firstValueFrom(http.get('/api/v1/b'))]);
    server.expectOne('/api/v1/a').flush(null, unauthorized);
    server.expectOne('/api/v1/b').flush(null, unauthorized);
    await settle();
    server.expectOne('/api/v1/auth/refresh').flush(session('new')); // expectOne fails if there were two
    await settle();
    for (const url of ['/api/v1/a', '/api/v1/b']) {
      const repeated = server.expectOne(url);
      expect(repeated.request.headers.get('Authorization')).toBe('Bearer new');
      repeated.flush({ ok: true });
    }
    expect(await calls).toEqual([{ ok: true }, { ok: true }]);
  });

  it('never sends the token to another website', () => {
    http.get('https://elsewhere.example/data').subscribe();
    expect(server.expectOne('https://elsewhere.example/data').request.headers.has('Authorization')).toBe(false);
  });

  it('logs the person out when the refresh fails', async () => {
    const call = firstValueFrom(http.get('/api/v1/a')).catch((e: { status: number }) => e.status);
    server.expectOne('/api/v1/a').flush(null, unauthorized);
    await settle();
    server.expectOne('/api/v1/auth/refresh').flush(null, unauthorized);
    expect(await call).toBe(401);
    expect(TestBed.inject(Auth).user()).toBeNull();
  });
});
