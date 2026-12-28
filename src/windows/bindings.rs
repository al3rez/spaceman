//! One effective keymap for registration, the tray, and the shortcut editor.
//! Edits use the upstream document and action catalog. Native registration
//! is checked by the host before the atomic, compare-before-save write.
use crate::{
    WorkspaceId,
    config::Config,
    settings_editor::{catalog, rules::Doc},
    shortcuts::{
        BUILT_IN_ACTION_DEFAULTS, Chord, Command, Key, Modifiers, parse_chord, parse_command,
        parse_modifier,
    },
};
use serde_json::{Value, json};
use std::collections::BTreeMap;

fn system_tab(c: Chord) -> bool {
    c.key == Key::Code(0x30) && (c.modifiers.option || c.modifiers.command)
}
pub(super) fn effective(source: &str, c: &Config) -> Result<BTreeMap<String, String>, String> {
    let raw: toml::Table = toml::from_str(source).map_err(|e| e.to_string())?;
    let s = c.shortcuts();
    let mut keys = BTreeMap::new();
    let base = s.modifier;
    if s.defaults {
        for &(cmd, shift, key) in BUILT_IN_ACTION_DEFAULTS {
            let chord = Chord {
                modifiers: if shift { base.with_shift() } else { base },
                key,
            };
            // Alt+Tab and Ctrl+Alt+Tab belong to Windows.
            if !system_tab(chord) {
                keys.insert(chord.source(), cmd.to_string());
            }
        }
        for ws in WorkspaceId::numbered().chain(c.named_workspaces()) {
            let k = if ws.number() == Some(10) {
                "0".to_string()
            } else {
                ws.to_string().to_lowercase()
            };
            keys.insert(format!("{}+{k}", base.source()), format!("switch {ws}"));
            keys.insert(
                format!("{}+{k}", base.with_shift().source()),
                format!("move {ws}"),
            );
        }
    }
    if s.scratchpad {
        keys.insert("alt+\\".into(), "scratchpad toggle".into());
        keys.insert("alt+shift+\\".into(), "scratchpad mark".into());
    }
    if let Some(bindings) = raw.get("shortcuts").and_then(|v| v.get("bindings")) {
        for b in &s.bindings {
            if let Some(cmd) = bindings.get(&b.source).and_then(|v| v.as_str()) {
                if b.command.is_some() {
                    keys.insert(b.chord.source(), cmd.to_owned());
                } else {
                    keys.remove(&b.chord.source());
                }
            }
        }
    }
    Ok(keys)
}

fn workspace_key(ws: WorkspaceId, base: Modifiers, moving: bool) -> Chord {
    Chord {
        modifiers: if moving { base.with_shift() } else { base },
        key: match ws.number() {
            Some(n) => Key::Number(n),
            None => Key::Character(ws.letter().expect("named workspace").to_ascii_lowercase()),
        },
    }
}

fn default_for(command: &Command, c: &Config) -> Option<Chord> {
    let s = c.shortcuts();
    if !s.defaults {
        return None;
    }
    match command {
        Command::Switch(ws) | Command::Move(ws) => Some(workspace_key(
            *ws,
            s.modifier,
            matches!(command, Command::Move(_)),
        )),
        _ => catalog::all()
            .find(|a| a.parsed().as_ref() == Some(command))?
            .active_default(s, &c.named_workspaces().collect::<Vec<_>>()),
    }
}

fn same(a: &str, b: &str) -> bool {
    a == b || matches!((parse_command(a),parse_command(b)),(Ok(Some(x)),Ok(Some(y))) if x==y)
}

pub(super) fn list(source: &str) -> Result<Value, String> {
    let c = Config::parse(source)?;
    let map = effective(source, &c)?;
    let mut items = vec![];
    let mut commands: Vec<String> = vec![];
    let mut add = |group: &str, title: &str, command: &str| {
        if commands.iter().any(|cmd| same(cmd, command)) {
            return;
        }
        commands.push(command.to_string());
        let keys = map
            .iter()
            .filter_map(|(k, v)| same(v, command).then_some(k))
            .collect::<Vec<_>>();
        let default = parse_command(command)
            .ok()
            .flatten()
            .and_then(|cmd| default_for(&cmd, &c))
            .map(|k| {
                if system_tab(k) {
                    Chord {
                        key: Key::Code(0x33),
                        ..k
                    }
                } else {
                    k
                }
            })
            .map(Chord::source);
        items.push(
            json!({"group":group,"title":title,"command":command,"keys":keys,"default":default}),
        );
    };
    for a in catalog::WORKSPACE_ACTIONS
        .iter()
        .chain(catalog::WORKSPACE_STEP_ACTIONS)
    {
        add("Navigation", a.title, a.command);
    }
    for a in catalog::LAYOUT_ACTIONS {
        add("Windows", a.title, a.command);
    }
    add("Windows", "Pin on every workspace", "pin");
    for ws in c
        .ordered_workspaces()
        .filter(|ws| ws.number().is_some() || c.named_workspaces().any(|n| n == *ws))
    {
        add(
            "Workspaces",
            &format!("Switch to workspace {ws}"),
            &format!("switch {ws}"),
        );
        add(
            "Workspaces",
            &format!("Move window to workspace {ws}"),
            &format!("move {ws}"),
        );
        add(
            "Tabs",
            &format!("Send tab to workspace {ws}"),
            &format!("move-tab {ws}"),
        );
        add(
            "Tabs",
            &format!("Send tab to workspace {ws} and follow"),
            &format!("move-tab {ws} --follow"),
        );
    }
    for cmd in map.values() {
        if let Ok(Some(parsed)) = parse_command(cmd) {
            add("Custom", &parsed.description(), cmd);
        } else if cmd.starts_with("scratchpad ") {
            add("Labs", cmd, cmd);
        }
    }
    Ok(Value::Array(items))
}

// Keep the two Windows Backspace substitutions in step with the base
// modifier. Preserve explicitly reassigned chords and suppressed commands.
fn modifier(doc: &mut Doc, next: Modifiers, reset: bool) -> Result<(), String> {
    let old = doc.shortcuts();
    let mut move_keys = vec![];
    for a in catalog::WORKSPACE_ACTIONS {
        let Some(default) = a.default_chord(old.modifier) else {
            continue;
        };
        let backspace = Chord {
            key: Key::Code(0x33),
            ..default
        };
        if reset
            || (old.defaults
                && old.binding(default) == Some(None)
                && old.binding(backspace) == Some(a.parsed().as_ref())
                && old
                    .bindings
                    .iter()
                    .filter(|b| b.command == a.parsed())
                    .count()
                    == 1)
        {
            let next_default = a.default_chord(next).ok_or("Missing built-in shortcut")?;
            let new = Chord {
                key: backspace.key,
                ..next_default
            };
            if !reset && backspace != new && old.binding(new).is_some() {
                return Err(format!("{} is already assigned or disabled", new.source()));
            }
            move_keys.push((a.command, next_default, new));
        }
    }
    doc.set_shortcut_modifier(next);
    for (cmd, default, key) in move_keys {
        doc.set_shortcut(cmd, Some(default), Some(key));
    }
    Ok(())
}

pub(super) fn plan(v: &Value, source: &str) -> Result<String, String> {
    let c = Config::parse(source)?;
    let mut doc = Doc::parse(source);
    match v["edit"].as_str().unwrap_or("bind") {
        "reset" => {
            doc.reset_shortcuts();
            modifier(&mut doc, parse_modifier("ctrl+alt")?, true)?;
        }
        "modifier" => modifier(
            &mut doc,
            parse_modifier(v["modifier"].as_str().ok_or("Missing modifier")?)?,
            false,
        )?,
        "bind" => {
            let command = v["command"].as_str().ok_or("Missing command")?;
            let action = parse_command(command)?.ok_or("Choose an action")?;
            let map = effective(source, &c)?;
            let key = v["key"].as_str().ok_or("Missing key")?.trim();
            let chord = if key.is_empty() {
                None
            } else {
                Some(parse_chord(key)?)
            };
            if let Some(next) = chord {
                if system_tab(next) {
                    return Err("That Tab shortcut belongs to Windows".into());
                }
                if let Some(bound) = map.get(&next.source())
                    && !same(bound, command)
                {
                    let label = catalog::all()
                        .find(|a| same(a.command, bound))
                        .map_or(bound.as_str(), |a| a.title);
                    return Err(format!("{} already runs {label}", next.source()));
                }
            }
            doc.set_shortcut(command, default_for(&action, &c), chord);
        }
        _ => return Err("Unknown shortcut edit".into()),
    }
    let output = doc.source();
    Config::parse(&output)?;
    Ok(output)
}

#[cfg(test)]
mod tests {
    use super::*;
    const TEMPLATE: &str = "version=1\n[shortcuts]\nmodifier='ctrl+alt'\n[shortcuts.bindings]\n'ctrl+alt+tab'='none'\n'ctrl+alt+shift+tab'='none'\n'ctrl+alt+backspace'='back-and-forth'\n'ctrl+alt+shift+backspace'='move-workspace next'\n";
    fn keys(s: &str) -> BTreeMap<String, String> {
        effective(s, &Config::parse(s).unwrap()).unwrap()
    }
    fn bind(s: &str, cmd: &str, key: &str) -> String {
        plan(&json!({"command":cmd,"key":key}), s).unwrap()
    }
    #[test]
    fn recover_unbound_workspace_and_layout() {
        for (cmd, key) in [
            ("switch 10", "ctrl+alt+0"),
            ("move 1", "ctrl+alt+shift+1"),
            ("layout", "ctrl+alt+/"),
        ] {
            let off = bind(TEMPLATE, cmd, "");
            assert!(!keys(&off).contains_key(key));
            let catalog = list(&off).unwrap();
            let item = catalog
                .as_array()
                .unwrap()
                .iter()
                .find(|i| i["command"] == cmd)
                .unwrap();
            assert_eq!(item["keys"], json!([]));
            assert_eq!(item["default"], key);
            assert_eq!(keys(&bind(&off, cmd, key)), keys(TEMPLATE));
        }
    }
    #[test]
    fn tab_shortcuts_are_opt_in_and_follow_is_independent() {
        let named = format!("{TEMPLATE}\n[[workspaces]]\nworkspace='W'\nmonitor='main'\n");
        let initial = keys(&named);
        let catalog = list(&named).unwrap();
        let tabs: Vec<_> = catalog
            .as_array()
            .unwrap()
            .iter()
            .filter(|r| r["group"] == "Tabs")
            .collect();
        assert_eq!(tabs.len(), 22);
        assert!(
            tabs.iter()
                .all(|r| r["default"].is_null() && r["keys"] == json!([]))
        );
        let sent = bind(&named, "move-tab W", "ctrl+shift+f6");
        let follow = bind(&sent, "move-tab 2 --follow", "ctrl+shift+f7");
        let active = keys(&follow);
        assert_eq!(active["ctrl+shift+f6"], "move-tab W");
        assert_eq!(active["ctrl+shift+f7"], "move-tab 2 --follow");
        assert_eq!(active["ctrl+alt+shift+2"], "move 2");
        assert_eq!(
            keys(&bind(
                &bind(&follow, "move-tab 2 --follow", ""),
                "move-tab W",
                ""
            )),
            initial
        );
    }
    #[test]
    fn reset_restores_windows_defaults_and_preserves_other_preferences() {
        let raw = "version=1\nshortcuts={modifier='alt',option_click_keep_visible=false,bindings={'alt+b'='balance'}}\n[settings]\nhud=false # retained\n";
        let out = plan(&json!({"edit":"reset"}), raw).unwrap();
        assert_eq!(keys(&out), keys(TEMPLATE));
        assert!(
            !Config::parse(&out)
                .unwrap()
                .shortcuts()
                .option_click_keep_visible
        );
        assert!(out.contains("# retained"));
    }
    #[test]
    fn modifier_keeps_windows_substitutions_and_suppression() {
        let raw = bind(TEMPLATE, "focus down", "ctrl+shift+f3");
        let out = plan(&json!({"edit":"modifier","modifier":"alt"}), &raw).unwrap();
        let k = keys(&out);
        assert_eq!(k["alt+backspace"], "back-and-forth");
        assert_eq!(k["alt+shift+backspace"], "move-workspace next");
        assert_eq!(k["ctrl+shift+f3"], "focus down");
        assert!(
            !k.contains_key("alt+j")
                && !k.contains_key("ctrl+alt+backspace")
                && !k.contains_key("alt+tab")
        );
    }
    #[test]
    fn named_workspace_and_fixed_shortcuts_win_collisions() {
        let raw = format!("{TEMPLATE}\n[[workspaces]]\nworkspace='H'\nmonitor='main'\n");
        assert!(
            plan(
                &json!({"command":"focus left","key":"option+control+H"}),
                &raw
            )
            .is_err()
        );
        assert!(plan(&json!({"command":"focus left","key":"alt+tab"}), &raw).is_err());
        assert_eq!(
            keys(&bind(&raw, "focus left", "ctrl+f3"))["ctrl+alt+h"],
            "switch H"
        );
        let custom = "version=1\n[labs]\nscratchpad=true\n[shortcuts]\ndefaults=false\n[shortcuts.bindings]\n'ctrl+f3'='layout'\n";
        assert_eq!(keys(custom)["alt+\\"], "scratchpad toggle");
        assert!(plan(&json!({"command":"balance","key":"alt+\\"}), custom).is_err());
    }
}
