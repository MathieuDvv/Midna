using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Midna.Settings;

internal enum LauncherScope { All, Apps, Windows, Menus, Files, Commands, Clipboard, Snippets, Emoji, Processes }
internal enum LauncherKind { App, File, Folder, Command, Calculation, Web, Window, Menu, Shell, Layout, Clipboard, Pinned, Snippet, Emoji, Process, Script, Package, System, Audio, Errand, Stream }

internal sealed record LauncherResult(string Name, string Detail, string Target, LauncherKind Kind) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ImageSource? Icon { get; private set; }
    // Parsec computers named after an Apple device (Mathieu's MacBook Pro, iMac, Mac mini) get the Apple logo.
    private static readonly System.Text.RegularExpressions.Regex AppleDevice = new(
        @"\b(apple|mac|macos|macbook|imac|mac ?mini|mac ?studio|mac ?pro|iphone|ipad|ipod|vision ?pro)(\b|\d)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private string? BrandPath => Kind == LauncherKind.Errand ? BrandGlyphs.RupeeOutline :
        Kind == LauncherKind.Shell && Target == "settings" ? BrandGlyphs.Midna :
        Kind == LauncherKind.Stream && Target.StartsWith("parsec:", StringComparison.Ordinal) && AppleDevice.IsMatch(Name) ? BrandGlyphs.AppleFilled : null;
    public Geometry? BrandGeometry => BrandPath is { } data ? BrandIcons.Geometry(data) : null;
    public Visibility ShowBrand => BrandPath is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowGlyph => Icon is null && BrandPath is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowDetail => IsFile || Kind is LauncherKind.Window or LauncherKind.Menu or
        LauncherKind.Process or LauncherKind.Package or LauncherKind.Script or LauncherKind.Audio or
        LauncherKind.Calculation or LauncherKind.Errand or LauncherKind.Stream || OpensTool ? Visibility.Visible : Visibility.Collapsed;
    public string TypeName => OpensTool ? "Tab" : Kind switch
    {
        LauncherKind.Calculation => "Calculator",
        LauncherKind.Stream => "App",
        LauncherKind.Layout => "Window layout",
        LauncherKind.Clipboard => ClipboardFormat,
        _ => Kind.ToString()
    };
    internal bool IconRequested { get; set; }
    internal string Argument { get; init; } = "";
    internal int Number { get; init; }
    internal string? CustomGlyph { get; init; }
    internal string ClipboardFormat { get; init; } = "";
    internal bool OpensTool => Kind == LauncherKind.System && Target.StartsWith("scope:", StringComparison.Ordinal);
    internal bool IsClipboard => Kind is LauncherKind.Clipboard or LauncherKind.Pinned;

    /// <summary>The shortcut shown beside this row while it is selected; empty otherwise.</summary>
    public string Hint { get; private set; } = "";
    public Visibility ShowHint => Hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowTypeName => Hint.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

    internal void SetHint(string value)
    {
        if (Hint == value) return;
        Hint = value;
        PropertyChanged?.Invoke(this, new(nameof(Hint)));
        PropertyChanged?.Invoke(this, new(nameof(ShowHint)));
        PropertyChanged?.Invoke(this, new(nameof(ShowTypeName)));
    }

    internal void SetIcon(ImageSource? icon)
    {
        if (icon is null) return;
        Icon = icon;
        PropertyChanged?.Invoke(this, new(nameof(Icon)));
        PropertyChanged?.Invoke(this, new(nameof(ShowGlyph)));
    }

    public override string ToString() => Name;
    internal bool IsFile => Kind is LauncherKind.File or LauncherKind.Folder;
    public string Glyph => CustomGlyph ?? (Kind switch
    {
        LauncherKind.App => "\uE71D", LauncherKind.File => "\uE8A5", LauncherKind.Folder => "\uE8B7",
        LauncherKind.Window => "\uE7C4", LauncherKind.Menu => "\uE700",
        LauncherKind.Clipboard or LauncherKind.Pinned => ClipboardFormat switch
        {
            "Image" => "\uE7C5", "Files" => "\uE8B7", _ => "\uE8A5"
        },
        LauncherKind.Emoji => "\uE76E", LauncherKind.Snippet => "\uE70B", LauncherKind.Script => "\uE756",
        LauncherKind.Calculation => "\uE8EF", LauncherKind.Web => "\uE774", LauncherKind.Audio => "\uE767",
        LauncherKind.Process => "\uE9D9", LauncherKind.Package => "\uE896",
        LauncherKind.Errand => "\uE734",
        // Capture cards show a game controller; remote Parsec computers a monitor.
        LauncherKind.Stream => Target.StartsWith("capture:", StringComparison.Ordinal) ? "\uE7FC" : "\uE7F4",
        LauncherKind.Layout => Target switch
        {
            "focus --direction left" => "\uE72B", "focus --direction right" => "\uE72A",
            "focus --direction up" => "\uE74A", "focus --direction down" => "\uE74B",
            "toggle-tiling-direction" => "\uE8AB", "toggle-tiling" => "\uF232",
            _ => Target.StartsWith("move ", StringComparison.Ordinal) ? "\uE7C2" : "\uE7C4"
        },
        _ => Target switch
        {
            "lock" => "\uE72E",
            "settings" or "ms-settings:" => "\uE713",
            "hide-dock" => "\uE70D", "show-dock" => "\uE70E",
            "focus-timer" => "\uE916", "dark" => "\uE708",
            "wifi" or "ms-settings:network-wifi" => "\uE701",
            "bluetooth" or "ms-settings:bluetooth" => "\uE702",
            "ms-settings:display" => "\uE7F4",
            "scope:audio-output" or "ms-settings:sound" => "\uE767",
            "ms-settings:appsfeatures" or "ms-settings:defaultapps" => "\uE71D",
            "ms-settings:windowsupdate" => "\uE777",
            "ms-settings:notifications" or "do-not-disturb" => "\uE7ED",
            "power-plan" or "scope:power-plan" or "ms-settings:powersleep" => "\uE7E8",
            "ms-settings:personalization" => "\uE771",
            "ms-settings:clipboard" or "scope:Clipboard" => "\uE77F",
            "scope:Menus" => "\uE700", "scope:Windows" => "\uE7C4",
            "scope:Snippets" => "\uE70B", "scope:Emoji" => "\uE76E",
            "scope:Processes" => "\uE9D9", "scope:winget" => "\uE896",
            "search-config" => "\uE70F", "search-scripts" => "\uE8B7",
            "shell:Downloads" => "\uE896", "shell:RecycleBinFolder" => "\uE74D",
            _ => "\uE756"
        }
    });
}

internal static class LauncherSearch
{
    internal const int FileLimit = 30;
    internal static readonly LauncherResult[] Commands =
    [
        new("Windows Settings", "System command", "ms-settings:", LauncherKind.Command),
        new("Bluetooth", "Windows Settings", "ms-settings:bluetooth", LauncherKind.Command),
        new("Wi-Fi", "Windows Settings", "ms-settings:network-wifi", LauncherKind.Command),
        new("Display Settings", "Windows Settings", "ms-settings:display", LauncherKind.Command),
        new("Sound Settings", "Windows Settings", "ms-settings:sound", LauncherKind.Command),
        new("Installed Apps", "Windows Settings", "ms-settings:appsfeatures", LauncherKind.Command),
        new("Windows Update", "Windows Settings", "ms-settings:windowsupdate", LauncherKind.Command),
        new("Notifications and Do Not Disturb", "Windows Settings", "ms-settings:notifications", LauncherKind.Command),
        new("Audio output device", "Windows Settings", "ms-settings:sound", LauncherKind.Command),
        new("Power and battery", "Windows Settings", "ms-settings:powersleep", LauncherKind.Command),
        new("Personalization", "Windows Settings", "ms-settings:personalization", LauncherKind.Command),
        new("Clipboard Settings", "Windows Settings", "ms-settings:clipboard", LauncherKind.Command),
        new("Default Apps", "Windows Settings", "ms-settings:defaultapps", LauncherKind.Command),
        new("Task Manager", "System command", Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"), LauncherKind.Command) { CustomGlyph = "\uE9D9" },
        new("Downloads", "Open folder", "shell:Downloads", LauncherKind.Command),
        new("Recycle Bin", "Open folder", "shell:RecycleBinFolder", LauncherKind.Command)
    ];

    internal static LauncherResult[] LoadApps() =>
        InstalledApps.Read().Select(app => new LauncherResult(app.Name, app.Source, app.Target, LauncherKind.App)).ToArray();

    internal static string? QualifiedPath(string query)
    {
        string path = Environment.ExpandEnvironmentVariables(query.Trim('"'));
        return Path.IsPathFullyQualified(path) ? path : null;
    }

    internal static LauncherResult? DirectPath(string path) =>
        Directory.Exists(path) || File.Exists(path) ? FromPath(path) : null;

    internal static LauncherResult? Calculate(string query)
    {
        string expression = query.TrimStart('=').Trim();
        if (expression.Length is 0 or > 160 || !expression.Any(char.IsAsciiDigit) ||
            expression.Any(character => !char.IsAsciiDigit(character) && !" +-*/%().".Contains(character)) ||
            !expression.Any(character => "+-*/%".Contains(character)) && !query.StartsWith('='))
            return null;

        try
        {
            using var calculator = new DataTable { Locale = CultureInfo.InvariantCulture };
            object number = calculator.Compute(expression, null);
            if (number is double value && !double.IsFinite(value)) return null;
            string formatted = Convert.ToString(number, CultureInfo.InvariantCulture) ?? "";
            return new(formatted, "Copy calculation result", formatted, LauncherKind.Calculation);
        }
        catch (Exception error) when (error is DataException or ArithmeticException) { return null; }
    }

    internal static List<LauncherResult> Indexed(string query, CancellationToken token)
    {
        var results = new List<LauncherResult>();
        var words = Words(query);
        var searchable = words.Where(word => word.Any(char.IsLetterOrDigit)).ToArray();
        if (searchable.Length == 0) return results;
        const string select = "SELECT TOP 40 System.ItemUrl FROM SystemIndex WHERE SCOPE='file:' AND ";
        string names = string.Join(" AND ", words.Select(word =>
            "System.FileName LIKE '%" + Literal(word.Replace("%", "[%]").Replace("_", "[_]")) + "%'"));
        string contents = string.Join(" AND ", searchable.Select(word =>
            "CONTAINS(System.Search.Contents, '\"" + Literal(word.Replace("\"", "")) + "*\"')"));
        object? connection = null;
        try
        {
            if (Type.GetTypeFromProgID("ADODB.Connection") is not { } type) return results;
            connection = Activator.CreateInstance(type);
            if (connection is null) return results;
            dynamic ado = connection;
            ado.ConnectionTimeout = 2;
            ado.CommandTimeout = 2;
            ado.Open("Provider=Search.CollatorDSO.1;Extended Properties='Application=Windows';", "", "", 0);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ReadRows(connection, select + names + " ORDER BY System.DateModified DESC", results, seen, token);
            if (results.Count < FileLimit)
                ReadRows(connection, select + contents + " ORDER BY System.Search.Rank DESC", results, seen, token);
        }
        catch (Exception error) when (ComFailure(error)) { }
        finally { CloseAdo(connection); }
        return results;
    }

    private static void ReadRows(object connection, string sql, List<LauncherResult> results, HashSet<string> seen,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        object? rows = null;
        try
        {
            rows = ((dynamic)connection).Execute(sql, out object _, 1);
            dynamic recordset = rows!;
            if (recordset.EOF) return;
            Array values = recordset.GetRows();
            int column = values.GetLowerBound(0);
            for (int row = values.GetLowerBound(1); row <= values.GetUpperBound(1) && results.Count < FileLimit; row++)
            {
                token.ThrowIfCancellationRequested();
                if (values.GetValue(column, row) is string url && IndexedPath(url) is { } path &&
                    seen.Add(path) && (File.Exists(path) || Directory.Exists(path)))
                    results.Add(FromPath(path));
            }
        }
        catch (Exception error) when (ComFailure(error)) { }
        finally { CloseAdo(rows); }
    }

    private static string? IndexedPath(string url)
    {
        if (!url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return null;
        string path = url[5..].TrimStart('/');
        if (path.Length >= 3 && path[1] == ':' && path[2] == '/')
            return Uri.UnescapeDataString(path).Replace('/', '\\');
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;
    }

    internal static void Scan(string query, CancellationToken token, Func<LauncherResult, bool> publish)
    {
        string[] words = Words(query);
        int found = 0;
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new[] { profile }
            .Concat(DriveInfo.GetDrives().Where(drive => drive.DriveType is DriveType.Fixed or DriveType.Removable)
                .Select(drive => drive.RootDirectory.FullName));
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var entries = new FileSystemEnumerable<LauncherResult>(root,
                    (ref FileSystemEntry entry) =>
                    {
                        string path = entry.ToFullPath();
                        return new(entry.FileName.ToString(), path, path, entry.IsDirectory ? LauncherKind.Folder : LauncherKind.File);
                    }, EnumerationOptions())
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    {
                        token.ThrowIfCancellationRequested();
                        return Matches(entry.FileName, words);
                    },
                    ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                    {
                        token.ThrowIfCancellationRequested();
                        return (entry.Attributes & FileAttributes.ReparsePoint) == 0 &&
                            (root == profile || !entry.ToFullPath().Equals(profile, StringComparison.OrdinalIgnoreCase));
                    }
                };
                foreach (var result in entries)
                {
                    if (publish(result) && ++found >= FileLimit) return;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }
    }

    internal static string[] Words(string query) => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    internal static int Rank(string name, string query, string[] words)
    {
        if (name.Equals(query, StringComparison.CurrentCultureIgnoreCase)) return 0;
        if (name.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)) return 1;
        if (Matches(name, words)) return 2;
        return 3;
    }

    internal static int Fuzzy(string name, string query, string[]? words = null)
    {
        words ??= Words(query);
        if (words.Length == 0) return 1;
        int rank = Rank(name, query, words);
        if (rank < 3) return 100 - rank * 16;
        foreach (string word in words)
        {
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase)) continue;
            if (word.Length < 2) return 0;
            int index = 0;
            foreach (char character in name)
                if (char.ToUpperInvariant(character) == char.ToUpperInvariant(word[index]) && ++index == word.Length) break;
            if (index == word.Length) continue;
            if (word.Length < 4 || !Words(name).Any(part => OneEdit(part, word))) return 0;
        }
        return 24;
    }

    private static bool OneEdit(string left, string right)
    {
        if (left.Length < right.Length) (left, right) = (right, left);
        if (left.Length - right.Length > 1) return false;
        int index = 0;
        while (index < right.Length && char.ToUpperInvariant(left[index]) == char.ToUpperInvariant(right[index])) index++;
        if (index == right.Length) return true;
        if (left.Length != right.Length) return left.AsSpan(index + 1).Equals(right.AsSpan(index), StringComparison.OrdinalIgnoreCase);
        if (left.AsSpan(index + 1).Equals(right.AsSpan(index + 1), StringComparison.OrdinalIgnoreCase)) return true;
        return index + 1 < right.Length &&
            char.ToUpperInvariant(left[index]) == char.ToUpperInvariant(right[index + 1]) &&
            char.ToUpperInvariant(left[index + 1]) == char.ToUpperInvariant(right[index]) &&
            left.AsSpan(index + 2).Equals(right.AsSpan(index + 2), StringComparison.OrdinalIgnoreCase);
    }

    private static bool Matches(ReadOnlySpan<char> name, string[] words)
    {
        foreach (string word in words)
            if (!name.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    internal static LauncherResult FromPath(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return new(name.Length > 0 ? name : path, path, path, Directory.Exists(path) ? LauncherKind.Folder : LauncherKind.File);
    }

    private static EnumerationOptions EnumerationOptions() => new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0
    };

    private static string Literal(string value) => value.Replace("'", "''");
    private static bool ComFailure(Exception error) => error is COMException or InvalidComObjectException or UnauthorizedAccessException or SecurityException or
        TargetInvocationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    private static void CloseAdo(object? value)
    {
        if (value is null) return;
        try { ((dynamic)value).Close(); }
        catch (Exception error) when (ComFailure(error)) { }
        finally { Release(value); }
    }
}
