<p align="center">
  <img src="Assets/Midna.png" width="88" alt="Midna logo">
</p>
<h1 align="center">Midna</h1>
<p align="center">
  A dock, a menu bar on every display, and keyboard-first search for Windows 11.
</p>
<p align="center">
  <a href="#get-started">Get started</a> ·
  <a href="#search">Search</a> ·
  <a href="#customize-your-desktop">Customize</a> ·
  <a href="#rupee">Rupee</a> ·
  <a href="#recovery">Recovery</a>
</p>

Midna puts your apps and downloads in a dock on the primary display. The menu bar shows the active app’s menus, system tray, and quick controls. Press <kbd>Win</kbd> + <kbd>Space</kbd> to find a file, switch windows, or run a command without leaving the keyboard.

<p align="center">
  <img src="Assets/WidgetPreviews/clock.png" height="46" alt="Clock">
  <img src="Assets/WidgetPreviews/calendar.png" height="46" alt="Calendar">
  <img src="Assets/WidgetPreviews/system.png" height="46" alt="CPU usage">
  <img src="Assets/WidgetPreviews/network.png" height="46" alt="Network speeds">
  <img src="Assets/WidgetPreviews/focus.png" height="46" alt="Focus timer">
</p>

## Get started

Midna runs on **Windows 11 x64**. By default, it hides the Windows taskbar and opens its own menu when you tap <kbd>Win</kbd>. Choose **Quit Midna** from the top-left menu to restore the usual desktop.

Install the **.NET 8 SDK** and **.NET 8 Desktop Runtime** for x64. The dock’s Acrylic effect requires Windows 11 22H2 or newer. Open PowerShell in the repository root and run the command below. The first build restores packages from NuGet.org.

```powershell
.\Update-Midna.ps1
```

This builds the WPF desktop and WinUI 3 Settings host, installs both in `dist\`, and starts Midna. Run the same command after pulling changes. It preserves your settings, widget definitions, and downloaded models.

**To preview the layout** with the Windows taskbar and Windows key unchanged, quit Midna first, then run `.\dist\Midna.exe --preview`.

To rebuild just the Settings host after the first installation, run `.\Update-Midna.ps1 -LauncherOnly`. This also restarts Midna.

## Your first session

Tap <kbd>Win</kbd> or click the top-left icon to open the Midna menu. Choose **Midna Settings** to customize the desktop or **Windows Start** for the usual Start menu.

| Action | How |
| --- | --- |
| Keep an app in the dock | Right-click a running app to pin it. Drag pins to reorder them or drop them into a group. Hover to preview open windows. |
| Adjust sound or network settings | Click Control Center for Windows Quick Settings. Right-click it for the volume mixer, audio outputs, and network settings. |
| Organize the tray | Click the arrow to reveal hidden icons. Hold <kbd>Ctrl</kbd> and drag to rearrange them. |
| Preview a file | Select it in Explorer or the dock’s Downloads stack and hold <kbd>Space</kbd>. Browse with <kbd>←</kbd> and <kbd>→</kbd>. Release <kbd>Space</kbd> to close the preview. |
| Start at sign-in | In **Settings → General**, set **Start Midna when I sign in** to **Standard** or **Priority**. |

## Search

Press <kbd>Win</kbd> + <kbd>Space</kbd> and type. Use <kbd>↑</kbd> and <kbd>↓</kbd> to select a result, <kbd>Enter</kbd> to open it, or <kbd>Ctrl</kbd> + <kbd>K</kbd> for more actions. Change the shortcut in **Settings → Search**.

| Try typing | What you can do |
| --- | --- |
| `window notepad` | Switch to an open Notepad window. Hold <kbd>Space</kbd> to preview it first. |
| `menu save` | Find a Save command if the previous app exposes its menus. |
| `clipboard meeting` | Find copied text, then press <kbd>Enter</kbd> to copy it again. |
| `15% of 80` or `12 km in mi` | Calculate a percentage or convert units. |
| `start focus timer 25m` | Start a 25-minute countdown. |
| `rupee find the latest budget file in Documents` | Send a request to [Rupee](#rupee). |

<details>
<summary>Files, clipboard history, and custom commands</summary>

- **Files.** Search uses the Windows index and can also query Everything. Put the official x64 `Everything64.dll` in `%LOCALAPPDATA%\Midna\Search` if needed. Press <kbd>Ctrl</kbd> + <kbd>Enter</kbd> on a file to reveal it in Explorer.
- **Clipboard.** Unpinned items stay in memory. Midna encrypts pins for your Windows account. Use <kbd>Ctrl</kbd> + <kbd>K</kbd> in clipboard history to pin or clear items.
- **Commands.** Run **Edit Search configuration** to define aliases, hotkeys, quicklinks, or snippets. Run **Open Search scripts folder** to add PowerShell or Python scripts. Start a script with a comment such as `# title: Open project` to name it in Search.

</details>

## Rupee

Rupee is an optional AI assistant that runs models on your PC. Choose a model in **Settings → Rupee**.

- **Ollama.** Install and start [Ollama for Windows](https://ollama.com/download/windows), then select **Use or download** in Rupee settings. The default Qwen3.5 4B model takes about 3.3 GB.
- **GGUF.** Choose a preset or paste a public Hugging Face model link and select **Import GGUF**. Choose the file and select **Download and use**. The first download also sets up llama.cpp.

Click the gem beside Search and try **“Which windows are open?”** or **“Start a 25-minute focus timer.”** Right-click the input to attach a document, add clipboard text, or schedule a routine. Routines run while Midna is open and the PC is unlocked.

The gem turns yellow while Rupee works, green on success, and red on error. Use the dots below it to move between results. Select **Done** or press <kbd>Ctrl</kbd> + <kbd>Enter</kbd> to dismiss a result.

## Customize your desktop

**Widgets.** Open **Settings → Widgets** to place a clock, calendar, media player, system monitor, battery gauge, photo, or slideshow. The dock also supports Focus Timer, Network, Storage, and Onbun Island. Select **Customize** to change each placement independently. For a custom widget, copy [the example](widgets.example.json) to `widgets.json` beside `Midna.exe` and keep its `id` stable when editing it.

**Dock and desktop.** Right-click the dock background to create a group, then drag pinned apps into it. If you enable automatic hiding, move the pointer to the bottom center of the primary display to reveal the dock. When an app goes fullscreen, Midna hides the bar on that display.

**Window tiling.** If you use GlazeWM, try `toggle tiling` or `move to workspace 3` in Search. Use **Settings → Overlay apps** to keep an app above the dock and menu bar and outside the tiled layout.

**Lock screen.** Choose **Lock Screen** from the Midna menu. The optional **Settings → Lock Screen → Open it with Win+L** switch disables Windows’ own lock command while Midna runs, including **Lock** on the Ctrl+Alt+Delete screen. Turn the switch off or quit Midna to restore it.

## Recovery

Choose **Quit Midna** to restore the Windows taskbar and any GlazeWM gaps Midna changed. If Midna stops unexpectedly and the taskbar stays hidden, make sure Midna is closed and run this command from the repository root. It also restores the Windows lock shortcut.

```powershell
.\dist\Midna.exe --restore-taskbar
```

<details>
<summary>Local files and command-line shortcuts</summary>

| Location | Contents |
| --- | --- |
| `dist\` | `settings.json`, optional `widgets.json`, `errands.json`, and the `Errand Notes` folder |
| `dist\Rupee\` | Portable runtimes and models. For portable Ollama, extract the standalone package so the executable is at `dist\Rupee\Ollama\ollama.exe`. |
| `%LOCALAPPDATA%\Midna\Search` | Search configuration, scripts, and saved positions |

While Midna is running, use `dist\Midna.exe --settings`, `--menu`, `--search`, `--lock`, or `--quit` for desktop shortcuts. Run `dist\Settings\Midna.Settings.exe --launcher` to start Search on its own.

</details>

## Credits

- The Pebble glyph draws on the Errands companion in [Loocal](https://github.com/MathieuDvv/loocal).
- [Windows 11 Start artwork](https://commons.wikimedia.org/wiki/File:Windows_11_start_button_icon.svg) by Microsoft and [Files dock icon](https://macosicons.com/?icon=K2qCQLKs3d) by pein1911.
- [Inter](Assets/Fonts/Inter-OFL.txt) and [Geist](Assets/Fonts/Geist-OFL.txt) ship under the SIL Open Font License.
