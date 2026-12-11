//! Dumps the operating system asks the app to open: paths on the command line, as "Open with" passes them on Windows and
//! Linux, and files that macOS sends to the app, also once it runs. The page takes them and opens them as it opens a
//! file the person chose; the host checks every path the page sends.

use std::ffi::OsString;
use std::path::PathBuf;
use std::sync::{Mutex, MutexGuard};

/// The event that tells the page that paths are waiting; it then takes them with the `opened_paths` command. Only macOS
/// sends paths to an app that runs.
#[cfg(target_os = "macos")]
pub const EVENT: &str = "dumpminer://opened";

/// Paths waiting for the page, in the order they came.
#[derive(Default)]
pub struct Opened {
    paths: Mutex<Vec<String>>,
}

impl Opened {
    /// The paths on the app's command line, without the program itself.
    pub fn from_args(args: impl IntoIterator<Item = OsString>) -> Self {
        let opened = Self::default();
        opened.add(
            args.into_iter()
                .skip(1)
                .filter(|arg| !arg.to_string_lossy().starts_with('-'))
                .map(PathBuf::from),
        );
        opened
    }

    /// Adds paths, made absolute against the current folder. A path that is not Unicode is left out: the host's
    /// protocol is JSON, and a path changed to fit it would name another file.
    pub fn add(&self, paths: impl IntoIterator<Item = PathBuf>) -> bool {
        let mut waiting = self.lock();
        let before = waiting.len();
        waiting.extend(
            paths
                .into_iter()
                .filter_map(|path| std::path::absolute(&path).ok())
                .filter_map(|path| path.to_str().map(str::to_owned)),
        );
        waiting.len() > before
    }

    /// Returns the paths that wait, and forgets them.
    pub fn take(&self) -> Vec<String> {
        std::mem::take(&mut *self.lock())
    }

    fn lock(&self) -> MutexGuard<'_, Vec<String>> {
        self.paths.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn args(list: &[&str]) -> Vec<OsString> {
        list.iter().map(OsString::from).collect()
    }

    #[test]
    fn the_program_and_options_are_not_paths() {
        let opened = Opened::from_args(args(&["dumpminer-desktop", "--some-flag", "-psn_0_1"]));
        assert_eq!(opened.take(), Vec::<String>::new());
    }

    #[test]
    fn paths_are_made_absolute_and_kept_in_order() {
        let current = std::env::current_dir().unwrap();
        let first = current.join("a.dmp");
        let opened = Opened::from_args(vec![
            OsString::from("dumpminer-desktop"),
            first.clone().into_os_string(),
            OsString::from("b.dmp"),
        ]);

        assert_eq!(
            opened.take(),
            vec![
                first.to_str().unwrap().to_owned(),
                current.join("b.dmp").to_str().unwrap().to_owned()
            ]
        );
        assert_eq!(opened.take(), Vec::<String>::new(), "taking the paths forgets them");
    }

    #[test]
    fn adding_says_whether_anything_new_waits() {
        let opened = Opened::default();
        assert!(!opened.add(Vec::new()));
        assert!(opened.add(vec![PathBuf::from("c.dmp")]));
        assert_eq!(opened.take().len(), 1);
    }

    #[cfg(unix)]
    #[test]
    fn a_path_that_is_not_unicode_is_left_out() {
        use std::os::unix::ffi::OsStringExt;

        let opened = Opened::from_args(vec![
            OsString::from("dumpminer-desktop"),
            OsString::from_vec(vec![b'/', 0xff, b'x']),
        ]);
        assert_eq!(opened.take(), Vec::<String>::new());
    }
}
