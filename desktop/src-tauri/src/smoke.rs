//! CI's launch test (feature `smoke-test`): the app exits with 0 once its page has rendered the open screen, and with
//! 1 if it does not within the time limit.
//!
//! The page shows the open screen only after the host answered `initialize` and `rules` through the shell, and reports
//! it only after it registered for dropped files. So a report shows that the window loaded, the page ran under the
//! content security policy, the shell's commands and events worked, and the host's lines reached the page.

#[cfg(not(debug_assertions))]
compile_error!("The smoke-test feature is for debug builds in CI only.");

use std::thread;
use std::time::Duration;

use tauri::{AppHandle, Manager, State};

const TIME_LIMIT: Duration = Duration::from_mins(2);

/// Tells the page that it runs a launch test.
pub const INITIALIZATION_SCRIPT: &str = "window.__DUMPMINER_LAUNCH_TEST__ = true;";

/// Lets the main window report that it rendered, and fails the test if it does not in time.
pub fn start(app: &AppHandle) -> tauri::Result<()> {
    app.add_capability(r#"{ "identifier": "launch-test", "windows": ["main"], "permissions": ["allow-launch-test-rendered"] }"#)?;
    thread::spawn(|| {
        thread::sleep(TIME_LIMIT);
        eprintln!("launch test: the page did not render within {} seconds", TIME_LIMIT.as_secs());
        std::process::exit(1);
    });
    Ok(())
}

#[tauri::command]
pub async fn launch_test_rendered(host: State<'_, crate::host::Host>) -> Result<(), String> {
    println!("launch test: the page rendered the open screen");
    host.shutdown();
    std::process::exit(0);
}
