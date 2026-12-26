//! The Windows bridge uses the same spatial resolver for control, shortcuts
//! and diagnostics. Display indices identify visible workspaces for this call
//! only. Slot zero never stands for an actual window.
use super::*;
use crate::navigation::{
    bordering_accepted, directional_from_display, rescue_from_display, target_by_recency,
};

#[derive(Deserialize)]
struct Output {
    display: usize,
    area: Rect,
}
#[derive(Deserialize)]
struct Tile {
    slot: u32,
    display: usize,
    frame: Rect,
    accepted: Rect,
    recent: u64,
}
#[derive(Deserialize)]
struct Search {
    outputs: Vec<Output>,
    tiles: Vec<Tile>,
    focus: u32,
    origin: Option<Rect>,
    current: usize,
    reorder: bool,
    spacing: spacing::Spacing,
    layout: config::LayoutMode,
}

pub(super) fn resolve(value: Value, direction: Direction) -> Result<Value, String> {
    let search: Search = serde_json::from_value(value).map_err(|e| e.to_string())?;
    let mut candidates = Vec::new();
    let mut frames = HashMap::new();
    let mut current = None;
    for output in search.outputs {
        let workspace = WorkspaceId::from_index(output.display);
        if workspace.index() != output.display {
            return Err("Display outside workspace limit".into());
        }
        let settings = Settings::for_output(output.area)
            .spaced(search.spacing)
            .with_layout(search.layout);
        if output.display == search.current {
            current = Some((workspace, output.area));
        }
        let start = candidates.len();
        for tile in search.tiles.iter().filter(|t| t.display == output.display) {
            if tile.slot == 0
                || frames
                    .insert(tile.slot, (tile.accepted, tile.recent))
                    .is_some()
            {
                return Err("Invalid navigation slot".into());
            }
            candidates.push(NavigationTile {
                workspace,
                window: id(tile.slot),
                frame: tile.frame,
                display: Some(settings.usable()),
            });
        }
        if start == candidates.len() {
            let mut placeholder = id(0);
            placeholder.app.pid = -1;
            placeholder.app.launched_at = output.display as u64;
            candidates.push(NavigationTile {
                workspace,
                window: placeholder,
                frame: settings.single(),
                display: Some(settings.usable()),
            });
        }
    }
    let (home, area) = current.ok_or("Current display is unavailable")?;
    let focused = id(search.focus);
    let actual;
    let destination = if search.reorder {
        navigation::target(&candidates, &focused, direction)
    } else if frames.contains_key(&search.focus) {
        let eligible = bordering_accepted(&candidates, &focused, direction, |id| {
            frames.get(&id.window_id).map(|f| f.0)
        });
        target_by_recency(&candidates, &focused, direction, |id| {
            let &(_, recent) = frames.get(&id.window_id)?;
            (recent > 0 && eligible.contains(id)).then_some(usize::MAX - recent as usize)
        })
    } else if let Some(origin) = search.origin {
        // Float or scratchpad: rescue back onto a real tile if no window
        // lies in the requested direction. Never rescue to a stand-in.
        actual = candidates
            .iter()
            .filter(|t| t.window.app.pid != -1)
            .cloned()
            .collect::<Vec<_>>();
        directional_from_display(&candidates, origin, Some(area), None, direction)
            .or_else(|| rescue_from_display(&actual, origin, Some(area), direction))
    } else {
        // An empty display keeps focus at its outer edge. The foreground
        // HWND may still refer to a window on the display we just left.
        directional_from_display(&candidates, area, Some(area), Some(home), direction)
    };
    Ok(match destination {
        Some(tile) => json!({"slot":tile.window.window_id,"display":tile.workspace.index()}),
        None => json!({"slot":0,"display":-1}),
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn split() -> Value {
        let tile = |slot, x, y, height, recent| {
            let frame = json!({"x": x,"y": y,"width": 600,"height": height});
            json!({"slot":slot, "frame":frame,"accepted":frame,"display":0,"recent":recent})
        };
        json!({
            "layout": config::LayoutMode::Dwindle,"spacing":{},"current":0,"reorder":false,
            "outputs":[{"display":0, "area":{"x":0,"y":0,"width":1200,"height":800}}],
            "tiles":[tile(1,0,0,800,10), tile(2,600,0,400,3), tile(3,600,400,400,8)],
            "focus":1
        })
    }

    #[test]
    fn last_used_border_wins_unless_the_window_does_not_reach_it() {
        let mut request = split();
        assert_eq!(
            resolve(request.clone(), Direction::Right).unwrap()["slot"],
            3
        );
        request["tiles"][0]["accepted"]["height"] = json!(350);
        assert_eq!(resolve(request, Direction::Right).unwrap()["slot"], 2);
    }

    #[test]
    fn negative_origin_with_empty_monitor_in_the_middle() {
        let mut request = split();
        request["outputs"].as_array_mut().unwrap().extend([
            json!({"display":1,"area":{"x":-950,"y":-45,"width":950,"height":750}}),
            json!({"display":2,"area":{"x":-2300,"y":-220,"width":1350,"height":920}}),
        ]);
        assert_eq!(
            resolve(request.clone(), Direction::Left).unwrap(),
            json!({"slot":0,"display":1})
        );
        request["focus"] = json!(0);
        request["current"] = json!(1);
        assert_eq!(
            resolve(request.clone(), Direction::Left).unwrap(),
            json!({"slot":0,"display":2})
        );
        assert_eq!(
            resolve(request, Direction::Right).unwrap(),
            json!({"slot":1,"display":0})
        );
    }
}
