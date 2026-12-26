//! Use the same lossless settings document for HUD actions and both settings panes.
use super::save_config;
use crate::{
    WorkspaceId, Workspaces,
    settings_editor::rules::{Doc, Place},
};
use serde_json::{Value, json};

fn workspace(v: &Value) -> Result<WorkspaceId, String> {
    WorkspaceId::parse(v["workspace"].as_str().ok_or("Choose a workspace")?)
}

fn name(p: Place) -> (&'static str, Option<String>) {
    match p {
        Place::Float => ("float", None),
        Place::Pin => ("pin", None),
        Place::Tile => ("tile", None),
        Place::Ignore => ("ignore", None),
        Place::Workspace(ws) => ("route", Some(ws.to_string())),
    }
}

fn executable(app: &str) -> Result<(), String> {
    if !app.to_ascii_lowercase().ends_with(".exe")
        || crate::config::validate_bundle_id(app).is_err()
    {
        return Err("Enter an executable name such as notepad.exe, without a path".into());
    }
    Ok(())
}

fn desk(doc: &mut Doc, v: &Value) -> Result<(), String> {
    let ws = workspace(v)?;
    let apps: Vec<String> =
        serde_json::from_value(v["launch"].clone()).map_err(|_| "Invalid launch list")?;
    let monitor = v["monitor"]
        .as_str()
        .filter(|m| !m.trim().is_empty())
        .ok_or("Choose a display")?;
    if apps != doc.launches(ws) {
        for app in &apps {
            executable(app)?;
        }
        doc.set_launches(ws, &apps);
    }
    let default = Workspaces::default_assignment(ws);
    if ws.letter().is_some() && !doc.named_workspaces().contains(&ws) {
        doc.set_monitor(ws, Some(monitor));
    } else if doc.monitor(ws).as_deref().unwrap_or(default.as_str()) != monitor {
        doc.set_monitor(ws, (monitor != default.as_str()).then_some(monitor));
    }
    Ok(())
}

pub(super) fn edit(v: &Value, source: &str) -> Result<Value, String> {
    let mut doc = Doc::parse(source);
    if let Some(error) = doc.error {
        return Err(error);
    }
    let op = v["op"].as_str().ok_or("Missing operation")?;
    if op == "edit-desk" {
        desk(&mut doc, v)?;
        return save_config(source, &doc.source());
    }
    if op == "settings-rules" {
        return Ok(Value::Array(doc.rules().into_iter().map(|rule|{
            let (kind,home)=name(rule.place);
            json!({"index":rule.index,"app":rule.bundle_id,"exact":rule.title,
                "filter":rule.title_contains,"kind":kind,"home":home,"all":doc.route_all(rule.index)})
        }).collect()));
    }
    let hud = op == "hud-rule";
    let app = v["app"].as_str().unwrap_or_default();
    let action = v["action"].as_str().ok_or("Missing action")?;
    if hud && action == "inspect" {
        let state = doc.app_place(app).map(name);
        return Ok(json!({"kind":state.as_ref().map(|p|p.0),"home":state.and_then(|p|p.1)}));
    }
    let rule = if hud {
        doc.rule_matching(app, None, None)
    } else if let Some(i) = v["index"].as_u64() {
        Some(
            doc.rules()
                .into_iter()
                .find(|r| r.index as u64 == i)
                .ok_or("Missing rule")?,
        )
    } else {
        None
    };
    if action == "clear" {
        if let Some(r) = rule {
            doc.remove_matching(&r)?;
        }
        return save_config(source, &doc.source());
    }
    let place = match action {
        "float" => Place::Float,
        "pin" => Place::Pin,
        "tile" => Place::Tile,
        "ignore" if !hud => Place::Ignore,
        "route" => Place::Workspace(workspace(v)?),
        _ => return Err("Choose an action".into()),
    };
    let filter = v["filter"].as_str().filter(|f| !f.is_empty());
    let all = hud || v["all"].as_bool().unwrap_or(false);
    if let Some(r) = rule {
        let changed = r.title_contains.as_deref() != filter;
        if changed {
            if r.title.is_some() {
                return Err("Edit exact title text in Config".into());
            }
            if let Some(id) = r.bundle_id.as_deref()
                && doc.rule_matching(id, filter, Some(r.index)).is_some()
            {
                return Err("Another rule already has this app and title condition".into());
            }
            doc.set_title_contains_matching(&r, filter)?;
        }
        // Changing a filter can reorder an app's fallback rule.
        let index = if changed && let Some(id) = r.bundle_id.as_deref() {
            doc.rule_matching(id, filter, None)
                .ok_or("Missing filtered rule")?
                .index
        } else {
            r.index
        };
        doc.place(index, place);
        if action == "route" {
            doc.set_route_all(index, all)?;
        }
    } else {
        executable(app)?;
        doc.add_rule(app, filter, place);
        if action == "route" {
            let index = doc
                .rule_matching(app, filter, None)
                .ok_or("Missing new route")?
                .index;
            doc.set_route_all(index, all)?;
        }
    }
    save_config(source, &doc.source())
}
