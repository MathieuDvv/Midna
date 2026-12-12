# Midna responsiveness audit

Fix menu stability first. Midna can close an app menu when command discovery finishes, shift Start menu rows after opening, and switch tabs when the pointer briefly crosses another label. These are concrete interaction problems even before frame timing is measured.

## Menu jumping and slow opens

| Priority | Finding | Recommended change |
| --- | --- | --- |
| P0 | **App menus can close or shift during discovery.** Midna shows fallback commands on foreground changes, then rebuilds the menu bar when discovery finishes. The rebuild closes an open non-Start bar menu. Hover switches to another menu as soon as the pointer crosses its label. | Keep the open menu and its command target stable while discovery runs. Apply late results after dismissal, reuse unchanged tabs, and test a short hover delay with diagonal pointer movement into submenus. |
| P0 | **The Start menu does extra work on click.** Opening it reads Recent Items, enumerates windows for Force Quit, and builds both submenus. A pending Windows update can add two power rows after the menu is visible. | Reuse the current window snapshot for Force Quit. Load Recent Items on submenu open. Resolve update status before the menu opens and keep the visible rows fixed for that opening. |
| P1 | **Native Windows flyouts have their own latency and placement behavior.** Quick Settings waits 155 ms after detection before sampling bounds. Tray overflow waits 170 ms before placement. Notifications can be repositioned after Windows makes them visible. | Measure each flyout separately. Place it before revealing it wherever possible. Use a bounded fallback when Windows does not report usable bounds, and test focus restoration after dismissal. |

Foreground discovery and rebuilding are in `Program.cs:600` and `MenuBar.cs:681`. Hover switching is in `MenuBar.cs:425`, the Start menu work is in `MenuBar.cs:335` and `MenuBar.cs:1107`, and native flyout placement is in `ShellFlyouts.cs:180`.

## Background work and layout stability

- **Shell and dock.** A 90 ms timer queues work on the UI thread, including periodic window enumeration and dock and widget updates. Measure which work overlaps slow interactions, then move eligible reads off the UI thread and publish snapshots only when relevant state changes. Dock magnification changes actual button widths each frame. Prototype transform-based motion with a stable dock footprint and predictable hit targets. See `Program.cs:250`, `Program.cs:381`, and `Dock.cs:619`.
- **Settings.** Refreshes rebuild the current page and queue scroll restoration. Update affected controls in place so scroll position, keyboard focus, and unfinished edits survive. In the installed Widgets page, placed widgets and the gallery repeat some dock removal and configuration actions. Give browsing, placement, and customization clear entry points. See `Settings/MainWindow.xaml.cs:67` and `Settings/Pages.cs:455`.
- **Search.** Search cancels outdated queries and tracks selection by identity. Provider results can still reorder visible rows as they arrive. Preserve the selected row and scroll position, and batch late results so keyboard and pointer targets stay predictable. See `Settings/LauncherWindow.xaml.cs:289`.

## Verification

1. Measure click-to-first-usable-frame on cold and warm opens. Record the median and 95th percentile separately for Start, app menus, and each native Windows flyout.
2. Switch foreground apps while discovery is pending, move diagonally into submenus, reopen quickly, and dismiss with click and Escape. Check for unexpected closes, moved rows, stale commands, and lost focus.
3. Repeat near screen edges on mixed-DPI displays and with Windows animation disabled. Exercise window changes during dock hover, incoming Search results during keyboard navigation, and external Settings updates while editing.
4. Compare the traces before and after each change. Verify that fewer unexpected moves or closes accompany any timing improvement.

General and Widgets were inspected in the installed Settings app. The shell was stopped during the audit, so the shell findings come from source review. No live shell latency baseline was collected.

## Implementation verification

The Release builds passed, and the workspace updater restarted the installed shell. The installed General and Widgets pages opened. The Widgets gallery showed placement state, with dock customization and removal available in the placed-widget section. An external edit to an isolated Settings file updated the file preview toggle while the Additional games field retained keyboard focus.

The `Midna-Responsiveness` EventSource exposes elapsed milliseconds and a request identifier. `FirstRender` marks the first WPF render callback for the Midna Start and app menus. Native flyouts report detection and placement or reveal stages. `UiTick` and `WindowEnumeration` report shell work durations. An in-process listener verified the timing payload.

Windows denied the live ETW session. Cold and warm medians and 95th percentiles remain unmeasured, and there is no before-and-after trace comparison. Live interaction checks for diagonal submenu entry, flyout focus restoration, mixed-DPI edges, disabled animations, incoming Search results, and preservation of unsaved Settings text remain open.
