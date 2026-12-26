//! Keep a Windows display-qualified destination alongside each upstream card.
use crate::{
    WorkspaceId,
    onboarding_plan::{self, Plan, PlannedWorkspace, Screen},
};
use serde::Deserialize;
use serde_json::{Value, json};

#[path = "../../agent/src/onboarding/arrange/geometry.rs"]
mod layout;

#[derive(Deserialize)]
struct Entry {
    name: WorkspaceId,
    display: usize,
    count: usize,
}

pub(super) fn geometry(v: Value) -> Result<Value, String> {
    let rows: Vec<Entry> = serde_json::from_value(v["rows"].clone()).map_err(|e| e.to_string())?;
    if rows.len() > 1024 || rows.iter().any(|r| r.count > 4096) {
        return Err("Too many setup items".into());
    }
    let plan = Plan {
        workspaces: rows
            .iter()
            .map(|r| PlannedWorkspace {
                workspace: r.name,
                screen: if r.display == 0 {
                    Screen::Main
                } else {
                    Screen::Secondary
                },
                tiles: vec![],
            })
            .collect(),
        floating: vec![],
    };
    let geometry = layout::Geometry::new(&plan);
    let mut cards = Vec::new();
    for (card, row) in geometry.cards.iter().zip(rows) {
        let [x, y, w, h] = layout::Geometry::mini(card);
        if geometry.target_at(x + w / 2., y + h / 2.) != Some(layout::Target::Workspace(row.name)) {
            return Err("Inconsistent setup card".into());
        }
        cards.push(json!({
            "frame":[x,y,w,h],
            "header":card.y,
            "tiles":geometry.tiles(card, row.count),
        }));
    }
    Ok(json!({"width":layout::WIDTH,"strip":geometry.strip_y,"cards":cards}))
}
