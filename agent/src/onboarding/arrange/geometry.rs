//! Pure workspace preview geometry shared by the macOS and Windows renderers.
use super::{Plan, Screen, WorkspaceId, onboarding_plan};

/// The step's width: five cards across at most.
pub const WIDTH: f32 = 640.0;
const CARD_GAP: f32 = 12.0;
const CARD_MAX_W: f32 = 184.0;
const PER_ROW: usize = 5;
/// A card's "1 · ⌥1" line, and the space under it.
pub(super) const HEAD_H: f32 = 20.0;
pub(super) const HEAD_GAP: f32 = 6.0;
const ROW_GAP: f32 = 20.0;
/// With two displays, the line naming each above its first card.
pub(super) const CAPTION_H: f32 = 20.0;
/// A display's width over its height, as the plan's Dwindle frames assume.
const ASPECT: f32 = 1.6;
/// Between a miniature's edge and its tiles, and between tiles.
pub(super) const INSET: f32 = 5.0;
const TILE_GAP: f32 = 4.0;
const STRIP_GAP: f32 = 16.0;
pub(super) const STRIP_H: f32 = 32.0;

/// Where a dragged tile would land.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Target {
    Workspace(WorkspaceId),
    Float,
}

#[derive(Clone, Debug, PartialEq)]
pub struct CardRect {
    pub workspace: WorkspaceId,
    /// The first card of its display, which carries the display's name when there are two.
    pub caption: Option<Screen>,
    pub x: f32,
    pub y: f32,
    pub w: f32,
    pub mini_h: f32,
}

/// Where every card and the Floating line sit, from the plan.
#[derive(Clone, Debug, PartialEq)]
pub struct Geometry {
    pub cards: Vec<CardRect>,
    pub strip_y: f32,
    pub height: f32,
}

impl Geometry {
    pub fn new(plan: &Plan) -> Self {
        let count = plan.workspaces.len().max(1);
        let dual = plan
            .workspaces
            .iter()
            .any(|workspace| workspace.screen == Screen::Secondary);
        let per_row = count.min(PER_ROW);
        let card_w = ((WIDTH - CARD_GAP * (per_row - 1) as f32) / per_row as f32)
            .min(CARD_MAX_W)
            .floor();
        let mini_h = (card_w / ASPECT).round();
        let caption_h = if dual { CAPTION_H } else { 0.0 };
        let row_h = caption_h + HEAD_H + HEAD_GAP + mini_h;
        let mut named: Vec<Screen> = Vec::new();
        let cards = plan
            .workspaces
            .iter()
            .enumerate()
            .map(|(index, planned)| {
                let (line, column) = (index / per_row, index % per_row);
                let in_line = (count - line * per_row).min(per_row);
                let line_w = in_line as f32 * card_w + (in_line - 1) as f32 * CARD_GAP;
                let caption = (dual && !named.contains(&planned.screen)).then(|| {
                    named.push(planned.screen);
                    planned.screen
                });
                CardRect {
                    workspace: planned.workspace,
                    caption,
                    x: ((WIDTH - line_w) / 2.0).round() + column as f32 * (card_w + CARD_GAP),
                    y: line as f32 * (row_h + ROW_GAP) + caption_h,
                    w: card_w,
                    mini_h,
                }
            })
            .collect();
        let lines = count.div_ceil(per_row);
        let strip_y = lines as f32 * row_h + (lines - 1) as f32 * ROW_GAP + STRIP_GAP;
        Self {
            cards,
            strip_y,
            height: strip_y + STRIP_H,
        }
    }

    pub(super) fn mini(card: &CardRect) -> [f32; 4] {
        [card.x, card.y + HEAD_H + HEAD_GAP, card.w, card.mini_h]
    }

    /// The board frames of a card's `count` tiles, in Dwindle's order.
    pub fn tiles(&self, card: &CardRect, count: usize) -> Vec<[f32; 4]> {
        let [x, y, w, h] = Self::mini(card);
        let span = |origin: f32, start: f32, length: f32, size: f32| {
            let inner = size - 2.0 * INSET;
            let lead =
                origin + INSET + start * inner + if start > 0.001 { TILE_GAP / 2.0 } else { 0.0 };
            let end = start + length;
            let trail =
                origin + INSET + end * inner - if end < 0.999 { TILE_GAP / 2.0 } else { 0.0 };
            (lead, trail - lead)
        };
        onboarding_plan::dwindle(count)
            .into_iter()
            .map(|[ux, uy, uw, uh]| {
                let (tx, tw) = span(x, ux, uw, w);
                let (ty, th) = span(y, uy, uh, h);
                [tx, ty, tw, th]
            })
            .collect()
    }

    /// What lies under a board point: a card (its header included) or the Floating line.
    pub fn target_at(&self, x: f32, y: f32) -> Option<Target> {
        if let Some(card) = self.cards.iter().find(|card| {
            (card.x..=card.x + card.w).contains(&x)
                && (card.y..=card.y + HEAD_H + HEAD_GAP + card.mini_h).contains(&y)
        }) {
            return Some(Target::Workspace(card.workspace));
        }
        ((self.strip_y - STRIP_GAP / 2.0..=self.height).contains(&y) && (0.0..=WIDTH).contains(&x))
            .then_some(Target::Float)
    }
}
