<p align="center"><img src="Assets/Midna.png" width="104" alt="Midna logo"></p>
<h1 align="center">Midna</h1>
<p align="center"><strong>A desktop layer for Windows 11</strong></p>
<p align="center">An Acrylic dock, a menu bar on every display, keyboard-first search, and a local AI for everyday errands.</p>
<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="#midna-search">Search</a> ·
  <a href="#rupee">Rupee</a> ·
  <a href="#dock-and-menu-bar">Desktop</a> ·
  <a href="#widgets">Widgets</a>
</p>

## At a glance

| Feature | What you can do |
| --- | --- |
| **Midna Search** | Find apps, files, windows, and commands. Use the clipboard, calculator, and emoji picker from the same bar. |
| **Rupee** | Give a local AI an errand. Ask it to find a file, open an app, switch audio output, or start a timer. |
| **Dock** | Pin and group apps, preview open windows, and keep recent downloads within reach. |
| **Menu bar** | Access the active app’s menus, system tray, notifications, and Control Center. |
| **Quick Look** | Hold <kbd>Space</kbd> to preview a file in Explorer or Downloads. |
| **Widgets** | Put live system stats, clocks, calendars, music, and photos on the dock or desktop. |

<p align="center">
  <img src="Assets/WidgetPreviews/clock.png" height="68" alt="Analog clock widget">
  <img src="Assets/WidgetPreviews/calendar.png" height="68" alt="Calendar widget">
  <img src="Assets/WidgetPreviews/system.png" height="68" alt="System Monitor widget">
  <img src="Assets/WidgetPreviews/network.png" height="68" alt="Network widget">
  <img src="Assets/WidgetPreviews/focus.png" height="68" alt="Focus Timer widget">
</p>

## Quick start

Use an x64 Windows 11 PC with the .NET 8 SDK and Desktop Runtime. The dock’s Acrylic backdrop requires Windows 11 22H2 or newer. Run this command from the repository root in PowerShell.

```powershell
.\Update-Midna.ps1
```

The script builds the WPF shell and WinUI 3 host, installs them in `dist`, and starts Midna. Run the same command after pulling updates. It preserves your settings, widgets, and local model files. The first build restores dependencies from NuGet.org.

Open **Midna Settings** from the top-left menu or by right-clicking the dock background. To try the layout with shell integrations disabled, quit Midna and launch `dist\Midna.exe --preview`.

## Midna Search

Press <kbd>Win</kbd> + <kbd>Space</kbd> or click the magnifier. Use <kbd>↑</kbd> and <kbd>↓</kbd> to select a result, <kbd>Enter</kbd> to run it, and <kbd>Ctrl</kbd> + <kbd>K</kbd> for result actions. Hold <kbd>Space</kbd> to preview a file or window. Press <kbd>Ctrl</kbd> + <kbd>Enter</kbd> to reveal a file in Explorer, or <kbd>↓</kbd> on an empty query to see recent results.

Drag the handle above the search field to move it. Midna saves the bar’s position per display across restarts and updates. In **Settings → Search**, you can change the shortcut, hide the magnifier, or disable Search.

| Try typing | What happens |
| --- | --- |
| `window notepad` or `menu save` | Switch windows or find a menu command in the app that was active when Search opened. |
| `clipboard meeting` | Find clipboard items. Press <kbd>Tab</kbd> for the Clipboard tool, <kbd>Enter</kbd> to copy, or <kbd>Ctrl</kbd> + <kbd>K</kbd> to pin or clear items. |
| `emoji arrow` or `symbol dash` | Find and copy an emoji or symbol. |
| `15% of 80`, `12 km in mi`, or `5pm PST in Paris` | Calculate, convert units, or convert time zones. Currency conversions fetch ECB reference rates when requested. |
| `start focus timer 25m`, `show dock`, or `lock screen` | Run a built-in Midna action. |
| `move to space 3` or `toggle tiling` | Arrange windows and switch spaces. |
| `toggle Wi-Fi`, `toggle Do Not Disturb`, or `audio output` | Access Windows controls. Availability varies with hardware and Windows policy. |
| `kill notepad` or `winget powertoys` | Inspect a process or browse WinGet packages. Ending a process or installing a package requires confirmation. |
| `rupee tell me what windows are open` | Send an errand to Rupee. Type `rupee` by itself to open the composer. |
| `? weather` or a full file path | Search the web or open a file directly. |

<details>
<summary>File providers, clipboard history, and custom commands</summary>

- **Files.** Midna uses Everything through its x64 SDK when available and Windows Search for indexed filenames and contents. The **Files** scope can also do a short local scan. If needed, place the official `Everything64.dll` in `%LOCALAPPDATA%\Midna\Search`.
- **Clipboard.** Unpinned items stay in memory. Pins are encrypted for your Windows account. Clipboard history respects Windows exclusion flags and skips common password managers.
- **Aliases, quicklinks, and snippets.** Run **Edit Search configuration** for examples. Aliases map to queries and can have hotkeys. Quicklinks insert your query into a URL. Expand a snippet in the focused app by typing a trigger such as `;date` then pressing <kbd>Space</kbd> or <kbd>Tab</kbd>.
- **Scripts.** Run **Open Search scripts folder** to add a PowerShell or Python script. Use a leading `# title: My command` comment and optional `# icon:` and `# arguments:` comments. Midna discovers changes in that folder.

</details>

## Rupee

Click the gem beside Search and type an errand. The Mica composer opens below the menu bar at the screen’s top right, and the answer appears in its own floating card. Try **“Open Microsoft Word”**, **“Find the latest budget file in Documents”**, or **“Start a 25-minute focus timer.”**

- **Windows tools.** Rupee can open installed apps and Windows Settings pages, switch windows, find and open files, read local text and Word documents, save plain-text notes, copy text, check battery and storage, and list or switch audio outputs.
- **This window.** Rupee can read the title, selected text, and visible text of the window you were using when you opened it, so “summarize this page” or “translate the selection” works. Select **Ignore** beside the window name to leave it out. After reading a window, Rupee won’t open apps or change settings in that errand.
- **Voice.** Hold the microphone in the composer and talk, or click it to start and stop. Whisper transcribes on your PC after a one-time 70 MB download.
- **Errands and routines.** Right-click the input for attachments, clipboard text, history, or scheduling. Routines can repeat daily, on weekdays, or weekly, or run when an app opens, a drive connects, a network connects, or you unlock the PC. They run while Midna is running and the PC is unlocked.
- **Status.** The gem is white at rest, yellow while working, green on success, and red on error. It shines when an errand finishes. When several errands are queued or unread, use the dots below it to switch between them. Select **Done** or press <kbd>Ctrl</kbd> + <kbd>Enter</kbd> to acknowledge a result.

### Local models

Open **Midna Settings → Rupee** to choose a model, hide the gem, or disable errands. Model downloads use the internet, and inference runs on your PC. Midna starts its portable runtime when needed and releases it after the errand. When using an existing local Ollama installation, Midna asks Ollama to unload the model after each errand.

| Model | Format | Approximate download |
| --- | --- | ---: |
| Qwen3.5 4B (default) | Ollama | 3.3 GB |
| Ternary Bonsai 2.5 27B | GGUF · Q2_0 | 7.7 GB |
| Inkling 2 Mini | GGUF · IQ4_NL | 17.6 GB |

To add a model, paste a public Hugging Face model page or a link to a single GGUF on its `main` branch under **Hugging Face**, select **Import GGUF**, choose the file, then select **Download and use**. The first GGUF download sets up a portable llama.cpp runtime. Tool calls depend on the model’s chat template. For portable Ollama, extract the standalone Windows package into `dist\Rupee\Ollama` so that it contains `ollama.exe`. [Ollama for Windows](https://ollama.com/download/windows) · [Bonsai GGUF](https://huggingface.co/prism-ml/Ternary-Bonsai-2.5-27B-GGUF) · [Inkling GGUF](https://huggingface.co/ggml-org/Inkling-2-Mini-GGUF)

## Dock and menu bar

### Dock

- **Pins and groups.** Right-click a running app to pin it. Drag pins to reorder them, or create a group from the dock’s right-click menu and drop apps onto it. Click the focused app to minimize it.
- **Window previews.** Hover over an app or group to see its windows. Use <kbd>←</kbd>, <kbd>→</kbd>, and <kbd>Enter</kbd> to select and activate a preview card.
- **Downloads and desktop.** See the 24 most recently modified downloads, drop files onto the Recycle Bin to recycle them after confirming, or hover beside it to peek at the desktop.
- **Automatic hiding.** The dock lives on the primary display. If automatic hiding is enabled, move the pointer to the bottom center to reveal it.

### Menu bar

- **App menus and tray.** The bar follows the foreground app’s menus where available. Use the tray arrow to expand overflow icons or rearrange them with Ctrl-drag.
- **Control Center.** Click for Windows Quick Settings. Right-click for **Volume mixer**, sound devices, audio output, Wi-Fi, Ethernet, mobile hotspot, and other network settings. The bar can show microphone, camera, and screen sharing activity.
- **Appearance.** Pick Windows, Midna, Rupee, Power, or Apple for the left menu icon. Choose a compact bar, adjust the text color, or hide Search and Rupee individually.
- **Fullscreen.** The menu bar hides on the fullscreen display, and the dock hides when that display is primary. Both return when you exit fullscreen. Midna reserves room for both, so maximized and arranged windows stay clear of them.

### Window snapping

Midna arranges windows side by side on every display, with a separate arrangement for each Windows space (virtual desktop). Switching spaces never moves a window.

- **Drag to rearrange.** Drag a window by its title bar, or hold <kbd>Win</kbd> and drag from anywhere inside it. A preview shows where it will land: beside another window, in its place when you aim at the middle, or as a full column at the edge of the display. Hold <kbd>Shift</kbd> to drop it freely, or press <kbd>Esc</kbd> to cancel. Drag an edge to resize the windows on both sides.
- **Shortcuts.** <kbd>Alt</kbd> + arrow focuses a window and <kbd>Alt</kbd> + <kbd>Shift</kbd> + arrow moves it. <kbd>Alt</kbd> + <kbd>U</kbd>, <kbd>P</kbd>, <kbd>O</kbd> and <kbd>I</kbd> resize, <kbd>T</kbd> lets a window float, <kbd>V</kbd> changes the direction of a row, <kbd>F</kbd> fills the display and <kbd>M</kbd> minimizes.
- **Spaces.** <kbd>Alt</kbd> + <kbd>1</kbd> to <kbd>9</kbd> goes to a space, <kbd>Alt</kbd> + <kbd>S</kbd> or <kbd>A</kbd> to the next or previous one and <kbd>Alt</kbd> + <kbd>D</kbd> back to the last one. Add <kbd>Shift</kbd> to a number to take the active window along.

Windows that run as administrator, fixed-size dialogs and windows kept on top stay where you put them. Turn arranging or its shortcuts off in **Settings → General**.

With arranging off, <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>←</kbd> or <kbd>→</kbd> snaps the active window to half the screen. Press it again for two thirds, then one third. Use <kbd>↑</kbd> or <kbd>↓</kbd> for the top or bottom half, <kbd>Enter</kbd> to fill, <kbd>Home</kbd>, <kbd>PgUp</kbd>, <kbd>End</kbd> and <kbd>PgDn</kbd> for quarters, <kbd>Shift</kbd> + <kbd>←</kbd> or <kbd>→</kbd> to move to another display, and <kbd>Backspace</kbd> to restore. The app’s **Window → Snap** menu and `snap` in Search offer every layout. Turn it off in **Settings → General**.

Tap the Windows key or click the left menu icon to open the Midna menu. **Windows Start** opens the original Start menu. **Overlay apps** keeps selected apps above Midna and out of the window arrangement, with Onbun supported by default.

## Quick Look and lock screen

**Quick Look.** Select a file in Explorer or the Downloads stack and hold <kbd>Space</kbd>. Preview images, the first page of a PDF, supported media, and Markdown. Use <kbd>←</kbd> and <kbd>→</kbd> to browse, <kbd>Tab</kbd> to switch Markdown views, and <kbd>Enter</kbd> to open the file. Choose Space, F7, or F8 in General settings.

**Lock screen.** Select **Lock Screen** from the Midna menu to see the clock, your account picture, and up to two widgets. Sign in with your account password or open Windows sign-in for your PIN or Windows Hello. **Settings → Lock Screen** controls the widgets and optional <kbd>Win</kbd> + <kbd>L</kbd> integration. Quitting Midna restores Windows’ lock shortcut.

## Widgets

Open **Settings → Widgets** for the gallery. Choose **Customize** beside a placed widget. Dock and desktop placements have independent settings. Drag desktop widgets to snap them to a display or another widget, and drag dock widgets to reorder them.

| Customize | Options |
| --- | --- |
| **Content** | Clock, calendar, Now Playing, battery, System Monitor, Photo, and Slideshow. The dock also offers Focus Timer, Network, Storage, and Onbun Island. |
| **Materials** | Solid or transparent backgrounds, two-color or animated gradients, and Acrylic for desktop widgets. |
| **Frames** | Baroque gilt, Beaded gallery, Oak frame, Gallery mat, and Neon frame. Adjust the text color, corners, and outline. |
| **Photos** | Select a file or folder, choose fill or fit, and set the slideshow interval. |

<details>
<summary>Define a widget in JSON</summary>

Use **Settings → Widgets → Edit widget definitions…** or start from [`widgets.example.json`](widgets.example.json). Save `widgets.json` next to `Midna.exe` to update the gallery and placed widgets. Keep a widget’s ID to retain its placement and compact setting.

- Use `value` and `caption` for text with tokens such as `{time}`, `{weekday}`, and `{month}`.
- Set `progress` to `hour`, `day`, or `month` for a progress fill. Style it with `background`, `foreground`, `accent`, `width`, and `radius`.
- Compiled dock widgets implement `IDockWidget` and are registered in [`Dock.cs`](Dock.cs). Built-in gallery entries are in [`WidgetCatalog.cs`](WidgetCatalog.cs).

</details>

## Startup, shortcuts, and local data

**Settings → General → Start Midna when I sign in** offers **Off**, **Standard** through Windows Startup Apps, and **Priority** through Task Scheduler. Use **Reload Midna** in the menu to restart. **Quit Midna** restores the Windows taskbar setting. If Midna stops abruptly, run `dist\Midna.exe --restore-taskbar` while it’s closed.

| Shortcut target | Action |
| --- | --- |
| `dist\Midna.exe --settings` | Open Midna Settings |
| `dist\Midna.exe --search` | Toggle Midna Search |
| `dist\Midna.exe --menu` | Toggle the Midna menu |
| `dist\Midna.exe --lock` | Open the lock screen |
| `dist\Midna.exe --quit` | Quit Midna |
| `dist\Settings\Midna.Settings.exe --launcher` | Start Search on its own |

**Settings → About → Backup** saves or restores your settings, widgets, Rupee routines and notes, and Search configuration as one zip. You can also choose a folder, such as one in OneDrive, for a daily backup. Midna keeps the last seven. Restoring saves your current setup in `%LOCALAPPDATA%\Midna\Backups` first.

Midna stores preferences in `dist\settings.json` and optional widget definitions in `dist\widgets.json`. Rupee keeps history in `dist\errands.json`, notes in `dist\Errand Notes`, and portable runtimes and models under `dist\Rupee`. Search keeps its configuration and saved bar positions under `%LOCALAPPDATA%\Midna\Search`.

## Credits

- The Pebble glyph is based on the Errands companion in [Loocal](https://github.com/MathieuDvv/loocal).
- Microsoft created the [Windows 11 Start artwork](https://commons.wikimedia.org/wiki/File:Windows_11_start_button_icon.svg).
- The Files dock icon is by pein1911. [macOSicons](https://macosicons.com/?icon=K2qCQLKs3d)
- Inter and Geist ship under their SIL Open Font Licenses. [Inter](Assets/Fonts/Inter-OFL.txt) · [Geist](Assets/Fonts/Geist-OFL.txt)
