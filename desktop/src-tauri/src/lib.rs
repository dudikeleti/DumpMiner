//! The DumpMiner desktop app's shell: it opens the window that shows the page, starts the DumpMiner host, and passes
//! lines between them without reading them (docs/desktop.md). All of the app's logic is in the host and the page.

mod host;
mod host_log;
mod keys;
mod look;
mod navigation;
mod opened;
#[cfg(feature = "smoke-test")]
mod smoke;
mod update;

use std::io::Write as _;

use host::{Host, HostEvent, Symbols};
use keys::{KeyState, Keys};
use look::{Look, Looks};
use opened::Opened;
use tauri::ipc::Channel;
use tauri::webview::NewWindowResponse;
use tauri::{AppHandle, Emitter, Manager, RunEvent, State, WebviewUrl, WebviewWindowBuilder};
use update::{Available, Pending, Progress};

/// Starts a host for the page, with the symbol servers its settings chose; the host's lines, and then its exit, arrive
/// on `events`. A page that loads again, or that changes those settings, gets a new host, and the previous one stops.
#[tauri::command]
async fn host_start(app: AppHandle, host: State<'_, Host>, events: Channel<HostEvent>, symbols: Option<Symbols>) -> Result<(), String> {
    let executable = host::executable(&app)?;
    let args = host::options(&symbols.unwrap_or_default())?;
    host.start(&executable, &args, move |event| events.send(event).is_ok())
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

/// Gives every window the page's look, and keeps it for the windows that open later and the next start.
#[tauri::command]
async fn window_look(app: AppHandle, looks: State<'_, Looks>, look: Look) -> Result<(), String> {
    looks.set(look);
    for window in app.webview_windows().values() {
        look.to_window(window).map_err(|error| error.to_string())?;
    }

    Ok(())
}

/// The window in which the person types the OpenAI key. Only its page may save, remove or see the end of the key
/// (capabilities/key.json): the main window's page shows text from dumps, and never has the key.
const KEY_WINDOW: &str = "key";

/// What the main window hears when the saved key changed, so that it checks OpenAI again.
const KEY_CHANGED: &str = "openai-key-changed";

/// Opens the key window, or brings it forward.
#[tauri::command]
async fn key_window_open(app: AppHandle) -> Result<(), String> {
    if let Some(window) = app.get_webview_window(KEY_WINDOW) {
        return window.set_focus().map_err(|error| error.to_string());
    }

    let builder = WebviewWindowBuilder::new(&app, KEY_WINDOW, WebviewUrl::App("key.html".into()));
    let mut window = app
        .state::<Looks>()
        .get()
        .to_builder(builder)
        .title("OpenAI API key")
        .inner_size(560.0, 440.0)
        .min_inner_size(420.0, 360.0)
        .center()
        .on_navigation(|url| navigation::allowed(url, tauri::is_dev()))
        .on_new_window(|_, _| NewWindowResponse::Deny);
    if let Some(main) = app.get_webview_window("main") {
        // Kept above the main window, like a dialog.
        window = window.parent(&main).map_err(|error| error.to_string())?;
    }

    window.build().map(drop).map_err(|error| error.to_string())
}

/// Gives the page's host the saved OpenAI key, once per host. The page asks before it uses OpenAI, so the store,
/// which can ask the person to unlock it, is read only for someone who chose OpenAI.
#[tauri::command]
async fn openai_key_load(app: AppHandle) -> Result<(), String> {
    blocking(app, |app| {
        let keys = app.state::<Keys>();
        let _busy = keys.lock();
        let host = app.state::<Host>();
        if !host.has_key() {
            match keys.read() {
                Ok(key) => host.give_key(Ok(key.as_deref())),
                Err(error) => host.give_key(Err(&error)),
            }
        }

        Ok(())
    })
    .await
}

/// Whether a key is saved, where, and how it ends: what the key window shows.
#[tauri::command]
async fn openai_key_state(app: AppHandle) -> Result<KeyState, String> {
    blocking(app, |app| Ok(app.state::<Keys>().state())).await
}

/// Saves the key the person typed in the key window, and gives it to the host.
#[tauri::command]
async fn openai_key_save(app: AppHandle, key: String) -> Result<(), String> {
    blocking(app, move |app| {
        let keys = app.state::<Keys>();
        let _busy = keys.lock();
        let saved = keys.save(&key)?;
        app.state::<Host>().give_key(Ok(Some(&saved)));
        let _ = app.emit_to("main", KEY_CHANGED, ());
        Ok(())
    })
    .await
}

/// Removes the saved key; the host goes back to the one in its environment, if any.
#[tauri::command]
async fn openai_key_remove(app: AppHandle) -> Result<(), String> {
    blocking(app, |app| {
        let keys = app.state::<Keys>();
        let _busy = keys.lock();
        keys.remove()?;
        app.state::<Host>().give_key(Ok(None));
        let _ = app.emit_to("main", KEY_CHANGED, ());
        Ok(())
    })
    .await
}

/// Runs `work` off the async runtime's threads: a credential store can wait for the person to unlock it.
async fn blocking<T: Send + 'static>(
    app: AppHandle,
    work: impl FnOnce(&AppHandle) -> Result<T, String> + Send + 'static,
) -> Result<T, String> {
    tauri::async_runtime::spawn_blocking(move || work(&app))
        .await
        .map_err(|error| error.to_string())?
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
        .manage(Keys::default())
        .manage(Pending::default())
        .manage(Opened::from_args(std::env::args_os()));
    #[cfg(not(feature = "smoke-test"))]
    let builder = builder.invoke_handler(tauri::generate_handler![
        host_start,
        host_send,
        host_stop,
        opened_paths,
        update_check,
        update_install,
        window_look,
        key_window_open,
        openai_key_load,
        openai_key_state,
        openai_key_save,
        openai_key_remove
    ]);
    #[cfg(feature = "smoke-test")]
    let builder = builder.invoke_handler(tauri::generate_handler![
        host_start,
        host_send,
        host_stop,
        opened_paths,
        update_check,
        update_install,
        window_look,
        key_window_open,
        openai_key_load,
        openai_key_state,
        openai_key_save,
        openai_key_remove,
        smoke::launch_test_mark,
        smoke::launch_test_report
    ]);

    builder
        .setup(|app| {
            let config = app.config().app.windows.first().ok_or("tauri.conf.json defines no window")?.clone();
            let looks = Looks::load(app.path().app_config_dir().ok().map(|folder| folder.join("look.json")));
            // The page shows text from the dump; a script injected there must not take the window elsewhere, where
            // it could send what the page shows, or open other windows.
            let window = looks
                .get()
                .to_builder(WebviewWindowBuilder::from_config(app, &config)?)
                .on_navigation(|url| navigation::allowed(url, tauri::is_dev()))
                .on_new_window(|_, _| NewWindowResponse::Deny);
            #[cfg(feature = "smoke-test")]
            let window = window.initialization_script(smoke::initialization_script());
            app.manage(looks);
            window.build()?;

            // The app has no console, so what its host writes to standard error is kept in a log for bug reports.
            let first_line = format!(
                "DumpMiner {} on {} {}",
                app.package_info().version,
                std::env::consts::OS,
                std::env::consts::ARCH
            );
            let kept = app
                .path()
                .app_log_dir()
                .map_err(|error| format!("The app's log folder is unknown: {error}"))
                .and_then(|folder| app.state::<Host>().keep_log(&folder, &first_line));
            if let Err(error) = kept {
                let _ = writeln!(std::io::stderr(), "{error}");
            }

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
