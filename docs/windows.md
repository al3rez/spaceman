# Spaceman for Windows x64

This independent, unsigned port of [Spaceman 0.3.11](https://github.com/anomalyco/spaceman/tree/552f7703710d574d25c1ebab315299012c114dfb) uses the upstream Rust layout engine, navigation, arrangement planner, swipe trackers, TOML parser and CLI. The Windows agent uses Win32, DWM, UI Automation and Windows Forms. The .NET runtime is bundled.

## Start

1. Extract the complete ZIP to a durable folder. Keep `Spaceman-Agent.exe`, `spaceman.exe` and `spaceman.dll` together.
2. Pause other automatic tiling managers. Save your work before trying a preview build.
3. Double-click **Spaceman-Agent.exe** as a standard user. A fresh interactive launch opens the setup tour. Existing profiles return to their saved tiling or paused state. Right-click the notification area icon for workspaces, Setup tour, Settings, Pause and restore, or Quit. A second manual launch opens Settings.

To inspect first, open PowerShell in the extracted folder. The first two commands are read-only. The third starts paused and opens Settings.

```powershell
.\spaceman.exe displays
.\spaceman.exe snapshot
.\Spaceman-Agent.exe --paused --settings
```

Select **Resume tiling** when ready. To review a one-time grouping first, choose **Settings → General → Preview arrangement**.

## Setup tour

The first interactive launch on a new profile shows four steps. The tour also opens from the tray or **Settings → General → Run tour**. A background launch never opens the tour.

1. Review the workspace controls and how to restore windows.
2. Keep the current startup setting or choose **Start Spaceman at sign-in**. The choice takes effect when you confirm or skip. The agent checks global shortcuts before it starts tiling.
3. **Your workspaces** shows open apps without document or window titles. Click an icon to send that window to the next workspace. Drag it to a card or the Floating row, or right-click it for a list. Each display has its own destinations. Pinned, fixed-size and rule-managed windows stay in place. Hidden tray apps, manually minimized windows and Scratchpad items stay out of the preview. Refresh to pick up changed windows or rules.
4. **Arrange & start** applies your choices once. Try switching workspaces with the shortcuts shown. **Undo & restore** returns to the preview and restores the original window positions on a first run. **Done** keeps the result. **Skip** starts tiling without applying the suggested grouping. An existing active session stays active when you undo an arrangement from General.

Closing before you start leaves a new profile paused across launches. Choose **Resume tiling** in the tray or General to reopen the preview. The command `spaceman.exe ctl resume` starts tiling directly. The arrangement never creates a routing rule. The upstream planner suggests destinations on up to two displays. Additional displays are available for manual placement. Miniatures use Dwindle proportions, with a compact icon grid for more than five windows on a card. Actual sizes depend on your layout, existing splits and app size limits.

Earlier workspace files load with setup complete. New state records whether setup is pending and tracks which windows have held a tile or taken a first-window rule. A floating splash screen leaves that rule available to the main tile.

## Default controls

Hold **Ctrl + Alt** with the following keys.

| Key | Action |
| --- | --- |
| 1–9 or 0 | Show workspace 1–10. Repeat to cycle windows. |
| Shift + 1–9 or 0 | Send the focused window there. |
| Letter, with optional Shift | Switch or send to an enabled letter workspace. Letters override overlapping defaults. |
| Backspace | Return to the previous workspace. |
| Shift + Backspace | Move the workspace to the next display. |
| H, J, K, L | Focus left, down, up, right. Add Shift to reorder or move. Directional focus also stops on an empty neighboring display. |
| Grave accent | Cycle windows. Add Shift to go backward. |
| / | Change the root split axis. |
| Minus or equals | Shrink or grow by 50 physical pixels. |
| Shift + F | Toggle stacked fullscreen layout. |
| Shift + Space | Float or retile the window. |
| Space or O | Open the optional desk switcher or window actions panel respectively. If unavailable, check the tray for F10 or F11 with Ctrl + Alt. |

Scratchpad uses **Alt + Shift + backslash** to mark and **Alt + backslash** to summon or hide. Enable it in Labs. Its keys are independent of the built-in shortcuts. Explicit bindings can override them.

If two tiles share the edge you move toward, Spaceman favors the one you focused most recently. On a display with only floating windows it focuses a visible window. On an empty display, press a direction again to continue to the next monitor. When moving a tile, Spaceman tries a local swap or a perpendicular split before crossing to another display. Exit Fullscreen Layout before reordering. The `targetWorkspaces` field in `ctl debug` includes empty destinations.

### Editing shortcuts

In **Settings → Shortcuts → Workspaces**, each workspace has a **Switch** and **Move window** button. The current workspace is highlighted. Scroll down for previous workspace, moving between displays and stepping to an adjacent workspace. **Windows** contains focus, layout, resize, pin and float actions. **Tabs** offers shortcuts for sending the selected tab to each workspace. **Other** lists additional configured actions and enabled Lab keys. **Touchpad** controls swipe recognition.

Click a combination or **Not set**, then press a key with Ctrl, Alt or Win. You can add Shift. Recording a valid combination saves it immediately and replaces all keys for that action. Backspace clears it. Esc or leaving the recorder cancels. You can also type a shortcut such as `ctrl+shift+f3`. TOML spells the Windows key `cmd`, the Backspace key `backspace` and the forward Delete key `forwarddelete`. Use the default key button to restore a single action.

**Base keys** changes the built-in modifier while preserving custom combinations. **Reset defaults** asks for confirmation before replacing custom bindings with the Windows defaults. The generated config leaves Alt+Tab and Ctrl+Alt+Tab to Windows. Backspace and Shift+Backspace with the base keys handle workspace navigation.

The recorder checks for other assigned actions, reserved Lab combinations, physical key overlap and Windows registration conflicts before saving. A failed edit leaves the active shortcuts intact. If an external edit cannot be mapped on the current keyboard, the last complete set stays active when available. A Windows conflict during actual registration can still pause tiling and restore windows. Resolve the conflict in Shortcuts and resume.

The scratchpad opens a new card centered at three quarters of the work area. After resizing it, summon it again to center it at the remembered size. Pausing clears scratchpad membership.

### Sending a tab

In **Settings → Shortcuts → Tabs**, choose **Send tab** to leave focus on the source workspace, or **Send and follow** to switch to the destination too. Each workspace has both actions. They start unbound. To assign one, click **Not set** and press a free key combination. The regular **Move window** shortcuts still send the entire window.

For example, in a private test profile you could add these lines to `[shortcuts.bindings]` if the keys are available.

```toml
"ctrl+alt+f6" = "move-tab 2"
"ctrl+alt+f7" = "move-tab 3 --follow"
```

The corresponding commands are `spaceman.exe ctl move-tab 2` and `spaceman.exe ctl move-tab 3 --follow`. These operate on the focused app. To send a browser tab, use a recorded shortcut while the browser has focus. Running the command from a foreground terminal targets the terminal.

For Google Chrome, the Windows agent checks the browser’s own tab strip through UI Automation. With one selected tab among several, the agent requests Chrome’s built-in move-tab command. It checks that the selected tab left the source, its siblings stayed, and exactly one new single-tab window appeared in that process. The new window takes the requested destination ahead of an app-wide route. The agent uses temporary UI Automation identifiers for these checks. It does not read web pages or URLs, simulate typing, require extensions or start a debugging service.

**A single tab moves its whole window.** If Chrome’s command number, tab strip or selection cannot be verified, the action stops. If a detach was already dispatched, the new window can remain where the app opened it. Other apps without a supported menu command fall back to moving their whole window.

### Desk switcher

Choose **Desk switcher** from the tray for a view that stays open until selection or dismissal. Enable **Desk switcher** under Settings → Labs for the optional **Ctrl + Alt + Space** shortcut. Release the modifiers within 120 ms to return to the previous window. Hold them to open the switcher, press Space again to cycle apps, then release to choose. If Windows refuses the combination, Spaceman tries **Ctrl + Alt + F10**. Press F10 again while holding the modifiers to advance. Window overlay similarly tries **Ctrl + Alt + F11** when **Ctrl + Alt + O** is busy. The tray and Settings show the registered combinations. If both choices for a feature are in use, you can still open it from the tray. A conflict with these optional keys leaves tiling and the rest of the keymap active.

**Replace Windows Alt + Tab** is a separate option under Settings → Labs (`labs.alt_tab`). It starts off, including on upgrades with Desk switcher enabled. Tap **Alt + Tab** to return to the previous window. Hold Alt for previews, press Tab to advance or **Shift + Tab** to go back, then release Alt to select. **Ctrl + Alt + Tab** stays with Windows. To restore the default behavior, clear the checkbox or run `spaceman.exe config set labs.alt_tab false`.

When enabled during tiling, Spaceman installs a [Windows keyboard hook](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc) on a separate thread. It filters for Tab and sends only the direction of an eligible switch to the UI. It stores no typed text. Injected input and combinations with Ctrl or the Windows key pass through. New presses go to Windows if the interface or placement worker misses its heartbeat. Pausing, disabling the option or quitting removes the listener.

The app row groups windows in recent order. The desk cards below it show live tiles, stacked fullscreen windows and separate circles for floats. A new snapshot follows the selected window when you move or float it. Only app names and icons appear. The switcher uses the same appearance setting as the HUD.

| Key | Action |
| --- | --- |
| Space or Tab, with Shift to reverse | Cycle apps. Use Space while holding Ctrl + Alt to avoid the Windows task switcher. |
| Grave accent, with Shift to reverse | Cycle windows in the selected app. |
| Left or Right, H or L | Select a workspace. |
| Down or J, Up or K | Enter the desk row and step through windows, or return to apps. |
| 1–9 or 0 | Select a numbered workspace, including an empty one. |
| D | Filter apps to the current workspace. |
| M | Bring the selected window here and focus it. |
| F | Float or tile a window on a visible workspace. |
| Shift + H | Minimize the selected app’s visible managed windows. |
| Q | Ask the selected app’s managed windows on this Windows desktop to close. Save prompts remain under app control. |
| Enter or Esc | Commit or dismiss. |

Click an app, tile, float or desk to switch directly. Drag a window onto a desk to tile it there, or drop it in the floating area on the right to float it. The switcher stays open after a drop.

To give Alt+Tab back to Windows for this session, run `spaceman.exe ctl restore-alt-tab`. The upstream spelling `restore-command-tab` works too. This cancels a pending Alt+Tab selection and leaves Ctrl+Alt+Space available. Reloading settings or pausing and resuming preserves the release. Turn **Replace Windows Alt + Tab** off and on to use Spaceman again, or restart the agent. If the agent has exited, Windows has already removed its listener. Neither command modifies the Windows shell or your configuration file.

## Workspace strip and window actions

The **Workspace HUD** shows up for a little over a second when you switch, move a window or change layout. Hover near the center of the bottom edge of your desktop work area, just above the taskbar if it is at the bottom. The strip stays open while you hover over it. For a six-second preview, choose **Show workspace HUD** from the tray, **Show HUD** in General, or run `spaceman.exe ctl hud`. The preview works even if you uncheck **Automatic workspace HUD** in the tray to turn off switch and edge triggers. Use `spaceman.exe ctl hud-status` for visibility, bounds and app counts.

The tray icon pairs a workspace label with a miniature split layout. A solid rectangle indicates fullscreen and two bars indicate pause. The icon follows the taskbar theme, including when it differs from the app theme. **Settings → General → Tray icon** uses `settings.menu_bar_icon`. Choose **full** for an icon per managed display, **compact** for the focused display or **off** to hide the icons during normal operation. Pausing or encountering an error keeps one icon available for recovery. Windows may put individual icons in its notification overflow. Run `spaceman.exe ctl tray-status` to inspect the icons the agent has enabled.

Right-click the tray icon to see the active and occupied workspaces for each display, up to six icons per row and the configured keyboard shortcuts. When the active workspace has apps, the first empty workspace is shown too. Find the remaining empty ones under **Other workspaces**. The tray menu, Settings and Window actions follow the Windows application theme. When each display has its own numbered workspaces, the menu shows number shortcuts only on the focused display.

In **Settings → General**, set **HUD position** to bottom or top. Under **HUD contents** choose **icons** or **layouts**. Both views keep the active group in sight and fade the edges when a long row scrolls.

If you send an app to another workspace while the strip is open, its icon fades out of the old group and into the new one. Nearby groups slide to make room. In Layouts, the miniature tiles follow changes to the split. A fading copy of an icon cannot be clicked. When Windows animation effects are off, a workspace change blends between stationary rows.

The strip exposes workspace and app buttons to Windows UI Automation without taking keyboard focus. **Switch to workspace** selects the whole workspace. **Focus** selects the app shown there. In Layouts, buttons for two tiles of the same app use their order in the layout instead of window titles. A button stops working when its target leaves the strip.

In Icons, click the workspace number or the blank space above or below an icon to switch workspaces. Click the icon itself to focus its app. If the window changes between pressing and releasing the mouse button, the strip cancels that click.

- **Icons** groups up to 12 distinct apps beside each workspace number in layout order, followed by floating apps. The app in front of a fullscreen stack stays visible when the group reaches the cap.
- **Layouts** shows a miniature of each occupied workspace and enlarges the active one. Click an app in a split to select that specific window. In fullscreen the front app is larger, with smaller icons for other apps that fit. A workspace with floating windows alone shows their icons. The strip and Desk switcher use the Rust layout engine for parked workspaces, so off-screen coordinates never determine the miniature.

**HUD appearance** defaults to **System**. The workspace strip has straight sides and softly rounded corners around the row and selected workspace. The strip, Desk switcher and window action card follow Windows’ application color mode and update when it changes. If you use Windows’ Custom setting, the app mode takes precedence over the taskbar mode. Choose **Light** or **Dark** to override it. The choice is stored in `hud-appearance.txt` in the data folder.

For a separate action card, enable **Window overlay** in Labs. Hold the configured modifier plus Shift (Ctrl + Alt + Shift by default) over a managed window. The card appears on the visible part of the window. Click a destination, the next empty workspace marked with +, a direction, Float, Pin or Full. Release the modifiers to dismiss. The tray also gives access to Window actions and the switcher.

Drag a title bar over the center of another tile to swap. Aim for the outer quarter of a tile to split it or a display edge to dock. Drag a window border to resize the split. The outline shows where the window will land. Nearby windows move temporarily to preview the result. Press Esc during a drag to cancel. A drop across displays previews both layouts. A floating window changes displays when its center crosses the boundary. With **Focus follows mouse** enabled, rest over a tile for 150 ms to focus it. Moving between displays retains each display’s previous workspace.

When the strip opens for a switch, the highlight moves from the previous workspace to the destination. Turning off Windows animation effects makes selection immediate. After you leave the strip or close its app menu, you have at least 600 ms to move back onto the strip. With the automatic HUD off, a swipe preview stays visible for 260 ms after release.

**Move pointer with focus** controls keyboard and `spaceman ctl` navigation. The default **off** leaves the pointer alone. **Display** centers it on the focused window when the pointer is on a different display. **Window** does so whenever the pointer is outside that window. For an empty workspace, the target is the display’s work area. Clicking an icon, using the switcher, swiping or dragging leaves the pointer in place.

### Laptop display and dock

Enable **Settings → General → Pause on built-in display only** to restore your windows when you disconnect the external display. Spaceman checks twice, 500 ms apart, before changing an active layout. It waits for pending window recovery to finish before resuming on reconnect. A mirrored monitor still counts as an external display.

A short notice appears at your chosen HUD position when tiling pauses or resumes automatically, even if the workspace strip is disabled. Starting on the laptop display alone stays quiet. The tray and Settings show why tiling paused. The `paused_for_builtin` field in `spaceman.exe ctl status` identifies this state.

Choose **Resume tiling** to keep tiling on the built-in display until your display connections change. If you pause manually, reconnecting a monitor leaves tiling paused. Disabling the setting while automatically paused also leaves tiling paused until you resume.

### Display sleep and locking

When Windows reports that your session’s display is off or the session is locked, Spaceman hides the strip, cancels unfinished gestures and stops routine window and pointer checks. Dimming keeps the desktop active. The agent still accepts commands and retries pending saves and recovery. If you restart while the screen is off, the agent applies the saved layout once before waiting for events. Once the session is unlocked and the display is on, it checks the work area, configuration and windows immediately. A workspace you left inactive stays parked. A deliberate pause stays in effect.

Run `spaceman.exe ctl status` to check `display_asleep` (off or locked), `display_notifications` and `lock_notifications`. The latter two show whether Windows accepted each subscription. If a subscription is unavailable, the agent keeps working without that signal.

### What happens when you switch

Spaceman places incoming windows in their final slots before moving ordinary outgoing windows past the edge of the displays. It uses minimization for maximized windows, owners of visible blocking dialogs and apps that resist moving off-screen. A maximized float returns maximized. A tile returns to its split. A busy app keeps its slot and retries independently. If the recovery file is busy after a window returns, Spaceman retries the save without repeating the move.

If a background app moves its window back on screen, Spaceman gives the original move up to two seconds to settle. It then moves that window off screen again, keeping its workspace and slot. If the app undoes three consecutive retries, the window joins the visible workspace. A second such return within five minutes lets that window stay visible across workspaces for the rest of the session. Several windows returning together from the same app do not count toward those retries.

Selecting a parked window from the taskbar takes you to its workspace. If the app has already brought the window back on screen and focused it after the move settled, the window joins the visible workspace instead.

Click an app in the strip to bring its workspace forward. When several windows share an icon, Spaceman prefers the most recently used window that you haven’t minimized. If you’ve minimized every window of that app on the workspace, the icon can still restore the most recent one.

Repeated workspace shortcuts cycle through the live tiles, then floats. Selecting the current workspace label keeps focus on the current window, including when the workspace has a configured launch app. If Windows accepts a focus request but takes a moment to report it, the next shortcut follows the requested window for up to 250 ms. A different selection or a minimized or closed target ends that wait.

During the first 1.5 seconds after activation, an app may put a different window of its own in front on another workspace. If Windows reports no further input, Spaceman can refocus the original window once for each such sibling. A new input event allows a deliberate workspace change. Spaceman checks the Windows session’s last input timestamp for this decision. It does not read which key you pressed.

If a window closes or hides while returning, Spaceman keeps the other tiles in place and can focus a surviving window. It briefly reserves a closed tile’s slot for a matching replacement. If every expected window disappears and no app is launching there, you stay on the previous workspace with your switch history intact. You can still switch to an empty workspace. A manual minimize during the return stays in effect until you restore the window.

Some apps temporarily switch to an always-on-top or tool window style. If the original window stays visible, Spaceman holds its place for two seconds before letting its neighbors expand. When it returns to normal, it can float in place for two more seconds if the same app still has another tile. This prevents repeated changes from resizing that tile. Pin, Move and Toggle Float take effect immediately. Rules that force tiling, floating or a workspace for every window take precedence.

An app can save its off-screen position if it exits while parked. When a new window appears at the parking position, Spaceman brings it into view before applying rules and layout. It checks for the exact parking column on the current desktop, allowing one pixel of rounding, and requires vertical overlap with a display. If several windows return together, their starting positions are staggered by 24 pixels. Windows already managed, ignored apps and windows elsewhere off screen stay put. An app that refuses a move is retried after two seconds, then at increasing intervals up to 32 seconds.

If an app recreates a window at the same tile position while focus is changing, Spaceman gives it up to one second to settle. A single matching replacement in the same process keeps the workspace, split and tile order. If the original stays open, a new window still follows its own routing rule. This can delay a rule for a window that opens directly over another tile of the same app.

For an off-screen replacement, Spaceman checks the exact parking position it observed, the process lifetime and any hosted app identity before transferring recovery. A confirmed replacement stays parked until its workspace is selected. Pause and restart also check for windows recreated between scans. Multiple matching windows can make the original slot ambiguous.

A save or confirmation prompt can open outside the desktop while its parent is parked. When the parent returns, Spaceman centers a stranded dialog in the work area of the parent’s display, preserving its size. For five seconds after the return, it also checks for delayed prompts. A focused off-screen prompt can bring its own workspace forward. Pinned windows stay on the current workspace. Hidden Scratchpad windows wait for a summon. Pause, quit and restart also check for a stranded prompt when recovering a window.

This applies to visible, captioned dialogs with a disabled owner in the same process. The agent checks the ownership chain and process lifetime. It leaves ignored prompts, tool palettes, hidden windows, minimized dialogs and partially visible windows in place. A narrow strip of up to two pixels at a display edge still counts as off-screen. Custom prompts with no Windows owner or a different process may require manual recovery.

The `frame` field in `ctl snapshot` records observed window bounds. During an upgrade Spaceman briefly restores original bounds. On inactive workspaces those cached frames can differ until the first switch. `layoutFrame` reports the current target for active tiles and the split calculated for inactive tiles that have a saved tree. `parked` marks windows Spaceman moved out of view. Relaunch memory uses those calculated inactive positions so the original desktop bounds do not change which split a returning app claims.

When you restore a minimized window from the taskbar, Spaceman follows it to its workspace. A floating window that you minimized while maximized returns maximized. A window reopened from the system tray joins the current workspace unless a routing rule assigns it elsewhere. The agent saves the tray-hidden state across restarts. If the app destroys its hidden window and opens a new one, Spaceman verifies the new window separately.

Windows virtual desktops are separate from Spaceman workspaces. The strip omits windows on other Windows desktops. When [Windows identifies the desktop](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-ivirtualdesktopmanager-getwindowdesktopid), Spaceman remembers the active and previous workspaces on each display, split weights, tile order, focus and fullscreen mode for that desktop. It keeps the current desktop and up to 16 others in `workspace-state.json`. A fullscreen stack whose members are all minimized retains its mode until restart.

If Windows reports conflicting desktop IDs, Spaceman keeps the last selection and retries. When no ID is available, Windows visibility and up to 12 alternate split trees per workspace help preserve layouts for returning groups of windows. Older session files start without desktop history.

Open **Settings → Shortcuts → Touchpad** to check detection and choose three or four fingers. **Check again** reads the connected devices without changing settings. If the device is missing, try a local session. [Windows Raw Input](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getrawinputdevicelist) does not list devices redirected over Remote Desktop.

Swipe horizontally once to step to the next or previous occupied workspace. Swipe direction follows the system setting when available. With **Swipe scrub** enabled in Labs, the strip previews movement across occupied workspaces on the starting display. Lift to switch. If the workspace list changes or the input is interrupted, lift your fingers and start again.

Windows can omit a [Precision Touchpad’s device handle](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-rawinputheader). Spaceman accepts an unidentified report only when its size and report ID match one connected touchpad. It combines [split contact reports](https://learn.microsoft.com/en-us/windows-hardware/design/component-guidelines/touchpad-buttons-report-level-usages) before moving the preview. Ambiguous reports cancel the selection.

Click a workspace on the strip to switch. In Icons view, click an app to select its most recent open window on that workspace. Right-click or Ctrl+click an app to edit its rule. When there is only one app in a group, you can also right-click the workspace itself.

A window you pin manually stays visible when you change workspaces. Drag it to another display and it stays there. **Toggle Float** tiles it on the workspace currently showing it. **Unpin** leaves it floating there. If an app rule pins the window, change the rule from the strip or Settings to unpin it.

The menu offers **Float** or **Tile**, **Pin** or **Unpin**, and **Always open on workspace**. Unpin leaves a floating window on the current workspace. Select the checked destination to remove a route, even from another workspace. A change replaces or removes the first app-wide rule for the executable, leaving earlier title-specific rules intact. If another editor changes the file while the menu is open, reopen the menu to retry.

## Workspaces and rules

Under **Settings → Workspaces**, choose **Switch** to visit a workspace or **Edit** to change its display and launch apps. **Add workspace** lets you pick an unused letter from A through Z. Numbered workspaces 1–5 default to the primary monitor and 6–10 use the secondary monitor when available. An offline display keeps its assignment. A workspace moved manually can return to its configured monitor with **Use the preferred display now**. With separate 1–10 pools per display, each numbered workspace shares its launch list across displays.

With separate pools enabled, disconnecting a monitor moves its windows to the same workspace number on the primary monitor. If that workspace has no tiles, the split sizes, tile order, Fullscreen Layout and focused tile travel with the windows. If it already has tiles, it keeps its layout and preferred tile, and incoming tiles join in their saved order. Reconnecting creates an empty pool for the returning display. When automatic pause on the built-in display is enabled, a temporary undock keeps the separate layouts for reconnection instead.

Add executable names with **Add app**. Select an entry to move it up or down, or remove it. Saving these changes leaves manual display moves intact. The workspace list updates when displays connect or disconnect. An open draft stays in place while you edit it.

Under **Settings → Rules**, select **Add rule** to choose a running app or type its executable name. Leave **Title contains** blank for the whole app or enter a case-insensitive substring. Choose **Send to workspace** to route windows to a number or letter. Leave **All windows** checked to send each new window there. A title-specific route applies to every matching window. The list follows file order. A new title condition precedes the app’s fallback rule. Adding the same app and condition updates its action. Choose **Edit** to change the action, adjust a substring or remove a rule. For exact title text and custom ordering, use **Config**.

The Windows panes and HUD use the upstream Settings editor for standard and inline TOML tables. If another editor saves first, Spaceman rejects the stale save and keeps your draft on screen. Copy any changes you need before reopening the pane.

Settings edits `%LOCALAPPDATA%\Spaceman\config.toml`. The agent reloads it and retains the last valid config after an invalid edit. Use `SPACEMAN_APPLICATION_SUPPORT` and `SPACEMAN_CONFIG` to override the data folder and config path. To create a named workspace and route an app, append this to Config.

```toml
[[workspaces]]
workspace = "W"
monitor = "main"
launch = "notepad.exe"

[[rules]]
bundle_id = "notepad.exe"
action = "route"
workspace = "W"
windows = "all"

[[rules]]
bundle_id = "CalculatorApp.exe"
action = "float"
```

Use executable names in `bundle_id`. The first matching rule wins. For Store apps inside ApplicationFrameHost, rules and icons use the child executable when it can be identified unambiguously. If a visible Store app briefly loses its child window, the manager holds its tile for up to 1.5 seconds. The app is unavailable for selection during that gap. A different child app gets its own slot and rules. Shell panels such as Quick Settings are excluded. Available actions are route, float, pin, tile and ignore. Gaps and size caps use physical pixels.

### Launch apps when you switch

Set `launch` to an executable name or an ordered list of names. Use apps registered in Windows App Paths or present in the Windows system directory. The agent does not search the working directory. Switching to that workspace prefers the configured app if it is already open there. Selecting an exact app icon takes precedence. Repeat the workspace shortcut to cycle windows.

If the app is already open elsewhere, switching leaves it there. Otherwise the agent requests a launch. Repeating the switch within 1.5 seconds avoids sending a duplicate request. A later retry keeps the same reserved tile for another 15 seconds. Switching away hides the launch preview and leaves the destination reserved. A title-specific route takes precedence over a launch, which in turn takes precedence over an app-wide route for the first main window.

Tiled apps get a temporary, click-through preview with a muted icon, app name and launch status. Smaller tiles show the name and icon or just the icon. The preview follows the HUD appearance. Floating apps do not reserve a tile. A fixed-size splash screen leaves the main window’s reservation available. Expired reservations and placeholders are excluded from the saved window list.

While an editor holds the config open for writing, Spaceman keeps the last valid settings and retries. If the recovery file is locked, a move that needs a new recovery record waits until that record can be saved.

## Window memory and privacy

Spaceman remembers arrangements that stay stable for ten seconds. When an app returns, the agent can match multiple windows even if they open in a different order. Routing rules take priority. A replacement handle can inherit a slot if the same process presents a unique focused replacement at the same frame within three scans. A manually minimized tile reserves its position while the other tiles expand.

At startup, the agent rebuilds saved split information for inactive workspaces from the layout tree. A fixed-size splash cannot take a tiled placement. An explicit route can recall a matching placement on the same display and workspace. If it replaces an old destination, that old placement cannot send the next window away. The agent tracks process lifetimes separately from window lifetimes so closing the last window of a running tray application does not count as a process restart.

The journal, CLI and overlays omit observed window titles. Workspace state records executable names, process and window identity, split trees, focus order and per-app placement. For apps with multiple windows, matching can store up to 512 characters of each title in `%LOCALAPPDATA%\Spaceman\window-memory.json`. This file uses Windows Data Protection under your user account and holds up to 32 placements per app for up to 128 apps. Programs running as your user may be able to decrypt it. To clear this history, quit the agent and delete only that file. Keep the recovery file until all windows have returned. Title conditions you type into config are plain text.

## Activity and diagnostics

Open **Settings → Activity** and choose **Enable Activity** to see the last 24 hours. This setting controls the report. The local journal continues recording while the panel is off. **Current windows** shows executable names, workspaces and dimensions.

The panel uses the same summary as `spaceman.exe doctor 24`. It shows process memory and handle count, persistent layout issues, recalled windows, placements corrected by hand within two minutes, agent starts and restore failures. The list shows up to 16 recent events, including Windows restart recovery. Routine snapshots and layout changes stay in the journal. **Show in Explorer** locates the file.

If a workspace looks wrong, use **Save snapshot** while tiling is active. It saves the arrangement with a timestamped marker, without capturing an image or any window titles. If another program locks the journal, Activity retries reads automatically. Retry the save once the file is available.

## Settings links

Open **Settings → General → Open spaceman:// links** to associate Settings links with this copy of Spaceman. This option is off by default. It applies only to your Windows account and leaves another program’s association intact. You can also register with `.\Spaceman-Agent.exe --register-links`. Turn it off or run `.\Spaceman-Agent.exe --remove-links` before moving or deleting this copy.

With the agent running, link clicks open Settings without changing workspaces. If an unsaved draft is open, the link uses a separate window. With the agent closed, a link opens Settings only. Starting tiling, registering shortcuts and restoring windows all wait until you start the agent. An Activity link falls back to General while Activity is disabled. Opening a link never enables a Lab.

Try `spaceman://features/hud`, `spaceman://settings/layout/gaps`, `spaceman://labs/swipe-scrub` or `spaceman://labs/alt-tab`. You can open a link without registering the scheme by passing it to the agent directly.

```powershell
.\Spaceman-Agent.exe --open-url "spaceman://features/hud"
```

Windows receives the URL through a [quoted protocol command](https://learn.microsoft.com/en-us/previous-versions/windows/internet-explorer/ie-developer/platform-apis/aa767914(v=vs.85)) registered under [per-user software classes](https://learn.microsoft.com/en-us/windows/win32/sysinfo/hkey-classes-root-key). The shared Rust parser rejects unsupported schemes, malformed paths, encoded path segments and overlong links. The agent ignores the query and fragment and rejects extra arguments. A browser may ask before opening an external app.

## PowerShell

```powershell
.\spaceman.exe --help
.\spaceman.exe ctl --help
.\spaceman.exe ctl status
.\spaceman.exe ctl debug
.\spaceman.exe ctl switch 2
.\spaceman.exe ctl move 3 --follow
.\spaceman.exe ctl resize width 900
.\spaceman.exe ctl balance
.\spaceman.exe ctl pin
.\spaceman.exe ctl open shortcuts
.\spaceman.exe ctl open-accessibility
.\spaceman.exe config set gaps.inner 8
.\spaceman.exe config check
.\spaceman.exe doctor 24
```

Live controls use a current-user Windows named pipe with a 4 KiB request limit. The live terminal HUD reads the agent. Press Ctrl+C to stop a stream. Use `ctl debug` for layout, focus and directional targets. Use `ctl wrong` to mark an arrangement for diagnosis. The journal records changes and persistent differences between requested and observed window positions. Use `doctor 24` to review the last day. Open Spaceman links with `open`. The portable build does not register a global URL handler.

Use `ctl open-accessibility` to open the **Window access** step in Setup. Windows controls access by session and privilege level. Spaceman cannot grant elevated access. The command leaves a setup arrangement already in progress intact.

### Watching a window

```powershell
$view = .\spaceman.exe snapshot | ConvertFrom-Json
$tile = $view.windows | Where-Object { $_.visible -and !$_.floating -and !$_.scratch -and !$_.parked } | Select-Object -First 1
if ($tile) { .\spaceman.exe watch-window $tile.window 8 }
.\spaceman.exe watch 4
```

The commands `snapshot` and `retile` include the Windows inventory along with a Rust observation and reconciliation for the active display. The reconciler starts with an empty model for each command. For the saved arrangement, use the inventory’s `layoutFrame` values. To get only the manager inventory, run `ctl snapshot`.

The finite commands `watch` and `watch-window` return one JSON object with a `steps` array. Each step includes the observation, logical model, placements and decisions. The CLI waits 250 ms between cycles. The command `run` streams one JSON cycle per line until you stop it. These probes omit observed titles and document paths.

Use a visible tiled window’s `window` ID for `watch-window`. The probe follows it on its original display. A nearby replacement in the same process lifetime can take its place. Siblings already present at the start stay out of scope. If the binding disappears, the probe reports up to eight unavailable cycles before reporting an empty window list.

Dry runs can inspect the desktop even with the agent stopped. To request actual placement, add `--apply` to `retile`, `watch`, `watch-window` or `run` with the matching agent actively tiling. The agent checks the handle, slot, process lifetime and display again and applies its current workspace split. The result includes `apply_results` for requested tiles. A drag prevents probe writes. Scoped probes do not change the agent’s normal background tiling of other windows.

## Recovery and removal

The agent saves original frames and native state in `parked-windows.json` before moving or minimizing windows. Pause and Quit return managed windows to their original positions. Windows you minimized yourself stay minimized. While paused, the agent retries busy windows and file writes once a second. A successful restore is remembered while a file is locked so that a retry leaves your subsequent adjustments alone.

After a crash, relaunch the agent to continue a valid session in place. Spaceman checks each window handle, process ID and process start time before keeping an inactive window parked. It restores unmatched surviving windows. New recovery records also preserve the last pre-parking frame and maximized state. Older records fall back to saved positions. If the recovery file is busy at startup, the agent waits and retries before arranging windows.

To restore everything without resuming the session, stop the agent and run `.\Spaceman-Agent.exe --recover`. A nonzero exit code means recovery did not finish. Keep recovery files until all windows have returned. Invalid top-level recovery data halts startup. If only some records are malformed, the agent quarantines a copy and recovers valid ones.

```powershell
.\spaceman.exe ctl pause
.\spaceman.exe ctl status
.\spaceman.exe ctl quit
.\Spaceman-Agent.exe --remove-startup
.\Spaceman-Agent.exe --remove-links
```

Confirm paused mode, `busy` set to `false`, `recovery_entries` equal to zero and the expected positions before removing files. Launch at login is optional and off by default. It uses one per-user Run entry named `Spaceman.Windows` pointing directly to the console-free agent with `--background`. Disable it in Settings or use the removal command above before moving or deleting the folder. No scheduled task, service or watchdog is installed. Delete the extracted folder after exit. Keep or remove the local profile as desired after recovery.

## Compatibility

- Built and tested on Windows 11 x64. The checks use native windows on a private desktop, simulated display layouts and synthetic touch contacts. Multi-monitor hot-plug, mixed DPI and physical touchpad hardware need device testing.
- Swipes read [Precision Touchpad reports](https://learn.microsoft.com/en-us/windows-hardware/design/component-guidelines/touchpad-windows-precision-touchpad-collection) via [Raw Input](https://learn.microsoft.com/en-us/windows/win32/inputdev/about-raw-input). If both gestures fire, turn off the same finger count in Windows touchpad settings. The agent cannot suppress Windows' own gestures or another app’s scrolling.
- Normal visible unowned windows are eligible for tiling. Blocking dialogs stay with their owners and do not get their own tiles. Tool windows, topmost windows, protected surfaces and native fullscreen apps may be excluded. Windows can decline foreground changes or block control of elevated or unresponsive apps. Apps can impose minimum sizes.
- Chrome support uses a local command table for stable branch builds 141 through 160. Chromium used different command numbers in [149](https://raw.githubusercontent.com/chromium/chromium/149.0.7827.201/chrome/app/chrome_command_ids.h) and [150](https://raw.githubusercontent.com/chromium/chromium/150.0.7871.189/chrome/app/chrome_command_ids.h). Branches must match the loaded chrome.dll. The table is based on one stable source tag per branch. The native tests exercised [Chrome 159.0.8154.113](https://raw.githubusercontent.com/chromium/chromium/159.0.8154.113/chrome/app/chrome_command_ids.h) with a horizontal tab strip. Older or newer versions, vertical tabs, tab groups, multiple selections and app windows may need manual detachment.
- Tabs sharing a window retain its slot. For other applications, Spaceman recognizes English commands such as Move Tab to New Window in native Win32 menus or accessible app menus. After invoking one it waits up to 800 ms for a unique new window in the same process. A failed lookup, timeout or ambiguous result stops the operation without sending the source window to the destination. Custom menus and apps that replace the native handle may require manual detachment. Per-app relaunch memory cannot distinguish every document of the same application.
- The switcher uses the upstream Rust session and desk geometry. The setup board shares its geometry and arrangement planner with macOS. Windows renders its own controls. The port omits the macOS Rune scenes and Apple permissions workflow. The portable source build has no telemetry or online update checks.

## Windows updates

Run `spaceman.exe ctl check-for-updates` to start a check and `spaceman.exe ctl update-status` to read its progress. Both return JSON. The `available` field indicates whether the build supports a publisher feed. The `working` field indicates a pending operation. Read `status` and `action` for the result. The CLI check only requests the release manifest. It never triggers an installation. Scheduled checks in publisher builds run independently.

**The included portable ZIP is an unsigned source build.** It makes no update requests. To upgrade it, pause, wait for zero recovery entries, quit, then replace the five application files from a trusted archive. Keep your profile. A publisher must establish trust in the first installation and operate a Windows release feed before offering online updates.

Publisher builds include the channel, version, HTTPS origin and a public verification key at compile time. **Settings → General** and the tray expose **Check for updates**. The first check runs after ten seconds, then hourly on stable or every 15 minutes on dev. Selecting a different channel requires a download confirmation. A staged release waits for **Install and restart**. If the installation folder is read-only, **Show signed ZIP** reveals the verified download for manual installation. No updater task, service or automatic installation on ordinary quit is used.

The client uses the upstream Rust release protocol for the `windows-x64` target, local rollout buckets, ETags and resumable downloads. It restricts package paths to the publisher’s `files/` directory and rejects HTTP redirects. It checks archive length, SHA-256 and an [RSA-PSS signature](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.rsa.verifydata?view=net-10.0) over the channel, version, target and exact file hashes. This package signature is separate from Windows Authenticode. The update stops if window restoration is incomplete. A temporary console-free helper waits for the old process to exit, verifies the staged files again, [retains file backups during replacement](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.replace?view=net-10.0), checks the new agent and DLL and relaunches the app. A failed replacement or startup check triggers rollback. The helper restores the other files even when one is locked, then retries the blocked replacements for about two seconds. If Windows still prevents rollback, preserve the hidden `.spaceman-update-*` folder and its `.old` files for recovery.

### Release engineering

`windows/publish-release.ps1` prepares a local ZIP and a schema 1 manifest. It never uploads them. Use PowerShell 7.4 or newer. Supply `-SigningKey` as a publisher-controlled .NET RSA provider of at least 3072 bits, `-Version`, `-Channel stable` or `dev`, `-Feed https://your-host.example/release/spaceman/`, `-Sequence` and an unused `-OutputDirectory`. Keep the same key and host across releases. Only the public key goes to the build. Keep private signing credentials outside the source tree. The service must serve the generated `desktop/` and `files/` paths under that HTTPS base. No live Windows publisher credentials or hosting are included.

After a normal build, run `./windows/test-update.ps1 -WorkDirectory <new-directory>` to exercise a complete local update between disposable executables. The test creates a temporary signing key in memory. It substitutes a file marker for the desktop UI on relaunch. It uses no live profile, keyboard input or publisher network.

## Build and verify

For optional real-browser checks, set `$env:SPACEMAN_TEST_CHROME='1'` in the build shell. This requires Chrome in the standard 64-bit Program Files folder. The test uses three generated local HTML files and a blank window in a disposable profile on the private desktop. It checks two real detachments, routing priority, switching, single-tab fallback and recovery. The regular suite requires no browser.

Install Rust 1.100.0 with the x64 MSVC target, Visual Studio C++ Build Tools with a Windows SDK and .NET 10 SDK. Run `.\windows\build.ps1` from the extracted source root in PowerShell. The independent Cargo manifest avoids the macOS Rune toolchain. The script runs the shared Rust tests, builds the CLI and DLL with static CRT linkage, publishes the agent and runs isolated native checks. Find the bundle in `windows\dist` and reports under `windows\checks`. The test desktop is never switched into view. Alt+Tab checks install and remove the listener on that private desktop, then test the decision logic and posted messages using simulated Tab and modifier states. They do not send system-wide keystrokes.
