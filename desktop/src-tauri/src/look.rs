//! How the page looks, given to every window: the title bar takes the page's theme, and a window shows the page's
//! background until its page paints, instead of a white flash. The main window's page sends the look whenever it
//! changes; the shell keeps the last one for the windows that open later and for the next start.

use std::path::PathBuf;
use std::sync::{Mutex, PoisonError};

use serde::{Deserialize, Serialize};
use tauri::window::Color;
use tauri::{Manager, Runtime, Theme, WebviewWindow, WebviewWindowBuilder};

/// What the windows take from the page.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct Look {
    /// The title bar's theme; none follows the system, as the page does then.
    pub theme: Option<Theme>,
    /// The page's background, red, green and blue; none until a page first sent it.
    pub background: Option<[u8; 3]>,
}

impl Look {
    fn color(self) -> Option<Color> {
        self.background.map(|[red, green, blue]| Color(red, green, blue, 255))
    }

    /// Gives a window that is about to open this look.
    pub fn to_builder<R: Runtime, M: Manager<R>>(self, builder: WebviewWindowBuilder<'_, R, M>) -> WebviewWindowBuilder<'_, R, M> {
        let builder = builder.theme(self.theme);
        match self.color() {
            Some(color) => builder.background_color(color),
            None => builder,
        }
    }

    /// Gives an open window this look.
    pub fn to_window<R: Runtime>(self, window: &WebviewWindow<R>) -> tauri::Result<()> {
        window.set_theme(self.theme)?;
        match self.color() {
            Some(color) => window.set_background_color(Some(color)),
            None => Ok(()),
        }
    }
}

/// The last look the page sent, and the file that keeps it for the next start.
pub struct Looks {
    look: Mutex<Look>,
    file: Option<PathBuf>,
}

impl Looks {
    /// The look kept in `file`; the default when there is none, or it cannot be read.
    pub fn load(file: Option<PathBuf>) -> Self {
        let look = file
            .as_ref()
            .and_then(|file| std::fs::read(file).ok())
            .and_then(|bytes| serde_json::from_slice(&bytes).ok())
            .unwrap_or_default();
        Self {
            look: Mutex::new(look),
            file,
        }
    }

    pub fn get(&self) -> Look {
        *self.look.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Keeps `look`, also in the file when it changed. The file is only a hint for the next start: when it cannot be
    /// written, the next start opens with the system's look, as before the page first sent one.
    pub fn set(&self, look: Look) {
        let mut kept = self.look.lock().unwrap_or_else(PoisonError::into_inner);
        if *kept == look {
            return;
        }

        *kept = look;
        if let Some(file) = &self.file {
            let _ = file
                .parent()
                .map_or(Ok(()), std::fs::create_dir_all)
                .and_then(|()| std::fs::write(file, serde_json::to_vec(&look).unwrap_or_default()));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn file(name: &str) -> PathBuf {
        std::env::temp_dir()
            .join(format!("dumpminer-look-{}-{name}", std::process::id()))
            .join("look.json")
    }

    #[test]
    fn reads_the_look_the_page_sends() {
        let look: Look = serde_json::from_str(r#"{"theme":"dark","background":[14,17,22]}"#).unwrap();
        assert_eq!(
            look,
            Look {
                theme: Some(Theme::Dark),
                background: Some([14, 17, 22])
            }
        );
        let follows: Look = serde_json::from_str(r#"{"theme":null,"background":[255,255,255]}"#).unwrap();
        assert_eq!(
            follows,
            Look {
                theme: None,
                background: Some([255, 255, 255])
            }
        );
    }

    #[test]
    fn keeps_the_look_for_the_next_start() {
        let path = file("kept");
        let looks = Looks::load(Some(path.clone()));
        assert_eq!(looks.get(), Look::default());

        let look = Look {
            theme: Some(Theme::Light),
            background: Some([255, 255, 255]),
        };
        looks.set(look);
        assert_eq!(looks.get(), look);
        assert_eq!(Looks::load(Some(path.clone())).get(), look);
        std::fs::remove_dir_all(path.parent().unwrap()).unwrap();
    }

    #[test]
    fn starts_with_the_system_look_when_the_file_is_not_one() {
        let path = file("garbled");
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(&path, b"not a look").unwrap();
        assert_eq!(Looks::load(Some(path.clone())).get(), Look::default());
        assert_eq!(Looks::load(None).get(), Look::default());
        std::fs::remove_dir_all(path.parent().unwrap()).unwrap();
    }
}
