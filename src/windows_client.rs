mod probe;

use std::{
    fs::OpenOptions,
    io::{Read, Write},
};

pub(crate) fn send(args: &[String]) -> Result<String, String> {
    request(args, None)
}

fn request(args: &[String], offline: Option<&str>) -> Result<String, String> {
    let pipe = spaceman::config::windows_pipe_name()?;
    let mut buf = serde_json::to_vec(args).map_err(|e| e.to_string())?;
    if buf.len() > 4096 {
        return Err("Command too long".into());
    }
    buf.push(b'\n');
    // A probe can send an identity-checked apply immediately after a read.
    // Wait for the agent's next pipe instance without resending any command.
    let mut retries = 0;
    let connection = loop {
        let attempt = OpenOptions::new().read(true).write(true).open(&pipe);
        if retries >= 12
            || !matches!(&attempt, Err(e) if e.raw_os_error()==Some(231) ||
            e.kind()==std::io::ErrorKind::NotFound && (offline.is_none() || retries<2))
        {
            break attempt;
        }
        retries += 1;
        std::thread::sleep(std::time::Duration::from_millis(15));
    };
    let mut p = match (connection, offline) {
        (Ok(pipe), _) => pipe,
        (Err(e), _) if e.kind() == std::io::ErrorKind::NotFound && restore_request(args) => {
            // Windows removes process-owned hooks on exit. There is no
            // persistent shell setting to change when Spaceman is absent.
            return Ok(r#"{"intercepting":false,"agent":"offline"}"#.into());
        }
        (Err(e), Some(op)) if e.kind() == std::io::ErrorKind::NotFound => return inspect(op),
        (Err(e), _) => {
            return Err(format!(
                "Could not connect to Spaceman Agent. Is it running? {e}"
            ));
        }
    };
    p.write_all(&buf).map_err(|e| e.to_string())?;
    let mut s = String::new();
    p.take(4 * 1024 * 1024)
        .read_to_string(&mut s)
        .map_err(|e| e.to_string())?;
    if let Some(msg) = s.strip_prefix("error: ") {
        return Err(msg.to_string());
    }
    if s.is_empty() {
        return Err("Agent disconnected".into());
    }
    Ok(s)
}

fn restore_request(args: &[String]) -> bool {
    matches!(args, [cmd] if matches!(cmd.as_str(), "restore-alt-tab" | "restore-command-tab"))
}

fn inspect(op: &str) -> Result<String, String> {
    let exe = std::env::current_exe()
        .map_err(|e| e.to_string())?
        .with_file_name("Spaceman-Agent.exe");
    let out = std::process::Command::new(exe)
        .args(["--inspect", op])
        .output()
        .map_err(|e| e.to_string())?;
    if !out.status.success() || out.stdout.is_empty() {
        return Err("Inspection unavailable".into());
    }
    String::from_utf8(out.stdout).map_err(|e| e.to_string())
}

fn snapshot(op: &str, allow_offline: bool) -> Result<String, String> {
    request(&[op.to_owned()], allow_offline.then_some(op))
}

pub fn execute(command: &str, args: &[String]) -> Result<String, String> {
    match command {
        "snapshot" | "retile" | "watch" | "watch-window" | "run" => probe::execute(command, args),
        "displays" if args.is_empty() => snapshot(command, true),
        "ctl" => send(args),
        "hud" if args.is_empty() => crate::run_hud(),
        "hud" | "displays" => Err("Unexpected arguments".into()),
        _ => send(&[&[command.to_owned()][..], args].concat()),
    }
}
