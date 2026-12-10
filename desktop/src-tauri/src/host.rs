//! Runs `dumpminer host` for the page and passes lines between them without changing them.

use std::io::{BufRead, BufReader, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::mpsc::{self, Sender};
use std::sync::{Arc, Mutex, MutexGuard};
use std::thread;
use std::time::{Duration, Instant};

use serde::Serialize;
use tauri::{AppHandle, Manager};

/// The longest line the page may send. Requests are small; documents only come the other way.
pub const MAX_LINE_BYTES: usize = 1024 * 1024;

/// How long a host that was asked to stop may take before it is killed. The host gives a hung engine 10 seconds
/// after cancelling it, then kills it, so this leaves it time to do so.
const STOP_GRACE: Duration = Duration::from_secs(15);

/// What the page receives from the host, in order: its lines, then its exit.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(tag = "event", rename_all = "camelCase")]
pub enum HostEvent {
    Line { line: String },
    Exit { code: Option<i32> },
}

/// The host of the page, when one runs. No lock is held while a pipe is read or written.
#[derive(Default)]
pub struct Host {
    running: Mutex<Option<Running>>,
}

struct Running {
    /// Lines for the host's input; dropping it ends the input once the lines queued before are written.
    input: Sender<String>,
    child: Arc<Mutex<Child>>,
}

impl Host {
    /// Starts `executable` with `args`, after stopping the host that runs. Each line it writes, then its exit, goes to
    /// `sink`, which returns false once no one listens.
    pub fn start(&self, executable: &Path, args: &[String], sink: impl Fn(HostEvent) -> bool + Send + 'static) -> Result<(), String> {
        let mut running = self.lock();
        if let Some(previous) = running.take() {
            previous.stop();
        }

        let mut command = Command::new(executable);
        command
            .args(args)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::inherit());
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            // CREATE_NO_WINDOW: the host and its engines are console programs, and the app shows no console.
            command.creation_flags(0x0800_0000);
        }

        let mut child = command
            .spawn()
            .map_err(|error| format!("Could not start {}: {error}", executable.display()))?;
        let (Some(mut stdin), Some(stdout)) = (child.stdin.take(), child.stdout.take()) else {
            let _ = child.kill();
            return Err("The host's standard input and output were not redirected.".to_owned());
        };

        let child = Arc::new(Mutex::new(child));
        let (input, lines) = mpsc::channel::<String>();
        spawn("dumpminer-host-writer", move || {
            for line in lines {
                if stdin
                    .write_all(line.as_bytes())
                    .and_then(|()| stdin.write_all(b"\n"))
                    .and_then(|()| stdin.flush())
                    .is_err()
                {
                    break;
                }
            }
        })?;

        let exited = Arc::clone(&child);
        spawn("dumpminer-host-reader", move || {
            let mut reader = BufReader::new(stdout);
            let mut line = Vec::new();
            let mut listening = true;
            while matches!(reader.read_until(b'\n', &mut line), Ok(read) if read > 0) {
                // Once no one listens, the host's output is still read, so that it never blocks on a full pipe.
                if listening {
                    let text = line.strip_suffix(b"\n").unwrap_or(&line);
                    let text = text.strip_suffix(b"\r").unwrap_or(text);
                    // The host writes UTF-8; a byte that is not would be a bug in the host, shown as U+FFFD.
                    listening = sink(HostEvent::Line {
                        line: String::from_utf8_lossy(text).into_owned(),
                    });
                }

                line.clear();
            }

            let Waited::Exited(code) = wait(&exited, None) else {
                unreachable!("a wait without a limit ends when the process does")
            };
            if listening {
                sink(HostEvent::Exit { code });
            }
        })?;

        *running = Some(Running { input, child });
        Ok(())
    }

    /// Queues one line from the page for the host's input.
    pub fn send(&self, line: &str) -> Result<(), String> {
        check_line(line)?;
        let running = self.lock();
        let running = running.as_ref().ok_or_else(|| "The DumpMiner host is not running.".to_owned())?;
        running
            .input
            .send(line.to_owned())
            .map_err(|_| "The DumpMiner host stopped reading.".to_owned())
    }

    /// Stops the host that runs, if any, and returns at once.
    pub fn stop(&self) {
        if let Some(running) = self.lock().take() {
            running.stop();
        }
    }

    /// Stops the host that runs, if any, and returns once it has ended: the app is about to exit, and threads that
    /// would end the host later end with the app.
    pub fn shutdown(&self) {
        self.shutdown_within(STOP_GRACE);
    }

    fn shutdown_within(&self, grace: Duration) {
        if let Some(running) = self.lock().take() {
            running.shutdown(grace);
        }
    }

    fn lock(&self) -> MutexGuard<'_, Option<Running>> {
        // A thread that panicked while holding the lock left a usable value: the worst case is a host that ended.
        self.running.lock().unwrap_or_else(std::sync::PoisonError::into_inner)
    }
}

impl Running {
    fn stop(self) {
        let _ = spawn("dumpminer-host-stop", move || self.shutdown(STOP_GRACE));
    }

    // The host stops when its input ends: it cancels what runs and ends its engines. One that does not is killed.
    fn shutdown(self, grace: Duration) {
        drop(self.input);
        if let Waited::StillRunning = wait(&self.child, Some(grace)) {
            let mut child = self.child.lock().unwrap_or_else(std::sync::PoisonError::into_inner);
            let _ = child.kill();
            let _ = child.wait();
        }
    }
}

enum Waited {
    /// The process ended, with its exit code; none when a signal ended it or its status could not be read.
    Exited(Option<i32>),
    StillRunning,
}

/// Waits for `child` to exit, at most `limit`, locking it only to check.
fn wait(child: &Mutex<Child>, limit: Option<Duration>) -> Waited {
    let start = Instant::now();
    loop {
        let status = child.lock().unwrap_or_else(std::sync::PoisonError::into_inner).try_wait();
        match status {
            Ok(Some(status)) => return Waited::Exited(status.code()),
            Err(_) => return Waited::Exited(None),
            Ok(None) if limit.is_some_and(|limit| start.elapsed() >= limit) => return Waited::StillRunning,
            Ok(None) => thread::sleep(Duration::from_millis(50)),
        }
    }
}

fn spawn(name: &str, body: impl FnOnce() + Send + 'static) -> Result<(), String> {
    thread::Builder::new()
        .name(name.to_owned())
        .spawn(body)
        .map(drop)
        .map_err(|error| format!("Could not start a thread for the host: {error}"))
}

/// Refuses what is not one line the host may read: the page must not be able to send two messages as one, or send
/// lines so long that the host holds them in memory.
pub fn check_line(line: &str) -> Result<(), String> {
    if line.len() > MAX_LINE_BYTES {
        Err(format!("A message to the host may have at most {MAX_LINE_BYTES} bytes."))
    } else if line.contains(['\n', '\r']) {
        Err("A message to the host must be one line.".to_owned())
    } else {
        Ok(())
    }
}

/// The host executable the app ships, next to its other resources. Builds for development and tests may name another
/// with `DUMPMINER_HOST`.
pub fn executable(app: &AppHandle) -> Result<PathBuf, String> {
    #[cfg(any(debug_assertions, feature = "smoke-test"))]
    if let Some(path) = std::env::var_os("DUMPMINER_HOST") {
        return Ok(PathBuf::from(path));
    }

    let name = if cfg!(windows) { "dumpminer.exe" } else { "dumpminer" };
    let path = app
        .path()
        .resource_dir()
        .map_err(|error| error.to_string())?
        .join("host")
        .join(name);
    if path.is_file() {
        Ok(path)
    } else {
        Err(format!(
            "DumpMiner's host is missing: {} does not exist. Reinstall DumpMiner.",
            path.display()
        ))
    }
}

/// The host's arguments. Builds for development and tests may add options with `DUMPMINER_HOST_ARGS`, such as
/// `--offline`.
pub fn options() -> Vec<String> {
    #[allow(unused_mut)]
    let mut args = vec!["host".to_owned()];
    #[cfg(any(debug_assertions, feature = "smoke-test"))]
    if let Ok(extra) = std::env::var("DUMPMINER_HOST_ARGS") {
        args.extend(extra.split_whitespace().map(str::to_owned));
    }

    args
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::mpsc;

    #[test]
    fn one_line_under_the_limit_passes() {
        assert!(check_line(r#"{"jsonrpc":"2.0","id":1,"method":"initialize"}"#).is_ok());
        assert!(check_line(&"x".repeat(MAX_LINE_BYTES)).is_ok());
    }

    #[test]
    fn line_breaks_and_long_lines_are_refused() {
        assert!(check_line("{}\n{}").is_err());
        assert!(check_line("{}\r").is_err());
        assert!(check_line(&"x".repeat(MAX_LINE_BYTES + 1)).is_err());
    }

    #[test]
    fn sending_without_a_host_fails() {
        assert!(Host::default().send("{}").is_err());
    }

    /// A stand-in host that answers each line it reads, then exits with 3 when its input ends.
    #[cfg(unix)]
    #[test]
    fn lines_pass_both_ways_unchanged_and_the_exit_comes_last() {
        let (events, received) = mpsc::channel();
        let host = Host::default();
        let script = r#"while IFS= read -r line; do printf 'got %s\n' "$line"; done; exit 3"#;
        host.start(Path::new("/bin/sh"), &["-c".to_owned(), script.to_owned()], move |event| {
            events.send(event).is_ok()
        })
        .unwrap();

        host.send(r#"{"id":1,"text":"a b  c"}"#).unwrap();
        let answer = received.recv_timeout(Duration::from_secs(10)).unwrap();
        host.stop();
        let exit = received.recv_timeout(Duration::from_secs(10)).unwrap();

        assert_eq!(
            answer,
            HostEvent::Line {
                line: r#"got {"id":1,"text":"a b  c"}"#.to_owned()
            }
        );
        assert_eq!(exit, HostEvent::Exit { code: Some(3) });
    }

    #[cfg(unix)]
    #[test]
    fn starting_again_stops_the_previous_host() {
        let (events, received) = mpsc::channel();
        let host = Host::default();
        let script = "while read -r line; do :; done; exit 5";
        let first = events.clone();
        host.start(Path::new("/bin/sh"), &["-c".to_owned(), script.to_owned()], move |event| {
            first.send(event).is_ok()
        })
        .unwrap();

        host.start(Path::new("/bin/sh"), &["-c".to_owned(), "cat".to_owned()], move |event| {
            events.send(event).is_ok()
        })
        .unwrap();

        assert_eq!(
            received.recv_timeout(Duration::from_secs(10)).unwrap(),
            HostEvent::Exit { code: Some(5) }
        );
        host.stop();
    }

    #[cfg(unix)]
    #[test]
    fn a_host_that_ignores_the_end_of_its_input_is_killed() {
        let (events, received) = mpsc::channel();
        let host = Host::default();
        host.start(
            Path::new("/bin/sh"),
            &["-c".to_owned(), "trap '' TERM; while :; do sleep 1; done".to_owned()],
            move |event| events.send(event).is_ok(),
        )
        .unwrap();

        let grace = Duration::from_millis(500);
        let started = Instant::now();
        host.shutdown_within(grace);

        assert!(started.elapsed() >= grace, "the host was killed before its grace period ended");
        // Killed by a signal: no exit code.
        assert_eq!(
            received.recv_timeout(Duration::from_secs(10)).unwrap(),
            HostEvent::Exit { code: None }
        );
    }

    #[test]
    fn a_missing_executable_is_an_error() {
        let error = Host::default().start(Path::new("/no/such/dumpminer"), &[], |_| true).unwrap_err();
        assert!(error.contains("Could not start"), "{error}");
    }
}
