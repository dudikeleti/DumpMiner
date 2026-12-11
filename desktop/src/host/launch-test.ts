import { invoke } from '@tauri-apps/api/core';

/** What launch-test builds of the shell set before the page loads (src-tauri/src/smoke.rs); other builds set nothing. */
interface LaunchTest {
    readonly dump: string | null;
    /** How long to stay idle after the analysis, before the report ends the app, so CI can sample idle memory. */
    readonly idleMs: number;
}

const launchTest = (): LaunchTest | undefined => (globalThis as { __DUMPMINER_LAUNCH_TEST__?: LaunchTest }).__DUMPMINER_LAUNCH_TEST__;

/** The dump CI's launch test opens once the open screen is ready, or null when it only checks that the page renders. */
export const launchTestDump = (): string | null => launchTest()?.dump ?? null;

/** Tells CI's launch test what the page shows, which ends the app. Only launch-test builds grant the command. */
export function reportToLaunchTest(result: () => Record<string, unknown>): void {
    const test = launchTest();
    if (test !== undefined) {
        void (async () => {
            if (test.dump !== null && test.idleMs > 0) {
                await mark({ name: 'idle', progressPaintMs: progressPaints });
                await new Promise((resolve) => setTimeout(resolve, test.idleMs));
            }

            await invoke('launch_test_report', { result: JSON.stringify(result()) });
        })();
    }
}

/**
 * Tells CI's launch test, once the open screen is on the screen, when the page loaded and painted, in milliseconds
 * since the page's time origin, which it gives as milliseconds since the Unix epoch.
 */
export async function markOpenScreenShown(): Promise<void> {
    if (launchTest() !== undefined) {
        await painted();
        const paint = performance.getEntriesByType('paint').find((entry) => entry.name === 'first-contentful-paint');
        await mark({ name: 'open', timeOriginEpochMs: performance.timeOrigin, firstContentfulPaintMs: paint?.startTime ?? null, shownMs: performance.now() });
    }
}

const progressReceived: number[] = [];
const progressPaints: number[] = [];

/** Notes, in a launch test, that a rule's progress came from the host. */
export function noteProgressReceived(): void {
    if (launchTest() !== undefined) {
        progressReceived.push(performance.now());
    }
}

/** Notes, in a launch test, that the page committed the progress it received: the time until it is painted counts. */
export function noteProgressCommitted(): void {
    if (launchTest() !== undefined && progressReceived.length > 0) {
        const received = progressReceived.splice(0);
        void painted().then(() => {
            const now = performance.now();
            progressPaints.push(...received.map((at) => Math.round(now - at)));
        });
    }
}

const mark = (value: Record<string, unknown>): Promise<unknown> => invoke('launch_test_mark', { mark: JSON.stringify(value) });

/** Resolves once the browser painted what was committed before the call: after the next frame's paint. */
const painted = (): Promise<void> => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve())));
