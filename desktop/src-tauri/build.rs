fn main() {
    // Listing the app's own commands makes them need a permission, so only the capabilities in capabilities/ grant
    // them, each to its own window. The launch_test_ commands exist only in CI's launch-test builds, which grant them at run
    // time.
    let commands = &[
        "host_start",
        "host_send",
        "host_stop",
        "opened_paths",
        "update_check",
        "update_install",
        "window_look",
        "key_window_open",
        "openai_key_load",
        "openai_key_state",
        "openai_key_save",
        "openai_key_remove",
        "launch_test_mark",
        "launch_test_report",
    ];
    tauri_build::try_build(tauri_build::Attributes::new().app_manifest(tauri_build::AppManifest::new().commands(commands)))
        .expect("the Tauri build script failed");
}
