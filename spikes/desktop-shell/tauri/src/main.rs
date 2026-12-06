//! Tauri host for the shell spike: shows web/index.html, runs the engine as a child process
//! when the page asks, and writes the timings the page reports to $DM_SPIKE_METRICS.

// No console window next to the app on Windows.
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use std::path::PathBuf;
use std::process::Command;
use std::sync::Mutex;
use std::time::{Instant, SystemTime, UNIX_EPOCH};

use serde_json::{Map, Value, json};
use tauri::{AppHandle, Manager, State};

/// Timings and facts collected during one run, written as JSON after the first render and when the page is done.
struct Metrics(Mutex<Map<String, Value>>);

impl Metrics {
    fn mark(&self, name: &str, value: Value) {
        self.0.lock().unwrap().insert(name.to_owned(), value);
    }

    fn write(&self, phase: &str) -> Result<(), String> {
        let Ok(path) = std::env::var("DM_SPIKE_METRICS") else {
            return Ok(());
        };
        let mut values = self.0.lock().unwrap();
        values.insert("phase".into(), json!(phase));
        let text = serde_json::to_string_pretty(&*values).map_err(|e| e.to_string())?;
        // Written beside the target and moved over it, so a reader never sees half a file.
        let temporary = format!("{path}.tmp");
        std::fs::write(&temporary, text).map_err(|e| e.to_string())?;
        std::fs::rename(&temporary, &path).map_err(|e| e.to_string())
    }
}

fn now_ms() -> f64 {
    SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_millis() as f64
}

#[tauri::command]
fn ready(user_agent: String, metrics: State<Metrics>) {
    metrics.mark("readyEpochMs", json!(now_ms()));
    metrics.mark("userAgent", json!(user_agent));
}

#[tauri::command]
async fn run_engine(app: AppHandle, metrics: State<'_, Metrics>) -> Result<Value, String> {
    let engine = engine_path(&app)?;
    let arguments: Vec<String> = match std::env::var("DM_SPIKE_DUMP") {
        Ok(dump) if !dump.is_empty() => vec!["analyze".into(), dump, "--json".into(), "--offline".into()],
        _ => vec!["rules".into(), "--json".into()],
    };
    let start = Instant::now();
    let output = tauri::async_runtime::spawn_blocking(move || {
        let mut command = Command::new(engine);
        command.args(arguments);
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            const CREATE_NO_WINDOW: u32 = 0x0800_0000;
            command.creation_flags(CREATE_NO_WINDOW);
        }
        command.output()
    })
    .await
    .map_err(|e| e.to_string())?
    .map_err(|e| format!("The engine could not be started: {e}"))?;
    let duration_ms = start.elapsed().as_secs_f64() * 1000.0;
    metrics.mark("engineMs", json!(duration_ms));
    Ok(json!({
        "exitCode": output.status.code(),
        "durationMs": duration_ms,
        "stdout": String::from_utf8_lossy(&output.stdout),
    }))
}

fn engine_path(app: &AppHandle) -> Result<PathBuf, String> {
    let name = if cfg!(windows) { "dumpminer.exe" } else { "dumpminer" };
    let resources = app.path().resource_dir().map_err(|e| e.to_string())?;
    Ok(resources.join("engine").join(name))
}

/// How long the page stays idle after rendering, from $DM_SPIKE_SETTLE_MS.
#[tauri::command]
fn rendered(metrics: State<Metrics>) -> Result<u64, String> {
    metrics.mark("renderedEpochMs", json!(now_ms()));
    metrics.write("rendered")?;
    Ok(std::env::var("DM_SPIKE_SETTLE_MS").ok().and_then(|v| v.parse().ok()).unwrap_or(0))
}

#[tauri::command]
fn payload(bytes: usize) -> String {
    "x".repeat(bytes)
}

#[tauri::command]
fn mark(name: String, value: Value, metrics: State<Metrics>) {
    metrics.mark(&name, value);
}

#[tauri::command]
fn fail(message: String, metrics: State<Metrics>) -> Result<(), String> {
    metrics.mark("error", json!(message));
    metrics.write("failed")
}

#[tauri::command]
fn done(metrics: State<Metrics>) -> Result<(), String> {
    metrics.write("done")
}

fn main() {
    let mut values = Map::new();
    values.insert("shell".into(), json!("tauri"));
    tauri::Builder::default()
        .manage(Metrics(Mutex::new(values)))
        .invoke_handler(tauri::generate_handler![ready, run_engine, rendered, payload, mark, fail, done])
        .run(tauri::generate_context!())
        .expect("the Tauri application failed to start");
}
