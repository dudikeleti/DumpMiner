//! Runs `dumpminer host` for the page and passes lines between them without changing them. The shell adds lines of
//! its own: the OpenAI key saved in the app (`keys.rs`), with a token the page never learns. What the host writes to
//! standard error goes to the app's log (`host_log.rs`).

use std::fmt::Write as _;
use std::io::{self, BufRead, BufReader, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::mpsc::{self, Sender};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock};
use std::thread;
use std::time::{Duration, Instant, SystemTime};

use serde::{Deserialize, Serialize};
use tauri::{AppHandle, Manager};

use crate::host_log::HostLog;

/// The longest line the page may send. Requests are small; documents only come the other way.
pub const MAX_LINE_BYTES: usize = 1024 * 1024;

/// How long a host that was asked to stop may take before it is killed. The host gives a hung engine 10 seconds
/// after cancelling it, then kills it, so this leaves it time to do so.
const STOP_GRACE: Duration = Duration::from_secs(15);

/// The environment variable in which the host gets the token of the shell's own messages.
const TOKEN_VARIABLE: &str = "DUMPMINER_SHELL_TOKEN";

/// The shell's message that gives the host the saved key; the host takes it only with the token.
const KEY_METHOD: &str = "$/shell/apiKey";

/// The environment variable in which the host gets the path of its log, to name it in the errors a person should report.
const LOG_VARIABLE: &str = "DUMPMINER_SHELL_LOG";

/// How long the host's exit waits for the last lines of its standard error to reach the log.
const LAST_LINES_WAIT: Duration = Duration::from_secs(2);

/// What the page receives from the host, in order: its lines, then its exit, with the log that holds what the host
/// wrote before it ended, if the app keeps one.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(tag = "event", rename_all = "camelCase")]
pub enum HostEvent {
    Line { line: String },
    Exit { code: Option<i32>, log: Option<String> },
}

/// The host of the page, when one runs. No lock is held while a pipe is read or written.
#[derive(Default)]
pub struct Host {
    running: Mutex<Option<Running>>,
    log: OnceLock<Arc<HostLog>>,
}

struct Running {
    /// Lines for the host's input; dropping it ends the input once the lines queued before are written.
    input: Sender<String>,
    child: Arc<Mutex<Child>>,
    /// Known only to the shell and this host: the host takes a key only from a message that carries it.
    token: String,
    /// Whether this host has the saved key, or knows that none is saved.
    has_key: bool,
}

impl Host {
    /// Keeps what the hosts started from now on write to standard error in a new log in `folder`, which starts with
    /// `first_line`. Without a log, or when it cannot be created, those lines go only to the app's standard error.
    pub fn keep_log(&self, folder: &Path, first_line: &str) -> Result<(), String> {
        let log = HostLog::create(folder, SystemTime::now())
            .map_err(|error| format!("Could not create the host's log in {}: {error}", folder.display()))?;
        log.write_line(SystemTime::now(), first_line);
        self.log.set(Arc::new(log)).map_err(|_| "The host already has a log.".to_owned())
    }

    /// Starts `executable` with `args`, after stopping the host that runs. Each line it writes, then its exit, goes to
    /// `sink`, which returns false once no one listens.
    pub fn start(&self, executable: &Path, args: &[String], sink: impl Fn(HostEvent) -> bool + Send + 'static) -> Result<(), String> {
        let mut running = self.lock();
        if let Some(previous) = running.take() {
            previous.stop();
        }

        let token = new_token()?;
        let log = self.log.get().cloned();
        let mut command = Command::new(executable);
        command
            .args(args)
            .env(TOKEN_VARIABLE, &token)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped());
        if let Some(log) = &log {
            command.env(LOG_VARIABLE, log.path());
            log.write_line(SystemTime::now(), &format!("Starting the host: {}", args.join(" ")));
        }
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            // CREATE_NO_WINDOW: the host and its engines are console programs, and the app shows no console.
            command.creation_flags(0x0800_0000);
        }

        let mut child = command
            .spawn()
            .map_err(|error| format!("Could not start {}: {error}", executable.display()))?;
        let (Some(mut stdin), Some(stdout), Some(stderr)) = (child.stdin.take(), child.stdout.take(), child.stderr.take()) else {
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

        let (errors_read, errors_done) = mpsc::channel::<()>();
        let errors_log = log.clone();
        spawn("dumpminer-host-errors", move || {
            let mut reader = BufReader::new(stderr);
            let mut line = Vec::new();
            while matches!(reader.read_until(b'\n', &mut line), Ok(read) if read > 0) {
                let text = String::from_utf8_lossy(trim_line_end(&line));
                // Also where it went before the app kept a log: the terminal of whoever started the app from one.
                let _ = writeln!(io::stderr().lock(), "{text}");
                if let Some(log) = &errors_log {
                    log.write_line(SystemTime::now(), &text);
                }

                line.clear();
            }

            drop(errors_read);
        })?;

        let exited = Arc::clone(&child);
        let log_path = log.map(|log| log.path().display().to_string());
        spawn("dumpminer-host-reader", move || {
            let mut reader = BufReader::new(stdout);
            let mut line = Vec::new();
            let mut listening = true;
            while matches!(reader.read_until(b'\n', &mut line), Ok(read) if read > 0) {
                // Once no one listens, the host's output is still read, so that it never blocks on a full pipe.
                if listening {
                    // The host writes UTF-8; a byte that is not would be a bug in the host, shown as U+FFFD.
                    listening = sink(HostEvent::Line {
                        line: String::from_utf8_lossy(trim_line_end(&line)).into_owned(),
                    });
                }

                line.clear();
            }

            let Waited::Exited(code) = wait(&exited, None) else {
                unreachable!("a wait without a limit ends when the process does")
            };
            if listening {
                // The page names the log, so the host's last lines should be in it. A process the host started and
                // that still holds its standard error must not hold up the exit, though.
                let _ = errors_done.recv_timeout(LAST_LINES_WAIT);
                sink(HostEvent::Exit { code, log: log_path });
            }
        })?;

        *running = Some(Running {
            input,
            child,
            token,
            has_key: false,
        });
        Ok(())
    }

    /// Gives the host the saved key, or tells it that none is saved, or why it could not be read: on its input, ahead
    /// of the page's later lines. Without a host, no one needs it: the next host is given it when the page asks.
    pub fn give_key(&self, key: Result<Option<&str>, &str>) {
        let mut running = self.lock();
        let Some(running) = running.as_mut() else {
            return;
        };

        let (value, error) = match key {
            Ok(value) => (value, None),
            Err(error) => (None, Some(error)),
        };
        let message = serde_json::json!({
            "jsonrpc": "2.0",
            "method": KEY_METHOD,
            "params": { "token": running.token, "key": value, "error": error },
        });
        // A key that could not be read may be readable when the page asks again, as after the person unlocks the store.
        // A host that stopped reading has ended, and the page starts another.
        running.has_key = running.input.send(message.to_string()).is_ok() && key.is_ok();
    }

    /// Whether the running host has the saved key, or knows that none is saved.
    pub fn has_key(&self) -> bool {
        self.lock().as_ref().is_some_and(|running| running.has_key)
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

/// `line` without its line break, `\n` or `\r\n`.
fn trim_line_end(line: &[u8]) -> &[u8] {
    let line = line.strip_suffix(b"\n").unwrap_or(line);
    line.strip_suffix(b"\r").unwrap_or(line)
}

/// 32 random bytes, in hex.
fn new_token() -> Result<String, String> {
    let mut bytes = [0_u8; 32];
    getrandom::fill(&mut bytes).map_err(|error| format!("Could not make a token for the host: {error}"))?;
    Ok(bytes.iter().fold(String::with_capacity(64), |mut token, byte| {
        let _ = write!(token, "{byte:02x}");
        token
    }))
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

/// How long one request on a dump may work, in seconds: the longest time limit the page offers an analysis
/// (`LONGEST_TIME_LIMIT_SECONDS` in `src/app/analysis-options.ts`). The page gives every analysis its own limit.
const CALL_TIME_LIMIT_SECONDS: u32 = 8 * 60 * 60;

/// Where the host gets what a dump needs and this machine lacks, as the page's settings chose it (src/app/symbols.ts):
/// the command-line tool's `--offline`, or the `--symbol-server` options in the order they are asked. No server and
/// not offline is the host's default, Microsoft's public symbol server.
#[derive(Clone, Debug, Default, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct Symbols {
    #[serde(default)]
    pub offline: bool,
    #[serde(default)]
    pub servers: Vec<String>,
}

/// The most symbol servers the settings name: the organization's and Microsoft's.
const MAX_SYMBOL_SERVERS: usize = 2;

/// The longest symbol server address the settings take.
const MAX_SERVER_LENGTH: usize = 2048;

/// The host's arguments: `host`, the shell's limit of one request, then the symbol options. Builds for development and
/// tests may add options with `DUMPMINER_HOST_ARGS`, such as `--offline`, or `--call-time-limit` in place of the shell's.
pub fn options(symbols: &Symbols) -> Result<Vec<String>, String> {
    if symbols.offline && !symbols.servers.is_empty() {
        return Err("Offline, the host asks no symbol server.".to_owned());
    }

    if symbols.servers.len() > MAX_SYMBOL_SERVERS {
        return Err(format!("At most {MAX_SYMBOL_SERVERS} symbol servers."));
    }

    let mut extra = Vec::new();
    if symbols.offline {
        extra.push("--offline".to_owned());
    }

    for server in &symbols.servers {
        check_server(server)?;
        extra.push("--symbol-server".to_owned());
        extra.push(server.clone());
    }

    #[cfg(any(debug_assertions, feature = "smoke-test"))]
    if let Ok(more) = std::env::var("DUMPMINER_HOST_ARGS") {
        extra.extend(more.split_whitespace().map(str::to_owned));
    }

    Ok(with_call_time_limit(extra))
}

/// `host`, the shell's limit of one request unless `extra` sets its own, then `extra`.
fn with_call_time_limit(extra: Vec<String>) -> Vec<String> {
    let mut args = vec!["host".to_owned()];
    if !extra.iter().any(|arg| arg == "--call-time-limit") {
        args.push("--call-time-limit".to_owned());
        args.push(CALL_TIME_LIMIT_SECONDS.to_string());
    }

    args.extend(extra);
    args
}

/// Refuses a symbol server the host would refuse too, before it starts: HTTPS, or HTTP to this machine, with no user
/// name in the address and nothing that is not printable.
fn check_server(server: &str) -> Result<(), String> {
    let refuse = || {
        Err(format!(
            "{server:?} is no symbol server address: use https://, or http:// for a server on this machine."
        ))
    };
    if server.is_empty() || server.len() > MAX_SERVER_LENGTH || server.chars().any(|c| c.is_whitespace() || c.is_control()) {
        return refuse();
    }

    let rest = if let Some(rest) = server.strip_prefix("https://") {
        rest
    } else if let Some(rest) = server.strip_prefix("http://") {
        let local = ["localhost", "127.0.0.1", "[::1]"].iter().any(|host| {
            rest.strip_prefix(host)
                .is_some_and(|after| after.is_empty() || after.starts_with([':', '/']))
        });
        if !local {
            return refuse();
        }

        rest
    } else {
        return refuse();
    };

    let authority = rest.split(['/', '?', '#']).next().unwrap_or_default();
    if authority.is_empty() || authority.contains('@') {
        return refuse();
    }

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_host_may_work_as_long_as_the_longest_time_limit_unless_told_otherwise() {
        assert_eq!(with_call_time_limit(Vec::new()), ["host", "--call-time-limit", "28800"]);
        assert_eq!(
            with_call_time_limit(vec!["--offline".to_owned()]),
            ["host", "--call-time-limit", "28800", "--offline"]
        );
        assert_eq!(
            with_call_time_limit(vec!["--call-time-limit".to_owned(), "10".to_owned()]),
            ["host", "--call-time-limit", "10"]
        );
    }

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
    fn the_symbol_settings_become_the_command_line_tools_options() {
        // `host` and the time limit lead, the environment's options end: the symbol options are in between.
        let extra = std::env::var("DUMPMINER_HOST_ARGS").map_or(0, |more| more.split_whitespace().count());
        let base = options(&Symbols::default()).unwrap();
        assert_eq!(base[0], "host");
        let lead = base.len() - extra;
        let offline = options(&Symbols {
            offline: true,
            servers: vec![],
        })
        .unwrap();
        assert_eq!(offline[lead..offline.len() - extra], ["--offline"]);
        let own = "https://symbols.example.com/store".to_owned();
        let microsoft = "https://msdl.microsoft.com/download/symbols/".to_owned();
        let servers = options(&Symbols {
            offline: false,
            servers: vec![own.clone(), microsoft.clone()],
        })
        .unwrap();
        assert_eq!(
            servers[lead..servers.len() - extra],
            ["--symbol-server", own.as_str(), "--symbol-server", microsoft.as_str()]
        );
        let local = options(&Symbols {
            offline: false,
            servers: vec!["http://localhost:8080/symbols".to_owned()],
        })
        .unwrap();
        assert_eq!(local[lead..lead + 2], ["--symbol-server", "http://localhost:8080/symbols"]);
    }

    #[test]
    fn a_symbol_server_the_host_would_refuse_is_refused_before_it_starts() {
        for server in [
            "",
            "http://symbols.example.com/",
            "http://localhost.example.com/",
            "ftp://symbols.example.com/",
            "https://user:secret@symbols.example.com/",
            "https://",
            "https://symbols.example.com/a b",
            "https://symbols.example.com/\n--offline",
        ] {
            assert!(
                options(&Symbols {
                    offline: false,
                    servers: vec![server.to_owned()]
                })
                .is_err(),
                "{server:?} passed"
            );
        }

        let three = vec!["https://a.example/".to_owned(); 3];
        assert!(
            options(&Symbols {
                offline: false,
                servers: three
            })
            .is_err()
        );
        assert!(
            options(&Symbols {
                offline: true,
                servers: vec!["https://a.example/".to_owned()]
            })
            .is_err()
        );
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
        assert_eq!(exit, HostEvent::Exit { code: Some(3), log: None });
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
            HostEvent::Exit { code: Some(5), log: None }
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
            HostEvent::Exit { code: None, log: None }
        );
    }

    /// A stand-in host that writes to standard error, also the path of the log it was given, and exits.
    #[cfg(unix)]
    #[test]
    fn what_the_host_writes_to_standard_error_is_kept_in_the_log_the_exit_names() {
        let folder = std::env::temp_dir().join(format!("dumpminer-host-log-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        let host = Host::default();
        host.keep_log(&folder, "DumpMiner 2.0.0 on linux x86_64").unwrap();
        let (events, received) = mpsc::channel();
        let script = r#"printf 'log %s\n' "$DUMPMINER_SHELL_LOG" >&2; printf 'second\r\n' >&2; exit 4"#;
        host.start(Path::new("/bin/sh"), &["-c".to_owned(), script.to_owned()], move |event| {
            events.send(event).is_ok()
        })
        .unwrap();

        let HostEvent::Exit { code, log: Some(log) } = received.recv_timeout(Duration::from_secs(10)).unwrap() else {
            panic!("the exit names no log");
        };
        assert_eq!(code, Some(4));
        let text = std::fs::read_to_string(&log).unwrap();
        // Each line starts with its time, then a space.
        let lines: Vec<&str> = text.lines().map(|line| line.split_once(' ').unwrap().1).collect();
        assert_eq!(
            lines,
            [
                "DumpMiner 2.0.0 on linux x86_64".to_owned(),
                format!("Starting the host: -c {script}"),
                format!("log {log}"),
                "second".to_owned(),
            ]
        );
        std::fs::remove_dir_all(folder).unwrap();
    }

    /// A stand-in host that prints the token it was given, then echoes each line.
    #[cfg(unix)]
    #[test]
    fn the_key_goes_to_the_host_with_the_token_it_was_given() {
        let (events, received) = mpsc::channel();
        let host = Host::default();
        let script = r#"printf 'token %s\n' "$DUMPMINER_SHELL_TOKEN"; while IFS= read -r line; do printf '%s\n' "$line"; done"#;
        host.start(Path::new("/bin/sh"), &["-c".to_owned(), script.to_owned()], move |event| {
            events.send(event).is_ok()
        })
        .unwrap();
        let next = || match received.recv_timeout(Duration::from_secs(10)).unwrap() {
            HostEvent::Line { line } => line,
            exit @ HostEvent::Exit { .. } => panic!("{exit:?}"),
        };

        let token = next().strip_prefix("token ").unwrap().to_owned();
        assert!(!host.has_key());
        host.give_key(Err("The store is locked."));
        let failed: serde_json::Value = serde_json::from_str(&next()).unwrap();
        assert!(!host.has_key(), "a key that could not be read is asked for again");
        host.give_key(Ok(Some("sk-test-0123456789")));
        let given: serde_json::Value = serde_json::from_str(&next()).unwrap();
        assert!(host.has_key());
        host.stop();

        assert_eq!(token.len(), 64);
        assert!(token.chars().all(|c| c.is_ascii_hexdigit()));
        assert_eq!(failed["method"], "$/shell/apiKey");
        assert_eq!(failed["params"]["token"], token.as_str());
        assert_eq!(failed["params"]["key"], serde_json::Value::Null);
        assert_eq!(failed["params"]["error"], "The store is locked.");
        assert_eq!(given["params"]["token"], token.as_str());
        assert_eq!(given["params"]["key"], "sk-test-0123456789");
        assert!(given.get("id").is_none(), "a notification, which the host never answers");
    }

    #[test]
    fn each_host_gets_its_own_token() {
        assert_ne!(new_token().unwrap(), new_token().unwrap());
    }

    #[test]
    fn giving_a_key_without_a_host_does_nothing() {
        let host = Host::default();
        host.give_key(Ok(Some("sk-test")));
        assert!(!host.has_key());
    }

    #[test]
    fn a_missing_executable_is_an_error() {
        let error = Host::default().start(Path::new("/no/such/dumpminer"), &[], |_| true).unwrap_err();
        assert!(error.contains("Could not start"), "{error}");
    }
}
