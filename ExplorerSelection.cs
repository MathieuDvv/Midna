using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Microsoft.CSharp.RuntimeBinder;

namespace Midna;

internal static class ExplorerSelection
{
    internal readonly record struct Context(nint Frame, nint View, nint Focus);
    internal sealed record Selection(string Folder, string[] Files);

    internal static Context? FocusedView()
    {
        nint frame = Native.GetForegroundWindow();
        if (frame == 0 || Native.Class(frame) != "CabinetWClass") return null;
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(0, ref info) || info.Focus == 0) return null;
        string focusedClass = Native.Class(info.Focus);
        if (focusedClass is not ("DirectUIHWND" or "SysListView32" or "SHELLDLL_DefView")) return null;
        for (nint parent = info.Focus; parent != 0 && parent != frame; parent = GetAncestor(parent, 1))
            if (Native.Class(parent) == "SHELLDLL_DefView") return new Context(frame, parent, info.Focus);
        return null;
    }

    internal static Selection? Read(Context context, Func<bool> cancelled)
    {
        try
        {
            if (cancelled() || FocusedView() != context || AutomationElement.FocusedElement?.Current.ControlType is not { } focused ||
                (focused != ControlType.List && focused != ControlType.ListItem && focused != ControlType.DataItem &&
                 focused != ControlType.DataGrid && focused != ControlType.Pane)) return null;
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic windows = shell.Windows();
                try
                {
                    int count = windows.Count;
                    int sameFrame = 0;
                    int onlyCandidate = -1;
                    for (int index = 0; index < count; index++)
                    {
                        if (cancelled()) return null;
                        dynamic? browser = windows.Item(index);
                        if (browser is null) continue;
                        try
                        {
                            if ((nint)(long)browser.HWND != context.Frame) continue;
                            sameFrame++;
                            onlyCandidate = index;
                            if (IsActiveView((object)browser, context)) return ReadView(browser, context, cancelled);
                        }
                        finally { Release(browser); }
                    }
                    if (sameFrame == 1 && !cancelled() && FocusedView() == context)
                    {
                        dynamic? browser = windows.Item(onlyCandidate);
                        try { return browser is not null ? ReadView(browser, context, cancelled) : null; }
                        finally { Release(browser); }
                    }
                }
                finally { Release(windows); }
            }
            finally { Release(shell); }
        }
        catch (Exception error) when (error is COMException or RuntimeBinderException or ElementNotAvailableException or
            UnauthorizedAccessException or InvalidCastException or InvalidOperationException or ArgumentException) { }
        return null;
    }

    private static Selection? ReadView(dynamic browser, Context context, Func<bool> cancelled)
    {
        string folder = browser.LocationURL ?? "";
        dynamic document = browser.Document;
        try
        {
            dynamic selected = document.SelectedItems();
            try
            {
                int count = selected.Count;
                if (count == 0) return null;
                var files = new List<string>(count);
                for (int index = 0; index < count; index++)
                {
                    if (cancelled()) return null;
                    dynamic item = selected.Item(index);
                    try
                    {
                        if (item.IsFileSystem == true && item.IsFolder == false)
                        {
                            string? path = item.Path as string;
                            if (path is not null && Path.IsPathFullyQualified(path)) files.Add(path);
                        }
                    }
                    finally { Release(item); }
                }
                return files.Count > 0 && FocusedView() == context ? new Selection(folder, files.ToArray()) : null;
            }
            finally { Release(selected); }
        }
        finally { Release(document); }
    }

    private static bool IsActiveView(object browser, Context context)
    {
        if (browser is not ServiceProvider provider) return false;
        Guid service = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
        Guid id = typeof(ShellBrowser).GUID;
        if (provider.QueryService(ref service, ref id, out ShellBrowser? shell) < 0 || shell is null) return false;
        try
        {
            if (shell.GetWindow(out nint tab) >= 0 && InsideView(tab, context.View, context.Frame)) return true;
            if (shell.QueryActiveShellView(out ShellView? view) < 0 || view is null) return false;
            try
            {
                return view.GetWindow(out nint hwnd) >= 0 &&
                    (InsideView(hwnd, context.View, context.Frame) || InsideView(context.View, hwnd, context.Frame));
            }
            finally { Release(view); }
        }
        finally { Release(shell); }
    }

    private static bool InsideView(nint ancestor, nint child, nint frame)
    {
        for (nint current = child; current != 0 && current != frame; current = GetAncestor(current, 1))
            if (current == ancestor) return true;
        return false;
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal Native.Rect CaretBounds;
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid id, out ShellBrowser? result);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ShellView
    {
        [PreserveSig] int GetWindow(out nint hwnd);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ShellBrowser
    {
        [PreserveSig] int GetWindow(out nint hwnd);
        [PreserveSig] int ContextSensitiveHelp(int enterMode);
        [PreserveSig] int InsertMenusSB(nint menu, nint widths);
        [PreserveSig] int SetMenuSB(nint menu, nint oleMenu, nint activeWindow);
        [PreserveSig] int RemoveMenusSB(nint menu);
        [PreserveSig] int SetStatusTextSB(nint text);
        [PreserveSig] int EnableModelessSB(int enable);
        [PreserveSig] int TranslateAcceleratorSB(nint message, ushort id);
        [PreserveSig] int BrowseObject(nint item, uint flags);
        [PreserveSig] int GetViewStateStream(uint mode, out nint stream);
        [PreserveSig] int GetControlWindow(uint id, out nint window);
        [PreserveSig] int SendControlMsg(uint id, uint message, nint wParam, nint lParam, out nint result);
        [PreserveSig] int QueryActiveShellView(out ShellView? view);
    }

    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
}
