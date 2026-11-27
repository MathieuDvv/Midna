using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Midna;

internal sealed record WidgetKind(string Id, string Name, string Description, string Glyph, string Accent, string Shade)
{
    internal WidgetDesign? Design { get; init; }
}

internal sealed record WidgetDesign(string Id, string Name, string? Value, string? Caption, string? Progress,
    string? Background, string? Foreground, string? Accent, double Width = 112, double Radius = 10);

internal static class WidgetCatalog
{
    internal const string DockSurface = "#151515";
    internal const string DockStroke = "#26FFFFFF";
    internal const string MediaAccent = "#D71935";
    internal static readonly WidgetKind Media = new("media", "Now Playing",
        "See what’s playing and open a larger player with a timeline.", "\uE8D6", MediaAccent, "#982A54");
    internal static readonly WidgetKind Onbun = new("onbun", "Onbun Island",
        "See your Onbun apps, controls and notifications, and open Onbun’s own settings.", "\uE713", "#C7CCD9", "#373943");
    internal static readonly WidgetKind Clock = new("clock", "Clock",
        "Read the local time on a rectangular analog dial.", "\uE823", "#EED9AF", "#536879");
    internal static readonly WidgetKind Calendar = new("calendar", "Calendar",
        "See today’s date and browse a month at a time.", "\uE787", "#FFA69A", "#834447");
    internal static readonly WidgetKind Focus = new("focus", "Focus Timer",
        "Choose a countdown and start, pause or reset it straight from the dock.", "\uE916", "#FFB465", "#845221");
    internal static readonly WidgetKind System = new("system", "System Monitor",
        "Watch live CPU activity and see how much memory is in use.", "\uE9D9", "#83D6FF", "#295F86");
    internal static readonly WidgetKind Battery = new("battery", "Battery",
        "Check charge level, power source and estimated time remaining when available.", "\uE850", "#9CEAB2", "#296C4E");
    internal static readonly WidgetKind Network = new("network", "Network",
        "See your active connections and live download and upload rates.", "\uE968", "#8EE8E0", "#266C73");
    internal static readonly WidgetKind Storage = new("storage", "Storage",
        "Check free space and usage on your fixed drives.", "\uEDA2", "#C9B6F1", "#594678");

    internal static readonly WidgetKind Photo = new("photo", "Photo",
        "Keep a favorite picture on your desktop or in the dock.", "\uEB9F", "#DBA878", "#584063");
    internal static readonly WidgetKind Slideshow = new("slideshow", "Slideshow",
        "Cycle through pictures from a folder.", "\uE91B", "#83CDD1", "#345A74");
    internal static bool IsImage(WidgetKind kind) => kind == Photo || kind == Slideshow;
    internal static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff"];

    private static readonly WidgetKind[] BuiltIns = [Media, Onbun, Clock, Calendar, Focus, System, Battery, Network, Storage, Photo, Slideshow];
    internal static IReadOnlyList<WidgetKind> All { get; private set; } = BuiltIns;

    /// <summary>Widgets that can sit on the lock screen and the desktop, on frosted glass.</summary>
    internal static IReadOnlyList<WidgetKind> Glass { get; } = [Calendar, Clock, Battery, System, Media];
    private static readonly WidgetKind[] DesktopBuiltIns = [.. Glass, Photo, Slideshow];
    internal static IReadOnlyList<WidgetKind> Desktop { get; private set; } = DesktopBuiltIns;

    internal const string FileName = "widgets.json";
    internal const string ExampleFileName = "widgets.example.json";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
    };
    private static (string Path, bool Exists, DateTime Modified, long Size)? lastScan;

    internal static bool Refresh(string settingsFile)
    {
        string folder = Path.GetDirectoryName(settingsFile) ?? "";
        string path = Path.Combine(folder, FileName);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) file = new FileInfo(Path.Combine(folder, ExampleFileName));
            var scan = (file.FullName, file.Exists, file.LastWriteTimeUtc, file.Exists ? file.Length : 0);
            if (lastScan == scan) return false;
            WidgetDesign?[] designs = file.Exists ? JsonSerializer.Deserialize<WidgetDesign?[]>(File.ReadAllText(file.FullName), Json) ?? [] : [];
            lastScan = scan;
            var kinds = new List<WidgetKind>();
            var ids = BuiltIns.Select(kind => kind.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var design in designs)
            {
                if (design is null || string.IsNullOrWhiteSpace(design.Id) || string.IsNullOrWhiteSpace(design.Name) ||
                    design.Id.Length > 64 || !design.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || !ids.Add(design.Id)) continue;
                kinds.Add(new WidgetKind(design.Id, design.Name, design.Caption ?? "", "\uE823",
                    Color(design.Accent, "#A8C78C"), Color(design.Background, "#DCEBCF")) { Design = design });
            }
            var all = BuiltIns.Concat(kinds).ToArray();
            if (All.SequenceEqual(all)) return false;
            All = all;
            Desktop = DesktopBuiltIns.Concat(kinds).ToArray();
            return true;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            // Editors can leave an incomplete save briefly. Keep the last working catalog.
            return false;
        }
    }

    internal static string Color(string? value, string fallback) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit) ? value : fallback;

    internal static string Format(string text, DateTime now, bool compact = false) => text
        .Replace("{time}", now.ToString(compact ? "HH:mm" : "t", CultureInfo.CurrentCulture), StringComparison.Ordinal)
        .Replace("{weekday}", now.ToString("dddd", CultureInfo.CurrentCulture), StringComparison.Ordinal)
        .Replace("{date}", now.ToString("d MMM", CultureInfo.CurrentCulture), StringComparison.Ordinal)
        .Replace("{day}", now.Day.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)
        .Replace("{month}", now.ToString("MMMM", CultureInfo.CurrentCulture), StringComparison.Ordinal);

    internal static double Progress(string? period, DateTime now) => period?.ToLowerInvariant() switch
    {
        "hour" => (now.Minute + now.Second / 60.0) / 60,
        "day" => now.TimeOfDay.TotalDays,
        "month" => (now.Day - 1 + now.TimeOfDay.TotalDays) / DateTime.DaysInMonth(now.Year, now.Month),
        _ => 0
    };

    internal static WidgetKind? FindGlass(string? id) => Glass.FirstOrDefault(kind => kind.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    internal static WidgetKind? FindDesktop(string? id) => Desktop.FirstOrDefault(kind => kind.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    internal static WidgetKind? Find(string? id) => All.FirstOrDefault(kind => kind.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    internal static string ResolvePlacementId(string id) =>
        id.Equals("hour-clock", StringComparison.OrdinalIgnoreCase) && Find(id) is null ? Clock.Id : id;
}
