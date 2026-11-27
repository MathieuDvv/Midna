using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.CSharp.RuntimeBinder;

namespace Midna;

internal sealed record InstalledApp(string Name, string Target, string Source);

internal static class InstalledApps
{
    internal static InstalledApp[] Read()
    {
        var results = new Dictionary<string, InstalledApp>(StringComparer.CurrentCultureIgnoreCase);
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
                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                            string target = Path.IsPathFullyQualified(path) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                                ? path : @"shell:AppsFolder\" + path;
                            results.TryAdd(name, new(name, target, "Application"));
                        }
                        finally { Release(item); }
                    }
                }
            }
        }
        catch (Exception error) when (error is COMException or InvalidComObjectException or UnauthorizedAccessException
            or SecurityException or TargetInvocationException or RuntimeBinderException) { }
        finally { Release(items); Release(folder); Release(shell); }

        foreach (var location in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var root = Environment.GetFolderPath(location);
            if (root.Length == 0 || !Directory.Exists(root)) continue;
            try
            {
                var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 };
                foreach (var link in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    string name = Path.GetFileNameWithoutExtension(link);
                    results.TryAdd(name, new(name, link, "Start menu"));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return results.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
}
