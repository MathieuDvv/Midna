using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Midna;

[Flags]
internal enum PerformanceMetric { Cpu = 1, Memory = 2, Disk = 4, All = Cpu | Memory | Disk }

internal sealed record WidgetOptions
{
    internal static readonly WidgetOptions Default = new();

    public string? Layout { get; init; }
    public string? Metric { get; init; }
    public PerformanceMetric? Details { get; init; }
    public string? Drive { get; init; }
    public string? Content { get; init; }
    public WidgetAppearance? Appearance { get; init; }
    public string? ImagePath { get; init; }
    public string? ImageFit { get; init; }
    public int? SlideSeconds { get; init; }

    internal bool Alternate => Layout == "classic";
    internal PerformanceMetric Primary => Metric switch { "memory" => PerformanceMetric.Memory, "disk" => PerformanceMetric.Disk, _ => PerformanceMetric.Cpu };
    internal IReadOnlyList<PerformanceMetric> VisibleMetrics => new[] { Primary, PerformanceMetric.Cpu, PerformanceMetric.Memory, PerformanceMetric.Disk }
        .Distinct().Where(metric => metric == Primary || (Details ?? PerformanceMetric.All).HasFlag(metric)).ToArray();

    internal DayOfWeek WeekStart => Content switch { "monday" => DayOfWeek.Monday, "sunday" => DayOfWeek.Sunday, _ => CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek };
    internal DateTime ClockTime(DateTime now) => Content == "utc" ? now.ToUniversalTime() : now;
    internal int FocusMinutes => int.TryParse(Content, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) && minutes is >= 1 and <= 120 ? minutes : 25;

    internal static string MetricName(PerformanceMetric metric) => metric switch
    {
        PerformanceMetric.Memory => "Memory", PerformanceMetric.Disk => "Disk space", _ => "CPU"
    };
}

internal sealed record WidgetAppearance
{
    internal static readonly WidgetAppearance Default = new();
    public string? Skin { get; init; }
    public string? Surface { get; init; }
    public string? Color { get; init; }
    public string? SecondColor { get; init; }
    public string? TextColor { get; init; }
    public string? Outline { get; init; }
    public string? OutlineColor { get; init; }
    public double? OutlineWidth { get; init; }
    public double? Radius { get; init; }

    internal bool ReplacesSurface => Surface is "solid" or "gradient" or "dynamic" or "clear" or "acrylic";
    internal bool ReplacesOutline => Outline is "none" or "solid" or "dashed" or "dotted";
    internal WidgetFrameArt? FrameArt => WidgetFrameArt.Find(Skin);
    internal bool HasSkin => FrameArt is not null || FrameWidth > 0;
    internal double FrameWidth => Skin switch { "mat" => 7, "oak" => 4, "neon" => 3, _ => 0 };
    internal (string Light, string Dark, string Edge) FrameColors => Skin switch
    {
        "oak" => ("#C48A5B", "#4D2C25", "#E4A973"),
        "mat" => ("#FFF6E2", "#D4C3AC", "#8A7970"),
        _ => ("#81FFF2", "#432467", "#D29CFF")
    };
    internal double Width => Limit(OutlineWidth, 1.5, .5, 8);
    internal double Corners(double fallback) => Limit(Radius, fallback, 0, 32);

    internal static readonly WidgetChoice[] Skins =
        [new(null, "None"), new("gilt", "Baroque gilt"), new("beaded", "Beaded gallery"),
         new("oak", "Oak frame"), new("mat", "Gallery mat"), new("neon", "Neon frame")];
    internal static readonly WidgetChoice[] Outlines =
        [new(null, "Widget default"), new("none", "None"), new("solid", "Solid"), new("dashed", "Dashed"), new("dotted", "Dotted")];
    internal static WidgetChoice[] Surfaces(bool desktop) => desktop
        ? [.. BaseSurfaces, new("acrylic", "Acrylic")]
        : BaseSurfaces;
    private static readonly WidgetChoice[] BaseSurfaces =
        [new(null, "Widget default"), new("solid", "Solid color"), new("gradient", "Two-color gradient"),
         new("dynamic", "Animated gradient"), new("clear", "Transparent")];

    private static double Limit(double? value, double fallback, double min, double max) =>
        value is double number && double.IsFinite(number) ? Math.Clamp(number, min, max) : fallback;
}

internal sealed record WidgetChoice(string? Value, string Label);
internal sealed record WidgetSetting(string Name, WidgetChoice[] Choices, Func<WidgetOptions, string?> Get, Func<WidgetOptions, string?, WidgetOptions> Set)
{
    internal int Selected(WidgetOptions options)
    {
        int index = Array.FindIndex(Choices, choice => string.Equals(choice.Value, Get(options), StringComparison.OrdinalIgnoreCase));
        return Math.Max(0, index);
    }
}

internal static class WidgetCustomization
{
    internal static WidgetSetting[] Settings(WidgetKind kind, WidgetOptions current, bool desktop)
    {
        if (kind == WidgetCatalog.Onbun || WidgetCatalog.IsImage(kind)) return [];
        var (main, alternate) = kind.Id switch
        {
            "clock" => desktop ? ("Dial and day timeline", "Round dial") : ("Dial and time", "Digital clock"),
            "calendar" => desktop ? ("Date tile and month", "Date and month") : ("Date tile", "Calendar page"),
            "focus" => ("Outline", "Ring"),
            "system" => ("Graph", "Ring"),
            "battery" => ("Battery cell", "Ring"),
            "network" => ("Traffic graph", "Arrows"),
            "storage" => ("Blocks", "Level"),
            "media" => desktop ? ("Wide timeline", "Side-by-side") : ("Player controls", "Track and artwork"),
            _ => ("Filled card", "Centered outline")
        };
        var fields = new List<WidgetSetting>
        {
            new("Layout", [new(null, main), new("classic", alternate)], option => option.Layout, (option, value) => option with { Layout = value })
        };
        if (kind.Id == "system")
        {
            fields.Add(new("Main reading", [new(null, "CPU"), new("memory", "Memory"), new("disk", "Disk space used")],
                option => option.Metric, (option, value) => option with { Metric = value }));
            if (desktop)
            {
                foreach (var metric in new[] { PerformanceMetric.Cpu, PerformanceMetric.Memory, PerformanceMetric.Disk })
                {
                    fields.Add(new("Also show " + WidgetOptions.MetricName(metric), [new(null, "On"), new("off", "Off")],
                        option => (option.Details ?? PerformanceMetric.All).HasFlag(metric) ? null : "off",
                        (option, value) => option with { Details = value is null ? (option.Details ?? PerformanceMetric.All) | metric : (option.Details ?? PerformanceMetric.All) & ~metric }));
                }
            }
        }
        if (kind.Id is "system" or "storage")
        {
            var drives = new List<WidgetChoice> { new(null, "System drive") };
            drives.AddRange(WidgetDrives.Fixed().Select(drive => new WidgetChoice(WidgetDrives.Display(drive.Name), WidgetDrives.Display(drive.Name))));
            if (current.Drive is { } saved && !drives.Any(choice => string.Equals(choice.Value, saved, StringComparison.OrdinalIgnoreCase)))
                drives.Add(new(saved, saved + " (unavailable)"));
            fields.Add(new("Drive", drives.ToArray(), option => option.Drive, (option, value) => option with { Drive = value }));
        }
        var extra = kind.Id switch
        {
            "clock" => Content("Time zone", new(null, "Local time"), new("utc", "UTC")),
            "calendar" => Content("Week starts on", new(null, "System default"), new("monday", "Monday"), new("sunday", "Sunday")),
            "focus" => Content("Default duration", new(null, "25 minutes"), new("5", "5 minutes"), new("15", "15 minutes"),
                new("30", "30 minutes"), new("50", "50 minutes"), new("60", "60 minutes")),
            "network" => Content("Traffic", new(null, "Download and upload"), new("download", "Download"), new("upload", "Upload")),
            "storage" => Content("Main value", new(null, "Free space"), new("used", "Used space")),
            "media" when desktop => Content("Timeline", new(null, "Show when available"), new("hidden", "Hide")),
            "battery" => Content("Under the percentage", new(null, "Automatic"), new("state", "Power state"), new("remaining", "Time remaining")),
            _ => null
        };
        if (extra is not null) fields.Add(extra);
        return fields.ToArray();

        static WidgetSetting Content(string label, params WidgetChoice[] choices) =>
            new(label, choices, option => option.Content, (option, value) => option with { Content = value });
    }
}

internal static class WidgetDrives
{
    internal static DriveInfo[] Fixed()
    {
        try { return DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed).OrderBy(drive => drive.Name).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static string Display(string name) => name.TrimEnd('\\', '/');
    internal static string SystemDrive => Display(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");

    internal static string Selection(string? drive) => string.IsNullOrWhiteSpace(drive) ? SystemDrive : Display(drive);

    internal static (long Free, long Capacity)? Space(DriveInfo drive)
    {
        try
        {
            if (drive.IsReady && drive.TotalSize is long capacity and > 0)
                return (Math.Clamp(drive.TotalFreeSpace, 0, capacity), capacity);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
