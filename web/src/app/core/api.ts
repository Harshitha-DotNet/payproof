import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { InvoiceFields } from './models';

/** Every call that changes something. Pages read data with httpResource, next to where they show it. */
@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  upload(file: File) {
    const form = new FormData();
    form.append('file', file);
    return this.post<{ invoiceId: string; alreadyUploaded: boolean }>('/api/v1/invoices', form);
  }
  correct(id: string, version: string, fields: InvoiceFields) {
    return firstValueFrom(this.http.put(`/api/v1/invoices/${id}/fields`, fields, { headers: ifMatch(version) }));
  }
  matchAgain(id: string) { return this.post(`/api/v1/invoices/${id}/match`, {}); }
  approve(id: string, version: string) { return this.post(`/api/v1/invoices/${id}/approve`, {}, ifMatch(version)); }
  reject(id: string, version: string, reason: string) { return this.post(`/api/v1/invoices/${id}/reject`, { reason }, ifMatch(version)); }
  acceptException(id: number, reason: string) { return this.post(`/api/v1/exceptions/${id}/accept`, { reason }); }
  investigate(exceptionId: number) { return this.post(`/api/v1/exceptions/${exceptionId}/investigation`, {}); }
  rateInvestigation(id: number, helpful: boolean) { return this.post(`/api/v1/investigations/${id}/feedback`, { helpful }); }
  pay(invoiceIds: string[], expectedTotal: number, idempotencyKey: string) {
    return this.post<{ runId: number }>('/api/v1/payment-runs', { invoiceIds, expectedTotal }, { 'Idempotency-Key': idempotencyKey });
  }
  invoiceFile(id: string) { return firstValueFrom(this.http.get(`/api/v1/invoices/${id}/file`, { responseType: 'blob' })); }

  private post<T>(url: string, body: unknown, headers: Record<string, string> = {}): Promise<T> {
    return firstValueFrom(this.http.post<T>(url, body, { headers }));
  }
}

/** Tells the server which version of the invoice this person was looking at. */
const ifMatch = (version: string) => ({ 'If-Match': `"${version}"` });

/** Turns any failed call into a sentence a person can act on. */
export function explain(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) return 'Something went wrong. Try again.';
  if (error.status === 0) return 'The server cannot be reached. Check your connection and try again.';
  if (error.status === 429) return 'Too many requests. Wait a minute and try again.';
  const problem = error.error as { title?: string; errors?: Record<string, string[]> } | null;
  if (problem?.errors) return Object.values(problem.errors).flat().join(' ');
  return problem?.title ?? 'Something went wrong. Try again.';
}
