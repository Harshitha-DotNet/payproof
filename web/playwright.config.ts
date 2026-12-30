import { defineConfig } from '@playwright/test';

// Runs against the whole system started by docker compose.
export default defineConfig({
  testDir: 'e2e',
  timeout: 60_000,
  expect: { timeout: 20_000 },
  retries: 0,
  use: { baseURL: process.env['BASE_URL'] ?? 'http://localhost:8080', launchOptions: { executablePath: process.env['CHROMIUM_PATH'] },
    trace: 'retain-on-failure', screenshot: 'only-on-failure' },
});
