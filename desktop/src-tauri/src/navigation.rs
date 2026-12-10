//! Where the window may go: only to the app's own page.

use tauri::Url;

/// The origin of the development server in tauri.conf.json, which `tauri dev` loads.
const DEV_ORIGIN: &str = "http://127.0.0.1:5173";

/// Whether the window may navigate to `url`: the page the app ships, served as `tauri://localhost` on Linux and macOS
/// and `http://tauri.localhost` on Windows, or the development server in a development build.
pub fn allowed(url: &Url, dev: bool) -> bool {
    match (url.scheme(), url.host_str()) {
        ("tauri", Some("localhost")) | ("http" | "https", Some("tauri.localhost")) => url.port().is_none(),
        _ => dev && url.origin().ascii_serialization() == DEV_ORIGIN,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn allowed_str(url: &str, dev: bool) -> bool {
        allowed(&Url::parse(url).unwrap(), dev)
    }

    #[test]
    fn the_apps_own_page_is_allowed() {
        assert!(allowed_str("tauri://localhost/index.html", false));
        assert!(allowed_str("http://tauri.localhost/", false));
        assert!(allowed_str("https://tauri.localhost/assets/index.js", false));
    }

    #[test]
    fn other_sites_and_schemes_are_refused() {
        for url in [
            "https://example.com/?d=secret",
            "http://tauri.localhost.example.com/",
            "http://localhost/",
            "http://tauri.localhost:8080/",
            "file:///etc/passwd",
            "data:text/html,hi",
            "javascript:alert(1)",
        ] {
            assert!(!allowed_str(url, false), "{url}");
            assert!(!allowed_str(url, true), "{url} in development");
        }
    }

    #[test]
    fn the_development_server_only_in_development() {
        assert!(allowed_str("http://127.0.0.1:5173/src/main.tsx", true));
        assert!(!allowed_str("http://127.0.0.1:5173/", false));
        assert!(!allowed_str("http://127.0.0.1:5174/", true));
    }
}
