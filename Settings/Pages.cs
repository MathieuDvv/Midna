using System;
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
            Ui.Switch(store.Bool("HideNativeTaskbar", true) && !launch.Preview, value => store.SetBool("HideNativeTaskbar", value), !launch.Preview)));
        page.Children.Add(Ui.Card("", "Open the Midna menu with the Windows key",
            "Tap the Windows key to open the Midna menu. Windows-key shortcuts keep working.",
            Ui.Switch(store.Bool("WindowsKeyOpensMenu", true), value => store.SetBool("WindowsKeyOpensMenu", value), !launch.Preview)));
        page.Children.Add(StartupCard(launch));
        page.Children.Add(Ui.Section("File previews"));
        page.Children.Add(Ui.Card("\uE8A5", "Hold a key to preview files",
            "Hold the preview key on a selected file in File Explorer. Release it to close the preview.",
            Ui.Switch(store.Bool("HoldFilePreview", true), value => store.SetBool("HoldFilePreview", value), !launch.Preview)));
        var previewKey = new ComboBox { MinWidth = 120, IsEnabled = !launch.Preview };
        int[] previewKeys = [0x20, 0x76, 0x77];
        foreach (string option in new[] { "Space", "F7", "F8" }) previewKey.Items.Add(option);
        previewKey.SelectedIndex = Math.Max(0, Array.IndexOf(previewKeys, store.Int("FilePreviewKey", 0x20)));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(previewKey, "File preview key");
        previewKey.SelectionChanged += (_, _) =>
        {
            if (previewKey.SelectedIndex >= 0) store.SetInt("FilePreviewKey", previewKeys[previewKey.SelectedIndex]);
        };
        page.Children.Add(Ui.Card("\uE765", "File preview key", null, previewKey));

        page.Children.Add(Ui.Section("Appearance"));
        var font = new ComboBox { MinWidth = 120 };
        font.Items.Add("Inter");
        font.Items.Add("Geist Sans");
        font.SelectedIndex = store.Bool("UseGeistSans", false) ? 1 : 0;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(font, "Interface font");
        font.SelectionChanged += (_, _) => store.SetBool("UseGeistSans", font.SelectedIndex == 1);
        page.Children.Add(Ui.Card("\uE8D2", "Interface font", "Reload Midna and reopen Settings to apply.", font));
        var menuBarColor = new ComboBox { MinWidth = 120 };
        foreach (string option in new[] { "Automatic", "White", "Black" }) menuBarColor.Items.Add(option);
        int preferredColor = store.Int("MenuBarTextColor", 0);
        menuBarColor.SelectedIndex = preferredColor is 1 or 2 ? preferredColor : 0;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menuBarColor, "Menu bar text color");
        menuBarColor.SelectionChanged += (_, _) =>
        {
            if (menuBarColor.SelectedIndex >= 0) store.SetInt("MenuBarTextColor", menuBarColor.SelectedIndex);
        };
        page.Children.Add(Ui.Card("\uE790", "Menu bar text color",
            "Choose a color or let each side of the bar adapt to the wallpaper.", menuBarColor));
        page.Children.Add(Ui.Card("\uE95E", "Compact menu bar", "Use less vertical space on every display.",
            Ui.Switch(store.Bool("CompactMenuBar", false), value => store.SetBool("CompactMenuBar", value))));
        page.Children.Add(Ui.Card("", "Acrylic tint opacity",
            "Adjust the dock’s accent tint and the frosting on widgets while Midna is running.",
            TransparencySlider(store)));
        return page;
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
        slider.ValueChanged += (_, _) =>
        {
            sample.TintOpacity = slider.Value / 100;
            if (!pending.IsRunning) pending.Start();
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
        var chosen = store.LockWidgets().Where(id => WidgetCatalog.FindGlass(id) is not null).ToList();
        page.Children.Add(LockPreview(chosen));
        page.Children.Add(Ui.Card("", "Use the Midna lock screen", "When off, Lock Screen in the Midna menu opens the Windows lock screen.",
            Ui.Switch(store.Bool("WinOSLockScreen", true), value => { store.SetBool("WinOSLockScreen", value); Refresh(store); })));
        page.Children.Add(Ui.Card("", "Open it with Win+L",
            "Windows handles Win+L itself, so Midna turns the Windows lock off while it runs (Lock also leaves the Ctrl+Alt+Del screen). It comes back when you turn this off or quit Midna. If Midna stops unexpectedly, run Midna.exe --restore-taskbar.",
            Ui.Switch(store.Bool("ReplaceWindowsLock", false), value => store.SetBool("ReplaceWindowsLock", value), store.Bool("WinOSLockScreen", true))));
        page.Children.Add(Ui.Card("", "Try it", "Locks your PC now. Enter your Windows password or use Windows Hello to come back.",
            Ui.Button("Lock now", () =>
            {
                using var request = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WinOS.Lock");
                request.Set();
            }, glyph: "")));

        page.Children.Add(Ui.Section("Widgets"));
        string[] slots = ["Top widget", "Bottom widget"];
        for (int slot = 0; slot < 2; slot++)
        {
            int position = slot;
            var picker = new ComboBox { MinWidth = 200 };
            picker.Items.Add("None");
            foreach (var kind in WidgetCatalog.Glass) picker.Items.Add(kind.Name);
            var current = position < chosen.Count ? WidgetCatalog.FindGlass(chosen[position]) : null;
            picker.SelectedIndex = current is null ? 0 : WidgetCatalog.Glass.ToList().IndexOf(current) + 1;
            picker.SelectionChanged += (_, _) =>
            {
                var next = chosen.ToList();
                while (next.Count < 2) next.Add("");
                next[position] = picker.SelectedIndex <= 0 ? "" : WidgetCatalog.Glass[picker.SelectedIndex - 1].Id;
                // A widget appears once: picking it for this slot takes it out of the other one.
                if (next[position].Length > 0 && string.Equals(next[1 - position], next[position], StringComparison.OrdinalIgnoreCase)) next[1 - position] = "";
                store.SetLockWidgets(next);
                Refresh(store);
            };
            page.Children.Add(Ui.Card(slot == 0 ? "" : "", slots[slot], slot == 0 ? "Sits under the clock." : "Sits under the top widget.", picker));
        }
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
            try { current = Startup.Read(); }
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
            Ui.Switch(store.Bool("AutoHideDock", false), value => store.SetBool("AutoHideDock", value))));
        page.Children.Add(Ui.Card("", "Magnify icons under the pointer", null,
            Ui.Switch(store.Bool("Magnification", true), value => store.SetBool("Magnification", value))));
        page.Children.Add(Ui.Card("\uE896", "Show Downloads stack", "See recently modified files from your Downloads folder.",
            Ui.Switch(store.Bool("ShowDownloadsStack", true), value => store.SetBool("ShowDownloadsStack", value))));

        page.Children.Add(Ui.Section("Apps kept in the dock"));
        var pins = store.Array("Pins");
        var list = new StackPanel { Spacing = 0 };
        for (int index = 0; index < pins.Count; index++)
        {
            if (pins[index] is not JsonObject pin) continue;
            int position = index;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            actions.Children.Add(Ui.IconButton("", "Move up", () => Move(store, pins, position, -1), position > 0));
            actions.Children.Add(Ui.IconButton("", "Move down", () => Move(store, pins, position, 1), position < pins.Count - 1));
            actions.Children.Add(Ui.IconButton("", "Remove from the dock", () =>
            {
                pins.Remove(pin);
                RemoveDockOrderItem(store, "app:" + SettingsStore.Text(pin, "AppKey"));
                store.Save();
                Refresh(store);
            }));
            list.Children.Add(AppRow(pin, actions));
        }
        var add = Ui.Button("Add an app…", async () =>
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            if (await picker.PickSingleFileAsync() is not { } file) return;
            string key = Path.GetFileNameWithoutExtension(file.Path).ToLowerInvariant();
            if (pins.OfType<JsonObject>().Any(pin => string.Equals(SettingsStore.Text(pin, "AppKey"), key, StringComparison.OrdinalIgnoreCase))) return;
            string name = FileVersionInfo.GetVersionInfo(file.Path).FileDescription?.Trim() is { Length: > 0 } description ? description : Path.GetFileNameWithoutExtension(file.Path);
            pins.Add(new JsonObject { ["Name"] = name, ["Target"] = file.Path, ["AppKey"] = key, ["Glyph"] = "", ["Color"] = "#587596" });
            store.Save();
            Refresh(store);
        }, accent: true, glyph: "");
        add.Margin = new Thickness(0, 10, 0, 0);
        page.Children.Add(Ui.Frame(list.Children.Count == 0 ? new TextBlock { Text = "No apps are kept in the dock.", Margin = new Thickness(4) } : list, new Thickness(8, 6, 8, 6)));
        page.Children.Add(add);

        page.Children.Add(Ui.Section("Groups"));
        var groups = store.Array("Groups");
        if (groups.Count == 0)
            page.Children.Add(Ui.Card("", "No groups yet", "Right-click the dock and select New group, then drag apps onto it. Apps in a group appear only inside it.", null));
        foreach (var group in groups.OfType<JsonObject>().ToArray())
        {
            var name = new TextBox { Text = SettingsStore.Text(group, "Name") ?? "Apps", MinWidth = 200, MaxWidth = 280 };
            name.LostFocus += (_, _) =>
            {
                var text = name.Text.Trim();
                if (text.Length == 0 || text == SettingsStore.Text(group, "Name")) return;
                group["Name"] = text;
                store.Save();
            };
            var members = group["Apps"] as JsonArray ?? [];
            var body = new StackPanel();
            foreach (var app in members.OfType<JsonObject>().ToArray())
                body.Children.Add(AppRow(app, Ui.IconButton("", "Remove from the group", () => { members.Remove(app); store.Save(); Refresh(store); })));
            var delete = Ui.Button("Delete group", () =>
            {
                // The group's apps go back to the dock rather than disappearing.
                foreach (var app in members.OfType<JsonObject>().ToArray())
                {
                    members.Remove(app);
                    if (!pins.OfType<JsonObject>().Any(pin => SettingsStore.Text(pin, "AppKey") == SettingsStore.Text(app, "AppKey"))) pins.Add(app);
                }
                groups.Remove(group);
                RemoveDockOrderItem(store, "group:" + SettingsStore.Text(group, "Id"));
                store.Save();
                Refresh(store);
            }, glyph: "");
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(name);
            header.Children.Add(delete);
            page.Children.Add(Ui.Card("", $"{members.Count} app{(members.Count == 1 ? "" : "s")}", "Apps in this group appear only inside it.", header,
                members.Count > 0 ? body : null));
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
        Refresh(store);
    }

    private static void RemoveDockOrderItem(SettingsStore store, string id)
    {
        var order = store.Array("DockOrder");
        for (int index = order.Count - 1; index >= 0; index--)
            if (order[index] is JsonValue value && value.TryGetValue<string>(out var key) && id.Equals(key, StringComparison.OrdinalIgnoreCase))
                order.RemoveAt(index);
    }

    /// <summary>Redraws the open page after a change this app made itself (the file watcher ignores those).</summary>
    private static void Refresh(SettingsStore store) => Refreshed?.Invoke();

    internal static event Action? Refreshed;

    #endregion

    #region Widgets

    internal static UIElement Widgets(SettingsStore store)
    {
        var page = Ui.Page("Widgets", "Add widgets to the dock or desktop, then choose Customize to change their layout or what they show.");
        var placed = store.Widgets();

        page.Children.Add(Ui.Section("On the desktop"));
        var desktop = new StackPanel();
        foreach (var kind in WidgetCatalog.Desktop)
        {
            bool shown = store.OnDesktop(kind.Id);
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 4, 2, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(WidgetGallery.Icon(kind, 32));
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = kind.Name, Style = Ui.Style("BodyTextBlockStyle") });
            words.Children.Add(new TextBlock
            {
                Text = shown ? "On the desktop · drag it to move it, right-click it to remove it" : kind.Description,
                Style = Ui.Style("CaptionTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            var toggle = shown
                ? Ui.Button("Remove", () => { store.SetOnDesktop(kind.Id, false); Refresh(store); }, glyph: "")
                : Ui.Button("Add to desktop", () => { store.SetOnDesktop(kind.Id, true); Refresh(store); }, glyph: "");
            toggle.VerticalAlignment = VerticalAlignment.Center;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (shown) actions.Children.Add(CustomizeWidget(store, kind, true));
            actions.Children.Add(toggle);
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            desktop.Children.Add(row);
        }
        page.Children.Add(Ui.Frame(desktop, new Thickness(8, 6, 8, 6)));

        page.Children.Add(Ui.Section("In your dock"));
        if (placed.Count == 0)
            page.Children.Add(Ui.Card("", "No widgets in the dock", "Add one from the gallery below.", null));
        else
        {
            var list = new StackPanel();
            for (int index = 0; index < placed.Count; index++)
            {
                var (id, compact) = placed[index];
                if (WidgetCatalog.Find(id) is not { } kind) continue;
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 4, 2, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(WidgetGallery.Icon(kind, 32));
                var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(new TextBlock { Text = kind.Name, Style = Ui.Style("BodyTextBlockStyle") });
                words.Children.Add(new TextBlock { Text = compact ? "Compact" : "Full size", Style = Ui.Style("CaptionTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush") });
                Grid.SetColumn(words, 1);
                row.Children.Add(words);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
                if (kind != WidgetCatalog.Onbun) actions.Children.Add(CustomizeWidget(store, kind, false));
                actions.Children.Add(Ui.IconButton("", "Move left in the dock", () => { store.MoveWidget(id, -1); Refresh(store); }, index > 0));
                actions.Children.Add(Ui.IconButton("", "Move right in the dock", () => { store.MoveWidget(id, 1); Refresh(store); }, index < placed.Count - 1));
                actions.Children.Add(Ui.IconButton("", "Remove from the dock", () => { store.SetWidget(id, false); Refresh(store); }));
                Grid.SetColumn(actions, 2);
                row.Children.Add(actions);
                list.Children.Add(row);
            }
            page.Children.Add(Ui.Frame(list, new Thickness(8, 6, 8, 6)));
        }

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
        var gallery = new ItemsRepeater
        {
            Layout = new UniformGridLayout { MinItemWidth = 300, MinItemHeight = 330, MinColumnSpacing = 12, MinRowSpacing = 12, ItemsStretch = UniformGridLayoutItemsStretch.Fill },
            ItemsSource = WidgetCatalog.All.Select(kind => WidgetCard(store, kind, placed)).ToList()
        };
        page.Children.Add(gallery);
        return page;
    }

    private static Button CustomizeWidget(SettingsStore store, WidgetKind kind, bool desktop)
    {
        var button = new Button { Content = "Customize", VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Customize {kind.Name}");
        button.Click += async (_, _) =>
        {
            var current = store.Options(kind.Id, desktop);
            var fields = new StackPanel { Spacing = 10 };
            if (kind == WidgetCatalog.System && desktop)
                fields.Children.Add(new TextBlock { Text = "The main reading is always visible.", TextWrapping = TextWrapping.Wrap });
            var selections = WidgetCustomization.Settings(kind, current, desktop).Select(setting =>
            {
                var combo = new ComboBox { Header = setting.Name, ItemsSource = setting.Choices.Select(choice => choice.Label).ToArray(),
                    SelectedIndex = setting.Selected(current), HorizontalAlignment = HorizontalAlignment.Stretch };
                fields.Children.Add(combo);
                return (setting, combo);
            }).ToArray();
            var dialog = new ContentDialog
            {
                XamlRoot = button.XamlRoot, Title = kind.Name, PrimaryButtonText = "Apply", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, Content = new ScrollViewer { Content = fields, MaxHeight = 460 }
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            // Preserve choices changed from the dock or desktop while this dialog was open.
            var updated = store.Options(kind.Id, desktop);
            foreach (var (setting, combo) in selections)
                if (combo.SelectedIndex >= 0 && combo.SelectedIndex != setting.Selected(current))
                    updated = setting.Set(updated, setting.Choices[combo.SelectedIndex].Value);
            store.SetOptions(kind.Id, desktop, updated);
        };
        return button;
    }

    private static UIElement WidgetCard(SettingsStore store, WidgetKind kind, System.Collections.Generic.IReadOnlyList<(string Id, bool Compact)> placed)
    {
        var entry = placed.FirstOrDefault(widget => string.Equals(widget.Id, kind.Id, StringComparison.OrdinalIgnoreCase));
        bool inDock = entry.Id is not null;
        bool compact = entry.Compact;
        var stack = new StackPanel { Spacing = 8 };
        var preview = WidgetGallery.Preview(kind, compact);
        stack.Children.Add(preview);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(4, 4, 4, 0) };
        heading.Children.Add(new TextBlock { Text = kind.Name, Style = Ui.Style("SubtitleTextBlockStyle"), FontSize = 18 });
        if (inDock)
        {
            heading.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                Background = Ui.Resource("AccentFillColorDefaultBrush"),
                Child = new TextBlock { Text = "In the dock", FontSize = 11, Foreground = Ui.Resource("TextOnAccentFillColorPrimaryBrush") }
            });
        }
        stack.Children.Add(heading);
        stack.Children.Add(new TextBlock
        {
            Text = kind.Description, Style = Ui.Style("BodyTextBlockStyle"), Foreground = Ui.Resource("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 0), Height = 46
        });
        var actions = new Grid { Margin = new Thickness(4, 0, 4, 2) };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var toggle = inDock
            ? Ui.Button("Remove", () => { store.SetWidget(kind.Id, false); Refresh(store); }, glyph: "")
            : Ui.Button("Add to dock", () => { store.SetWidget(kind.Id, true); Refresh(store); }, accent: true, glyph: "");
        actions.Children.Add(toggle);
        var compactSwitch = new CheckBox { Content = "Compact", IsChecked = compact, IsEnabled = inDock, MinWidth = 0 };
        compactSwitch.Click += (_, _) => { store.SetCompact(kind.Id, compactSwitch.IsChecked == true); Refresh(store); };
        Grid.SetColumn(compactSwitch, 1);
        actions.Children.Add(compactSwitch);
        stack.Children.Add(actions);
        if (kind.Id == "onbun")
        {
            var hide = new CheckBox { Content = "Hide Onbun’s floating island", IsChecked = store.Bool("HideOnbunIsland", true), Margin = new Thickness(4, -4, 4, 0) };
            ToolTipService.SetToolTip(hide, "While the Onbun widget is in the dock");
            hide.Click += (_, _) => store.SetBool("HideOnbunIsland", hide.IsChecked == true);
            stack.Children.Add(hide);
        }
        return Ui.Frame(stack, new Thickness(8, 8, 8, 12));
    }

    #endregion

    #region Overlay apps

    internal static UIElement Overlays(SettingsStore store)
    {
        var page = Ui.Page("Overlay apps", "Overlay apps stay above the menu bar and the dock and outside GlazeWM tiling. They don't appear in the dock.");
        var apps = store.Array("OverlayApps");
        var list = new StackPanel();
        foreach (var node in apps.ToArray())
        {
            if (node?.GetValue<string>() is not { } key) continue;
            var row = new Grid { Padding = new Thickness(10, 4, 2, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = key + ".exe", VerticalAlignment = VerticalAlignment.Center });
            var remove = Ui.IconButton("", $"Remove {key}", () => { apps.Remove(node); store.Save(); Refresh(store); });
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            list.Children.Add(row);
        }
        if (list.Children.Count > 0) page.Children.Add(Ui.Frame(list, new Thickness(8, 6, 8, 6)));
        var input = new TextBox { PlaceholderText = "Executable name, such as onbun.exe", MinWidth = 280 };
        void Add()
        {
            string value = input.Text.Trim().Trim('"');
            string key = (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(value) : value).ToLowerInvariant();
            if (key.Length == 0 || key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || apps.Any(item => item?.GetValue<string>() == key)) return;
            apps.Add(key);
            store.Save();
            Refresh(store);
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

    internal static UIElement About(SettingsStore store, App.Launch launch)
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
        return page;
    }

    #endregion
}
