//! Keep the journal cursor between background reads while the Activity page is open.
use crate::{
    journal::{JOURNAL_FILE, ROTATED_JOURNAL_FILE, unix_millis},
    settings_editor::activity::ActivityPane,
};
use serde_json::{Value, json};
use std::{path::PathBuf, sync::Mutex};

static CACHE: Mutex<Option<(PathBuf, ActivityPane)>> = Mutex::new(None);

/// NTFS can give two files the same creation time, even across replacement.
/// Fall back to a full read on change if the volume lacks stable file IDs.
pub(crate) fn file_id(path: &std::path::Path) -> Option<[u64; 3]> {
    use std::os::windows::io::{AsRawHandle, RawHandle};
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetFileInformationByHandleEx(
            file: RawHandle,
            class: i32,
            out: *mut u64,
            size: u32,
        ) -> i32;
    }
    let file = std::fs::File::open(path).ok()?;
    let mut id = [0u64; 3];
    // SAFETY: FileIdInfo (18) fills FILE_ID_INFO, a u64 volume serial and
    // 16-byte ID. Both the handle and the 24-byte buffer live through the call.
    let ok = unsafe { GetFileInformationByHandleEx(file.as_raw_handle(), 18, id.as_mut_ptr(), 24) };
    (ok != 0).then_some(id)
}

pub(super) fn report(request: &Value) -> Result<Value, String> {
    let dir = PathBuf::from(request["dir"].as_str().ok_or("Missing journal folder")?);
    let mut cache = CACHE.lock().map_err(|_| "Activity unavailable")?;
    if request["close"].as_bool() == Some(true) {
        *cache = None;
        return Ok(Value::Bool(true));
    }
    if cache.as_ref().is_none_or(|(root, _)| root != &dir) {
        *cache = Some((dir, ActivityPane::default()));
    }
    let (root, pane) = cache.as_mut().ok_or("Missing activity state")?;
    let now = request["now"].as_u64().unwrap_or_else(unix_millis);
    pane.refresh(
        &root.join(JOURNAL_FILE),
        &root.join(ROTATED_JOURNAL_FILE),
        now,
    );
    if pane.error.is_some() {
        return Err("Journal unavailable".into());
    }
    let r = &pane.report;
    Ok(json!({
        "total":r.total_events, "skipped":r.skipped_lines,
        "starts":r.starts, "restores":r.restores, "failed":r.restore_failures,
        "recalls":r.recalled_windows, "corrections":r.wrong_placements,
        "issues":r.anomalies, "open":r.open_anomalies,
        "frequent":r.top_anomaly.map(|(kind,n)| format!("{} × {n}", kind.display_label())),
        "snapshot":r.last_snapshot, "rows":r.rows
    }))
}
