//! The DumpMiner desktop app's shell: it opens the window that shows the page, starts the DumpMiner host, and passes
//! lines between them without reading them (docs/desktop.md). All of the app's logic is in the host and the page.

mod host;
mod navigation;
mod opened;
#[cfg(feature = "smoke-test")]
mod smoke;
mod update;

use host::{Host, HostEvent};
use opened::Opened;
use tauri::ipc::Channel;
use tauri::webview::NewWindowResponse;
use tauri::{AppHandle, Manager, RunEvent, State, WebviewWindowBuilder};
use update::{Available, Pending, Progress};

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

/// Returns the dumps the operating system asked the app to open since the page last asked, and forgets them.
#[tauri::command]
async fn opened_paths(opened: State<'_, Opened>) -> Result<Vec<String>, String> {
    Ok(opened.take())
}

/// Asks whether a release newer than the app exists. Only the page's request does: the app never checks by itself.
#[tauri::command]
async fn update_check(app: AppHandle, pending: State<'_, Pending>) -> Result<Option<Available>, String> {
    pending.check(&app).await
}

/// Installs the release the last check found and starts the app again.
#[tauri::command]
async fn update_install(app: AppHandle, pending: State<'_, Pending>, progress: Channel<Progress>) -> Result<(), String> {
    pending.install(&app, &progress).await
}

/// Runs the app until its window closes.
///
/// # Panics
///
/// When the window cannot be created, such as when the system has no web view.
pub fn run() {
    let builder = tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .manage(Host::default())
        .manage(Pending::default())
        .manage(Opened::from_args(std::env::args_os()));
    #[cfg(not(feature = "smoke-test"))]
    let builder = builder.invoke_handler(tauri::generate_handler![
        host_start,
        host_send,
        host_stop,
        opened_paths,
        update_check,
        update_install
    ]);
    #[cfg(feature = "smoke-test")]
    let builder = builder.invoke_handler(tauri::generate_handler![
        host_start,
        host_send,
        host_stop,
        opened_paths,
        update_check,
        update_install,
        smoke::launch_test_mark,
        smoke::launch_test_report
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
            let window = window.initialization_script(smoke::initialization_script());
            window.build()?;

            // Only installers update themselves: the release build's configuration names where releases come from
            // and the key that signs them (tauri.release.conf.json).
            if update::configured(app.handle()) {
                app.handle().plugin(tauri_plugin_updater::Builder::new().build())?;
            }

            #[cfg(feature = "smoke-test")]
            smoke::start(app.handle())?;
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("DumpMiner could not open its window")
        .run(|app, event| match event {
            RunEvent::Exit => app.state::<Host>().shutdown(),
            // Files opened from Finder, also while the app runs, come as events rather than arguments.
            #[cfg(target_os = "macos")]
            RunEvent::Opened { urls } => {
                let paths = urls.into_iter().filter_map(|url| url.to_file_path().ok());
                if app.state::<Opened>().add(paths) {
                    let _ = tauri::Emitter::emit_to(app, "main", opened::EVENT, ());
                }
            }
            _ => {}
        });
}
