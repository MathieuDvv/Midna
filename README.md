<p align="center"><img src="Assets/Midna.png" width="112" alt="Midna logo"></p>
<h1 align="center">Midna</h1>
<p align="center">A floating Acrylic dock, a transparent menu bar, and a keyboard-first launcher for Windows 11.</p>
<p align="center"><a href="#quick-start">Quick start</a> · <a href="#use-midna">User guide</a> · <a href="#edit-widgets-live">Widget customization</a></p>

## At a glance

| Feature | What you can do |
| --- | --- |
| **Dock** | Pin apps, group them, preview open windows, and keep recent downloads within reach. |
| **Menu bar** | Access foreground app menus, tray icons, and Windows Quick Settings from the top of each display. |
| **Midna Search** | Press <kbd>Win</kbd> + <kbd>Space</kbd> to find apps, files, and commands or calculate an expression. |
| **File preview** | Hold <kbd>Space</kbd> on a selection in File Explorer or Downloads to preview images, PDFs, media, and Markdown. |
| **Widgets** | Put clocks, calendars, media controls, and live system stats on the dock or desktop. |

<p align="center">
  <img src="Assets/WidgetPreviews/clock.png" height="60" alt="Analog clock widget">
  <img src="Assets/WidgetPreviews/calendar.png" height="60" alt="Calendar widget">
  <img src="Assets/WidgetPreviews/system.png" height="60" alt="CPU activity widget">
  <img src="Assets/WidgetPreviews/network.png" height="60" alt="Network activity widget">
</p>

## Quick start

Use an x64 Windows 11 PC (22H2 or newer for the dock’s Acrylic backdrop) with the .NET 8 SDK and Desktop Runtime. The first build restores dependencies from NuGet.org. From the repository root in PowerShell, run the updater to build the WPF shell and its WinUI 3 host, install both in `dist`, and start Midna.

```powershell
.\Update-Midna.ps1
```

Use **Quit Midna** in the top-left menu to restore the Windows taskbar and any GlazeWM gaps Midna changed. After quitting, you can launch `dist\Midna.exe --preview` to try the layout with Windows taskbar, Windows-key, and overlay integration disabled.

Midna keeps personal preferences in `dist\settings.json` and reads custom widgets from `dist\widgets.json` when present. The updater preserves these files.

## Use Midna

The menu bar runs on each display and the dock lives on the primary display. With a supported GlazeWM config, Midna reserves space through GlazeWM’s `outer_gap` values, releasing the bottom gap when the dock finishes hiding. Midna falls back to Windows AppBars when it cannot apply GlazeWM gaps.

1. Open `dist\Midna.exe`.
2. Right-click the dock background and select **Midna settings**.
3. Turn on **Automatically hide the dock** if you want it tucked away. Move the pointer to the bottom center of the primary display to reveal it.
4. Right-click a running app to keep it in the dock, or use **Add an app to the dock** in settings. Pinned apps come first and running apps follow them, like a classic taskbar. Click the focused app to minimize it. **Files** (File Explorer) is pinned first by default.
5. Drag a pinned app to reorder it. Drag a running app among the pinned apps to keep it. Drag a pin well outside the dock or onto the Recycle Bin to unpin it.
6. Right-click the dock and select **New group…** to make an app group. Drag an app onto a group, or use **Add to group** on an app, to add it. Click a group to open its apps. An app in a group appears only inside its group.
7. Widgets sit at the end of the dock. Right-click the dock and open **Widgets** to add or remove one, or select **Widget gallery…** to browse them in settings. Drag widgets to reorder them. Right-click a widget for compact mode or removal. **Now Playing** opens a player with a timeline, **Calendar** opens a month view, and **Focus Timer** runs a countdown. **System Monitor**, **Battery**, **Network**, and **Storage** show live Windows data. **Onbun Island** shows Onbun’s app controls and notifications. Its gear opens the original Onbun settings panel, including when the floating island is hidden. Use the arrows or scroll wheel to move through the dock when it fills the screen.
8. Click the Recycle Bin to open it. Drop files onto it to recycle them after confirming. Hover the blank space to its right to peek at the desktop. Click the space, use the **Desktop** menu, or press Win+D to show the desktop.

9. Select **Lock Screen** in the Midna menu to lock with Midna's macOS-style lock screen: the date and time, up to two widgets in the middle, and your account picture with a password field. Unlock with your account password (your Microsoft account password if you sign in with one), or with your PIN or Windows Hello: click your picture or **Use your PIN or Windows Hello**. After two wrong passwords you can switch to the Windows lock screen instead. Choose the widgets or turn this off in **Lock Screen** settings. Turn on **Open it with Win+L** there to have Win+L open it: Windows' own lock is then off while Midna runs and comes back when Midna quits. `dist\Midna.exe --lock` locks from a shortcut.
10. **Calendar**, **Clock**, **Battery**, **System Monitor** and **Now Playing** are available on the desktop and lock screen. The dock and desktop **Clock** use a rectangular analog dial. Add desktop widgets in **Widgets** settings, drag them to move them and right-click one to remove it. They sit behind your windows, on the wallpaper. While dragging, guides appear and snap the widget to either center axis of its display or to the center axes of another widget.
11. **Acrylic tint opacity** in General settings updates the dock and Acrylic widgets as you drag the slider. Right-click a desktop widget to switch between **Use Acrylic** and **Use Solid Color**. The choice is saved per desktop widget. Live desktop Acrylic is available on supported systems. Lock-screen widgets use a blurred crop of the current wallpaper.

12. Hover over a running app or app group for window previews. Click an app with several windows, or choose **Window previews** from its right-click menu, to use Left and Right to switch between cards and Enter to activate the selected window. Press Escape to close.
13. Select files in File Explorer or in the dock’s **Downloads** stack and hold Space to open the WinUI file preview. It sizes itself for images, the first page of a PDF, and supported videos. Videos start muted. Markdown files have **Preview** and **Source** tabs. Use Tab to switch views, Left and Right to browse, and Enter to open the current file. Release Space or press Escape to close. In General settings, you can turn file previews off or choose F7 or F8. Downloads shows the 24 most recently modified files.
14. Click the tray arrow to reveal or hide the icons on its left inline. Ctrl-drag an icon across the arrow or use **Edit tray items** to change which side it belongs to. Use **Compact menu bar** there or in General settings to reduce the height on all displays.
15. When an app enters fullscreen, Midna hides the menu bar on that display and hides the dock if the app is on the primary display. The bars return when you leave fullscreen.

Tap the Windows key or click the Windows logo to open the Midna menu. Windows-key combinations keep their native behavior. **Windows Start** in that menu opens the original Start menu. The top bar follows the foreground app's menus where available, including in-window menu bars such as Notepad's and uses the active GlazeWM workspace edges for alignment. Midna uses Acrylic for its own menus. Click outside a menu to close it. The native Quick Settings panel reveals downward from its Midna button, with the full control grid and media controls when active. Native notifications open below the clock on supported Windows builds.

Open **Midna Search** from the menu bar magnifier, the **Search** menu item, or **Win+Space**. You can press either key first. Type to find installed apps, system commands, and files or folders on accessible local drives. Windows Search adds matches from indexed file contents. Paste a full path to open it directly. Use **↑/↓** to select a result, **Enter** to open it, **Ctrl+Enter** to reveal a file in Explorer, and **Esc** to close the launcher. Prefix a query with `?` to search the web, or type an expression such as `12 * (8 + 2)` and press Enter to copy the answer. Drag the handle across the top of the launcher to move it. Guides snap it to either center axis on the display under the pointer.

Search opens as a single bar and expands as you type. Press **↓** on the empty bar to see recent items and quick actions, or use the scope menu to search only apps, files, or commands. **Ctrl+K** opens actions for the selected result.

To open just the launcher from a shortcut, target `dist\Settings\Midna.Settings.exe --launcher`. The global hotkey is available while the Midna shell runs.

The tray uses Windows’ cached artwork and accessible tray controls. The downward arrow reveals Explorer's overflow from the top bar when available. The fallback icon grid opens the corresponding apps. The Windows taskbar stays fully hidden while Midna runs, including on hover, Win+T and when apps flash.

Onbun Island stays above the bars and outside GlazeWM's control while Midna runs. Add another executable under **Overlay apps** in settings to give it the same treatment. Overlay apps are omitted from the dock. If an app was removed from GlazeWM's layout, reopen its window after removing it from the overlay list to let GlazeWM manage it again.

Use **Reload Midna** in the Midna menu to restart the shell. **Quit Midna** restores your taskbar setting and GlazeWM gaps. If Midna was stopped abruptly, run `dist\Midna.exe --restore-taskbar` while Midna is closed to restore both.

In **Midna Settings → General → Start Midna when I sign in**, choose **Off**, **Standard**, or **Priority**. Standard uses the Windows Startup Apps list. Priority uses a Task Scheduler sign-in trigger with above-normal process priority. Windows controls the exact launch order. If the setting shows **Previous setup**, choose a mode to replace the old WinOS startup entry.

For shortcuts and scripts, `dist\Midna.exe` accepts `--settings` to open Settings, `--menu` to toggle the Midna menu, `--search` to toggle Midna Search, and `--quit` to close the app.

## Edit widgets live

Right-click a placed widget and choose **Customize**, or use **Settings → Widgets → Customize**. Dock and desktop choices are independent. Layouts include classic alternatives such as a round desktop clock, progress rings, and a simpler media card. System Monitor can highlight CPU, memory, or disk space. On the desktop, you can hide its secondary readings. Both System Monitor and Storage let you select a fixed drive. Changes take effect without restarting Midna.

In **Settings → Widgets → Edit widget definitions…**, edit `widgets.json` next to `Midna.exe`. The shipped `widgets.example.json` contains Day Progress and is used until you create your own file. Save to update the gallery and any placed instances within about a second.

- Duplicate the Day Progress entry with a new `id` and `name` to add another widget to the dock and desktop gallery. Keep the same ID when editing a placed widget to retain its position and compact setting.
- Set `value` and `caption` to any text. `{time}`, `{weekday}`, `{date}`, `{day}` and `{month}` update in local time. Use `progress` with `hour`, `day` or `month` for a fill that moves from left to right.
- `background`, `foreground` and `accent` take six-digit hex colors. `width` sets the expanded dock width in DIPs. `radius` controls the corner radius.
- A JSON syntax error keeps the current definitions visible while you edit. To hide a widget from the gallery and both surfaces, remove its definition. Restoring its ID brings back any saved placements.

Compiled widget behaviors, such as playback controls and system sensors, still use the regular build. Dock implementations implement `IDockWidget` and are registered in `Dock.cs`. Built-in gallery metadata lives in `WidgetCatalog.cs`.

## Credits

- Microsoft created the Windows 11 Start artwork. [Wikimedia Commons](https://commons.wikimedia.org/wiki/File:Windows_11_start_button_icon.svg)
- The Files dock icon uses the Windows icon uploaded by pein1911. [macOSicons](https://macosicons.com/?icon=K2qCQLKs3d)
- Inter and Geist ship with their SIL Open Font Licenses. [Inter](Assets/Fonts/Inter-OFL.txt) · [Geist](Assets/Fonts/Geist-OFL.txt)
