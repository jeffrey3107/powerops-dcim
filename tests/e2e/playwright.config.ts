import { defineConfig } from '@playwright/test'

// Run through scripts/e2e.sh, which starts the app and sets POWEROPS_WEB.
export default defineConfig({
  testDir: '.',
  timeout: 90_000,
  expect: { timeout: 10_000 },
  // Each test uses its own rack or sensor, so they can share one running app.
  fullyParallel: true,
  workers: 3,
  reporter: [['list']],
  use: { baseURL: process.env.POWEROPS_WEB, channel: 'chrome', screenshot: 'only-on-failure', trace: 'retain-on-failure' },
})
