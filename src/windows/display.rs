//! The native host owns the policy snapshot and supplies confirmed active
//! paths. A missing query is not evidence that an external output exists.
use crate::display_policy::{
    BuiltinDisplayAction, BuiltinDisplayPolicy, DisplayTopology, StartDecision,
};
use serde::Deserialize;
use serde_json::{Value, json};

#[derive(Deserialize)]
enum Event {
    Start,
    ManualResume,
    ManualPause,
    Setting,
    Observe,
}

#[derive(Deserialize)]
struct Input {
    event: Event,
    state: Option<BuiltinDisplayPolicy>,
    enabled: bool,
    automatic: bool,
    restoring: bool,
    paths: Option<Vec<bool>>,
}

pub(super) fn apply(v: Value) -> Result<Value, String> {
    let input: Input = serde_json::from_value(v).map_err(|error| error.to_string())?;
    let topology = input
        .paths
        .filter(|paths| !paths.is_empty())
        .map(DisplayTopology::from_builtin_flags);
    let mut state = input.state.unwrap_or_default();
    let mut action = BuiltinDisplayAction::None;
    match input.event {
        Event::Start => {
            if state.on_start(false, input.enabled, topology) == StartDecision::AutoPause {
                action = BuiltinDisplayAction::AutoPause;
            }
        }
        Event::ManualResume => state.on_manual_resume(input.enabled, topology),
        Event::ManualPause => state.on_manual_pause(),
        Event::Setting => state.on_setting_changed(input.enabled),
        Event::Observe => {
            if let Some(topology) = topology {
                action = state.evaluate(
                    input.enabled,
                    input.automatic,
                    true,
                    input.restoring,
                    topology,
                );
            }
        }
    }
    Ok(
        json!({"state":state, "action":action, "paused":state.auto_paused_for_builtin,
        "confirming":state.awaiting_confirmation()}),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn unknown_output_does_not_resume_or_discard_the_pause() {
        let mut req = json!({"event":"Start","enabled":true,"automatic":true,
            "restoring":false,"paths":[true]});
        let start = apply(req.clone()).unwrap();
        assert_eq!(start["action"], "AutoPause");
        req["state"] = start["state"].clone();
        req["automatic"] = json!(false);
        req["event"] = json!("Observe");
        for paths in [Value::Null, json!([]), json!([true, true])] {
            req["paths"] = paths;
            let output = apply(req.clone()).unwrap();
            assert_eq!(output["action"], "None");
            assert_eq!(output["paused"], true);
            req["state"] = output["state"].clone();
        }
        req["paths"] = json!([true, false]);
        assert_eq!(apply(req).unwrap()["action"], "AutoResume");
    }
}
