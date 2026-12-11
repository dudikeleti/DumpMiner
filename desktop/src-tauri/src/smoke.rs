//! CI's launch test (feature `smoke-test`): the app prints what its page shows and exits with 0 once the page reports,
//! and exits with 1 if it does not report within the time limit.
//!
//! The page shows the open screen only after the host answered `initialize` and `rules` through the shell, and reports
//! only after it registered for dropped files. With `DUMPMINER_LAUNCH_TEST_DUMP` set, it then opens that dump instead and
//! reports once the analysis ended, with the verdict it rendered. So a report shows that the window loaded, the page ran
//! under the content security policy, the shell's commands and events worked, and the host's lines reached the page.
//!
//! On the way, the page prints measurements: when it painted the open screen, and how long each rule's progress took
//! from the host to the screen. With `DUMPMINER_LAUNCH_TEST_IDLE_MS` set, it stays idle that long after the analysis,
//! so that a script can sample the app's idle memory, before it reports.

#[cfg(not(debug_assertions))]
compile_error!("The smoke-test feature is for debug builds in CI only.");

use std::thread;
use std::time::{Duration, Instant};

use tauri::{AppHandle, Manager, State};

const TIME_LIMIT: Duration = Duration::from_mins(5);

/// The line before the page's report on standard output, which CI looks for.
const REPORT_PREFIX: &str = "launch test: ";

/// The line before each measurement the page takes on the way (scripts/measure-launch.py).
const MARK_PREFIX: &str = "launch test mark: ";

/// Tells the page that it runs a launch test, which dump to open, if any, and how long to stay idle after analysing it.
pub fn initialization_script() -> String {
    let dump = std::env::var("DUMPMINER_LAUNCH_TEST_DUMP").ok().filter(|dump| !dump.is_empty());
    let dump = serde_json::to_string(&dump).expect("a string serializes");
    let idle_ms: u32 = std::env::var("DUMPMINER_LAUNCH_TEST_IDLE_MS")
        .ok()
        .and_then(|ms| ms.parse().ok())
        .unwrap_or(0);
    format!("window.__DUMPMINER_LAUNCH_TEST__ = {{ dump: {dump}, idleMs: {idle_ms} }};")
}

/// Lets the main window report, and fails the test if it does not in time.
pub fn start(app: &AppHandle) -> tauri::Result<()> {
    app.add_capability(
        r#"{ "identifier": "launch-test", "windows": ["main"], "permissions": ["allow-launch-test-report", "allow-launch-test-mark"] }"#,
    )?;
    thread::spawn(|| {
        thread::sleep(TIME_LIMIT);
        eprintln!("{REPORT_PREFIX}the page did not report within {} seconds", TIME_LIMIT.as_secs());
        std::process::exit(1);
    });
    Ok(())
}

/// Prints a measurement the page took, as one JSON object, and lets the app run on.
#[tauri::command]
pub async fn launch_test_mark(mark: String) -> Result<(), String> {
    println!("{MARK_PREFIX}{mark}");
    Ok(())
}

/// Prints what the page shows, as one JSON object, stops the host, and ends the app.
#[tauri::command]
pub async fn launch_test_report(app: AppHandle, host: State<'_, crate::host::Host>, result: String) -> Result<(), String> {
    println!("{REPORT_PREFIX}{result}");
    let stopping = Instant::now();
    host.shutdown();
    eprintln!("{REPORT_PREFIX}the host stopped in {} ms", stopping.elapsed().as_millis());
    // Through the event loop, which closes the window on its own thread: a process that exits from this thread can
    // crash while the web view tears down.
    app.exit(0);
    Ok(())
}
