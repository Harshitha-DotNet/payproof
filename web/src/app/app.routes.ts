import { Routes } from '@angular/router';
import { allow } from './core/auth';

// Each page is downloaded only when someone opens it.
export const routes: Routes = [
  { path: 'login', title: 'Log in | PayProof', loadComponent: () => import('./pages/login').then((m) => m.LoginPage) },
  {
    path: '',
    canActivate: [allow()],
    loadComponent: () => import('./shared/shell').then((m) => m.Shell),
    children: [
      { path: '', pathMatch: 'full', title: 'Overview | PayProof', loadComponent: () => import('./pages/overview').then((m) => m.OverviewPage) },
      { path: 'invoices', title: 'Invoices | PayProof', loadComponent: () => import('./pages/invoices').then((m) => m.InvoicesPage) },
      { path: 'invoices/:id', title: 'Invoice | PayProof', loadComponent: () => import('./pages/invoice').then((m) => m.InvoicePage) },
      { path: 'exceptions', title: 'Exceptions | PayProof', loadComponent: () => import('./pages/exceptions').then((m) => m.ExceptionsPage) },
      { path: 'payments', title: 'Payments | PayProof', canActivate: [allow('Treasury', 'Auditor')], loadComponent: () => import('./pages/payments').then((m) => m.PaymentsPage) },
      { path: 'payments/:id', title: 'Payment run | PayProof', canActivate: [allow('Treasury', 'Auditor')], loadComponent: () => import('./pages/payment-run').then((m) => m.PaymentRunPage) },
    ],
  },
  { path: '**', redirectTo: '' },
];
