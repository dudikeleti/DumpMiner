//! The DumpMiner desktop app's shell: it opens the window that shows the page, starts the DumpMiner host, and passes
//! lines between them without reading them (docs/desktop.md). All of the app's logic is in the host and the page.

mod host;
mod navigation;
#[cfg(feature = "smoke-test")]
mod smoke;

use host::{Host, HostEvent};
use tauri::ipc::Channel;
use tauri::webview::NewWindowResponse;
use tauri::{AppHandle, Manager, RunEvent, State, WebviewWindowBuilder};

/// Starts a host for the page; the host's lines, and then its exit, arrive on `events`. A page that loads again gets
/// a new host, and the previous one stops.
#[tauri::command]
async fn host_start(app: AppHandle, host: State<'_, Host>, events: Channel<HostEvent>) -> Result<(), String> {
    let executable = host::executable(&app)?;
    host.start(&executable, &host::options(), move |event| events.send(event).is_ok())
}

/// Sends one line from the page to the host.
#[tauri::command]
async fn host_send(host: State<'_, Host>, line: String) -> Result<(), String> {
    host.send(&line)
}

/// Stops the page's host, as when the page gives up on it.
#[tauri::command]
async fn host_stop(host: State<'_, Host>) -> Result<(), String> {
    host.stop();
    Ok(())
}

/// Runs the app until its window closes.
///
/// # Panics
///
/// When the window cannot be created, such as when the system has no web view.
pub fn run() {
    let builder = tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .manage(Host::default());
    #[cfg(not(feature = "smoke-test"))]
    let builder = builder.invoke_handler(tauri::generate_handler![host_start, host_send, host_stop]);
    #[cfg(feature = "smoke-test")]
    let builder = builder.invoke_handler(tauri::generate_handler![
        host_start,
        host_send,
        host_stop,
        smoke::launch_test_rendered
    ]);

    builder
        .setup(|app| {
            let config = app.config().app.windows.first().ok_or("tauri.conf.json defines no window")?.clone();
            // The page shows text from the dump; a script injected there must not take the window elsewhere, where
            // it could send what the page shows, or open other windows.
            let window = WebviewWindowBuilder::from_config(app, &config)?
                .on_navigation(|url| navigation::allowed(url, tauri::is_dev()))
                .on_new_window(|_, _| NewWindowResponse::Deny);
            #[cfg(feature = "smoke-test")]
            let window = window.initialization_script(smoke::INITIALIZATION_SCRIPT);
            window.build()?;

            #[cfg(feature = "smoke-test")]
            smoke::start(app.handle())?;
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("DumpMiner could not open its window")
        .run(|app, event| {
            if let RunEvent::Exit = event {
                app.state::<Host>().shutdown();
            }
        });
}
