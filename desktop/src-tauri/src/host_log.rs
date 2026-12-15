//! The host's log: what the host and its engines write to standard error, which the app shows nowhere (it has no
//! console), kept in a file that a person can attach to a bug report. Each start of the app writes a file of its own,
//! so that two windows never write the same one, and the newest few are kept.

use std::fs::{self, File};
use std::io::{self, Write};
use std::path::{Path, PathBuf};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{SystemTime, UNIX_EPOCH};

/// How many logs are kept: this start's and the ones before it.
const KEPT: usize = 10;

/// Past this size a log takes one last line that says so, and no more. A host that writes this much is broken in a way
/// its first lines tell.
const MAX_BYTES: u64 = 16 * 1024 * 1024;

const PREFIX: &str = "host-";
const EXTENSION: &str = ".log";

/// The log of this start of the app, shared by the hosts it starts one after another.
pub struct HostLog {
    path: PathBuf,
    file: Mutex<Written>,
}

struct Written {
    file: File,
    bytes: u64,
    full: bool,
}

impl HostLog {
    /// Starts a log in `folder`, named after the time and this process, and removes the oldest ones beyond those kept.
    pub fn create(folder: &Path, now: SystemTime) -> io::Result<Self> {
        fs::create_dir_all(folder)?;
        let name = format!("{PREFIX}{}-{}{EXTENSION}", timestamp(now).replace(':', "-"), std::process::id());
        let path = folder.join(name);
        let file = File::create(&path)?;
        remove_old(folder, KEPT);
        Ok(Self {
            path,
            file: Mutex::new(Written {
                file,
                bytes: 0,
                full: false,
            }),
        })
    }

    pub fn path(&self) -> &Path {
        &self.path
    }

    /// Adds `text` as one line that starts with the time. Once the log is full, one line says so and later lines are
    /// dropped; the host's output is still read, so that it never waits on a full pipe.
    pub fn write_line(&self, now: SystemTime, text: &str) {
        let mut written = self.lock();
        if written.full {
            return;
        }

        let line = format!("{} {text}\n", timestamp(now));
        let line = if written.bytes + line.len() as u64 > MAX_BYTES {
            written.full = true;
            format!(
                "{} The log reached {} MiB; later lines are left out.\n",
                timestamp(now),
                MAX_BYTES / (1024 * 1024)
            )
        } else {
            line
        };

        // Written at once: the lines that matter most come just before a crash.
        if written.file.write_all(line.as_bytes()).and_then(|()| written.file.flush()).is_ok() {
            written.bytes += line.len() as u64;
        }
    }

    fn lock(&self) -> MutexGuard<'_, Written> {
        self.file.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

/// Removes the oldest logs in `folder` until `kept` remain. Their names start with the time, so they sort by it.
fn remove_old(folder: &Path, kept: usize) {
    let Ok(entries) = fs::read_dir(folder) else {
        return;
    };

    let mut logs: Vec<PathBuf> = entries
        .filter_map(Result::ok)
        .map(|entry| entry.path())
        .filter(|path| {
            path.file_name()
                .and_then(|name| name.to_str())
                .is_some_and(|name| name.starts_with(PREFIX) && name.ends_with(EXTENSION))
        })
        .collect();
    logs.sort();
    let extra = logs.len().saturating_sub(kept);
    for old in &logs[..extra] {
        // A log that another start of the app still writes may refuse; it goes next time.
        let _ = fs::remove_file(old);
    }
}

/// `time` in UTC as `2026-12-15T17:30:05.123Z`.
fn timestamp(time: SystemTime) -> String {
    let since = time.duration_since(UNIX_EPOCH).unwrap_or_default();
    let seconds = since.as_secs();
    let (year, month, day) = civil_from_days(seconds / 86_400);
    let of_day = seconds % 86_400;
    format!(
        "{year:04}-{month:02}-{day:02}T{:02}:{:02}:{:02}.{:03}Z",
        of_day / 3600,
        of_day / 60 % 60,
        of_day % 60,
        since.subsec_millis()
    )
}

/// The date of a day counted from 1970-01-01, in the proleptic Gregorian calendar (Howard Hinnant's algorithm).
fn civil_from_days(days: u64) -> (u64, u64, u64) {
    let z = days + 719_468;
    let era = z / 146_097;
    let day_of_era = z % 146_097;
    let year_of_era = (day_of_era - day_of_era / 1460 + day_of_era / 36_524 - day_of_era / 146_096) / 365;
    let day_of_year = day_of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let month_index = (5 * day_of_year + 2) / 153;
    let day = day_of_year - (153 * month_index + 2) / 5 + 1;
    let month = if month_index < 10 { month_index + 3 } else { month_index - 9 };
    let year = year_of_era + era * 400 + u64::from(month <= 2);
    (year, month, day)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    fn at(seconds: u64, millis: u64) -> SystemTime {
        UNIX_EPOCH + Duration::from_secs(seconds) + Duration::from_millis(millis)
    }

    fn folder(name: &str) -> PathBuf {
        let folder = std::env::temp_dir().join(format!("dumpminer-log-test-{name}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&folder);
        folder
    }

    #[test]
    fn times_are_written_in_utc() {
        assert_eq!(timestamp(at(0, 0)), "1970-01-01T00:00:00.000Z");
        assert_eq!(timestamp(at(951_782_400, 7)), "2000-02-29T00:00:00.007Z");
        assert_eq!(timestamp(at(1_797_355_805, 123)), "2026-12-15T17:30:05.123Z");
        assert_eq!(timestamp(at(4_107_542_399, 999)), "2100-02-28T23:59:59.999Z");
    }

    #[test]
    fn each_line_starts_with_its_time() {
        let folder = folder("lines");
        let log = HostLog::create(&folder, at(1_797_355_805, 0)).unwrap();
        log.write_line(at(1_797_355_806, 250), "The open request failed: boom");
        log.write_line(at(1_797_355_807, 0), "   at DumpMiner.Engine...");

        let name = log.path().file_name().unwrap().to_str().unwrap().to_owned();
        assert_eq!(name, format!("host-2026-12-15T17-30-05.000Z-{}.log", std::process::id()));
        assert_eq!(
            fs::read_to_string(log.path()).unwrap(),
            "2026-12-15T17:30:06.250Z The open request failed: boom\n2026-12-15T17:30:07.000Z    at DumpMiner.Engine...\n"
        );
        fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_full_log_says_so_once_and_takes_no_more() {
        let folder = folder("full");
        let log = HostLog::create(&folder, at(0, 0)).unwrap();
        let megabyte = "x".repeat(1024 * 1024);
        for _ in 0..20 {
            log.write_line(at(1, 0), &megabyte);
        }

        let text = fs::read_to_string(log.path()).unwrap();
        assert!(text.len() as u64 <= MAX_BYTES + 100);
        assert_eq!(text.matches("later lines are left out").count(), 1);
        assert!(text.ends_with("1970-01-01T00:00:01.000Z The log reached 16 MiB; later lines are left out.\n"));
        fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn only_the_newest_logs_are_kept() {
        let folder = folder("kept");
        fs::create_dir_all(&folder).unwrap();
        for day in 1..=12 {
            fs::write(folder.join(format!("host-2026-11-{day:02}T00-00-00.000Z-1.log")), "").unwrap();
        }
        fs::write(folder.join("notes.txt"), "").unwrap();

        let log = HostLog::create(&folder, at(1_797_355_805, 0)).unwrap();

        let mut left: Vec<String> = fs::read_dir(&folder)
            .unwrap()
            .map(|entry| entry.unwrap().file_name().into_string().unwrap())
            .collect();
        left.sort();
        assert_eq!(left.len(), KEPT + 1, "{left:?}");
        assert_eq!(left[0], "host-2026-11-04T00-00-00.000Z-1.log");
        assert!(left.contains(&log.path().file_name().unwrap().to_str().unwrap().to_owned()));
        assert!(left.contains(&"notes.txt".to_owned()));
        fs::remove_dir_all(folder).unwrap();
    }
}
