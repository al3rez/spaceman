//! Keep the desktop release service's shared decision vectors on Windows.
#[path = "../updater/protocol.rs"]
mod protocol;
use protocol::{Decision, Install};
use serde_json::{Value, json};

pub(super) fn plan(request: &Value, source: &str) -> Result<Value, String> {
    let string = |name: &str| request[name].as_str().ok_or("Incomplete release request");
    let channel = string("channel")?;
    let base = string("base")?;
    let install = Install {
        version: string("version")?.into(),
        target: "windows-x64".into(),
        distribution: "direct".into(),
        rollout_bucket: request["bucket"]
            .as_u64()
            .filter(|n| *n < 100)
            .ok_or("Invalid rollout bucket")?,
        sha256: request["sha"].as_str().map(str::to_owned),
        channel: Some(string("built")?.into()),
    };
    let mut decision = protocol::decide("spaceman", "desktop", channel, source, &install);
    if let Decision::Install { target, .. } = &mut decision {
        let manifest = format!("{base}desktop/{channel}.json");
        let url = protocol::resolve_url(&manifest, &target.url)
            .filter(|url| url.starts_with(&format!("{base}files/")))
            .filter(|url| !url.contains('%') && url.ends_with(".zip"))
            .ok_or("Invalid Windows release URL")?;
        if target.size == 0 {
            return Err("Empty release".into());
        }
        target.url = url;
    }
    Ok(json!(decision))
}

#[cfg(test)]
mod tests {
    use super::*;
    fn decision(url: &str, target: &str, channel: &str) -> Result<Value, String> {
        let doc = json!({"schema":1,"app":"spaceman","artifact":"desktop","channel":"stable","published_at":"today","sequence":2,
            "release":{"version":"next","rollout_percent":100,"targets":{(target):{"size":80,"url":url,"sha256":"b".repeat(64)}},"distributions":[]}});
        plan(
            &json!({"version":"current","bucket":0,"channel":channel,"built":"stable","base":"https://test.invalid/release/spaceman/"}),
            &doc.to_string(),
        )
    }

    #[test]
    fn only_direct_windows_artifacts_on_the_pinned_files_path() {
        let d = decision("../files/build.zip", "windows-x64", "stable").unwrap();
        assert_eq!(
            d["target"]["url"],
            "https://test.invalid/release/spaceman/files/build.zip"
        );
        assert_eq!(
            decision("../files/build.zip", "macos-arm64", "stable").unwrap()["reason"],
            "no_target"
        );
        assert_eq!(
            decision("../files/build.zip", "windows-x64", "dev").unwrap()["reason"],
            "wrong_channel"
        );
        for url in [
            "https://elsewhere.invalid/build.zip",
            "//test.invalid/build.zip",
            "../other/build.zip",
            "../files/../other/build.zip",
            "../files/%2e%2e/evil.zip",
            "../files/build.zip?x",
            "../files/foo.exe",
        ] {
            assert!(decision(url, "windows-x64", "stable").is_err(), "{url}");
        }
    }
}
