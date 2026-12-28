//! Windows observation adapter for the same cycle engine and scoped tab
//! tracking as the macOS probes. The agent owns all native writes.
use serde::Deserialize;
use serde_json::{Value, json};
use spaceman::{
    AppInstanceId, AppObservation, Engine, NativeObservation, ObservedApplication, ObservedWindow,
    PhysicalWindowId, Rect, Settings,
    live::{self, window_scope::WindowScope},
};
use std::{collections::HashMap, io::Write, time::Duration};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Window {
    app: String,
    pid: i32,
    birth: u64,
    hosted_pid: i32,
    hosted_birth: u64,
    window: u32,
    slot: u32,
    display: usize,
    frame: Rect,
    target: Option<Rect>,
    resizable: bool,
    visible: bool,
    parked: bool,
    floating: bool,
    scratch: bool,
    settling: bool,
}
impl Window {
    fn id(&self) -> PhysicalWindowId {
        let (pid, launched_at) = if self.hosted_pid > 0 && self.hosted_birth > 0 {
            (self.hosted_pid, self.hosted_birth)
        } else {
            (self.pid, self.birth)
        };
        PhysicalWindowId {
            app: AppInstanceId { pid, launched_at },
            window_id: self.window,
        }
    }
    fn eligible(&self) -> bool {
        self.visible
            && !self.parked
            && !self.floating
            && !self.scratch
            && self.frame.width > 0
            && self.frame.height > 0
    }
}
#[derive(Deserialize)]
struct Display {
    name: String,
    area: Rect,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Sample {
    displays: Vec<Display>,
    display: usize,
    foreground: u32,
    mouse_down: bool,
    windows: Vec<Window>,
    layout: spaceman::config::LayoutMode,
    spacing: spaceman::spacing::Spacing,
}

#[cfg(test)]
mod tests;

type Apply<'a> = &'a mut dyn FnMut(&[String]) -> Result<String, String>;

#[derive(Default)]
struct Probe {
    engine: Engine,
    scope: Option<(String, WindowScope)>,
    known: HashMap<AppInstanceId, String>,
}

impl Probe {
    fn step(
        &mut self,
        sample: Sample,
        id: Option<u32>,
        single: bool,
        mut apply: Option<Apply<'_>>,
    ) -> Result<Value, String> {
        let display = if let Some((name, _)) = &self.scope {
            sample
                .displays
                .iter()
                .position(|d| &d.name == name)
                .ok_or("The watched display is no longer connected")?
        } else if let Some(id) = id {
            sample
                .windows
                .iter()
                .find(|w| w.window == id && w.eligible())
                .map(|w| w.display)
                .ok_or_else(|| format!("window {id} is not currently eligible"))?
        } else {
            sample.display
        };
        let screen = sample.displays.get(display).ok_or("No active display")?;
        let mut settings = Settings::for_output(screen.area)
            .spaced(sample.spacing)
            .with_layout(sample.layout);
        self.engine.invalidate();
        let ticket = self.engine.begin_cycle();
        let mut observation = NativeObservation {
            cycle: ticket.cycle,
            mouse_down: sample.mouse_down,
            applications: vec![],
        };
        for w in sample
            .windows
            .iter()
            .filter(|w| w.display == display && (w.eligible() || w.settling))
        {
            let physical = w.id();
            let found = observation
                .applications
                .iter()
                .position(|a| a.app_id() == &physical.app);
            let i = found.unwrap_or_else(|| {
                observation.applications.push(AppObservation::Complete {
                    app: ObservedApplication {
                        id: physical.app.clone(),
                        bundle_id: w.app.clone(),
                    },
                    focused: None,
                    windows: vec![],
                });
                observation.applications.len() - 1
            });
            if w.settling {
                observation.applications[i] = AppObservation::Unavailable {
                    app: physical.app,
                    error: "window binding is settling".into(),
                };
            } else if let AppObservation::Complete {
                windows, focused, ..
            } = &mut observation.applications[i]
            {
                if w.window == sample.foreground {
                    *focused = Some(physical.clone())
                }
                windows.push(ObservedWindow {
                    id: physical,
                    frame: w.frame,
                    resizable: w.resizable,
                    title: None,
                    document: None,
                });
            }
        }
        if let Some(id) = id {
            if self.scope.is_none() {
                self.scope = Some((
                    screen.name.clone(),
                    WindowScope::discover(&observation, id, screen.area)?,
                ));
            }
            if let Some((_, scope)) = &mut self.scope {
                scope.filter(&mut observation);
                settings.output = scope.frame;
            }
        } else {
            // A tray hide, workspace change or minimization is not a terminated app.
            live::add_absent_applications_with(
                &mut observation,
                &mut self.known,
                |id| sample.windows.iter().any(|w| &w.id().app == id),
                |_| false,
            );
        }
        let mut reconciliation = self
            .engine
            .accept(ticket, &observation, &settings)
            .map_err(|e| format!("Rejected observation: {e:?}"))?;
        if single {
            reconciliation.placements = self.engine.placements(&settings);
        }
        let mut step = json!({"observation":observation,"reconciliation":reconciliation});
        if let Some(send) = apply.as_mut() {
            let mut applied = vec![];
            if single
                && observation
                    .applications
                    .iter()
                    .any(|a| matches!(a, AppObservation::Unavailable { .. }))
            {
                return Err("refusing to apply an incomplete window observation".into());
            }
            if !observation.mouse_down {
                // No untrusted geometry crosses the pipe. The agent checks the
                // lifetime and slot again, then uses its own current split.
                for app in &observation.applications {
                    let AppObservation::Complete { windows, .. } = app else {
                        continue;
                    };
                    for w in windows {
                        let Some(native) = sample
                            .windows
                            .iter()
                            .find(|f| f.eligible() && f.id() == w.id)
                        else {
                            continue;
                        };
                        if !single && native.target.is_some_and(|target| native.frame == target) {
                            continue;
                        }
                        let req = [
                            "probe-retile".to_owned(),
                            native.window.to_string(),
                            native.slot.to_string(),
                            w.id.app.pid.to_string(),
                            w.id.app.launched_at.to_string(),
                            screen.name.clone(),
                        ];
                        let response = send(&req)?;
                        let result: Value =
                            serde_json::from_str(&response).map_err(|e| e.to_string())?;
                        let returned = &result["windows"][0];
                        if returned["window"] != native.window || returned["slot"] != native.slot {
                            return Err("Agent returned a different window".into());
                        }
                        applied.push(json!({"window":w.id,"frame":returned["frame"],"target":returned["target"]}));
                    }
                }
            }
            step["apply_results"] = Value::Array(applied);
        }
        Ok(step)
    }
}

pub(super) fn execute(command: &str, args: &[String]) -> Result<String, String> {
    let (params, apply) = match args.split_last() {
        Some((s, rest)) if s == "--apply" => (rest, true),
        _ => (args, false),
    };
    let single = matches!(command, "snapshot" | "retile");
    let stream = command == "run";
    let (id, cycles) = match (command, params) {
        ("snapshot", []) if !apply => (None, 1),
        ("retile", []) => (None, 1),
        ("watch", [n]) => (None, crate::parse_cycles(n)?),
        ("watch-window", [h, n]) => (Some(crate::parse_window_id(h)?), crate::parse_cycles(n)?),
        ("run", []) => (None, u64::MAX),
        _ => {
            return Err(format!(
                "Unexpected arguments. See spaceman {command} --help"
            ));
        }
    };
    let mut steps = vec![];
    let mut probe = Probe::default();
    let mut writer = super::send;
    for cycle in 0..cycles {
        if cycle != 0 {
            std::thread::sleep(Duration::from_millis(250));
        }
        let raw = super::snapshot("snapshot", !apply)?;
        let mut source: Value =
            serde_json::from_str(&raw).map_err(|e| format!("Invalid snapshot: {e}"))?;
        let sample = serde_json::from_value(source.clone())
            .map_err(|e| format!("Expected a matching Windows agent: {e}"))?;
        let step = probe.step(
            sample,
            id,
            single,
            if apply { Some(&mut writer) } else { None },
        )?;
        if single {
            for (key, value) in step.as_object().ok_or("Invalid probe step")? {
                source[key] = value.clone();
            }
            return Ok(source.to_string());
        }
        if stream {
            let line = json!({"type":"cycle","step":step});
            if writeln!(std::io::stdout(), "{line}").is_err() {
                break;
            }
        } else {
            steps.push(step);
        }
    }
    if stream {
        Ok(String::new())
    } else {
        Ok(json!({"steps":steps}).to_string())
    }
}
