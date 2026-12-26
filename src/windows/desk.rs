//! Windows adapter for the upstream switcher and desk geometry. Logical slots
//! identify both floats and tiles, even across a native handle replacement.
use crate::{Rect, SlotId, WorkspaceId, switcher::*, window_mru::SwitchWindowTarget};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{collections::HashMap, time::Instant};
// The Rune renderer depends on Apple frameworks. Only its numeric metrics and
// tile transform are needed here (agent/src/switcher/look.rs and hud/grow.rs).
mod look {
    pub const SCREEN_H: f32 = 98.0;
    pub const LANDSCAPE_W: f32 = 160.0;
    pub const DESK_RADIUS: f32 = 22.0;
    pub const DESK_INSET: f32 = 7.0;
    pub const TILE_RADIUS: f32 = 15.0;
    pub const TILE_GAP: f32 = 4.0;
    pub const STACK_CHIP_H: f32 = 20.0;
    pub const STACK_CHIP_W: f32 = 26.0;
    pub const STACK_CHIP_GAP: f32 = 4.0;
    pub const STACK_CHIP_RADIUS: f32 = 6.0;
    pub const DOCK_MAX_W: f32 = 1000.0;
    pub const BADGE_D: f32 = 20.0;
    pub const BADGE_R: f32 = BADGE_D / 2.0;
    pub const BADGE_AT: f32 = DESK_RADIUS - BADGE_R;
    pub const CARD_GAP: f32 = 12.0;
    pub const ROW_GAP: f32 = 12.0;
    pub const DISPLAY_GAP: f32 = 24.0;
    pub const MAX_CARDS_PER_ROW: usize = 5;
    pub const FLOAT_BREATH: f32 = 20.0;
    pub const ORB_SIZE: f32 = 44.0;
    pub const ORB_RADIUS: f32 = ORB_SIZE / 2.0;
    pub const ORB_GAP: f32 = 8.0;
    pub const ORB_ONE_ROW: usize = 3;
    pub const ORB_MAX_COLS: usize = 5;
}
mod grow {
    use super::Rect;
    pub fn scale_tile_in(
        rect: Rect,
        preview: Rect,
        inset: f32,
        inner_w: f32,
        inner_h: f32,
        gap: f32,
        min_side: f32,
    ) -> (f32, f32, f32, f32) {
        let pw = preview.width.max(1) as f32;
        let ph = preview.height.max(1) as f32;
        (
            inset + (rect.x as f32 / pw) * inner_w + gap,
            inset + (rect.y as f32 / ph) * inner_h + gap,
            ((rect.width as f32 / pw) * inner_w - gap * 2.0).max(min_side),
            ((rect.height as f32 / ph) * inner_h - gap * 2.0).max(min_side),
        )
    }
}
#[path = "../../agent/src/switcher/layout.rs"]
mod layout;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
struct UiSwitcherSelection {
    workspace: WorkspaceId,
    target: Option<SwitchWindowTarget>,
}
#[derive(Default)]
struct UiSwitcherSnapshot {
    displays: Vec<UiSwitcherDisplay>,
}
struct UiSwitcherDisplay {
    portrait: bool,
    workspaces: Vec<UiSwitcherWorkspace>,
}
struct UiSwitcherWorkspace {
    workspace: WorkspaceId,
    fullscreen: bool,
    front_tile: Option<u64>,
    tiles: Vec<UiSwitcherTile>,
    floating: Vec<Orb>,
}
struct UiSwitcherTile {
    tile: Tile,
    window: Option<u32>,
}
struct Tile {
    rect: Rect,
    key: u64,
    bundle: Option<String>,
}
struct Orb {
    window_id: u32,
    bundle: Option<String>,
}
pub(super) fn hud_preview_rect(portrait: bool) -> Rect {
    let (width, height) = if portrait { (1100, 1500) } else { (1500, 1100) };
    Rect {
        x: 0,
        y: 0,
        width,
        height,
    }
}
#[derive(Deserialize)]
struct Desk {
    key: String,
    name: String,
    display: usize,
    full: bool,
}
#[derive(Deserialize)]
struct Item {
    slot: u32,
    app: String,
    desk: String,
    frame: Rect,
    preview: Option<Rect>,
    floating: bool,
}
#[derive(Deserialize)]
struct Model {
    desks: Vec<Desk>,
    areas: Vec<Rect>,
    active: Vec<String>,
    focus: u32,
    current: String,
    windows: Vec<Item>,
}
#[derive(Default)]
struct Session {
    engine: Switcher,
    keys: HashMap<WorkspaceId, String>,
    snapshot: UiSwitcherSnapshot,
}
thread_local! {static SESSION:std::cell::RefCell<Session>=std::cell::RefCell::default();}
fn slot(t: SwitchWindowTarget) -> u32 {
    match t {
        SwitchWindowTarget::Slot(n) => n.0 as u32,
        SwitchWindowTarget::Window(n) => n,
    }
}
fn normalize(r: Rect, a: Rect, p: Rect) -> Rect {
    let scale = |v: i32, n: i32, m: i32| {
        ((i64::from(v) * i64::from(m)) / i64::from(n.max(1))).clamp(0, i64::from(m)) as i32
    };
    let x = scale(r.x.saturating_sub(a.x), a.width, p.width).min(p.width - 1);
    let y = scale(r.y.saturating_sub(a.y), a.height, p.height).min(p.height - 1);
    Rect {
        x,
        y,
        width: scale(r.width, a.width, p.width).clamp(1, p.width - x),
        height: scale(r.height, a.height, p.height).clamp(1, p.height - y),
    }
}
impl Session {
    fn load(&mut self, m: Model) -> Result<Choices, String> {
        let mut ids = HashMap::new();
        let mut choices = Choices::default();
        let mut snapshot = UiSwitcherSnapshot::default();
        for (i, area) in m.areas.iter().enumerate() {
            let portrait = area.height > area.width;
            let mut display = UiSwitcherDisplay {
                portrait,
                workspaces: vec![],
            };
            for d in m.desks.iter().filter(|d| d.display == i) {
                let mut id = WorkspaceId::parse(&d.name)?;
                if let Some(n) = id.number()
                    && d.key.contains('@')
                {
                    id = WorkspaceId::for_pool(i, n).ok_or("Invalid workspace pool")?;
                }
                ids.insert(d.key.clone(), id);
                choices.workspaces.push(id);
                if d.key == m.current {
                    choices.current = Some(id);
                }
                if m.active.contains(&d.key) {
                    choices.shown.push(id);
                }
                let mut ws = UiSwitcherWorkspace {
                    workspace: id,
                    fullscreen: d.full,
                    front_tile: None,
                    tiles: vec![],
                    floating: vec![],
                };
                for w in m.windows.iter().filter(|w| w.desk == d.key) {
                    let bundle = Some(w.app.clone());
                    if w.floating {
                        ws.floating.push(Orb {
                            window_id: w.slot,
                            bundle,
                        });
                    } else {
                        let key = u64::from(w.slot);
                        ws.front_tile.get_or_insert(key);
                        let rect = w.preview.unwrap_or_else(|| {
                            normalize(w.frame, *area, hud_preview_rect(portrait))
                        });
                        ws.tiles.push(UiSwitcherTile {
                            window: Some(w.slot),
                            tile: Tile { key, rect, bundle },
                        });
                    }
                }
                ws.tiles.sort_by_key(|t| t.tile.key);
                display.workspaces.push(ws);
            }
            snapshot.displays.push(display);
        }
        for w in m.windows {
            let Some(&workspace) = ids.get(&w.desk) else {
                continue;
            };
            let target = if w.floating {
                SwitchWindowTarget::Window(w.slot)
            } else {
                SwitchWindowTarget::Slot(SlotId(u64::from(w.slot)))
            };
            if w.slot == m.focus {
                choices.active = Some(choices.windows.len());
            }
            choices.windows.push(Choice {
                workspace,
                target,
                bundle: Some(w.app),
                window: w.slot,
            });
        }
        self.keys = ids.into_iter().map(|(k, id)| (id, k)).collect();
        self.snapshot = snapshot;
        Ok(choices)
    }
    fn canvas(&self, pocket: bool) -> Value {
        use layout::{CanvasLayout, CardContent::*};
        let canvas = CanvasLayout::build(&self.snapshot, pocket);
        let mut nodes = Vec::new();
        for c in &canvas.cards {
            let key = &self.keys[&c.workspace];
            nodes.push(json!({"kind":"desk","desk":key,"rect":c.screen}));
            let tiles = match &c.content {
                Empty => continue,
                Split(items) => items.as_slice(),
                FullscreenSingle(item) => std::slice::from_ref(item),
                FullscreenDeck {
                    hero_rect,
                    front_slot,
                    chips,
                } => {
                    nodes
                        .push(json!({"kind":"hero","desk":key,"rect":hero_rect,"slot":front_slot}));
                    chips.as_slice()
                }
            };
            for t in tiles {
                nodes.push(json!({"kind":"tile","desk":key,"rect":t.rect,"slot":t.slot}));
            }
        }
        if let Some(f) = &canvas.floats {
            for o in &f.orbs {
                nodes.push(json!({"kind":"orb","desk":self.keys[&o.workspace],"rect":o.rect,"slot":o.window_id}));
            }
            if let Some((rect, count)) = f.more {
                nodes.push(json!({"kind":"more","rect":rect,"count":count}));
            }
            if let Some(rect) = f.pocket {
                nodes.push(json!({"kind":"pocket","rect":rect}));
            }
        }
        let ring = self
            .engine
            .selected()
            .and_then(|(workspace, target)| {
                canvas.focus_ring_for(UiSwitcherSelection { workspace, target })
            })
            .map(|r| [r.x, r.y, r.w, r.h, r.radius]);
        json!({"width":canvas.width,"height":canvas.height,"nodes":nodes,"ring":ring,"pocket":canvas.pocket_w})
    }
    fn run(&mut self, v: Value) -> Result<Value, String> {
        let now = Instant::now();
        let key = v["event"].as_str().ok_or("Missing switcher event")?;
        let backward = v["backward"].as_bool().unwrap_or(false);
        let held = v["held"].as_bool().unwrap_or(true);
        let index = v["slot"].as_u64().unwrap_or(0) as u32;
        let address = |k: &str| {
            self.keys
                .iter()
                .find_map(|(id, s)| (Some(s.as_str()) == v[k].as_str()).then_some(*id))
                .ok_or("Missing desk")
        };
        let result = match key {
            "start" | "menu" | "refresh" => {
                let choices = self
                    .load(serde_json::from_value(v["model"].clone()).map_err(|e| e.to_string())?)?;
                if key == "refresh" {
                    self.engine.refresh(choices)
                } else {
                    let _ = self.engine.cancel();
                    let r = self.engine.press(now, backward, held, || choices);
                    if key == "menu" {
                        self.engine.tick(now + HOLD_TO_OPEN, true)
                    } else {
                        r
                    }
                }
            }
            "press" => self.engine.press(now, backward, held, Choices::default),
            "tick" => self.engine.tick(now, held),
            "cancel" => self.engine.cancel(),
            "commit" => self.engine.command_up(),
            "paint" => Outcome::default(),
            "hover" | "click" | "drop" => {
                let ws = address("desk")?;
                let target = self
                    .engine
                    .choices()
                    .windows
                    .iter()
                    .find(|w| w.workspace == ws && w.window == index)
                    .map(|w| w.target);
                if index != 0 && target.is_none() {
                    return Err("Stale switcher item".into());
                }
                match key {
                    "hover" => self.engine.hover(ws, target),
                    "click" => self.engine.click(ws, target),
                    _ => self.engine.place(
                        ws,
                        target.ok_or("Missing window")?,
                        address("to")?,
                        v["floating"].as_bool(),
                    ),
                }
            }
            _ => {
                use SwitcherKey::*;
                let k = match key {
                    "tab" => Tab { backward },
                    "escape" => Escape,
                    "grave" => Grave { backward },
                    "filter" => ThisDesk,
                    "float" => Float,
                    "left" => Left,
                    "right" => Right,
                    "up" => Up,
                    "down" => Down,
                    "bring" => Bring,
                    "quit" => Quit,
                    "hide" => Hide,
                    _ => Workspace(key.parse().map_err(|_| "Invalid switcher key")?),
                };
                self.engine.key(now, k)
            }
        };
        let selected = self.engine.selected();
        let chosen = selected.and_then(|(_, t)| t.map(slot)).unwrap_or(0);
        let mut command: Vec<String> = vec![];
        if let Some(cmd) = result.command {
            use SwitcherCommand::*;
            command = match cmd {
                Switch {
                    workspace,
                    target: None,
                } => vec!["switch-target".into(), self.keys[&workspace].clone()],
                Switch {
                    target: Some(t), ..
                } => vec![
                    "selected".into(),
                    slot(t).to_string(),
                    "focus-selected".into(),
                ],
                Bring { target, .. } => {
                    vec!["selected".into(), slot(target).to_string(), "bring".into()]
                }
                Place {
                    target, to, float, ..
                } => vec![
                    "selected".into(),
                    slot(target).to_string(),
                    match float {
                        Some(true) => "place-float",
                        Some(false) => "place-tile",
                        None => "move",
                    }
                    .into(),
                    self.keys[&to].clone(),
                ],
                Hide(_) => vec!["selected".into(), chosen.to_string(), "hide-app".into()],
                Quit(_) => vec!["selected".into(), chosen.to_string(), "close-app".into()],
            };
        }
        let apps = self
            .engine
            .apps()
            .iter()
            .map(|g| {
                g.windows
                    .iter()
                    .map(|&i| self.engine.choices().windows[i].window)
                    .collect::<Vec<_>>()
            })
            .collect::<Vec<_>>();
        let canvas = self
            .engine
            .is_open()
            .then(|| self.canvas(v["drag"].as_bool().unwrap_or(false)));
        Ok(
            json!({"active":self.engine.is_active(),"open":self.engine.is_open(),"changed":result.changed,"slot":chosen,
            "desk":selected.and_then(|(id,_)|self.keys.get(&id)),"local":self.engine.current_only(),"tray":self.engine.zone()==Zone::Desks,
            "apps":apps,"command":command,"canvas":canvas}),
        )
    }
}
pub(super) fn dispatch(v: Value) -> Result<Value, String> {
    SESSION.with_borrow_mut(|s| s.run(v))
}
