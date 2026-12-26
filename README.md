<p align="center">
  <img src="Assets/Midna.png" width="88" alt="Midna logo">
</p>
<h1 align="center">Midna</h1>
<p align="center">
  A dock, a menu bar on every display, and keyboard-driven window management for Windows 11.
</p>
<p align="center">
  <a href="#get-started">Get started</a> ·
  <a href="#search">Search</a> ·
  <a href="#windows-and-spaces">Shortcuts</a> ·
  <a href="#rupee">Rupee</a> ·
  <a href="#backup-and-recovery">Recovery</a>
</p>

Midna puts your apps and downloads in a dock on the primary display. The menu bar shows the active app’s menus, system tray, and quick controls. Press <kbd>Win</kbd> + <kbd>Space</kbd> to find a file, switch windows, or run a command without leaving the keyboard.

<p align="center">
  <img src="Assets/Screenshot.jpg" alt="A Windows 11 desktop running Midna, with the menu bar along the top, Search open in the middle, and the dock at the bottom">
</p>

<p align="center">
  <img src="Assets/WidgetPreviews/clock.png" height="46" alt="Clock">
  <img src="Assets/WidgetPreviews/calendar.png" height="46" alt="Calendar">
  <img src="Assets/WidgetPreviews/system.png" height="46" alt="CPU usage">
  <img src="Assets/WidgetPreviews/network.png" height="46" alt="Network speeds">
  <img src="Assets/WidgetPreviews/focus.png" height="46" alt="Focus timer">
</p>

## Get started

Midna runs on **Windows 11 x64**. By default, it hides the Windows taskbar and opens its own menu when you tap <kbd>Win</kbd>. Choose **Quit Midna** from the top-left menu to restore the usual desktop.

Download `MidnaSetup.exe` from the [latest release](https://github.com/MathieuDvv/Midna/releases/latest), run it, and select **Install and open Midna**. Setup includes the runtimes, installs to `%LOCALAPPDATA%\Programs\Midna`, and adds a Start menu shortcut. To update a custom installation, run Setup from the folder containing both `Midna.exe` and `Settings\Midna.Settings.exe`.

### Run from source

Install the **.NET 8 SDK** and open PowerShell in the repository root. The first build restores packages from NuGet.org.

```powershell
.\Update-Midna.ps1
```

This builds the WPF desktop and WinUI 3 Settings host, installs both in `dist\`, and starts Midna. Run the same command after pulling changes. It preserves your settings, widget definitions, and downloaded models.

**To preview the layout** with the Windows taskbar and Windows key unchanged, quit Midna first, then run `.\dist\Midna.exe --preview`.

<details>
<summary>Build a standalone installer or update just the Settings host</summary>

| PowerShell command | Result |
| --- | --- |
| `.\Build-MidnaSetup.ps1` | Creates `dist\MidnaSetup.exe` without restarting your desktop. |
| `.\Update-Midna.ps1 -LauncherOnly` | Rebuilds the Settings host for an existing workspace installation and restarts Midna. |

For GPU capture rendering, install CMake 3.24 or newer, Visual C++ x64 build tools, and the Windows SDK with `fxc`. If CMake or the C++ tools are absent, the build skips the native renderer. Standard capture playback still works.

</details>

## Your first session

Tap <kbd>Win</kbd> or click the top-left icon to open the Midna menu. Choose **Midna Settings** to customize the desktop or **Windows Start** for the usual Start menu.

| Action | How |
| --- | --- |
| Keep an app in the dock | Right-click a running app to pin it. Drag pins to reorder them or drop them into a group. Hover to preview open windows. |
| Open Control Center | Press <kbd>Win</kbd> + <kbd>A</kbd> to switch audio outputs, change volume, toggle Wi-Fi, or turn on Do Not Disturb. |
| Check notifications | Press <kbd>Win</kbd> + <kbd>N</kbd> or click the clock to open the calendar and notifications. Selecting a notification opens its app. |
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

## Windows and spaces

Midna arranges windows side by side by default. Each display has its own layout on each Windows virtual desktop, called a *space*. Drag a title bar to preview a new position, or hold <kbd>Win</kbd> to drag from anywhere inside a window. Hold <kbd>Shift</kbd> to drop it freely.

| While automatic arranging is on | Shortcut |
| --- | --- |
| Focus a neighboring window | `Alt` + arrow |
| Move the active window | `Alt` + `Shift` + arrow |
| Shrink or grow the width | `Alt+U` / `Alt+P` |
| Shrink or grow the height | `Alt+I` / `Alt+O` |
| Float a window or return it to the layout | `Alt+T` |
| Maximize or restore a window | `Alt+F` |
| Switch to a numbered space | `Alt+1` through `Alt+9`. Add `Shift` to take the window along. |
| Visit the previous, next, or last-used space | `Alt+A` / `Alt+S` / `Alt+D` |

For manual placement, turn off **Settings → General → Arrange windows automatically**. With keyboard snapping enabled, press `Ctrl+Alt+Left` or `Ctrl+Alt+Right` repeatedly to cycle through half, two thirds, and one third of the screen. Use `Ctrl+Alt+Backspace` to restore the window, or type `snap` in Search for all layouts.

## Rupee

Rupee is an optional AI assistant that runs models on your PC. Choose a model in **Settings → Rupee**.

- **Ollama.** Install and start [Ollama for Windows](https://ollama.com/download/windows), then select **Use or download** in Rupee settings. The default Qwen3.5 4B model takes about 3.3 GB.
- **GGUF.** Choose a preset or paste a public Hugging Face model link and select **Import GGUF**. Choose the file and select **Download and use**. The first download also sets up llama.cpp.

Click the gem beside Search and try **“Which windows are open?”** or **“Start a 25-minute focus timer.”** Hold the microphone to dictate with Whisper after a one-time 70 MB download. Right-click the input to attach a file or schedule a routine.

**Window context.** Rupee can read the previous window’s title, selection, and visible text. Select **Ignore** beside its name to leave it out. After reading a window, Rupee won’t open apps or change settings during that errand.

## Customize your desktop

**Widgets.** Open **Settings → Widgets** to place a clock, calendar, media player, system monitor, battery gauge, photo, or slideshow. The dock also supports Focus Timer, Network, Storage, and Onbun Island. Select **Customize** to change each placement independently. For a custom widget, copy [the example](widgets.example.json) to `widgets.json` beside `Midna.exe` and keep its `id` stable when editing it.

**Streams.** Open Search and type the name of a connected capture card or an online computer from your signed-in Parsec account. Configure capture rendering under **Settings → General → Capture display**.

**Gaming.** Gaming Mode hides the bar and dock on the game’s display and can pause widgets and animations while you play. Press `Ctrl+Alt+F` to toggle the performance overlay in windowed or borderless games. Frame-rate monitoring requests administrator permission.

> **Before enabling Gaming Mode**, review **Settings → General → Gaming Mode → Apps to close**. Midna can force-close listed apps when a game starts. The default list includes Slack, Spotify, and Teams.

**Keyboard lights.** Connect a CHERRY MX-LP 2.1 over USB and open **Settings → General → Keyboard lights** to highlight shortcuts or show volume and timer progress on the keys. Workspace builds also include English next-letter predictions, word completion, and typo correction. The standalone installer omits the typing model.

## Backup and recovery

**Settings → About → Backup** saves your preferences, widgets, Rupee routines, history and notes, and Search configuration and scripts to a ZIP file. Choose a folder for daily backups to keep the last seven. Clipboard pins stay on this PC. Before restoring, Midna saves your current setup in `%LOCALAPPDATA%\Midna\Backups`.

**If the taskbar stays hidden after a crash**, close Midna and run this command in the folder containing `Midna.exe`. It also restores Windows edge snapping and the lock shortcut.

```powershell
.\Midna.exe --restore-taskbar
```

<details>
<summary>Local files and command-line shortcuts</summary>

| Location | Contents |
| --- | --- |
| Beside `Midna.exe` | `settings.json`, optional `widgets.json`, `errands.json`, and the `Errand Notes` folder |
| `Rupee\` beside `Midna.exe` | Portable runtimes and models. For portable Ollama, place the standalone package here with the executable at `Rupee\Ollama\ollama.exe`. |
| `%LOCALAPPDATA%\Midna\Search` | Search configuration, scripts, and saved positions |

While Midna is running, use `Midna.exe --settings`, `--menu`, `--search`, `--lock`, or `--quit` for desktop shortcuts. Run `Settings\Midna.Settings.exe --launcher` to start Search on its own.

</details>

## Credits

- The Pebble glyph draws on the Errands companion in [Loocal](https://github.com/MathieuDvv/loocal).
- [Windows 11 Start artwork](https://commons.wikimedia.org/wiki/File:Windows_11_start_button_icon.svg) by Microsoft and [Files dock icon](https://macosicons.com/?icon=K2qCQLKs3d) by pein1911.
- [Inter](Assets/Fonts/Inter-OFL.txt) and [Geist](Assets/Fonts/Geist-OFL.txt) ship under the SIL Open Font License.
- The typing assistant uses the curve-S2 model from [makes-sense/keyboard-36kb](https://huggingface.co/makes-sense/keyboard-36kb) under Apache 2.0, packed to 8 bits with [pack_model.py](Cherry%20Typing%20Lab/pack_model.py).

## License

Midna is available under the [MIT License](LICENSE). The fonts, artwork, and third-party code listed under Credits or carrying their own notices keep their original licenses.
