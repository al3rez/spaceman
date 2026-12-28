//! Win32 work areas and physical pointer samples for the shared drag hit tests.
use crate::{Direction, Rect, Settings, spacing::Spacing};
use serde::Deserialize;
use serde_json::{Value, json};

#[path = "../app/commands/drag/bands.rs"]
mod bands;

#[derive(Clone, Copy, Deserialize)]
struct PointerBounds {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}
impl PointerBounds {
    fn entirely_inside(self, rect: Rect) -> bool {
        rect.contains(self.left, self.top) && rect.contains(self.right, self.bottom)
    }
}
struct DisplayOutputs {
    screen: Rect,
}
#[derive(Deserialize)]
struct Hit {
    slot: u32,
    frame: Rect,
}
#[derive(Deserialize)]
struct DropInput {
    point: (i32, i32),
    bounds: PointerBounds,
    output: Rect,
    screen: Rect,
    spacing: Spacing,
    tiles: Vec<Hit>,
    cross: bool,
    columns: bool,
}
pub(super) fn resolve(input: Value) -> Result<Value, String> {
    let DropInput {
        point,
        bounds,
        output,
        screen,
        spacing,
        tiles,
        cross,
        columns,
    } = serde_json::from_value(input).map_err(|e| e.to_string())?;
    let usable = Settings::for_output(output).spaced(spacing).usable();
    if !tiles.is_empty()
        && let Some(d) = bands::display_edge_or_row_drop(
            point,
            output,
            usable,
            Some(bounds),
            &DisplayOutputs { screen },
        )
    {
        return Ok(json!({"action":format!("dock {d}"),"other":0}));
    }
    if let Some(hit) = tiles.iter().find(|t| t.frame.contains(point.0, point.1)) {
        let direction = bands::drop_direction(point, hit.frame).or_else(|| {
            cross.then_some(if columns || hit.frame.width >= hit.frame.height {
                Direction::Right
            } else {
                Direction::Down
            })
        });
        let action = direction.map_or_else(|| "swap".into(), |d| format!("nest {d}"));
        return Ok(json!({"action":action,"other":hit.slot}));
    }
    Ok(json!({"action":"","other":0}))
}
