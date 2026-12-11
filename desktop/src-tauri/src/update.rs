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
