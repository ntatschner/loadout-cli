import { defineConfig } from '@playwright/test';

// The layout tests, in a real browser: the component tests run in a document
// without layout, so they cannot see a list carrying the page away. They run
// against the committed build, which is what the daemon serves, so build
// before running them after a change.
export default defineConfig({
  testDir: 'browser',
  outputDir: 'node_modules/.playwright',
  fullyParallel: true,
  workers: process.env.CI ? 2 : 4,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 30_000,
  reporter: 'list',
  use: { browserName: 'chromium' },
});
