import { defineConfig, devices } from '@playwright/test';

// The page in a browser, talking to a real `dumpminer host` through the development relay (dev/host-relay.ts).
// DUMPMINER_HOST names the built dumpminer executable; DUMPMINER_CORPUS, a generated corpus, enables the tests on dumps.
/** The options every test host starts with, after the page's own. */
export const hostArgs = process.env.DUMPMINER_HOST_ARGS ?? '--offline';

/** The rule after which the engines of the second server crash, and those of the third hang, as the runtime's DAC can on a damaged dump. */
export const crashAfterRule = 'DM0200';

/** The third server's time limit of a host request, in seconds, which cuts the analysis of a hung engine short. */
export const hangTimeLimitSeconds = 10;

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
    webServer: [
        {
            command: 'npm run preview',
            url: 'http://127.0.0.1:4173',
            reuseExistingServer: !process.env.CI,
            // The AI settings of the machine that runs the tests stay out: Ollama at a port nothing listens on, no key.
            env: {
                DUMPMINER_HOST_ARGS: hostArgs,
                DUMPMINER_RELAY_TEST_HOOKS: '1',
                OLLAMA_HOST: '127.0.0.1:9',
                OPENAI_API_KEY: '',
                DUMPMINER_AI_PROVIDER: '',
                DUMPMINER_AI_MODEL: '',
                DUMPMINER_AI_ENDPOINT: '',
            },
        },
        {
            command: 'npm run preview -- --port 4174 --strictPort --bypass-lock',
            url: 'http://127.0.0.1:4174',
            reuseExistingServer: !process.env.CI,
            env: { DUMPMINER_HOST_ARGS: hostArgs, DUMPMINER_ENGINE_CRASH_ON: crashAfterRule },
        },
        {
            command: 'npm run preview -- --port 4175 --strictPort --bypass-lock',
            url: 'http://127.0.0.1:4175',
            reuseExistingServer: !process.env.CI,
            env: { DUMPMINER_HOST_ARGS: `${hostArgs} --call-time-limit ${String(hangTimeLimitSeconds)}`, DUMPMINER_ENGINE_HANG_ON: crashAfterRule },
        },
    ],
});
