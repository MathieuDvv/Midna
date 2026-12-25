using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Midna.Settings;

internal static class Pages
{
    #region General

    internal static UIElement General(SettingsStore store, App.Launch launch)
    {
        var page = Ui.Page("General");
        if (launch.Preview)
        {
            var info = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational, Title = "Preview",
                Message = "Midna is running as a preview, so it leaves the Windows taskbar and the Windows key as they are." };
            page.Children.Add(info);
        }
        page.Children.Add(Ui.Section("Windows integration"));
        page.Children.Add(Ui.Card("", "Hide the Windows taskbar",
            "The taskbar stays hidden while Midna runs: it doesn't appear at the screen edge, when apps open or when they ask for attention.",
            launch.Preview ? Ui.Switch(false, _ => { }, enabled: false) : Ui.SettingSwitch(page, store, "HideNativeTaskbar", true)));
        page.Children.Add(Ui.Card("", "Open the Midna menu with the Windows key",
            "Tap the Windows key to open the Midna menu. Windows-key shortcuts keep working.",
            Ui.SettingSwitch(page, store, "WindowsKeyOpensMenu", true, !launch.Preview)));
        page.Children.Add(StartupCard(launch));
        page.Children.Add(Ui.Section("Windows and spaces"));
        page.Children.Add(Ui.Card("\uE737", "Arrange windows automatically",
            "Midna places windows side by side and keeps a separate arrangement for every display and space. Drag a window to rearrange: " +
            "a preview shows where it will land. Hold the Windows key to drag from anywhere in a window, or Shift to drop it freely.",
            Ui.SettingSwitch(page, store, "TileWindows", true, !launch.Preview)));
        page.Children.Add(Ui.Card("\uE765", "Window shortcuts",
            "Alt+arrow focuses the next window and Alt+Shift+arrow moves the active one. Alt+U, P, O and I resize it, Alt+T lets it float, " +
            "Alt+F fills the display, and Alt+1 to 9 goes to a space (add Shift to take the window along).",
            Ui.SettingSwitch(page, store, "WindowShortcuts", true, !launch.Preview)));
        page.Children.Add(Ui.Card("\uE737", "Snap windows with the keyboard",
            "While automatic arranging is off, Ctrl+Alt+Left or Right puts the active window on half the screen; press again for two thirds, " +
            "then one third. Ctrl+Alt+Up or Down uses the top or bottom half, Ctrl+Alt+Enter fills the screen, Ctrl+Alt+Home, PgUp, End and " +
            "PgDn use the quarters, Ctrl+Alt+Shift+Left or Right moves to another display, and Ctrl+Alt+Backspace restores the window. " +
            "The app’s Window menu and Search also offer every layout.",
            Ui.SettingSwitch(page, store, "WindowSnapping", true, !launch.Preview)));
        AddKeyboardLights(page, store, launch);
        AddPerformance(page, store);
        AddGamingMode(page, store, launch.Preview);
        page.Children.Add(Ui.Section("File previews"));
        page.Children.Add(Ui.Card("\uE8A5", "Hold a key to preview files",
            "Hold the preview key on a selected file in File Explorer. Release it to close the preview.",
            Ui.SettingSwitch(page, store, "HoldFilePreview", true, !launch.Preview)));
        var previewKey = new ComboBox { MinWidth = 120, IsEnabled = !launch.Preview };
        int[] previewKeys = [0x20, 0x76, 0x77];
        foreach (string option in new[] { "Space", "F7", "F8" }) previewKey.Items.Add(option);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(previewKey, "File preview key");
        Ui.SettingChoice(page, store, previewKey, () => Math.Max(0, Array.IndexOf(previewKeys, store.Int("FilePreviewKey", 0x20))),
            index => store.SetInt("FilePreviewKey", previewKeys[index]));
        page.Children.Add(Ui.Card("\uE765", "File preview key", null, previewKey));

        page.Children.Add(Ui.Section("Appearance"));
        var font = new ComboBox { MinWidth = 120 };
        font.Items.Add("Inter");
        font.Items.Add("Geist Sans");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(font, "Interface font");
        Ui.SettingChoice(page, store, font, () => store.Bool("UseGeistSans", false) ? 1 : 0,
            index => store.SetBool("UseGeistSans", index == 1));
        page.Children.Add(Ui.Card("\uE8D2", "Interface font", "Reload Midna and reopen Settings to apply.", font));
        var menuBarColor = new ComboBox { MinWidth = 120 };
        foreach (string option in new[] { "Automatic", "White", "Black" }) menuBarColor.Items.Add(option);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menuBarColor, "Menu bar text color");
        Ui.SettingChoice(page, store, menuBarColor, () => store.Int("MenuBarTextColor", 0) is 1 or 2
            ? store.Int("MenuBarTextColor", 0) : 0, index => store.SetInt("MenuBarTextColor", index));
        page.Children.Add(Ui.Card("\uE790", "Menu bar text color",
            "Choose a color or let each side of the bar adapt to the wallpaper.", menuBarColor));
        var menuIcon = new ComboBox { MinWidth = 155 };
        for (int i = 0; i < BrandGlyphs.MenuLabels.Length; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            row.Children.Add(i switch
            {
                1 => BrandIcons.Create(BrandGlyphs.MidnaFilled),
                2 => BrandIcons.Create(BrandGlyphs.Rupee),
                3 => new FontIcon { Glyph = "\uE7E8", FontSize = 16 },
                4 => BrandIcons.Create(BrandGlyphs.AppleFilled),
                _ => BrandIcons.Create(BrandGlyphs.Windows)
            });
            row.Children.Add(new TextBlock { Text = BrandGlyphs.MenuLabels[i], VerticalAlignment = VerticalAlignment.Center });
            menuIcon.Items.Add(new ComboBoxItem { Content = row });
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menuIcon, "Midna menu icon");
        Ui.SettingChoice(page, store, menuIcon, () => Math.Clamp(store.Int("MenuBarStartIcon", 0), 0, BrandGlyphs.MenuLabels.Length - 1),
            index => store.SetInt("MenuBarStartIcon", index));
        page.Children.Add(Ui.Card("\uE8A7", "Midna menu icon", "Choose the icon at the left edge of the menu bar.", menuIcon));
        page.Children.Add(Ui.Card("\uE823", "Show changes in the clock",
            "The date and time make way for a moment when the volume, audio output, microphone or space changes, when the focus timer ends, " +
            "and when Rupee finishes. Replaces the Windows volume popup for the volume keys.",
            Ui.SettingSwitch(page, store, "ClockFeedback", true)));
        page.Children.Add(Ui.Card("\uE95E", "Compact menu bar", "Use less vertical space on every display.",
            Ui.SettingSwitch(page, store, "CompactMenuBar", false)));
        page.Children.Add(Ui.Card("", "Acrylic tint opacity",
            "Adjust the dock’s accent tint and the frosting on widgets while Midna is running.",
            TransparencySlider(store)));
        return page;
    }

    private static void AddKeyboardLights(StackPanel page, SettingsStore store, App.Launch launch)
    {
        page.Children.Add(Ui.Section("Keyboard lights"));
        page.Children.Add(Ui.Card("\uEB51", "Play a turning heart when idle",
            "Needs a CHERRY MX-LP 2.1 connected by USB, on its first lighting profile. The keys stay white while any of these switches is on, " +
            "and a red heart turns on the left side after ten seconds without typing.",
            Ui.SettingSwitch(page, store, "KeyboardHeart", false, !launch.Preview)));
        page.Children.Add(Ui.Card("\uE8D7", "Light Midna’s shortcuts",
            "Hold Alt, or Ctrl and Alt, to light only the keys that do something: " +
            "blue to move around, purple for spaces, orange to resize, green for the window, and red to close it.",
            Ui.SettingSwitch(page, store, "KeyboardShortcutMap", false, !launch.Preview)));
        page.Children.Add(Ui.Card("\uE9D9", "Use the right-hand keys as a display",
            "Insert, Delete, Page Up and Page Down show the volume, the focus timer, Rupee’s errands and your spaces. They keep their usual jobs. " +
            "Hold Alt and press one to go to spaces 1 to 4, or add Shift to take the window along.",
            Ui.SettingSwitch(page, store, "KeyboardBar", false, !launch.Preview)));
        // Packaged builds come without the typing model.
        if (Path.GetDirectoryName(launch.Midna) is not { } directory ||
            !File.Exists(Path.Combine(directory, "KeyboardModel", "model-s2.bin"))) return;
        page.Children.Add(Ui.Card("\uE765", "Light the next keys while you type",
            "The three likeliest next letters light up in color in every app. Predictions are in English. What you type is processed on this PC, " +
            "never saved, and ignored in password fields.",
            Ui.SettingSwitch(page, store, "KeyboardAssistant", false, !launch.Preview)));
        page.Children.Add(Ui.Card("\uE8FD", "Finish words with Tab",
            "The Tab key lights green when it can finish the current word. The rest of the time, Tab works as usual.",
            Ui.SettingSwitch(page, store, "KeyboardCompleteWithTab", false, !launch.Preview)));
        page.Children.Add(Ui.Card("\uE8AC", "Fix English typos",
            "Corrects a word when you press Space after it, using the key positions of your layout. Text in other languages is left alone. " +
            "Press Backspace right after a fix to stop Midna from fixing that word again.",
            Ui.SettingSwitch(page, store, "KeyboardCorrectWords", false, !launch.Preview)));
    }

    private static void AddPerformance(StackPanel page, SettingsStore store)
    {
        page.Children.Add(Ui.Section("Performance"));
        page.Children.Add(Ui.Card("\uE950", "Low-memory mode",
            "Use solid surfaces for the dock and acrylic desktop widgets. Release the Search host after a minute of inactivity. Reload Midna to apply.",
            Ui.SettingSwitch(page, store, "LowMemoryMode", false)));
        page.Children.Add(Ui.Card("\uE7C3", "Windows startup apps",
            "Turn off apps you don’t need running at sign-in to free memory and reduce background work.",
            SettingsButton("Open startup apps", "ms-settings:startupapps")));
        page.Children.Add(Ui.Card("\uE701", "Windows update bandwidth",
            "Set bandwidth limits for background downloads and manage sharing updates with other PCs.",
            SettingsButton("Open Delivery Optimization", "ms-settings:delivery-optimization")));

        static Button SettingsButton(string text, string uri) =>
            Ui.Button(text, async () => { await Windows.System.Launcher.LaunchUriAsync(new Uri(uri)); });
    }

    private static void AddGamingMode(StackPanel page, SettingsStore store, bool preview)
    {
        page.Children.Add(Ui.Section("Gaming Mode"));
        page.Children.Add(Ui.Card("\uE7FC", "Enable Gaming Mode",
            "Hides the menu bar and dock on the game’s display and closes the apps listed below.",
            preview ? Ui.Switch(false, _ => { }, enabled: false) : Ui.SettingSwitch(page, store, "GamingModeEnabled", false)));
        AddList("Additional games", "Enter executable names for games Midna should detect, separated by commas.",
            "GamingModeGames", "", "mygame.exe");
        AddList("Apps to close", "Enter executable names separated by commas. Midna keeps Discord running and may force-close listed apps that stay open.",
            "GamingModeCloseApps", GamingModeOptions.DefaultCloseApps, "", GamingModeOptions.WithoutDiscord);
        page.Children.Add(Ui.Card("\uEC4A", "Free up resources while gaming",
            "While a game runs, Midna pauses widgets and animations and slows its own background checks, switches Windows to its best-performance power mode, " +
            "and raises the game’s priority. Everything goes back when the game closes.",
            preview ? Ui.Switch(false, _ => { }, enabled: false) : Ui.SettingSwitch(page, store, "GamingModeBoost", true)));
        AddList("Apps to slow down", "Enter executable names separated by commas. They keep running at a lower priority while you play.",
            "GamingModeLowerApps", GamingBoostOptions.DefaultLowerApps, "OneDrive.exe");

        page.Children.Add(Ui.Section("Capture display"));
        page.Children.Add(Ui.Card("\uE7FC", "Show active capture cards in the menu bar",
            "Show a shortcut beside Search when a card has video. Midna briefly checks capture cards while the desktop is unlocked.",
            Ui.SettingSwitch(page, store, "CaptureInMenuBar", false, !preview)));
        AddCaptureFeature("AMD FSR 1 upscaling", "Upscale lower-resolution capture frames to the display resolution.",
            CaptureRenderFeatures.Fsr, CaptureRendering.FsrSetting);
        AddCaptureFeature("Capture frame generation", "Interpolate a frame between each pair of 30 fps capture frames for 60 fps. Works independently of upscaling.",
            CaptureRenderFeatures.FrameGeneration, CaptureRendering.FrameGenerationSetting);
        AddCaptureFeature("NVIDIA Reflex", "Reduce render queue latency in Midna’s local capture viewer.",
            CaptureRenderFeatures.Reflex, CaptureRendering.ReflexSetting);

        page.Children.Add(Ui.Section("Performance overlay"));
        page.Children.Add(Ui.Card("\uE9D2", "Show the performance overlay",
            "A small readout of frame rate, processor, graphics, and memory use that stays above windowed and borderless games. " +
            "Games in exclusive fullscreen hide it.",
            preview ? Ui.Switch(false, _ => { }, enabled: false) : Ui.SettingSwitch(page, store, "PerformanceOverlay", false)));
        page.Children.Add(Ui.Card("\uE7FC", "Show frame rate",
            "Reading frame rates asks for administrator permission once each time you turn the overlay on.",
            Ui.SettingSwitch(page, store, "PerformanceOverlayFrameRate", true, !preview)));
        var shortcut = new ComboBox { MinWidth = 155, IsEnabled = !preview };
        foreach (var choice in OverlayShortcutChoice.Choices) shortcut.Items.Add(choice.Name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(shortcut, "Performance overlay shortcut");
        Ui.SettingChoice(page, store, shortcut,
            () => Array.IndexOf(OverlayShortcutChoice.Choices, OverlayShortcutChoice.Resolve(store.Text("PerformanceOverlayHotkey"))),
            index => store.SetText("PerformanceOverlayHotkey", OverlayShortcutChoice.Choices[index].Name));
        page.Children.Add(Ui.Card("\uE765", "Overlay shortcut", "Show or hide the overlay from anywhere, including in games.", shortcut));
        var corner = new ComboBox { MinWidth = 155, IsEnabled = !preview };
        foreach (string option in OverlayShortcutChoice.Corners) corner.Items.Add(option);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(corner, "Performance overlay position");
        Ui.SettingChoice(page, store, corner, () => Math.Clamp(store.Int("PerformanceOverlayCorner", 0), 0, OverlayShortcutChoice.Corners.Length - 1),
            index => store.SetInt("PerformanceOverlayCorner", index));
        page.Children.Add(Ui.Card("\uE8A0", "Overlay position", null, corner));

        void AddCaptureFeature(string title, string description, CaptureRenderFeatures feature, string key)
        {
            bool supported = CaptureRendering.SupportedFeatures.HasFlag(feature);
            string detail = description + (supported ? " Reopen the capture viewer to apply." : " Unavailable with the current capture renderer.");
            var toggle = supported ? Ui.SettingSwitch(page, store, key, false, !preview) : Ui.Switch(false, _ => { }, enabled: false);
            page.Children.Add(Ui.Card("\uE7F4", title, detail, toggle));
        }

        void AddList(string title, string description, string key, string fallback, string placeholder, Func<string, string>? normalize = null)
        {
            string StoredValue()
            {
                string value = store.Text(key) ?? fallback;
                return normalize?.Invoke(value) ?? value;
            }
            string saved = StoredValue();
            var input = new TextBox { Text = saved, PlaceholderText = placeholder, IsEnabled = !preview };
            Ui.OnSettingsChanged(page, store, () =>
            {
                string current = StoredValue();
                if (input.Text == saved) input.Text = current;
                saved = current;
            });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input, title);
            var save = Ui.Button("Save", () =>
            {
                input.Text = normalize?.Invoke(input.Text) ?? input.Text.Trim();
                store.SetText(key, input.Text);
                saved = input.Text;
            });
            save.IsEnabled = !preview;
            page.Children.Add(Ui.Card(null, title, description, save, input));
        }
    }

    private static FrameworkElement TransparencySlider(SettingsStore store)
    {
        var slider = new Slider
        {
            Minimum = 0, Maximum = 100, StepFrequency = 5, TickFrequency = 25, TickPlacement = Microsoft.UI.Xaml.Controls.Primitives.TickPlacement.Outside,
            Value = Math.Clamp(store.Int("AcrylicOpacity", 100), 0, 100), Width = 240
        };
        var sample = new AcrylicTintSample { TintOpacity = slider.Value / 100 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, "Acrylic tint opacity");
        slider.ThumbToolTipValueConverter = new PercentLabel();
        // Write the setting once the thumb settles, so dragging doesn't rewrite settings.json on every step.
        var pending = slider.DispatcherQueue.CreateTimer();
        pending.Interval = TimeSpan.FromMilliseconds(100);
        pending.IsRepeating = false;
        pending.Tick += (_, _) => store.SetInt("AcrylicOpacity", (int)Math.Round(slider.Value));
        bool refreshing = false;
        Ui.OnSettingsChanged(slider, store, () =>
        {
            if (pending.IsRunning || slider.FocusState == FocusState.Pointer) return;
            refreshing = true;
            slider.Value = Math.Clamp(store.Int("AcrylicOpacity", 100), 0, 100);
            refreshing = false;
        });
        slider.ValueChanged += (_, _) =>
        {
            sample.TintOpacity = slider.Value / 100;
            if (!refreshing && !pending.IsRunning) pending.Start();
        };
        slider.Unloaded += (_, _) =>
        {
            if (!pending.IsRunning) return;
            pending.Stop();
            store.SetInt("AcrylicOpacity", (int)Math.Round(slider.Value));
        };
        var labels = new Grid { Margin = new Thickness(0, -4, 0, 0) };
        labels.Children.Add(new TextBlock { Text = "Clear glass", Style = Ui.Style("CaptionTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush") });
        labels.Children.Add(new TextBlock { Text = "More tint", Style = Ui.Style("CaptionTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush"), HorizontalAlignment = HorizontalAlignment.Right });
        var stack = new StackPanel { Width = 240 };
        stack.Children.Add(sample);
        stack.Children.Add(slider);
        stack.Children.Add(labels);
        return stack;
    }

    private sealed class PercentLabel : Microsoft.UI.Xaml.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) => value is double number ? $"{number:0}%" : "";
        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }

    #endregion

    #region Lock screen

    internal static UIElement LockScreen(SettingsStore store)
    {
        var page = Ui.Page("Lock Screen", "Select Lock Screen in the Midna menu to lock your PC with a macOS-style lock screen. Unlock it with your Microsoft account or Windows password, or with your PIN or Windows Hello.");
        var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        page.Children.Add(preview);
        var useLock = Ui.SettingSwitch(page, store, "WinOSLockScreen", true);
        var shortcut = Ui.SettingSwitch(page, store, "ReplaceWindowsLock", false, store.Bool("WinOSLockScreen", true));
        useLock.Toggled += (_, _) => shortcut.IsEnabled = useLock.IsOn;
        page.Children.Add(Ui.Card("", "Use the Midna lock screen", "When off, Lock Screen in the Midna menu opens the Windows lock screen.", useLock));
        page.Children.Add(Ui.Card("", "Open it with Win+L",
            "Windows handles Win+L itself, so Midna turns the Windows lock off while it runs (Lock also leaves the Ctrl+Alt+Del screen). It comes back when you turn this off or quit Midna. If Midna stops unexpectedly, run Midna.exe --restore-taskbar.",
            shortcut));
        page.Children.Add(Ui.Card("", "Try it", "Locks your PC now. Enter your Windows password or use Windows Hello to come back.",
            Ui.Button("Lock now", () =>
            {
                using var request = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Lock");
                request.Set();
            }, glyph: "")));

        page.Children.Add(Ui.Section("Widgets"));
        string[] slots = ["Top widget", "Bottom widget"];
        var pickers = new ComboBox[slots.Length];
        string[] shown = [];
        bool refreshing = false;
        for (int position = 0; position < slots.Length; position++)
        {
            int slot = position;
            var picker = pickers[slot] = new ComboBox { MinWidth = 200 };
            picker.Items.Add("None");
            foreach (var kind in WidgetCatalog.Glass) picker.Items.Add(kind.Name);
            picker.SelectionChanged += (_, _) =>
            {
                if (refreshing) return;
                var next = store.LockWidgets().ToList();
                while (next.Count < pickers.Length) next.Add("");
                next[slot] = picker.SelectedIndex <= 0 ? "" : WidgetCatalog.Glass[picker.SelectedIndex - 1].Id;
                if (next[slot].Length > 0 && string.Equals(next[1 - slot], next[slot], StringComparison.OrdinalIgnoreCase)) next[1 - slot] = "";
                store.SetLockWidgets(next);
                UpdateWidgets();
            };
            page.Children.Add(Ui.Card(slot == 0 ? "" : "", slots[slot], slot == 0 ? "Sits under the clock." : "Sits under the top widget.", picker));
        }
        void UpdateWidgets()
        {
            var chosen = store.LockWidgets().Where(id => WidgetCatalog.FindGlass(id) is not null).ToArray();
            if (preview.Content is not null && chosen.SequenceEqual(shown)) return;
            shown = chosen;
            refreshing = true;
            for (int index = 0; index < pickers.Length; index++)
            {
                var kind = index < chosen.Length ? WidgetCatalog.FindGlass(chosen[index]) : null;
                pickers[index].SelectedIndex = kind is null ? 0 : WidgetCatalog.Glass.ToList().IndexOf(kind) + 1;
            }
            refreshing = false;
            preview.Content = LockPreview(chosen);
        }
        UpdateWidgets();
        Ui.OnSettingsChanged(page, store, UpdateWidgets);
        return page;
    }

    /// <summary>A sketch of the lock screen: the clock, the chosen widgets and the sign-in.</summary>
    private static FrameworkElement LockPreview(System.Collections.Generic.IReadOnlyList<string> widgets)
    {
        var screen = new Grid { Height = 250, CornerRadius = new CornerRadius(8), Background = Ui.Gradient("#FF3B5B7A", "#FF1C2B24"), Margin = new Thickness(0, 0, 0, 12) };
        screen.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 360, Height = 360, Fill = Ui.Solid("#3364A8C8"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(-80, 0, 0, -200) });
        var top = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        top.Children.Add(Center(Ui.Text(DateTime.Now.ToString("dddd d MMMM"), 10, "#E6FFFFFF", bold: true)));
        top.Children.Add(Center(Ui.Text(DateTime.Now.ToString("H:mm"), 40, "#E6FFFFFF", bold: true)));
        screen.Children.Add(top);
        var middle = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 5, Margin = new Thickness(0, 34, 0, 0) };
        foreach (var id in widgets)
        {
            if (WidgetCatalog.FindGlass(id) is not { } kind) continue;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            row.Children.Add(new FontIcon { Glyph = kind.Glyph, FontSize = 12, Foreground = Ui.Solid(kind.Accent) });
            row.Children.Add(Ui.Text(kind.Name, 10, "#E6FFFFFF", bold: true));
            middle.Children.Add(new Border { Width = 132, Height = 40, CornerRadius = new CornerRadius(9), Background = Ui.Solid("#38FFFFFF"), BorderBrush = Ui.Solid("#40FFFFFF"), BorderThickness = new Thickness(.6), Child = row });
        }
        screen.Children.Add(middle);
        var bottom = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 12), Spacing = 4 };
        bottom.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 22, Height = 22, Fill = Ui.Solid("#B3D0D6E0") });
        bottom.Children.Add(new Border { Width = 70, Height = 10, CornerRadius = new CornerRadius(5), Background = Ui.Solid("#40FFFFFF") });
        screen.Children.Add(bottom);
        return screen;

        static FrameworkElement Center(FrameworkElement element) { element.HorizontalAlignment = HorizontalAlignment.Center; return element; }
    }

    private static FrameworkElement StartupCard(App.Launch launch)
    {
        var mode = new ComboBox { MinWidth = 120, IsEnabled = !launch.Preview && launch.Midna is not null };
        mode.Items.Add("Off");
        mode.Items.Add("Standard");
        mode.Items.Add("Priority");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mode, "Start Midna when I sign in");

        var status = new InfoBar { IsClosable = false };
        var current = Startup.Mode.Off;
        if (mode.IsEnabled)
        {
            try
            {
                if (launch.Midna is { } installed) Startup.Repair(installed);
                current = Startup.Read();
            }
            catch (Exception error) when (Startup.IsRegistrationError(error))
            {
                mode.IsEnabled = false;
                ShowError("Could not read Windows startup settings", error);
            }
        }
        if (current == Startup.Mode.Legacy) mode.PlaceholderText = "Previous setup";
        mode.SelectedIndex = Index(current);
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedIndex < 0 || mode.SelectedIndex == Index(current) || launch.Midna is not { } executable) return;
            var selected = (Startup.Mode)mode.SelectedIndex;
            try
            {
                Startup.Set(selected, executable);
                current = selected;
                status.IsOpen = false;
            }
            catch (Exception error) when (Startup.IsRegistrationError(error))
            {
                mode.SelectedIndex = Index(current);
                ShowError("Could not change Windows startup settings", error);
            }
        };
        return Ui.Card("", "Start Midna when I sign in",
            "Standard uses Windows Startup Apps. Priority starts Midna at sign-in with above-normal process priority.", mode, status);

        static int Index(Startup.Mode value) => value == Startup.Mode.Legacy ? -1 : (int)value;

        void ShowError(string title, Exception error)
        {
            status.Severity = InfoBarSeverity.Error;
            status.Title = title;
            status.Message = error.Message;
            status.IsOpen = true;
        }
    }

    #endregion

    #region Dock

    internal static UIElement Dock(SettingsStore store, Window window)
    {
        var page = Ui.Page("Dock");
        page.Children.Add(Ui.Card("", "Automatically hide the dock", "Move the pointer to the bottom of the screen to reveal it.",
            Ui.SettingSwitch(page, store, "AutoHideDock", false)));
        page.Children.Add(Ui.Card("", "Magnify icons under the pointer", null,
            Ui.SettingSwitch(page, store, "Magnification", true)));
        page.Children.Add(Ui.Card("\uE896", "Show Downloads stack", "See recently modified files from your Downloads folder.",
            Ui.SettingSwitch(page, store, "ShowDownloadsStack", true)));

        page.Children.Add(Ui.Section("Apps kept in the dock"));
        var list = new StackPanel { Spacing = 0 };
        var noPins = new TextBlock { Text = "No apps are kept in the dock.", Margin = new Thickness(4) };
        var pinRows = new Dictionary<string, (JsonObject Node, UIElement View, Button Up, Button Down)>(StringComparer.OrdinalIgnoreCase);
        var groupRows = new Dictionary<string, (UIElement View, Action<JsonObject> Update)>(StringComparer.OrdinalIgnoreCase);
        var groupList = new StackPanel();
        var noGroups = Ui.Card("", "No groups yet", "Right-click the dock and select New group, then drag apps onto it. Apps in a group appear only inside it.", null);
        var add = Ui.Button("Add an app…", async () =>
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            if (await picker.PickSingleFileAsync() is not { } file) return;
            var pins = store.Array("Pins");
            string key = Path.GetFileNameWithoutExtension(file.Path).ToLowerInvariant();
            if (pins.OfType<JsonObject>().Any(pin => string.Equals(SettingsStore.Text(pin, "AppKey"), key, StringComparison.OrdinalIgnoreCase))) return;
            string name = FileVersionInfo.GetVersionInfo(file.Path).FileDescription?.Trim() is { Length: > 0 } description ? description : Path.GetFileNameWithoutExtension(file.Path);
            pins.Add(new JsonObject { ["Name"] = name, ["Target"] = file.Path, ["AppKey"] = key, ["Glyph"] = "", ["Color"] = "#587596" });
            store.Save();
            UpdateLists();
        }, accent: true, glyph: "");
        add.Margin = new Thickness(0, 10, 0, 0);
        page.Children.Add(Ui.Frame(list, new Thickness(8, 6, 8, 6)));
        page.Children.Add(add);

        page.Children.Add(Ui.Section("Groups"));
        page.Children.Add(groupList);
        UpdateLists();
        Ui.OnSettingsChanged(page, store, UpdateLists);

        void UpdateLists()
        {
            var pins = store.Array("Pins");
            var pinViews = new List<UIElement>();
            var pinIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int position = 0; position < pins.Count; position++)
            {
                if (pins[position] is not JsonObject pin || SettingsStore.Text(pin, "AppKey") is not { } key || !pinIds.Add(key)) continue;
                if (!pinRows.TryGetValue(key, out var item) || !JsonNode.DeepEquals(item.Node, pin))
                {
                    var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
                    var up = Ui.IconButton("", "Move up", () => MovePin(key, -1));
                    var down = Ui.IconButton("", "Move down", () => MovePin(key, 1));
                    actions.Children.Add(up);
                    actions.Children.Add(down);
                    actions.Children.Add(Ui.IconButton("", "Remove from the dock", () =>
                    {
                        var currentPins = store.Array("Pins");
                        var currentPin = Find(currentPins, "AppKey", key);
                        if (currentPin is null) return;
                        currentPins.Remove(currentPin);
                        RemoveDockOrderItem(store, "app:" + key);
                        store.Save();
                        UpdateLists();
                    }));
                    pinRows[key] = item = ((JsonObject)pin.DeepClone(), AppRow(pin, actions), up, down);
                }
                item.Up.IsEnabled = position > 0;
                item.Down.IsEnabled = position < pins.Count - 1;
                pinViews.Add(item.View);
            }
            SyncRows(list.Children, pinViews.Count == 0 ? [noPins] : pinViews);
            foreach (var key in pinRows.Keys.Where(key => !pinIds.Contains(key)).ToArray()) pinRows.Remove(key);

            var groups = store.Array("Groups");
            var groupViews = new List<UIElement>();
            var groupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups.OfType<JsonObject>())
            {
                if (SettingsStore.Text(group, "Id") is not { } key || !groupIds.Add(key)) continue;
                if (!groupRows.TryGetValue(key, out var item)) groupRows[key] = item = GroupRow(key, group);
                item.Update(group);
                groupViews.Add(item.View);
            }
            SyncRows(groupList.Children, groupViews.Count == 0 ? [noGroups] : groupViews);
            foreach (var key in groupRows.Keys.Where(key => !groupIds.Contains(key)).ToArray()) groupRows.Remove(key);
        }

        static JsonObject? Find(JsonArray list, string key, string value) =>
            list.OfType<JsonObject>().FirstOrDefault(item => string.Equals(SettingsStore.Text(item, key), value, StringComparison.OrdinalIgnoreCase));

        void MovePin(string key, int offset)
        {
            var pins = store.Array("Pins");
            if (Find(pins, "AppKey", key) is not { } pin) return;
            Move(store, pins, pins.IndexOf(pin), offset);
            UpdateLists();
        }

        (UIElement, Action<JsonObject>) GroupRow(string id, JsonObject initial)
        {
            string saved = SettingsStore.Text(initial, "Name") ?? "Apps";
            var name = new TextBox { Text = saved, MinWidth = 200, MaxWidth = 280 };
            name.LostFocus += (_, _) =>
            {
                string text = name.Text.Trim();
                if (text.Length == 0 || text == saved || Find(store.Array("Groups"), "Id", id) is not { } group) return;
                group["Name"] = saved = text;
                store.Save();
            };
            var delete = Ui.Button("Delete group", () =>
            {
                var groups = store.Array("Groups");
                if (Find(groups, "Id", id) is not { } group) return;
                var pins = store.Array("Pins");
                if (group["Apps"] is JsonArray members)
                {
                    foreach (var app in members.OfType<JsonObject>().ToArray())
                    {
                        members.Remove(app);
                        if (!pins.OfType<JsonObject>().Any(pin => SettingsStore.Text(pin, "AppKey") == SettingsStore.Text(app, "AppKey"))) pins.Add(app);
                    }
                }
                groups.Remove(group);
                RemoveDockOrderItem(store, "group:" + id);
                store.Save();
                UpdateLists();
            }, glyph: "");
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(name);
            header.Children.Add(delete);
            var body = new StackPanel { Spacing = 8 };
            var count = new TextBlock { Foreground = Ui.Resource("TextFillColorSecondaryBrush") };
            body.Children.Add(count);
            var memberList = new StackPanel();
            body.Children.Add(memberList);
            JsonArray? shownMembers = null;
            return (Ui.Card("", "Dock group", null, header, body), group =>
            {
                string current = SettingsStore.Text(group, "Name") ?? "Apps";
                if (name.Text == saved) name.Text = current;
                saved = current;
                var members = group["Apps"] as JsonArray ?? [];
                if (JsonNode.DeepEquals(shownMembers, members)) return;
                shownMembers = (JsonArray)members.DeepClone();
                count.Text = $"{members.Count} app{(members.Count == 1 ? "" : "s")}";
                memberList.Children.Clear();
                foreach (var app in members.OfType<JsonObject>())
                {
                    string? appKey = SettingsStore.Text(app, "AppKey");
                    memberList.Children.Add(AppRow(app, Ui.IconButton("", "Remove from the group", () =>
                    {
                        if (appKey is null || Find(store.Array("Groups"), "Id", id)?["Apps"] is not JsonArray currentMembers ||
                            Find(currentMembers, "AppKey", appKey) is not { } currentApp) return;
                        currentMembers.Remove(currentApp);
                        store.Save();
                        UpdateLists();
                    })));
                }
            });
        }
        return page;
    }

    private static Grid AppRow(JsonObject app, UIElement actions)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 4, 2, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bool files = SettingsStore.Text(app, "AppKey") == "explorer";
        var tile = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(7),
            Background = files ? Ui.Gradient("#FF6FB6FF", "#FF2F7BF6", false) : Ui.Gradient(Lighter(SettingsStore.Text(app, "Color") ?? "#587596"), SettingsStore.Text(app, "Color") ?? "#587596", false),
            Child = new FontIcon { Glyph = SettingsStore.Text(app, "Glyph") ?? "", FontSize = 15, Foreground = Ui.Solid("#FFFFFFFF") }
        };
        row.Children.Add(tile);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = SettingsStore.Text(app, "Name") ?? "App", Style = Ui.Style("BodyTextBlockStyle") });
        words.Children.Add(new TextBlock
        {
            Text = SettingsStore.Text(app, "Target") ?? "", Style = Ui.Style("CaptionTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        Grid.SetColumn((FrameworkElement)actions, 2);
        row.Children.Add(actions);
        return row;
    }

    private static string Lighter(string hex)
    {
        var color = Ui.Hex(hex);
        byte Lift(byte value) => (byte)(value + (255 - value) * .25);
        return $"#FF{Lift(color.R):X2}{Lift(color.G):X2}{Lift(color.B):X2}";
    }

    private static void Move(SettingsStore store, JsonArray list, int index, int offset)
    {
        int target = index + offset;
        if (target < 0 || target >= list.Count) return;
        var item = list[index];
        list.RemoveAt(index);
        list.Insert(target, item);
        var order = store.Array("DockOrder");
        if (order.Count > 0)
        {
            var keys = list.OfType<JsonObject>().Select(pin => "app:" + SettingsStore.Text(pin, "AppKey")).ToArray();
            var pinned = keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            int next = 0;
            for (int slot = 0; slot < order.Count; slot++)
                if (order[slot] is JsonValue value && value.TryGetValue<string>(out var id) && pinned.Contains(id))
                    order[slot] = keys[next++];
            foreach (var key in keys.Skip(next)) order.Add(key);
        }
        store.Save();
    }

    private static void RemoveDockOrderItem(SettingsStore store, string id)
    {
        var order = store.Array("DockOrder");
        for (int index = order.Count - 1; index >= 0; index--)
            if (order[index] is JsonValue value && value.TryGetValue<string>(out var key) && id.Equals(key, StringComparison.OrdinalIgnoreCase))
                order.RemoveAt(index);
    }

    #endregion

    #region Widgets

    internal static UIElement Widgets(SettingsStore store, Window window)
    {
        var page = Ui.Page("Widgets");
        page.Children.Add(Ui.Section("On the desktop"));
        var desktop = new StackPanel();
        var emptyDesktop = new TextBlock { Text = "Add a widget to the desktop from the gallery.", Margin = new Thickness(6) };
        desktop.Children.Add(emptyDesktop);
        page.Children.Add(Ui.Frame(desktop, new Thickness(8, 6, 8, 6)));

        page.Children.Add(Ui.Section("In your dock"));
        var dock = new StackPanel();
        var emptyDock = new TextBlock { Text = "Add a widget from the gallery.", Margin = new Thickness(6) };
        dock.Children.Add(emptyDock);
        page.Children.Add(Ui.Frame(dock, new Thickness(8, 6, 8, 6)));

        page.Children.Add(Ui.Section("Gallery"));
        var editorError = new InfoBar { Severity = InfoBarSeverity.Error, Title = "Couldn’t open widget definitions" };
        page.Children.Add(Ui.Button("Edit widget definitions…", () =>
        {
            try
            {
                var folder = Path.GetDirectoryName(store.Path) ?? AppContext.BaseDirectory;
                var target = Path.Combine(folder, WidgetCatalog.FileName);
                if (!File.Exists(target))
                {
                    var example = Path.Combine(folder, WidgetCatalog.ExampleFileName);
                    if (File.Exists(example)) File.Copy(example, target);
                    else File.WriteAllText(target, "[]");
                }
                var editor = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
                editor.ArgumentList.Add(target);
                using var process = Process.Start(editor);
                editorError.IsOpen = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                editorError.Message = error.Message;
                editorError.IsOpen = true;
            }
        }, glyph: "\uE70F"));
        page.Children.Add(editorError);
        var cards = new ObservableCollection<UIElement>();
        page.Children.Add(new ItemsRepeater
        {
            Layout = new UniformGridLayout { MinItemWidth = 300, MinItemHeight = 300, MinColumnSpacing = 12, MinRowSpacing = 12, ItemsStretch = UniformGridLayoutItemsStretch.Fill },
            ItemsSource = cards
        });

        var desktopRows = new Dictionary<WidgetKind, (UIElement View, Action<bool> Update)>();
        var dockRows = new Dictionary<WidgetKind, (UIElement View, Action<int, int, bool> Update)>();
        var galleryCards = new Dictionary<WidgetKind, (UIElement View, Action<bool> Update)>();
        void UpdateWidgets()
        {
            var placed = store.Widgets();
            // The gallery handles discovery; these sections list only placed widgets, one row each.
            var desktopViews = new List<UIElement> { emptyDesktop };
            foreach (var kind in WidgetCatalog.Desktop)
            {
                if (!store.OnDesktop(kind.Id)) continue;
                if (!desktopRows.TryGetValue(kind, out var item))
                    desktopRows[kind] = item = DesktopRow(kind);
                item.Update(true);
                desktopViews.Add(item.View);
            }
            emptyDesktop.Visibility = desktopViews.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
            SyncRows(desktop.Children, desktopViews);
            foreach (var kind in desktopRows.Keys.Where(kind => !desktopViews.Contains(desktopRows[kind].View)).ToArray()) desktopRows.Remove(kind);

            var dockViews = new List<UIElement> { emptyDock };
            for (int index = 0; index < placed.Count; index++)
            {
                var (id, compact) = placed[index];
                if (WidgetCatalog.Find(id) is not { } kind) continue;
                if (!dockRows.TryGetValue(kind, out var item))
                    dockRows[kind] = item = DockRow(kind);
                item.Update(index, placed.Count, compact);
                dockViews.Add(item.View);
            }
            emptyDock.Visibility = dockViews.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
            SyncRows(dock.Children, dockViews);
            foreach (var kind in dockRows.Keys.Where(kind => !dockViews.Contains(dockRows[kind].View)).ToArray()) dockRows.Remove(kind);

            var installed = placed.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var activeCards = new List<UIElement>();
            foreach (var kind in WidgetCatalog.All)
            {
                if (!galleryCards.TryGetValue(kind, out var item))
                    galleryCards[kind] = item = WidgetCard(store, kind, UpdateWidgets);
                item.Update(installed.Contains(kind.Id));
                activeCards.Add(item.View);
            }
            for (int index = cards.Count - 1; index >= 0; index--)
                if (!activeCards.Contains(cards[index])) cards.RemoveAt(index);
            for (int index = 0; index < activeCards.Count; index++)
            {
                int oldIndex = cards.IndexOf(activeCards[index]);
                if (oldIndex < 0) cards.Insert(index, activeCards[index]);
                else if (oldIndex != index) cards.Move(oldIndex, index);
            }
            foreach (var kind in galleryCards.Keys.Except(WidgetCatalog.All).ToArray()) galleryCards.Remove(kind);
        }

        (UIElement, Action<bool>) DesktopRow(WidgetKind kind)
        {
            var customize = WidgetEditor.Button(store, window, kind, desktop: true);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            actions.Children.Add(customize);
            actions.Children.Add(Ui.IconButton("", "Remove from the desktop", () => { store.SetOnDesktop(kind.Id, false); UpdateWidgets(); }));
            var row = WidgetRow(kind, actions, out var description);
            return (row, _ => description.Text = kind.Description);
        }

        (UIElement, Action<int, int, bool>) DockRow(WidgetKind kind)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            var customize = WidgetEditor.Button(store, window, kind, desktop: false);
            var compact = new CheckBox { Content = "Compact", MinWidth = 0 };
            compact.Click += (_, _) => { store.SetCompact(kind.Id, compact.IsChecked == true); UpdateWidgets(); };
            Button? left = null, right = null;
            // Reordering re-inserts the row; keep focus on the arrow that was used so the user stays on this row.
            void Move(int direction)
            {
                store.MoveWidget(kind.Id, direction);
                UpdateWidgets();
                var keep = direction < 0 ? left! : right!;
                (keep.IsEnabled ? keep : direction < 0 ? right! : left!).Focus(FocusState.Programmatic);
            }
            left = Ui.IconButton("", "Move left in the dock", () => Move(-1));
            right = Ui.IconButton("", "Move right in the dock", () => Move(1));
            actions.Children.Add(compact);
            actions.Children.Add(customize);
            actions.Children.Add(left);
            actions.Children.Add(right);
            actions.Children.Add(Ui.IconButton("", "Remove from the dock", () => { store.SetWidget(kind.Id, false); UpdateWidgets(); }));
            var row = WidgetRow(kind, actions, out var description);
            UIElement view = row;
            CheckBox? hideIsland = null;
            if (kind.Id == "onbun")
            {
                hideIsland = new CheckBox { Content = "Hide Onbun’s floating island", Margin = new Thickness(6, 0, 0, 4) };
                hideIsland.Click += (_, _) => store.SetBool("HideOnbunIsland", hideIsland.IsChecked == true);
                var panel = new StackPanel();
                panel.Children.Add(row);
                panel.Children.Add(hideIsland);
                view = panel;
            }
            return (view, (index, count, isCompact) =>
            {
                if (hideIsland is not null) hideIsland.IsChecked = store.Bool("HideOnbunIsland", true);
                left.IsEnabled = index > 0;
                right.IsEnabled = index < count - 1;
                compact.IsChecked = isCompact;
                description.Text = isCompact ? "Compact" : "Full size";
            });
        }

        UpdateWidgets();
        Ui.OnSettingsChanged(page, store, UpdateWidgets);
        return page;
    }

    private static void SyncRows(UIElementCollection children, IReadOnlyList<UIElement> desired)
    {
        for (int index = children.Count - 1; index >= 0; index--)
            if (!desired.Contains(children[index])) children.RemoveAt(index);
        for (int index = 0; index < desired.Count; index++)
        {
            if (index < children.Count && children[index] == desired[index]) continue;
            children.Remove(desired[index]);
            children.Insert(index, desired[index]);
        }
    }

    private static Grid WidgetRow(WidgetKind kind, StackPanel actions, out TextBlock description)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 4, 2, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(WidgetGallery.Icon(kind, 32));
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = kind.Name, Style = Ui.Style("BodyTextBlockStyle") });
        description = new TextBlock { Style = Ui.Style("CaptionTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        words.Children.Add(description);
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        actions.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return row;
    }

    private static (UIElement View, Action<bool> Update) WidgetCard(SettingsStore store, WidgetKind kind, Action update)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(WidgetGallery.Preview(kind, compact: false));
        stack.Children.Add(new TextBlock { Text = kind.Name, Style = Ui.Style("SubtitleTextBlockStyle"), FontSize = 18, Margin = new Thickness(4, 4, 4, 0) });
        stack.Children.Add(new TextBlock
        {
            Text = kind.Description, Style = Ui.Style("BodyTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 0), Height = 46
        });
        var add = new Button { Style = Ui.Style("AccentButtonStyle") };
        add.Click += (_, _) => { store.SetWidget(kind.Id, true); update(); };
        var placements = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        placements.Children.Add(add);
        Button? addDesktop = null;
        if (WidgetCatalog.Desktop.Contains(kind))
        {
            addDesktop = new Button();
            addDesktop.Click += (_, _) => { store.SetOnDesktop(kind.Id, true); update(); };
            placements.Children.Add(addDesktop);
        }
        stack.Children.Add(placements);
        return (Ui.Frame(stack, new Thickness(8, 8, 8, 12)), installed =>
        {
            add.Content = installed ? "In the dock" : "Add to dock";
            add.IsEnabled = !installed;
            if (addDesktop is not null)
            {
                bool shown = store.OnDesktop(kind.Id);
                addDesktop.Content = shown ? "On the desktop" : "Add to desktop";
                addDesktop.IsEnabled = !shown;
            }
        });
    }

    #endregion

    #region Overlay apps

    internal static UIElement Overlays(SettingsStore store)
    {
        var page = Ui.Page("Overlay apps", "Overlay apps stay above the menu bar and the dock and outside the window arrangement. They don't appear in the dock.");
        var list = new StackPanel();
        var frame = Ui.Frame(list, new Thickness(8, 6, 8, 6));
        page.Children.Add(frame);
        var rows = new Dictionary<string, UIElement>(StringComparer.OrdinalIgnoreCase);
        void UpdateList()
        {
            var keys = store.Array("OverlayApps").OfType<JsonValue>()
                .Select(item => item.TryGetValue<string>(out string? key) ? key : null)
                .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (string key in keys)
            {
                if (rows.ContainsKey(key)) continue;
                var row = new Grid { Padding = new Thickness(10, 4, 2, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = key + ".exe", VerticalAlignment = VerticalAlignment.Center });
                var remove = Ui.IconButton("", $"Remove {key}", () =>
                {
                    var apps = store.Array("OverlayApps");
                    var item = apps.OfType<JsonValue>().FirstOrDefault(node =>
                        node.TryGetValue<string>(out var value) && string.Equals(value, key, StringComparison.OrdinalIgnoreCase));
                    if (item is null) return;
                    apps.Remove(item);
                    store.Save();
                    UpdateList();
                });
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);
                rows.Add(key, row);
            }
            SyncRows(list.Children, keys.Select(key => rows[key]).ToArray());
            frame.Visibility = keys.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (string key in rows.Keys.Except(keys, StringComparer.OrdinalIgnoreCase).ToArray()) rows.Remove(key);
        }
        UpdateList();
        Ui.OnSettingsChanged(page, store, UpdateList);
        var input = new TextBox { PlaceholderText = "Executable name, such as onbun.exe", MinWidth = 280 };
        void Add()
        {
            var apps = store.Array("OverlayApps");
            string value = input.Text.Trim().Trim('"');
            string key = (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(value) : value).ToLowerInvariant();
            if (key.Length == 0 || key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || apps.Any(item => item?.GetValue<string>() == key)) return;
            apps.Add(key);
            store.Save();
            input.Text = "";
            UpdateList();
        }
        input.KeyDown += (_, args) => { if (args.Key == Windows.System.VirtualKey.Enter) Add(); };
        var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row2.Children.Add(input);
        row2.Children.Add(Ui.Button("Add", Add, accent: true));
        page.Children.Add(Ui.Card("", "Add an overlay app", null, row2));
        return page;
    }

    #endregion

    #region About

    internal static UIElement About(SettingsStore store, App.Launch launch, Window window)
    {
        var page = Ui.Page("About Midna");
        string version = launch.Midna is { } path && File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).ProductVersion?.Split('+')[0] ?? "" : "";
        page.Children.Add(Ui.Card("", "Midna", $"A macOS-style menu bar and dock for Windows{(version.Length > 0 ? " · version " + version : "")}", null));
        page.Children.Add(Ui.Card("", "Settings file", store.Path,
            Ui.Button("Show in Files", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{store.Path}\"") { UseShellExecute = true }))));
        page.Children.Add(Ui.Card("", "Quit Midna", "Restores the Windows taskbar until you open Midna again.",
            Ui.Button("Quit", () =>
            {
                using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Quit");
                quit.Set();
            })));
        AddBackup(page, store, launch, window);
        return page;
    }

    private static void AddBackup(StackPanel page, SettingsStore store, App.Launch launch, Window window)
    {
        string folder = Path.GetDirectoryName(store.Path)!;
        nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var status = new InfoBar { IsClosable = true };
        page.Children.Add(Ui.Section("Backup"));
        page.Children.Add(status);
        void Report(InfoBarSeverity severity, string message)
        {
            status.Severity = severity;
            status.Message = message;
            status.IsOpen = true;
        }

        page.Children.Add(Ui.Card("\uE8F1", "Back up Midna",
            "Saves your dock, widgets, menu bar and feature settings, Rupee’s routines, history and notes, and Search’s configuration, scripts " +
            "and positions to one file. Clipboard pins stay on this PC.",
            Ui.Button("Back up…", async () =>
            {
                var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = $"Midna backup {DateTime.Now:yyyy-MM-dd}" };
                picker.FileTypeChoices.Add("Midna backup", [".zip"]);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
                if (await picker.PickSaveFileAsync() is not { } file) return;
                try
                {
                    int count = await System.Threading.Tasks.Task.Run(() => MidnaBackup.Create(folder, file.Path));
                    Report(InfoBarSeverity.Success, $"Saved {count} files to {file.Path}.");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Report(InfoBarSeverity.Error, "Midna couldn’t write the backup: " + error.Message);
                }
            })));

        page.Children.Add(Ui.Card("\uE777", "Restore a backup",
            "Midna closes, replaces its settings, routines, notes and Search configuration with the backup’s, then starts again. " +
            "Your current setup is saved first in %LOCALAPPDATA%\\Midna\\Backups.",
            Ui.Button("Restore…", async () =>
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add(".zip");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
                if (await picker.PickSingleFileAsync() is not { } file) return;
                try { MidnaBackup.Inspect(file.Path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Report(InfoBarSeverity.Error, error is InvalidDataException ? "This file isn’t a Midna backup." : "Midna couldn’t open the backup: " + error.Message);
                    return;
                }
                var confirm = new ContentDialog
                {
                    Title = "Restore this backup?", XamlRoot = page.XamlRoot,
                    Content = $"Midna will close and restart with the settings, routines, notes and Search configuration from {file.Name}.",
                    PrimaryButtonText = "Restore", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
                };
                if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
                Report(InfoBarSeverity.Informational, "Restoring…");
                try
                {
                    int count = await System.Threading.Tasks.Task.Run(() =>
                    {
                        Directory.CreateDirectory(MidnaBackup.SafetyFolder);
                        MidnaBackup.Create(folder, Path.Combine(MidnaBackup.SafetyFolder, $"Before restore {DateTime.Now:yyyy-MM-dd HHmmss}.zip"));
                        bool restart = StopMidna(launch.Midna);
                        int restored = MidnaBackup.Restore(file.Path, folder);
                        if (restart && launch.Midna is { } midna && File.Exists(midna))
                        {
                            var start = new ProcessStartInfo(midna) { UseShellExecute = false, WorkingDirectory = folder };
                            if (launch.Preview) start.ArgumentList.Add("--preview");
                            using var process = Process.Start(start);
                        }
                        return restored;
                    });
                    Report(InfoBarSeverity.Success, $"Restored {count} files.");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                    or System.ComponentModel.Win32Exception)
                {
                    Report(InfoBarSeverity.Error, "The restore didn’t finish: " + error.Message + " Your previous setup is in %LOCALAPPDATA%\\Midna\\Backups.");
                }
            })));

        var daily = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Ui.Style("CaptionTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush") };
        var choose = Ui.Button("Choose folder…", async () =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
            if (await picker.PickSingleFolderAsync() is { } chosen) store.SetText("BackupFolder", chosen.Path);
        });
        var off = Ui.Button("Turn off", () => store.SetText("BackupFolder", ""));
        void ShowDaily()
        {
            string target = store.Text("BackupFolder") ?? "";
            daily.Text = target.Length == 0 ? "Off" : target;
            off.Visibility = target.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowDaily();
        Ui.OnSettingsChanged(daily, store, ShowDaily);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(choose);
        buttons.Children.Add(off);
        page.Children.Add(Ui.Card("\uE895", "Daily backups",
            "While Midna runs, it saves a backup to this folder once a day and keeps the last seven. Pick a OneDrive folder to keep " +
            "them in sync with your other PCs, then restore one there.", buttons, daily));
    }

    /// <summary>Asks Midna to quit and waits for it; true if it was running.</summary>
    private static bool StopMidna(string? midna)
    {
        string name = Path.GetFileNameWithoutExtension(midna ?? "Midna.exe");
        var running = Process.GetProcessesByName(name);
        try
        {
            if (running.Length == 0) return false;
            using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Quit")) quit.Set();
            foreach (var process in running)
                if (!process.WaitForExit(15_000)) throw new IOException("Midna didn’t close.");
            return true;
        }
        finally { foreach (var process in running) process.Dispose(); }
    }

    #endregion
}
