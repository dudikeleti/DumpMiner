//! The OpenAI API key the person types in the key window, kept in the system's credential store: Windows Credential
//! Manager, the macOS keychain, or the Secret Service on Linux. The page never has it: the key window gives it to the
//! shell, and the shell gives it to the host on the host's input, with a token the page never learns (`host.rs`).

use std::sync::{Arc, Mutex, MutexGuard, OnceLock};

use keyring_core::{CredentialStore, Entry, Error};
use serde::Serialize;

/// The service and user of the key's entry in the store: the app's identifier, and what the entry holds.
const SERVICE: &str = "io.github.dudikeleti.dumpminer";
const USER: &str = "openai-api-key";

/// The longest key the window takes. OpenAI's keys have under 200 characters; a longer text is not a key.
pub const MAX_KEY_CHARS: usize = 512;

/// The environment variable the host reads a key from when none is saved.
pub const ENVIRONMENT_VARIABLE: &str = "OPENAI_API_KEY";

/// What the key window shows: whether a key is saved, and where.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct KeyState {
    /// The store, as the window names it, such as "Windows Credential Manager".
    pub store: &'static str,
    /// The last 4 characters of the saved key, so the person can tell which key it is; null when none is saved.
    pub saved_ending: Option<String>,
    /// Whether the app's environment has `OPENAI_API_KEY` too, which the saved key then takes the place of.
    pub environment_key: bool,
    /// Why the store could not be read; null when it was.
    pub error: Option<String>,
}

/// The store, opened when it is first used: reading it can ask the person to unlock it, which only someone who chose
/// OpenAI should see.
pub struct Keys {
    store: OnceLock<Result<Arc<CredentialStore>, String>>,
    open: fn() -> Result<Arc<CredentialStore>, String>,
    /// One change or read at a time, so the host always ends up with the key the store holds.
    busy: Mutex<()>,
}

impl Default for Keys {
    fn default() -> Self {
        Self::with_store(platform_store)
    }
}

impl Keys {
    fn with_store(open: fn() -> Result<Arc<CredentialStore>, String>) -> Self {
        Self {
            store: OnceLock::new(),
            open,
            busy: Mutex::new(()),
        }
    }

    /// Holds off other reads and changes until the guard drops.
    pub fn lock(&self) -> MutexGuard<'_, ()> {
        self.busy.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
    }

    /// The saved key; none when none is saved.
    pub fn read(&self) -> Result<Option<String>, String> {
        match self.entry()?.get_password() {
            Ok(key) => Ok(Some(key)),
            Err(Error::NoEntry) => Ok(None),
            Err(error) => Err(failure("read the key saved in", &error)),
        }
    }

    /// Saves `key`, after checking it looks like one; returns it as saved, without the spaces around it.
    pub fn save(&self, key: &str) -> Result<String, String> {
        let key = check_key(key)?;
        self.entry()?
            .set_password(&key)
            .map_err(|error| failure("save the key in", &error))?;
        Ok(key)
    }

    /// Removes the saved key, if there is one.
    pub fn remove(&self) -> Result<(), String> {
        match self.entry()?.delete_credential() {
            Ok(()) | Err(Error::NoEntry) => Ok(()),
            Err(error) => Err(failure("remove the key from", &error)),
        }
    }

    /// What the key window shows.
    pub fn state(&self) -> KeyState {
        let (saved_ending, error) = match self.read() {
            Ok(key) => (key.map(|key| ending(&key)), None),
            Err(error) => (None, Some(error)),
        };
        KeyState {
            store: STORE_NAME,
            saved_ending,
            environment_key: std::env::var_os(ENVIRONMENT_VARIABLE).is_some_and(|value| !value.to_string_lossy().trim().is_empty()),
            error,
        }
    }

    fn entry(&self) -> Result<Entry, String> {
        let store = self.store.get_or_init(self.open).as_ref().map_err(Clone::clone)?;
        Entry::new_in_store(store, SERVICE, USER).map_err(|error| failure("use", &error))
    }
}

/// The store, as messages name it.
#[cfg(windows)]
const STORE_NAME: &str = "Windows Credential Manager";
#[cfg(target_os = "macos")]
const STORE_NAME: &str = "the macOS keychain";
#[cfg(all(unix, not(target_os = "macos")))]
const STORE_NAME: &str = "the system's keyring (Secret Service)";

#[cfg(windows)]
fn platform_store() -> Result<Arc<CredentialStore>, String> {
    windows_native_keyring_store::Store::new()
        .map(|store| store as Arc<CredentialStore>)
        .map_err(|error| failure("open", &error))
}

#[cfg(target_os = "macos")]
fn platform_store() -> Result<Arc<CredentialStore>, String> {
    apple_native_keyring_store::keychain::Store::new()
        .map(|store| store as Arc<CredentialStore>)
        .map_err(|error| failure("open", &error))
}

#[cfg(all(unix, not(target_os = "macos")))]
fn platform_store() -> Result<Arc<CredentialStore>, String> {
    dbus_secret_service_keyring_store::Store::new()
        .map(|store| store as Arc<CredentialStore>)
        .map_err(|error| failure("open", &error))
}

/// A store's error, which never holds the key: keyring-core's messages name what failed, not the secret.
fn failure(action: &str, error: &Error) -> String {
    match error {
        Error::NoStorageAccess(_) => {
            format!("DumpMiner could not {action} {STORE_NAME}, which may be locked: unlock it, then try again. ({error})")
        }
        _ => format!("DumpMiner could not {action} {STORE_NAME}: {error}."),
    }
}

/// The key without the spaces around it, when it can be one: one line of printable characters without spaces. The
/// person may have copied a line break or a space with it.
pub fn check_key(key: &str) -> Result<String, String> {
    let key = key.trim();
    if key.is_empty() {
        Err("Paste the key first.".to_owned())
    } else if key.chars().count() > MAX_KEY_CHARS {
        Err(format!(
            "This has more than {MAX_KEY_CHARS} characters, so it is not an API key: copy only the key."
        ))
    } else if key.chars().any(|c| c.is_whitespace() || c.is_control()) {
        Err("An API key has no spaces or line breaks: copy only the key.".to_owned())
    } else {
        Ok(key.to_owned())
    }
}

/// The last 4 characters of `key`, as OpenAI shows them in its list of keys.
fn ending(key: &str) -> String {
    let count = key.chars().count();
    key.chars().skip(count.saturating_sub(4)).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mock_store() -> Result<Arc<CredentialStore>, String> {
        keyring_core::mock::Store::new()
            .map(|store| store as Arc<CredentialStore>)
            .map_err(|error| error.to_string())
    }

    #[test]
    fn a_saved_key_is_read_back_until_it_is_removed() {
        let keys = Keys::with_store(mock_store);
        assert_eq!(keys.read(), Ok(None));

        assert_eq!(keys.save("  sk-proj-abc123XYZ\n").as_deref(), Ok("sk-proj-abc123XYZ"));
        assert_eq!(keys.read(), Ok(Some("sk-proj-abc123XYZ".to_owned())));
        assert_eq!(keys.state().saved_ending.as_deref(), Some("3XYZ"));

        keys.remove().unwrap();
        assert_eq!(keys.read(), Ok(None));
        assert_eq!(keys.state().saved_ending, None);
        // Removing what is not there is not an error.
        keys.remove().unwrap();
    }

    #[test]
    fn what_cannot_be_a_key_is_refused_and_not_saved() {
        let keys = Keys::with_store(mock_store);
        for (text, reason) in [
            ("   ", "Paste the key first."),
            ("sk-abc def", "no spaces"),
            ("sk-abc\ndef", "no spaces"),
            ("sk-abc\u{7}", "no spaces"),
        ] {
            let error = keys.save(text).unwrap_err();
            assert!(error.contains(reason), "{text:?}: {error}");
        }

        assert!(keys.save(&"k".repeat(MAX_KEY_CHARS)).is_ok());
        assert!(keys.save(&"k".repeat(MAX_KEY_CHARS + 1)).unwrap_err().contains("not an API key"));
        assert_eq!(keys.read().map(|key| key.map(|key| key.len())), Ok(Some(MAX_KEY_CHARS)));
    }

    #[test]
    fn a_store_that_cannot_be_opened_is_reported_in_every_answer() {
        let keys = Keys::with_store(|| Err("DumpMiner could not open the test store: no service.".to_owned()));

        assert_eq!(keys.read(), Err("DumpMiner could not open the test store: no service.".to_owned()));
        assert!(keys.save("sk-abc").is_err());
        let state = keys.state();
        assert_eq!(state.saved_ending, None);
        assert_eq!(state.error.as_deref(), Some("DumpMiner could not open the test store: no service."));
    }

    #[test]
    fn a_failure_of_the_store_names_it_and_not_the_key() {
        let keys = Keys::with_store(mock_store);
        keys.save("sk-secret-1234").unwrap();
        let entry = keys.entry().unwrap();
        let mock: &keyring_core::mock::Cred = entry.as_any().downcast_ref().unwrap();
        mock.set_error(Error::NoStorageAccess(Box::new(std::io::Error::other("locked"))));

        let error = keys.read().unwrap_err();

        assert!(
            error.starts_with(&format!("DumpMiner could not read the key saved in {STORE_NAME}")),
            "{error}"
        );
        assert!(error.contains("which may be locked: unlock it, then try again"), "{error}");
        assert!(error.contains("(Couldn't access platform storage: locked)"), "{error}");
        assert!(!error.contains("sk-secret"), "{error}");
    }

    #[test]
    fn the_ending_has_the_last_four_characters() {
        assert_eq!(ending("sk-proj-abcd1234"), "1234");
        assert_eq!(ending("ab"), "ab");
    }

    /// The system's own store, where the machine has one and `DUMPMINER_TEST_KEY_STORE` is 1: CI's Windows and macOS
    /// runners have one, and Linux has one with a Secret Service such as GNOME Keyring.
    #[test]
    fn the_systems_store_keeps_a_key() {
        if std::env::var("DUMPMINER_TEST_KEY_STORE").as_deref() != Ok("1") {
            return;
        }

        let store = platform_store().unwrap();
        let entry = Entry::new_in_store(&store, SERVICE, "test-key").unwrap();
        entry.set_password("sk-test-0123456789").unwrap();
        assert_eq!(entry.get_password().unwrap(), "sk-test-0123456789");
        entry.delete_credential().unwrap();
        assert!(matches!(entry.get_password(), Err(Error::NoEntry)));
    }
}
