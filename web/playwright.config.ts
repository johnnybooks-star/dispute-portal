import { defineConfig, devices } from '@playwright/test'

// End-to-end tests of the client flow in a real browser, against a running portal. CI runs them against the
// single-container demo; locally, start a fresh one with docker run (see the README) and run `npm run e2e`.
// The tests lodge real disputes, so run them against a fresh container: a second run finds those transactions
// already disputed.
export default defineConfig({
  testDir: './e2e',
  // The tests share one demo client, and each one leaves a dispute behind, so they run in order.
  workers: 1,
  fullyParallel: false,
  forbidOnly: !!process.env.CI,
  retries: 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:8080',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [
    {
      // A typical mid-range Android phone: the client screens are built mobile first.
      name: 'mobile',
      testIgnore: /staff-.*\.spec\.ts/,
      use: {
        ...devices['Pixel 7'],
        launchOptions: process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {},
      },
    },
    {
      // Staff work at a desk, so the workbench is tested on a laptop screen.
      name: 'desktop',
      testMatch: /staff-.*\.spec\.ts/,
      use: {
        ...devices['Desktop Chrome'],
        launchOptions: process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH } : {},
      },
    },
  ],
})
