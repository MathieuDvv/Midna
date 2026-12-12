using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace Midna.Settings;

/// <summary>
/// Midna's settings.json, edited in place so settings this app does not know about survive. Every change is written
/// at once and Midna is asked to reload; changes Midna makes (from the dock's menus) flow back here.
/// </summary>
internal sealed class SettingsStore : IDisposable
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly DispatcherQueue queue;
    private readonly FileSystemWatcher? watcher;
    private readonly DispatcherQueueTimer debounce;
    private readonly DispatcherQueueTimer widgetScan;
    private JsonObject root = new();

    internal SettingsStore(string path, DispatcherQueue queue)
    {
        Path = path;
        this.queue = queue;
        WidgetCatalog.Refresh(path);
        Load();
        widgetScan = queue.CreateTimer();
        widgetScan.Interval = TimeSpan.FromSeconds(1);
        widgetScan.Tick += (_, _) => { if (WidgetCatalog.Refresh(Path)) Changed?.Invoke(); };
        widgetScan.Start();
        debounce = queue.CreateTimer();
        debounce.Interval = TimeSpan.FromMilliseconds(250);
        debounce.IsRepeating = false;
        debounce.Tick += (_, _) => { if (Load()) Changed?.Invoke(); };
        if (System.IO.Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder))
        {
            watcher = new FileSystemWatcher(folder, System.IO.Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size, EnableRaisingEvents = true
            };
            watcher.Changed += (_, _) => External();
            watcher.Renamed += (_, _) => External();
            watcher.Created += (_, _) => External();
        }
    }

    internal string Path { get; }

    /// <summary>Raised on the UI thread after Midna changed the file.</summary>
    internal event Action? Changed;

    internal bool Bool(string name, bool fallback) => root[name] is JsonValue value && value.TryGetValue(out bool result) ? result : fallback;
    internal string? Text(string name) => Text(root, name);

    internal void SetText(string name, string value)
    {
        root[name] = value;
        Save();
    }

    internal void SetBool(string name, bool value)
    {
        root[name] = value;
        Save();
    }

    internal JsonArray Array(string name)
    {
        if (root[name] is JsonArray array) return array;
        array = [];
        root[name] = array;
        return array;
    }

    internal static string? Text(JsonNode? node, string name) => node?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    internal void Save(bool appearanceOnly = false)
    {
        try
        {
            var pending = Path + ".tmp";
            File.WriteAllText(pending, root.ToJsonString(Indented));
            File.Move(pending, Path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
        using var reload = new EventWaitHandle(false, EventResetMode.AutoReset,
            appearanceOnly ? "Local\\WinOS.Appearance" : "Local\\WinOS.Reload");
        reload.Set();
    }

    private void External()
    {
        queue.TryEnqueue(() => { debounce.Stop(); debounce.Start(); });
    }

    private bool Load()
    {
        JsonObject loaded;
        try { loaded = File.Exists(Path) ? JsonNode.Parse(File.ReadAllText(Path)) as JsonObject ?? new() : new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }
        var previous = root;
        root = loaded;
        Migrate();
        NormalizeWidgetIds("Widgets");
        NormalizeWidgetIds("DesktopWidgets");

        // Keep unchanged arrays alive for the controls editing them.
        bool changed = false;
        foreach (var key in previous.Select(entry => entry.Key).ToArray())
            if (!loaded.ContainsKey(key)) changed |= previous.Remove(key);
        foreach (var (key, value) in loaded)
        {
            if (previous.ContainsKey(key) && JsonNode.DeepEquals(previous[key], value)) continue;
            previous[key] = value?.DeepClone();
            changed = true;
        }
        root = previous;
        return changed;
    }

    private void NormalizeWidgetIds(string key)
    {
        if (root[key] is not JsonArray list) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var placement in list.OfType<JsonObject>().ToArray())
        {
            if (Text(placement, "Id") is not { } oldId) continue;
            var id = WidgetCatalog.ResolvePlacementId(oldId);
            if (!seen.Add(id)) list.Remove(placement);
            else if (id != oldId) placement["Id"] = id;
        }
    }

    /// <summary>Mirrors Midna's own upgrade so both read the same widget list.</summary>
    private void Migrate()
    {
        int version = root["Version"] is JsonValue value && value.TryGetValue(out int number) ? number : 0;
        if (version >= 3 && root["Widgets"] is JsonArray) return;
        if (root.Count == 0) version = 3;
        var widgets = new JsonArray();
        bool media = root["MediaWidget"] is JsonValue m && m.TryGetValue(out bool shown) ? shown : true;
        bool compact = root["MediaCompact"] is JsonValue c && c.TryGetValue(out bool small) && small;
        bool clock = root["ClockWidget"] is JsonValue k && k.TryGetValue(out bool time) && time;
        if (media) widgets.Add(new JsonObject { ["Id"] = "media", ["Compact"] = compact });
        if (clock) widgets.Add(new JsonObject { ["Id"] = "clock", ["Compact"] = false });
        root.Remove("MediaWidget");
        root.Remove("MediaCompact");
        root.Remove("ClockWidget");
        if (root["Widgets"] is not JsonArray) root["Widgets"] = widgets;
        root["Version"] = Math.Max(version, 3);
    }

    #region Widgets

    internal IReadOnlyList<(string Id, bool Compact)> Widgets() => Array("Widgets").OfType<JsonObject>()
        .Select(widget => (Text(widget, "Id") ?? "", widget["Compact"] is JsonValue value && value.TryGetValue(out bool compact) && compact))
        .Where(widget => widget.Item1.Length > 0).ToList();

    internal void SetWidget(string id, bool placed)
    {
        var list = Array("Widgets");
        var existing = list.OfType<JsonObject>().FirstOrDefault(widget => string.Equals(Text(widget, "Id"), id, StringComparison.OrdinalIgnoreCase));
        if (placed && existing is null) list.Add(new JsonObject { ["Id"] = id, ["Compact"] = false });
        else if (!placed && existing is not null) list.Remove(existing);
        Save();
    }

    internal void SetCompact(string id, bool compact)
    {
        if (Array("Widgets").OfType<JsonObject>().FirstOrDefault(widget => string.Equals(Text(widget, "Id"), id, StringComparison.OrdinalIgnoreCase)) is not { } widget) return;
        widget["Compact"] = compact;
        Save();
    }

    private JsonObject? WidgetPlacement(string id, bool desktop) => Array(desktop ? "DesktopWidgets" : "Widgets").OfType<JsonObject>()
        .FirstOrDefault(widget => string.Equals(Text(widget, "Id"), id, StringComparison.OrdinalIgnoreCase));

    internal WidgetOptions Options(string id, bool desktop)
    {
        try { return WidgetPlacement(id, desktop)?["Options"]?.Deserialize<WidgetOptions>() ?? WidgetOptions.Default; }
        catch (JsonException) { return WidgetOptions.Default; }
    }

    internal void SetOptions(string id, bool desktop, WidgetOptions options)
    {
        if (WidgetPlacement(id, desktop) is not { } placement || Options(id, desktop) == options) return;
        if (options == WidgetOptions.Default) placement.Remove("Options");
        else placement["Options"] = JsonSerializer.SerializeToNode(options);
        Save();
    }

    internal void MoveWidget(string id, int offset)
    {
        var list = Array("Widgets");
        var item = list.OfType<JsonObject>().FirstOrDefault(widget => string.Equals(Text(widget, "Id"), id, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        int index = list.IndexOf(item), target = Math.Clamp(index + offset, 0, list.Count - 1);
        if (target == index) return;
        list.RemoveAt(index);
        list.Insert(target, item);
        Save();
    }

    #endregion

    #region Appearance, lock screen and desktop widgets

    internal int Int(string name, int fallback) => root[name] is JsonValue value && value.TryGetValue(out int result) ? result : fallback;

    internal void SetInt(string name, int value)
    {
        if (Int(name, int.MinValue) == value) return;
        root[name] = value;
        Save(appearanceOnly: name == "AcrylicOpacity");
    }

    /// <summary>The lock screen's widgets, top first; Midna shows calendar and battery until the user changes them.</summary>
    internal IReadOnlyList<string> LockWidgets() => root["LockScreenWidgets"] is JsonArray array
        ? array.Select(item => item is JsonValue value && value.TryGetValue(out string? id) ? id : null).OfType<string>().ToList()
        : ["calendar", "battery"];

    internal void SetLockWidgets(IEnumerable<string> ids)
    {
        var array = new JsonArray();
        foreach (var id in ids.Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(2)) array.Add(id);
        root["LockScreenWidgets"] = array;
        Save();
    }

    internal bool OnDesktop(string id) => Array("DesktopWidgets").OfType<JsonObject>().Any(widget => string.Equals(Text(widget, "Id"), id, StringComparison.OrdinalIgnoreCase));

    internal void SetOnDesktop(string id, bool shown)
    {
        var list = Array("DesktopWidgets");
        var existing = list.OfType<JsonObject>().FirstOrDefault(widget => string.Equals(Text(widget, "Id"), id, StringComparison.OrdinalIgnoreCase));
        if (shown && existing is null) list.Add(new JsonObject { ["Id"] = id });
        else if (!shown && existing is not null) list.Remove(existing);
        Save();
    }

    #endregion

    public void Dispose()
    {
        watcher?.Dispose();
        debounce.Stop();
        widgetScan.Stop();
    }
}
