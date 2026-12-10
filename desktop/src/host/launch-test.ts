import { invoke } from '@tauri-apps/api/core';

/** What launch-test builds of the shell set before the page loads (src-tauri/src/smoke.rs); other builds set nothing. */
interface LaunchTest {
    readonly dump: string | null;
}

const launchTest = (): LaunchTest | undefined => (window as { __DUMPMINER_LAUNCH_TEST__?: LaunchTest }).__DUMPMINER_LAUNCH_TEST__;

/** The dump CI's launch test opens once the open screen is ready, or null when it only checks that the page renders. */
export const launchTestDump = (): string | null => launchTest()?.dump ?? null;

/** Tells CI's launch test what the page shows, which ends the app. Only launch-test builds grant the command. */
export function reportToLaunchTest(result: () => Record<string, unknown>): void {
    if (launchTest() !== undefined) {
        void invoke('launch_test_report', { result: JSON.stringify(result()) });
    }
}
