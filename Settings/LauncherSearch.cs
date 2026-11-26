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

internal enum LauncherScope { All, Apps, Files, Commands }
internal enum LauncherKind { App, File, Folder, Command, Calculation, Web }

internal sealed record LauncherResult(string Name, string Detail, string Target, LauncherKind Kind) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ImageSource? Icon { get; private set; }
    public Visibility ShowGlyph => Icon is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ShowDetail => IsFile ? Visibility.Visible : Visibility.Collapsed;
    public string TypeName => Kind == LauncherKind.Calculation ? "Calculator" : Kind.ToString();
    internal bool IconRequested { get; set; }

    internal void SetIcon(ImageSource? icon)
    {
        if (icon is null) return;
        Icon = icon;
        PropertyChanged?.Invoke(this, new(nameof(Icon)));
        PropertyChanged?.Invoke(this, new(nameof(ShowGlyph)));
    }

    public override string ToString() => Name;
    internal bool IsFile => Kind is LauncherKind.File or LauncherKind.Folder;
    public string Glyph => Kind switch
    {
        LauncherKind.App => "\uE7F4", LauncherKind.File => "\uE8A5", LauncherKind.Folder => "\uE8B7",
        LauncherKind.Calculation => "\uE8EF", LauncherKind.Web => "\uE774", _ => "\uE713"
    };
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
        new("Task Manager", "System command", Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"), LauncherKind.Command),
        new("Downloads", "Open folder", "shell:Downloads", LauncherKind.Command),
        new("Recycle Bin", "Open folder", "shell:RecycleBinFolder", LauncherKind.Command)
    ];

    internal static LauncherResult[] LoadApps()
    {
        var results = new Dictionary<string, LauncherResult>(StringComparer.CurrentCultureIgnoreCase);
        object? shell = null, folder = null, items = null;
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is { } type)
            {
                shell = Activator.CreateInstance(type);
                folder = ((dynamic)shell!).NameSpace("shell:AppsFolder");
                if (folder is not null)
                {
                    items = ((dynamic)folder).Items();
                    int count = ((dynamic)items!).Count;
                    for (int index = 0; index < count; index++)
                    {
                        object? item = ((dynamic)items!).Item(index);
                        if (item is null) continue;
                        try
                        {
                            string name = ((dynamic)item).Name, path = ((dynamic)item).Path;
                            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path))
                            {
                                string target = Path.IsPathFullyQualified(path) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                                    ? path : @"shell:AppsFolder\" + path;
                                results.TryAdd(name, new(name, "Application", target, LauncherKind.App));
                            }
                        }
                        finally { Release(item); }
                    }
                }
            }
        }
        catch (Exception error) when (ComFailure(error)) { }
        finally { Release(items); Release(folder); Release(shell); }

        foreach (var location in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var root = Environment.GetFolderPath(location);
            if (string.IsNullOrEmpty(root)) continue;
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var link in Directory.EnumerateFiles(root, "*.lnk", EnumerationOptions()))
                {
                    string name = Path.GetFileNameWithoutExtension(link);
                    results.TryAdd(name, new(name, "Start menu", link, LauncherKind.App));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return results.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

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

    private static bool Matches(ReadOnlySpan<char> name, string[] words)
    {
        foreach (string word in words)
            if (!name.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static LauncherResult FromPath(string path)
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
