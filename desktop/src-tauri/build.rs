fn main() {
    // Listing the app's own commands makes them need a permission, so only the capabilities in capabilities/ grant
    // them, to the main window. launch_test_rendered exists only in CI's launch-test builds, which grant it at run time.
    let commands = &["host_start", "host_send", "host_stop", "launch_test_rendered"];
    tauri_build::try_build(tauri_build::Attributes::new().app_manifest(tauri_build::AppManifest::new().commands(commands)))
        .expect("the Tauri build script failed");
}
