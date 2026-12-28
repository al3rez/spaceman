//! Stateless bridge. Only logical slot numbers cross the layout boundary.
pub(crate) mod activity;
mod bindings;
mod desk;
mod direction;
mod display;
mod pointer;
mod releases;
mod settings;
mod setup_board;
use crate::{config::Config, layout_tree::LayoutTree, *};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, HashMap},
    ffi::{CStr, CString, c_char},
};

fn id(n: u32) -> PhysicalWindowId {
    PhysicalWindowId {
        app: AppInstanceId {
            pid: 0,
            launched_at: 0,
        },
        window_id: n,
    }
}
fn config(source: &str) -> Result<Value, String> {
    let c = Config::parse(source)?;
    let keys = bindings::effective(source, &c)?;
    let s = c.shortcuts();
    let base = s.modifier;
    let desks=c.ordered_workspaces().filter(|ws|ws.number().is_some()||c.named_workspaces().any(|n|n==*ws))
         .map(|ws|json!({"name":ws.to_string(),"monitor":c.workspace_monitor_or_default(ws).as_str(),"launch":c.workspace_launches(ws)})).collect::<Vec<_>>();
    Ok(
        json!({"keys":keys,"desks":desks,"layout":c.layout(),"spacing":c.spacing(),
        "hud":c.hud(),"style":c.hud_style().as_str(),"position":c.hud_position().as_str(),"mouse":c.mouse_follows_focus().as_str(),
        "channel":c.update_channel().as_str(),"menu":c.menu_bar_icon().as_str(),"labs":c.labs(),"perDisplay":c.per_display_workspaces(),"floatNew":c.float_new_windows(),
        "modifier":base.source(),"defaults":s.defaults,"swipe":c.trackpad_swipe(),"percent":c.trackpad_swipe_threshold().percent(),"fingers":c.swipe_fingers().count(),"pauseBuiltin":c.pause_on_builtin_display()}),
    )
}
#[derive(Deserialize)]
struct Request {
    output: Rect,
    layout: config::LayoutMode,
    spacing: spacing::Spacing,
    slots: Vec<u32>,
    tree: Option<LayoutTree>,
    focus: u32,
    anchor: u32,
    other: u32,
    action: String,
    frame: Option<Rect>,
    minima: Vec<(u32, i32, i32)>,
    #[serde(default)]
    apps: HashMap<u32, String>,
    #[serde(default)]
    recall: HashMap<u32, window_memory::RememberedTile>,
    #[serde(default)]
    reserved: Vec<u32>,
}
fn arrange(r: Request) -> Result<Value, String> {
    let settings = Settings::for_output(r.output)
        .spaced(r.spacing)
        .with_layout(r.layout);
    let mut e = Engine::default();
    let minimums = r
        .minima
        .into_iter()
        .map(|(n, w, h)| (id(n), (w, h)))
        .collect::<HashMap<_, _>>();
    let slot = |n| Slot::bound(SlotId(u64::from(n)), id(n));
    if let Some(t) = r.tree {
        let before = t.slots();
        for n in &before {
            e.insert_slot(slot(u32::try_from(n.0).map_err(|_| "Invalid slot")?));
        }
        t.validate(&e.model().workspace.slots)?;
        e.restore_layout(t);
        for n in before {
            if !r.slots.contains(&(n.0 as u32)) {
                e.take_slot_with(&id(n.0 as u32), r.layout, settings.canvas());
            }
        }
    }
    let bundles: HashMap<SlotId, &str> = r
        .apps
        .iter()
        .map(|(slot, app)| (SlotId(u64::from(*slot)), app.as_str()))
        .collect();
    let mut anchor = e.slot_for_window(&id(r.anchor));
    for &n in &r.slots {
        if e.slot_for_window(&id(n)).is_none() {
            e.insert_recalled_slot_with(
                slot(n),
                r.layout,
                settings.canvas(),
                anchor,
                r.recall.get(&n),
                &bundles,
            );
            anchor = Some(SlotId(u64::from(n)));
        }
    }
    if r.action == "preview" {
        // Use the same normalized, gap-free display layout as the macOS HUD.
        // The live settings above decide the insertion axis for new members.
        let preview = desk::hud_preview_rect(r.output.height > r.output.width);
        return Ok(Value::Array(
            e.preview_placements(preview)
                .into_iter()
                .map(|p| json!({"slot":p.slot,"frame":p.frame}))
                .collect(),
        ));
    }
    e.fit_minimums(&settings, &minimums);
    let w = id(r.focus);
    let dest = id(r.other);
    let changed = match r.action.split_whitespace().collect::<Vec<_>>().as_slice() {
        [] => false,
        ["layout"] => {
            e.toggle_axis();
            true
        }
        ["swap"] => e.swap_windows(&w, &dest),
        ["balance"] => e.balance_focused_parent(&w, &settings, &minimums),
        ["resize", "grow"] => {
            e.resize_focused_tile(&w, ResizeDirection::Grow, 50, &settings, &minimums)
        }
        ["resize", "shrink"] => {
            e.resize_focused_tile(&w, ResizeDirection::Shrink, 50, &settings, &minimums)
        }
        ["resize", dim, val] => {
            let (axis, n) = parse_resize_to(dim, val)?;
            e.resize_focused_tile_to(&w, axis, n, &settings, &minimums)
        }
        ["drag-size"] => {
            e.resize_window(&w, r.frame.ok_or("No resize frame")?, &settings, &minimums)
        }
        ["dock", d] => e.dock_window_at_edge(&w, d.parse()?),
        ["nest", d] => e.move_window_relative(&w, &dest, d.parse()?),
        ["move-direction", d] => {
            if r.other != 0 {
                e.swap_windows(&w, &dest)
            } else {
                let direction = d.parse()?;
                let perpendicular = matches!(
                    (e.root_axis(), direction),
                    (Axis::Horizontal, Direction::Down | Direction::Up)
                        | (Axis::Vertical, Direction::Left | Direction::Right)
                );
                perpendicular && e.create_implicit_split(&w, direction)
            }
        }
        _ => return Err("Invalid layout command".into()),
    };
    e.fit_minimums(&settings, &minimums);
    let frames = e.placements(&settings);
    // Stage launch placeholders only in memory. Project them out before serializing
    // the durable tree or recording split neighbors for recalled applications.
    let staged = (!r.reserved.is_empty()).then(|| e.layout().clone());
    for n in &r.reserved {
        e.take_slot_with(&id(*n), r.layout, settings.canvas());
    }
    let tiles = frames
        .into_iter()
        .map(|p| json!({"slot":p.slot,"frame":p.frame,"memory":e.layout().remember_tile(p.slot,&bundles)}))
        .collect::<Vec<_>>();
    Ok(
        json!({"tree":e.layout(),"staged":staged,"tiles":tiles,"single":settings.spacing.single(settings.usable()),"changed":changed}),
    )
}
fn claim_placements(v: Value) -> Result<Value, String> {
    use window_memory::{RememberedWindow, WindowCandidate, assign_with};
    #[derive(Deserialize)]
    struct Candidate {
        slot: u32,
        frame: Rect,
        title: Option<String>,
        route: Option<WorkspaceId>,
        #[serde(default)]
        fixed: bool,
        #[serde(default)]
        pool: usize,
    }
    #[derive(Deserialize)]
    struct Recall {
        remembered: Vec<RememberedWindow>,
        #[serde(default)]
        pools: Vec<usize>,
        candidates: Vec<Candidate>,
    }
    let Recall {
        mut remembered,
        pools,
        mut candidates,
    } = serde_json::from_value(v).map_err(|_| "Invalid recall request")?;
    // Workspace labels repeat when each display has its own numbered set.
    let in_pool = |workspace: WorkspaceId, pool: usize| {
        workspace
            .number()
            .and_then(|n| WorkspaceId::for_pool(pool, n))
            .unwrap_or(workspace)
    };
    for (entry, pool) in remembered.iter_mut().zip(pools) {
        entry.workspace = in_pool(entry.workspace, pool);
    }
    for candidate in &mut candidates {
        candidate.route = candidate.route.map(|ws| in_pool(ws, candidate.pool));
    }
    let windows = candidates
        .iter()
        .map(|w| WindowCandidate {
            id: w.slot,
            frame: w.frame,
            title: w.title.as_deref(),
            document: None,
        })
        .collect::<Vec<_>>();
    let claimed = assign_with(&remembered, &windows, |w, r| {
        candidates
            .iter()
            .find(|c| c.slot == w.id)
            .is_some_and(|c| (!c.fixed || r.floating) && c.route.is_none_or(|ws| ws == r.workspace))
    });
    Ok(json!(claimed))
}

thread_local! {
    static ANOMALIES:std::cell::RefCell<(std::time::Instant,journal::AnomalyTracker)>=std::cell::RefCell::new((std::time::Instant::now(),journal::AnomalyTracker::default()));
}
fn anomalies(v: Value) -> Result<Value, String> {
    #[derive(Deserialize)]
    struct Sample {
        at: u64,
        current: Vec<journal::Anomaly>,
    }
    let sample: Sample = serde_json::from_value(v).map_err(|_| "Invalid diagnostic sample")?;
    ANOMALIES.with_borrow_mut(|(start, tracker)| {
        let now = start
            .checked_add(std::time::Duration::from_millis(sample.at))
            .ok_or("Invalid diagnostic clock")?;
        Ok(json!(tracker.update(now, sample.current)))
    })
}
fn call(input: &[u8]) -> Result<Value, String> {
    let v: Value = serde_json::from_slice(input).map_err(|_| "Invalid request")?;
    let source = v["source"].as_str().unwrap_or("");
    match v["op"].as_str() {
        Some("config") => config(source),
        Some("switcher") => desk::dispatch(v),
        Some("builtin-display") => display::apply(v),
        Some("parking-limits") => {
            use crate::parking_policy::*;
            Ok(json!({
                "settle": PARK_SETTLE_GRACE.as_millis(),
                "repeat": PARKING_EXEMPT_WINDOW.as_millis(),
                "unhide": SET_ASIDE_UNHIDE_GRACE.as_millis(),
            }))
        }
        Some("parking-drift") => {
            #[derive(Deserialize)]
            struct Report { settling: bool, moved: bool, group: bool, reparks: u8 }
            let r: Report = serde_json::from_value(v).map_err(|_| "Invalid parking observation")?;
            Ok(json!(crate::parking_policy::drift(r.settling, r.moved, r.group, r.reparks)))
        }
        Some("drop-target") => pointer::resolve(v),
        Some("modal-target") => {
            #[derive(Deserialize)]
            struct Prompt { frame: Rect, screens: Vec<Rect>, area: Rect }
            let p: Prompt = serde_json::from_value(v).map_err(|_|"Invalid dialog geometry")?;
            Ok(json!({"target":geometry::modal_target(p.frame,&p.screens,p.area)}))
        }
        Some("summon") => {
            #[derive(Deserialize)]
            struct Summon { area: Rect, size: Option<(i32, i32)> }
            let call: Summon = serde_json::from_value(v).map_err(|e|e.to_string())?;
            Ok(json!(scratchpad::summon_frame(call.area, call.size)))
        }
        Some("anomalies") => anomalies(v),
        Some("diff") => {
            let before: journal::Arrangement = serde_json::from_value(v["before"].clone())
                .map_err(|_| "Invalid earlier arrangement")?;
            let after: journal::Arrangement =
                serde_json::from_value(v["after"].clone()).map_err(|_| "Invalid arrangement")?;
            Ok(json!({"event":journal::diff(&before,&after)}))
        }
        Some("claim") => claim_placements(v),
        Some("tile-memory") => {
            let tree: LayoutTree =
                serde_json::from_value(v["tree"].clone()).map_err(|_| "Invalid split tree")?;
            let apps: HashMap<u32, String> =
                serde_json::from_value(v["apps"].clone()).map_err(|_| "Invalid slot map")?;
            let bundles: HashMap<_, _> = apps
                .iter()
                .map(|(id, name)| (SlotId(u64::from(*id)), name.as_str()))
                .collect();
            let memories: BTreeMap<_,_> = apps.keys().map(|&slot| {
                (slot,tree.remember_tile(SlotId(u64::from(slot)), &bundles))
            }).collect();
            Ok(json!(memories))
        }
        Some("validate-tree") => {
            let tree: LayoutTree =
                serde_json::from_value(v["tree"].clone()).map_err(|_| "Invalid split tree")?;
            let slots = tree
                .slots()
                .into_iter()
                .map(|n| Slot::bound(n, id(n.0 as u32)))
                .collect::<Vec<_>>();
            tree.validate(&slots)?;
            Ok(json!(slots.iter().map(|s| s.id).collect::<Vec<_>>()))
        }
        Some("release") => releases::plan(&v, source),
        Some("activity") => activity::report(&v),
        Some("shortcut-list") => bindings::list(source),
        Some("shortcut-plan") => bindings::plan(&v, source).map(Value::String),
        Some("rebind") => save_config(source, &bindings::plan(&v, source)?),
        Some("hud-rule" | "settings-rules" | "edit-rule" | "edit-desk") => settings::edit(&v, source),
        Some("hud-enabled") => {
            use toml_edit::{DocumentMut, Item, Table, Value as Setting};
            let enabled = v["enabled"].as_bool().ok_or("Missing HUD preference")?;
            let mut doc = source.parse::<DocumentMut>().map_err(|e| e.to_string())?;
            if doc.get("settings").is_none() {
                doc["settings"] = Item::Table(Table::new());
            }
            let settings = doc["settings"].as_table_like_mut().ok_or("Invalid settings")?;
            let mut value = Setting::from(enabled);
            if let Some(old) = settings.get("hud").and_then(Item::as_value) {
                *value.decor_mut() = old.decor().clone();
            }
            settings.insert("hud", Item::Value(value));
            save_config(source, &doc.to_string())
        }
        Some("gesture-reset") => {
            SWIPE.with_borrow_mut(|tracker| tracker.reset());
            SCRUB.with_borrow_mut(|tracker| {let _ = tracker.reset();});
            Ok(json!(true))
        }
        Some("gesture") => gesture(v),
        Some("plan") => suggest(v),
        Some("setup-board") => setup_board::geometry(v),
        Some("save") => save_config(v["before"].as_str().ok_or("Missing original")?, source),
        Some("card-placement") => {
            #[derive(Deserialize)]
            struct Placement { area: Rect, window: Rect, width: f32, height: f32, fronts: Vec<Rect> }
            let p: Placement = serde_json::from_value(v).map_err(|e|e.to_string())?;
            let (x,y) = crate::card_placement::place(p.area,p.window,(p.width,p.height),&p.fronts);
            Ok(json!([x as i32 + p.area.x,y as i32 + p.area.y]))
        }
        Some("destination") => deep_link::parse_input(source)
            .map(|link| {
                let target=link.resolve();
                json!({"pane":target.pane.map_or("general",|p|p.as_str()),"focus":target.highlight_lab.or(target.highlight_feature)})
            }).map_err(|e|e.to_string()),
        Some("url") => deep_link::parse_url(source)
            .map(|link| json!(link.canonical_url()))
            .map_err(|e| e.to_string()),
        Some("link") => deep_link::parse_input(source)
            .map(|link| json!(link.canonical_url()))
            .map_err(|e| e.to_string()),
        Some("rule") => {
            let c = Config::parse(source)?;
            let app = v["app"].as_str().ok_or("No app")?;
            let w = ObservedWindow {
                id: id(1),
                frame: Rect::default(),
                resizable: true,
                title: v["title"].as_str().map(Into::into),
                document: None,
            };
            let p = c.patch(app, &w);
            Ok(
                json!({"kind":p.management.map(|m|format!("{m:?}")),"home":p.home.map(|n|n.to_string()),
                "all":c.routes_every_window(app,&w)||c.matches_title_route(app,&w),
                "titleRoute":c.matches_title_route(app,&w)}),
            )
        }
        Some("layout") => arrange(serde_json::from_value(v).map_err(|e| e.to_string())?),
        Some("target") => {
            let direction = source.parse()?;
            direction::resolve(v, direction)
        }
        _ => Err("Unknown request".into()),
    }
}

// SAFETY: these two uniquely named exports implement the private agent ABI.
#[unsafe(no_mangle)]
unsafe extern "C" fn spaceman_request(input: *const c_char) -> *mut c_char {
    let result = std::panic::catch_unwind(|| {
        // SAFETY: the P/Invoke marshaler supplies a live NUL-terminated UTF-8 string.
        call(unsafe { CStr::from_ptr(input) }.to_bytes())
    })
    .unwrap_or_else(|_| Err("Layout engine error".into()));
    CString::new(result.unwrap_or_else(|e| json!({"error":e})).to_string())
        .unwrap_or_default()
        .into_raw()
}
// SAFETY: unique deallocation entry point for the agent.
#[unsafe(no_mangle)]
unsafe extern "C" fn spaceman_release(p: *mut c_char) {
    // SAFETY: called once in a finally block on the exact pointer returned above.
    drop(unsafe { CString::from_raw(p) });
}

fn suggest(v: Value) -> Result<Value, String> {
    use crate::onboarding_plan::{Inventory, Lane, OpenWindow, plan};
    #[derive(Deserialize)]
    struct Input {
        lanes: Vec<Screen>,
        windows: Vec<Open>,
    }
    #[derive(Deserialize)]
    struct Screen {
        width: i32,
        workspaces: Vec<WorkspaceId>,
    }
    #[derive(Deserialize)]
    struct Open {
        app: String,
        width: i32,
        height: i32,
        resizable: bool,
    }
    let input: Input = serde_json::from_value(v).map_err(|e| e.to_string())?;
    let mut lanes = input.lanes.into_iter().map(|s| Lane {
        width: s.width,
        workspaces: s.workspaces,
    });
    let mut inventory = Inventory {
        apps: vec![],
        main: lanes.next().ok_or("No display")?,
        secondary: lanes.next(),
    };
    for w in input.windows {
        inventory.add_window(
            &w.app,
            OpenWindow {
                width: w.width,
                height: w.height,
                resizable: w.resizable,
            },
        );
    }
    // Numbered workspace names may repeat across Windows displays.
    // Preserve the screen from the original Plan along with each tile.
    let suggestion = plan(&inventory);
    let mut map: BTreeMap<String, Vec<Value>> = BTreeMap::new();
    for row in suggestion.workspaces {
        let display = usize::from(row.screen == crate::onboarding_plan::Screen::Secondary);
        for app in row.tiles {
            map.entry(app).or_default().push(json!({
                "display": display, "name": row.workspace.to_string()
            }));
        }
    }
    for app in suggestion.floating {
        map.insert(app, vec![json!({"display":0, "name":"float"})]);
    }
    Ok(json!(map))
}

thread_local! {
    static SWIPE:std::cell::RefCell<swipe::SwipeTracker>=const { std::cell::RefCell::new(swipe::SwipeTracker::new(swipe::SwipeThreshold::NORMAL)) };
    static SCRUB:std::cell::RefCell<swipe::ScrubTracker>=const { std::cell::RefCell::new(swipe::ScrubTracker::new(swipe::Fingers::Three,swipe::SwipeThreshold::NORMAL)) };
}
fn gesture(v: Value) -> Result<Value, String> {
    use swipe::{Fingers, ScrubEvent, Swipe, SwipeThreshold};
    #[derive(Deserialize)]
    struct Frame {
        at: f64,
        points: Vec<(f64, f64)>,
        fingers: i64,
        percent: i64,
        scrub: bool,
    }
    let natural = !v["reversed"].as_bool().unwrap_or(false);
    let lifted = v["lifted"].as_bool().unwrap_or(false);
    let Frame {
        at,
        points,
        fingers,
        percent,
        scrub,
    } = serde_json::from_value(v).map_err(|e| e.to_string())?;
    let threshold = SwipeThreshold::check(percent)?;
    let count = Fingers::check(fingers)?;
    if scrub {
        let event = SCRUB.with_borrow_mut(|tracker| {
            tracker.set_threshold(threshold);
            let _previous = tracker.set_fingers(count);
            tracker.frame_with_lift(at, &points, lifted)
        });
        return Ok(match event.map(|e| e.for_scroll_direction(natural)) {
            Some(ScrubEvent::Update {
                target_offset,
                progress,
            }) => {
                json!({"preview":true,"steps":target_offset,"progress":progress})
            }
            Some(ScrubEvent::Cancel) => json!({"steps":0}),
            Some(ScrubEvent::Commit { steps }) => json!({"steps":steps}),
            None => json!({}),
        });
    }
    let result = SWIPE.with_borrow_mut(|tracker| {
        tracker.set_threshold(threshold);
        tracker.frame(at, &points)
    });
    Ok(match result {
        Some((direction, n)) if n == count => {
            json!({"steps":if direction.for_scroll_direction(natural)==Swipe::Left {1}else{-1}})
        }
        _ => json!({}),
    })
}

fn save_config(source: &str, output: &str) -> Result<Value, String> {
    Config::parse(output)?;
    let path = config::config_path().ok_or("Missing config path")?;
    let _lock = config::lock_config(&path).map_err(|e| e.to_string())?;
    let before = std::fs::read_to_string(&path).map_err(|e| e.to_string())?;
    if before.trim_start_matches('\u{feff}') != source {
        return Err("Config changed on disk. Open Config to reload.".into());
    }
    config::write_config_atomic(&path, output.as_bytes()).map_err(|e| e.to_string())?;
    Ok(json!(true))
}
