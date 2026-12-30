import { DestroyRef, Injectable, Signal, effect, inject, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HubConnection, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { Subject, auditTime, filter } from 'rxjs';
import { Auth } from './auth';

export interface Change { area: 'invoices' | 'payment-runs' | 'investigations'; id: string; status: string }

/**
 * News from the server over SignalR. This is a stream of events over time, so it uses RxJS.
 * What a page shows right now is a value, so pages use signals.
 */
@Injectable({ providedIn: 'root' })
export class Updates {
  private readonly auth = inject(Auth);
  private readonly changes = new Subject<Change>();
  private connection: HubConnection | null = null;

  constructor() {
    effect(() => {
      const loggedIn = this.auth.user() !== null;
      untracked(() => void (loggedIn ? this.connect() : this.disconnect()));
    });
  }

  /** Calls reload when something in the area changes, at most about three times a second. */
  watch(area: Change['area'], reload: () => void, id?: Signal<string | number>): void {
    this.changes
      .pipe(filter((c) => c.area === area && (id === undefined || c.id === String(id()))), auditTime(300), takeUntilDestroyed(inject(DestroyRef)))
      .subscribe(reload);
  }

  private async connect(): Promise<void> {
    if (this.connection) return;
    this.connection = new HubConnectionBuilder()
      .withUrl('/hubs/updates', {
        accessTokenFactory: async () => {
          if (!this.auth.token) await this.auth.refresh();
          return this.auth.token ?? '';
        },
      })
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (retry) => Math.min(1000 * 2 ** retry.previousRetryCount, 30_000) })
      .configureLogging(LogLevel.Error)
      .build();
    this.connection.on('changed', (change: Change) => this.changes.next(change));
    try { await this.connection.start(); } catch { this.connection = null; } // pages still work, they just do not refresh by themselves
  }

  private async disconnect(): Promise<void> {
    const old = this.connection;
    this.connection = null;
    await old?.stop();
  }
}
