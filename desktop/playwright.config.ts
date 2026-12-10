import { defineConfig, devices } from '@playwright/test';

// The page in a browser, talking to a real `dumpminer host` through the development relay (dev/host-relay.ts).
// DUMPMINER_HOST names the built dumpminer executable; DUMPMINER_CORPUS, a generated corpus, enables the tests on dumps.
export default defineConfig({
    testDir: 'e2e',
    fullyParallel: false,
    workers: 1,
    forbidOnly: !!process.env.CI,
    retries: 0,
    reporter: process.env.CI ? [['list'], ['github']] : 'list',
    timeout: 180_000,
    use: {
        baseURL: 'http://127.0.0.1:4173',
        trace: 'off',
        ...devices['Desktop Chrome'],
        // A browser installed elsewhere, such as a preinstalled Chromium; CI installs Playwright's own.
        ...(process.env.PLAYWRIGHT_CHROMIUM_PATH ? { launchOptions: { executablePath: process.env.PLAYWRIGHT_CHROMIUM_PATH } } : {}),
    },
    webServer: {
        command: 'npm run preview',
        url: 'http://127.0.0.1:4173',
        reuseExistingServer: !process.env.CI,
        env: { DUMPMINER_HOST_ARGS: process.env.DUMPMINER_HOST_ARGS ?? '--offline' },
    },
});
