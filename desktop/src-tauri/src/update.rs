//! Updates on request: the page asks whether a newer release exists, and once the person agrees, the app downloads
//! it, checks its signature, installs it and starts again. Nothing goes to the network unless the page asks.

use std::sync::{Mutex, PoisonError};

use serde::Serialize;
use tauri::ipc::Channel;
use tauri::{AppHandle, Manager};
use tauri_plugin_updater::{Update, UpdaterExt};

use crate::host::Host;

/// The update the page was last told about, until it is installed or another check replaces it.
#[derive(Default)]
pub struct Pending(Mutex<Option<Update>>);

/// A release newer than the app.
#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Available {
    pub version: String,
    pub notes: Option<String>,
}

/// How much of the update has arrived; `total` is unknown when the server does not say.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Progress {
    pub received: u64,
    pub total: Option<u64>,
}

/// Where a person finds the releases a test build cannot install by itself.
const RELEASES: &str = "https://github.com/dudikeleti/DumpMiner/releases/latest";

/// Whether this build knows where its releases are and which key signs them.
pub fn configured(app: &AppHandle) -> bool {
    app.config().plugins.0.contains_key("updater")
}

impl Pending {
    /// Asks the release endpoint in the configuration for a newer release, and keeps it for [`Pending::install`].
    pub async fn check(&self, app: &AppHandle) -> Result<Option<Available>, String> {
        if !configured(app) {
            return Err("This build of DumpMiner does not update itself. Installed releases do.".into());
        }
        let version = app.package_info().version.to_string();
        if test_build(&version) {
            return Err(format!(
                "DumpMiner {version} is a test build: its updates are signed with a key that releases do not use, so it \
                 cannot install one. Install the latest release from {RELEASES}."
            ));
        }

        let handle = app.clone();
        let update = app
            .updater_builder()
            // On Windows the installer replaces the app, which exits at once rather than through its event loop.
            .on_before_exit(move || handle.state::<Host>().shutdown())
            .build()
            .map_err(|error| error.to_string())?
            .check()
            .await
            .map_err(|error| error.to_string())?;
        let available = update.as_ref().map(|update| Available {
            version: update.version.clone(),
            notes: update.body.clone(),
        });
        *self.lock() = update;
        Ok(available)
    }

    /// Installs the update the last check found, reporting the download on `progress`, then starts the app again.
    pub async fn install(&self, app: &AppHandle, progress: &Channel<Progress>) -> Result<(), String> {
        let update = self
            .lock()
            .take()
            .ok_or("There is no update to install. Check for updates first.")?;
        let mut received = 0u64;
        let mut reported = Progress { received, total: None };
        update
            .download_and_install(
                |chunk, total| {
                    received += chunk as u64;
                    let now = Progress { received, total };
                    if reported.total != total || percent(now) != percent(reported) {
                        reported = now;
                        let _ = progress.send(now);
                    }
                },
                || {},
            )
            .await
            .map_err(|error| error.to_string())?;
        app.request_restart();
        Ok(())
    }

    fn lock(&self) -> std::sync::MutexGuard<'_, Option<Update>> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// Whether `version` is that of a test build: the release workflow names a build of a commit, not of a release tag,
/// X.Y.Z-dev.N and signs it with a throwaway key, so a release's signature would fail its check.
fn test_build(version: &str) -> bool {
    version
        .split_once('-')
        .is_some_and(|(_, prerelease)| prerelease.starts_with("dev."))
}

/// The whole percent of the download that arrived, so that the page hears of each step once and not of every chunk.
fn percent(progress: Progress) -> Option<u64> {
    progress
        .total
        .filter(|total| *total > 0)
        .map(|total| progress.received.min(total) * 100 / total)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn percent_counts_whole_steps() {
        assert_eq!(
            percent(Progress {
                received: 0,
                total: Some(200)
            }),
            Some(0)
        );
        assert_eq!(
            percent(Progress {
                received: 199,
                total: Some(200)
            }),
            Some(99)
        );
        assert_eq!(
            percent(Progress {
                received: 300,
                total: Some(200)
            }),
            Some(100)
        );
    }

    #[test]
    fn only_a_build_of_a_commit_is_a_test_build() {
        assert!(test_build("2.0.0-dev.212"));
        assert!(test_build("2.1.0-dev.1"));
        assert!(!test_build("2.0.0"));
        assert!(!test_build("2.0.0-rc.3"));
        assert!(!test_build("0.0.2"));
    }

    #[test]
    fn percent_is_unknown_without_a_total() {
        assert_eq!(percent(Progress { received: 10, total: None }), None);
        assert_eq!(
            percent(Progress {
                received: 10,
                total: Some(0)
            }),
            None
        );
    }
}
