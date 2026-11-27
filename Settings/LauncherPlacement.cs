using System;
using System.IO;
using System.Text.Json;

namespace Midna.Settings;

internal sealed class LauncherPlacement(string? directory = null)
{
    private sealed record Position(double X, double Y);
    private readonly string folder = directory ?? Path.Combine(SearchConfiguration.DirectoryPath, "Placement");

    // Store the position within the area the collapsed bar can move through.
    internal DesktopAlignment.Point? Read(string? device, DesktopAlignment.Rect work, int width, int height)
    {
        if (FileFor(device) is not { } path) return null;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (JsonSerializer.Deserialize<Position>(stream) is { } position)
                return new(work.Left + (int)Math.Round(Math.Clamp(position.X, 0, 1) * (work.Width - width)),
                    work.Top + (int)Math.Round(Math.Clamp(position.Y, 0, 1) * (work.Height - height)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    internal void Save(string? device, DesktopAlignment.Rect work, int width, int height, DesktopAlignment.Point point)
    {
        if (FileFor(device) is not { } path) return;
        var position = new Position(Fraction(point.X - work.Left, work.Width - width),
            Fraction(point.Y - work.Top, work.Height - height));
        try
        {
            Directory.CreateDirectory(folder);
            string temporary = path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(position));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private string? FileFor(string? device)
    {
        const string displayPrefix = @"\\.\";
        if (device is null || !device.StartsWith(displayPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        string name = Path.GetFileName(device[displayPrefix.Length..]);
        return name.Length == 0 ? null : Path.Combine(folder, name + ".json");
    }

    private static double Fraction(int offset, int range) => range > 0 ? Math.Clamp((double)offset / range, 0, 1) : .5;
}
