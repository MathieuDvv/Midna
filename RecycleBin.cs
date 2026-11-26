using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace Midna;

internal static class RecycleBin
{
    internal static void Open() => DesktopApps.Launch("shell:RecycleBinFolder");

    /// <summary>Empties the Recycle Bin; Windows shows its own confirmation and progress.</summary>
    internal static void Empty(Window owner) => SHEmptyRecycleBin(Native.Handle(owner), null, 0);

    internal static bool Full()
    {
        var info = new QueryInfo { Size = (uint)Marshal.SizeOf<QueryInfo>() };
        return SHQueryRecycleBin(null, ref info) >= 0 && info.Items != 0;
    }

    internal static ImageSource? Icon(bool full)
    {
        var info = new StockIcon { Size = (uint)Marshal.SizeOf<StockIcon>() };
        uint id = full ? 32u : 31u;
        if (SHGetStockIconInfo(id, 0x4000, ref info) >= 0 && DesktopApps.LargeShellIcon(info.SystemIndex) is { } large)
            return large;
        if (SHGetStockIconInfo(id, 0x100, ref info) < 0 || info.Icon == 0) return null;
        try { return DesktopApps.IconHandle(info.Icon); }
        finally { DestroyIcon(info.Icon); }
    }

    internal static void MoveFiles(Window owner, string[] candidates)
    {
        var files = candidates.Where(path => Path.IsPathFullyQualified(path) && Path.GetPathRoot(path) != path &&
            (File.Exists(path) || Directory.Exists(path))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) return;
        if (MessageBox.Show(owner, $"Move {files.Length} {(files.Length == 1 ? "item" : "items")} to the Recycle Bin?", "Recycle Bin",
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var operation = new FileOperation
        {
            Window = Native.Handle(owner), Operation = 3, From = string.Join('\0', files) + "\0\0",
            Flags = 0x0040 | 0x4000 // Allow undo and let Windows warn when an item cannot be recycled.
        };
        if (SHFileOperation(ref operation) != 0 && !operation.Aborted)
            MessageBox.Show(owner, "Windows couldn’t recycle one or more of the items.", "Recycle Bin", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryInfo { internal uint Size; internal long Bytes, Items; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockIcon
    {
        internal uint Size;
        internal nint Icon;
        internal int SystemIndex, ResourceIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Path;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        internal nint Window;
        internal uint Operation;
        internal string From;
        internal string? To;
        internal ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] internal bool Aborted;
        internal nint NameMappings;
        internal string? Progress;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref QueryInfo result);
    [DllImport("shell32.dll")] private static extern int SHGetStockIconInfo(uint icon, uint flags, ref StockIcon result);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref FileOperation operation);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(nint window, string? root, uint flags);
}
