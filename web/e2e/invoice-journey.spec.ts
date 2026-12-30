import { Browser, Page, expect, test } from '@playwright/test';
import { join } from 'node:path';

const password = process.env['SEED_PASSWORD'] ?? 'PayProof-demo-1';
const sample = (name: string) => join(__dirname, '../../samples', name);

// A page can look fine to a test and still have crashed halfway. Any Angular error fails the test.
const pageErrors: string[] = [];
test.afterEach(() => expect(pageErrors.splice(0)).toEqual([]));

async function logIn(browser: Browser, name: string): Promise<Page> {
  const page = await (await browser.newContext()).newPage();
  page.on('console', (m) => pageErrors.push(...(m.type() === 'error' && m.text().includes('ERROR') ? [m.text()] : [])));
  await page.goto('/');
  await page.getByLabel('Email').fill(`${name}@payproof.demo`);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Log in' }).click();
  await expect(page.getByRole('heading', { name: 'Overview' })).toBeVisible();
  await expect(page.getByText('Calculated at')).toBeVisible();
  await expect(page.locator('tbody tr').first()).toBeVisible();
  return page;
}

async function upload(page: Page, file: string) {
  await page.getByRole('link', { name: 'Invoices', exact: true }).click();
  await page.locator('input[type=file]').setInputFiles(sample(file));
  await page.waitForURL(/\/invoices\/[0-9a-f-]+$/);
}

// Uses the sample files in order, so it needs freshly seeded data: docker compose down -v, then up.
test('an overpriced invoice is explained, accepted, approved by someone else and paid', async ({ browser }) => {
  const clerk = await logIn(browser, 'clerk');
  await upload(clerk, '2-price-too-high.pdf');
  // No reload anywhere below: SignalR must bring each change to the screen.
  await expect(clerk.getByRole('heading', { name: 'Price' })).toBeVisible();
  await clerk.getByRole('button', { name: 'Explain with the contract' }).click();
  await expect(clerk.getByText('up to 5% per quarter')).toBeVisible();
  await expect(clerk.getByRole('button', { name: 'Approve' })).toHaveCount(0);

  const approver = await logIn(browser, 'approver');
  await approver.goto(new URL(clerk.url()).pathname); // a full page load: the session must survive it
  await approver.getByLabel('Why is this acceptable?').fill('Clause 3 allows up to 5%');
  await approver.getByRole('button', { name: 'Accept the difference' }).click();
  await approver.getByRole('button', { name: 'Approve' }).click();
  await expect(approver.locator('.page-head app-status')).toHaveText('Approved');

  const treasury = await logIn(browser, 'treasury');
  await treasury.getByRole('link', { name: 'Payments' }).click();
  await treasury.getByLabel('Due on or before').fill('2027-12-31');
  await treasury.getByLabel('Pay NW-2042').check();
  await treasury.getByRole('button', { name: /^Pay 1 invoice, 2,496.00 USD/ }).click();
  await expect(treasury.getByRole('heading', { name: /Payment run/ })).toBeVisible();
  await expect(treasury.locator('.page-head app-status')).toHaveText('Completed');
  await expect(clerk.locator('.page-head app-status')).toHaveText('Paid');
});

test('a document the reader cannot understand is completed by a person', async ({ browser }) => {
  const clerk = await logIn(browser, 'clerk');
  await upload(clerk, '5-needs-a-person.pdf');
  await expect(clerk.getByRole('heading', { name: 'Check the details against the document' })).toBeVisible();
  await clerk.getByRole('button', { name: 'Save and match' }).click();
  await expect(clerk.getByRole('alert')).toContainText('Choose a supplier.');

  await clerk.getByLabel('Supplier').selectOption({ label: 'Northwind Steel' });
  await clerk.getByLabel('Purchase order').fill('PO-1001');
  await clerk.getByLabel('Invoice number').fill('NW-2043');
  await clerk.getByLabel('Invoice date').fill('2026-12-28');
  await clerk.getByLabel('Due date').fill('2027-01-27');
  await clerk.getByLabel('Item code').fill('STL-200');
  await clerk.getByLabel('Quantity').fill('50');
  await clerk.getByLabel('Price').fill('18.5');
  await clerk.getByLabel('Total').fill('925');
  await clerk.getByRole('button', { name: 'Save and match' }).click();
  await expect(clerk.locator('.page-head app-status')).toHaveText('Matched');
});

test('a role only sees its own work', async ({ browser }) => {
  const clerk = await logIn(browser, 'clerk');
  await expect(clerk.getByRole('link', { name: 'Payments' })).toHaveCount(0);
  await clerk.goto('/payments');
  await expect(clerk.getByRole('heading', { name: 'Overview' })).toBeVisible();
});
