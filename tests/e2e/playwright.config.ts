import { defineConfig } from '@playwright/test'

// Run through scripts/e2e.sh, which starts the app and sets POWEROPS_WEB.
export default defineConfig({
  testDir: '.',
  timeout: 90_000,
  expect: { timeout: 10_000 },
  workers: 1,
  reporter: [['list']],
  use: { baseURL: process.env.POWEROPS_WEB, channel: 'chrome', screenshot: 'only-on-failure', trace: 'retain-on-failure' },
})
