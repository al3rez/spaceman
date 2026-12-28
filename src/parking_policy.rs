//! When a parked window moves back on screen, distinguish a pending write
//! from an app undoing it. Both hosts supply their own window observations.
use std::time::Duration;

pub(crate) const PARK_SETTLE_GRACE: Duration = Duration::from_secs(2);
pub(crate) const PARKING_EXEMPT_WINDOW: Duration = Duration::from_secs(300);
pub(crate) const SET_ASIDE_UNHIDE_GRACE: Duration = Duration::from_secs(5);
pub(crate) const REPARK_ATTEMPT_LIMIT: u8 = 3;

#[cfg_attr(windows, derive(serde::Serialize))]
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) enum Drift {
    Wait,
    Repark,
    ReparkGroup,
    Adopt,
}

/// Only successful re-parks subsequently undone by the app count. Restoring
/// several hidden windows together must never create a parking exemption.
pub(crate) fn drift(
    settling: bool,
    moved_since_park: bool,
    unhide_return: bool,
    reparks: u8,
) -> Drift {
    if settling && !moved_since_park {
        Drift::Wait
    } else if unhide_return {
        Drift::ReparkGroup
    } else if reparks >= REPARK_ATTEMPT_LIMIT {
        Drift::Adopt
    } else {
        Drift::Repark
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_a_confirmed_move_can_bypass_settling() {
        assert_eq!(drift(true, false, false, 0), Drift::Wait);
        assert_eq!(drift(true, false, false, 3), Drift::Wait);
        assert_eq!(drift(true, true, false, 0), Drift::Repark);
    }

    #[test]
    fn bulk_returns_do_not_escalate() {
        for n in 0..=4 {
            assert_eq!(drift(false, false, true, n), Drift::ReparkGroup);
        }
    }

    #[test]
    fn three_undone_reparks_precede_adoption() {
        for n in 0..3 {
            assert_eq!(drift(false, false, false, n), Drift::Repark);
        }
        assert_eq!(drift(false, false, false, 3), Drift::Adopt);
    }
}
