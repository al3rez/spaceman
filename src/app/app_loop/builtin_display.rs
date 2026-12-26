//! Auto-pause when only the built-in display is connected, and auto-resume when an external
//! display reconnects (`settings.pause_on_builtin_display`).

use std::time::{Duration, Instant};

use crate::display_policy::BuiltinDisplayAction;
pub(super) use crate::display_policy::{BuiltinDisplayPolicy, StartDecision};
use crate::macos;

use super::*;

pub(super) const TOAST_PAUSED: &str = "Tiling paused — built-in display";
pub(super) const TOAST_RESUMED: &str = "Tiling resumed — external display";
pub(super) const PAUSED_STATUS: &str = "Paused · built-in display";
/// How often the main loop checks connected display topology when the feature is active.
const DISPLAY_TOPOLOGY_INTERVAL: Duration = Duration::from_millis(500);

impl MainThreadAgent {
    pub(super) fn set_pause_on_builtin_display(&mut self, enabled: bool) {
        if self.pause_on_builtin_display == enabled {
            return;
        }
        self.pause_on_builtin_display = enabled;
        self.builtin_display.on_setting_changed(enabled);
        self.display_topology_dirty = true;
        if !self.automatic {
            status_item::set_status(self.paused_status());
        }
    }

    pub(super) fn tick_builtin_display(&mut self) {
        if self.exit_intent.is_some()
            || self.startup_tiling.prevents_startup()
            || (!self.pause_on_builtin_display && !self.builtin_display.auto_paused_for_builtin)
        {
            return;
        }
        let due = self.display_topology_dirty
            || self.last_display_topology_check.elapsed() >= DISPLAY_TOPOLOGY_INTERVAL;
        if !due {
            return;
        }
        self.display_topology_dirty = false;
        self.last_display_topology_check = Instant::now();
        let Some(topology) = macos::display_topology() else {
            return;
        };
        let trusted = macos::accessibility_trusted();
        let action = self.builtin_display.evaluate(
            self.pause_on_builtin_display,
            self.automatic,
            trusted,
            self.worker.is_restoring_or_pending(),
            topology,
        );
        match action {
            BuiltinDisplayAction::None => {}
            BuiltinDisplayAction::AutoPause => {
                self.awaiting_accessibility = false;
                self.stop_automatic_and_restore(RestoreKind::Restore);
                self.builtin_display.mark_auto_paused();
                log_event!("auto-paused tiling: built-in display only");
                status_item::set_status(if self.worker.is_busy() {
                    PAUSED_STATUS
                } else {
                    "Paused · worker unavailable"
                });
                self.bridge.publish_toast(UiHudToast::paused(TOAST_PAUSED));
            }
            BuiltinDisplayAction::AutoResume => {
                self.start_automatic(false);
                if self.automatic {
                    log_event!("auto-resumed tiling: external display connected");
                    self.bridge
                        .publish_toast(UiHudToast::resumed(TOAST_RESUMED));
                }
            }
        }
    }
}
