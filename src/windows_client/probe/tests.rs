use super::*;

fn tile(window: u32, x: i32) -> Window {
    Window {
        app: "fixture.exe".into(),
        pid: 79,
        birth: 485803000000133311,
        hosted_pid: 0,
        hosted_birth: 0,
        window,
        slot: window,
        target: None,
        display: 0,
        frame: Rect {
            x,
            y: 80,
            width: 480,
            height: 600,
        },
        resizable: true,
        visible: true,
        parked: false,
        floating: false,
        scratch: false,
        settling: false,
    }
}

fn sample(windows: Vec<Window>, foreground: u32) -> Sample {
    Sample {
        displays: vec![Display {
            name: "primary".into(),
            area: Rect {
                x: 0,
                y: 0,
                width: 1440,
                height: 900,
            },
        }],
        display: 0,
        foreground,
        mouse_down: false,
        windows,
        layout: spaceman::config::LayoutMode::Dwindle,
        spacing: spaceman::spacing::Spacing::NONE,
    }
}

#[test]
fn watch_tracks_new_handle_but_never_an_existing_sibling() {
    let mut p = Probe::default();
    let mut writes = vec![];
    let mut apply = |args: &[String]| {
        let window = args[1].parse::<u32>().unwrap();
        assert_eq!(args[4], "485803000000133311");
        writes.push(window);
        Ok(json!({"windows":[{"slot":window,"window":window}]}).to_string())
    };
    let cases = [
        (vec![tile(1, 0), tile(2, 500)], 1),
        (vec![tile(1, 300), tile(2, 500)], 1),
        (vec![tile(2, 301)], 2),
        (vec![tile(2, 301), tile(3, 304)], 3),
    ];
    for (windows, foreground) in cases {
        let step = p
            .step(
                sample(windows, foreground),
                Some(1),
                false,
                Some(&mut apply),
            )
            .unwrap();
        let app = &step["observation"]["applications"][0];
        if foreground == 2 {
            assert_eq!(app["status"], "unavailable");
            assert!(step["apply_results"].as_array().unwrap().is_empty());
        } else {
            assert_eq!(app["windows"][0]["id"]["window_id"], foreground);
        }
    }
    assert_eq!(writes, [1, 1, 3]);
}

#[test]
fn reborn_process_cannot_claim_the_watch_even_with_the_same_handle() {
    let mut p = Probe::default();
    p.step(sample(vec![tile(4, 0)], 4), Some(4), false, None)
        .unwrap();
    for i in 1..=9 {
        let mut changed = tile(4, 0);
        changed.birth += 1;
        let step = p
            .step(
                sample(vec![changed], 4),
                Some(4),
                false,
                Some(&mut |_| panic!("unexpected write")),
            )
            .unwrap();
        let app = &step["observation"]["applications"][0];
        if i <= 8 {
            assert_eq!(app["status"], "unavailable");
        } else {
            assert_eq!(app["windows"], json!([]));
        }
    }
}

#[test]
fn hosted_child_identity_and_display_scope_survive_monitor_reordering() {
    let mut p = Probe::default();
    let mut w = tile(2, 0);
    w.hosted_pid = 188;
    w.hosted_birth = 300;
    let step = p.step(sample(vec![w], 2), Some(2), false, None).unwrap();
    assert_eq!(
        step["observation"]["applications"][0]["app"]["id"]["pid"],
        188
    );
    let mut new = tile(3, 1);
    new.hosted_pid = 188;
    new.hosted_birth = 300;
    new.display = 1;
    let mut next = sample(vec![new], 3);
    next.displays.insert(
        0,
        Display {
            name: "secondary".into(),
            area: next.displays[0].area,
        },
    );
    let step = p.step(next, Some(2), false, None).unwrap();
    assert_eq!(
        step["observation"]["applications"][0]["windows"][0]["id"]["window_id"],
        3
    );
    let mut gone = sample(vec![], 0);
    gone.displays.clear();
    assert!(p.step(gone, Some(2), false, None).is_err());
}

#[test]
fn no_writes_for_drag_incomplete_or_ineligible_samples() {
    let mut p = Probe::default();
    let mut miss = tile(1, 0);
    miss.settling = true;
    assert!(
        p.step(
            sample(vec![miss], 1),
            None,
            true,
            Some(&mut |_| panic!("incomplete"))
        )
        .is_err()
    );
    let mut drag = sample(vec![tile(2, 0)], 2);
    drag.mouse_down = true;
    let step = p
        .step(drag, None, false, Some(&mut |_| panic!("drag")))
        .unwrap();
    assert_eq!(step["apply_results"], json!([]));
    let mut hidden = tile(2, 0);
    hidden.parked = true;
    let mut float = tile(3, 0);
    float.floating = true;
    let mut scratch = tile(4, 0);
    scratch.scratch = true;
    let step = p
        .step(
            sample(vec![hidden, float, scratch], 0),
            None,
            false,
            Some(&mut |_| panic!("not tiled")),
        )
        .unwrap();
    assert_eq!(step["observation"]["applications"][0]["windows"], json!([]));
    assert!(p.step(sample(vec![], 0), Some(999), false, None).is_err());
}

#[test]
fn invalid_probe_arguments_fail_before_opening_a_pipe() {
    for (cmd, args) in [
        ("watch", vec!["0"]),
        ("watch-window", vec!["0", "1"]),
        ("watch-window", vec!["1", "1", "typo"]),
        ("snapshot", vec!["--apply"]),
        ("run", vec!["1"]),
    ] {
        assert!(
            execute(
                cmd,
                &args.into_iter().map(str::to_owned).collect::<Vec<_>>()
            )
            .is_err()
        );
    }
}
