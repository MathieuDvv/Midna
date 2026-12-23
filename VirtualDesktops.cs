using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Midna;

/// <summary>
/// Windows' own virtual desktops, which Midna calls spaces. Reading them uses the documented API and the registry.
/// Jumping to a numbered space and sending another app's window there need Explorer's private interface; its answers are
/// checked against the documented ones first, and without it those two commands fall back or do nothing.
/// </summary>
internal sealed class VirtualDesktops
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
    // Windows files windows shown on every desktop under these instead of a desktop.
    private static readonly Guid PinnedWindow = new("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC"), PinnedApp = new("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC");
    private IVirtualDesktopManager? manager;

    /// <summary>Every space in order. Windows writes the list only once there has been more than one.</summary>
    internal static IReadOnlyList<Guid> All()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        if (key?.GetValue("VirtualDesktopIDs") is not byte[] { Length: >= 16 } ids || ids.Length % 16 != 0) return [];
        return ids.Chunk(16).Select(id => new Guid(id)).ToArray();
    }

    internal static Guid Current()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue("CurrentVirtualDesktop") is byte[] { Length: 16 } id ? new Guid(id) : All().FirstOrDefault();
    }

    /// <summary>The space a window belongs to, or null when it is on every space or Windows does not know it (yet).</summary>
    internal Guid? Of(nint window)
    {
        try
        {
            manager ??= (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new("AA509086-5CA9-4C25-8F95-589D3C07B48A"))!)!;
            if (manager.GetWindowDesktopId(window, out var id) < 0 || id == Guid.Empty || id == PinnedWindow || id == PinnedApp) return null;
            return id;
        }
        catch (COMException) { manager = null; return null; } // Explorer restarted.
        catch (InvalidComObjectException) { manager = null; return null; }
    }

    internal static bool Switch(Guid space) => WithExplorer((desktops, _) =>
    {
        nint target = Find(desktops, space);
        if (target == 0) return false;
        try { return desktops.SwitchDesktop(target) >= 0; }
        finally { Marshal.Release(target); }
    });

    internal static bool Move(nint window, Guid space) => WithExplorer((desktops, views) =>
    {
        nint target = Find(desktops, space), view = 0;
        if (target == 0) return false;
        try
        {
            return views.GetViewForHwnd(window, out view) >= 0 && view != 0 && desktops.CanViewMoveDesktops(view, out int movable) >= 0 &&
                movable != 0 && desktops.MoveViewToDesktop(view, target) >= 0;
        }
        finally
        {
            Marshal.Release(target);
            if (view != 0) Marshal.Release(view);
        }
    });

    /// <summary>Steps to the neighbouring space with Windows' own shortcut, which also plays its slide animation.</summary>
    internal static void Step(bool next) => Native.Shortcut(0x11, 0x5B, next ? (ushort)0x27 : (ushort)0x25);

    internal static bool CanMoveWindows => WithExplorer((_, _) => true);

    private static bool WithExplorer(Func<IVirtualDesktopManagerInternal, IApplicationViewCollection, bool> use)
    {
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromCLSID(new("C2F03A33-21F5-47FA-B4BB-156362A2F239"))!);
            if (shell is not IServiceProvider services) return false;
            Guid service = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B"), id = typeof(IVirtualDesktopManagerInternal).GUID, views = typeof(IApplicationViewCollection).GUID;
            if (services.QueryService(ref service, ref id, out var internals) < 0 || internals is not IVirtualDesktopManagerInternal desktops ||
                services.QueryService(ref views, ref views, out var collection) < 0 || collection is not IApplicationViewCollection found) return false;
            // A Windows update can change this interface: use it only while it agrees with what the registry says.
            var known = All();
            if (known.Count == 0 || desktops.GetCount(out int count) < 0 || count != known.Count ||
                desktops.GetCurrentDesktop(out nint current) < 0 || current == 0) return false;
            // Both must be held to be compared: a released proxy's address can be reused.
            nint same = Find(desktops, Current());
            bool agrees = current == same;
            Marshal.Release(current);
            if (same != 0) Marshal.Release(same);
            return agrees && use(desktops, found);
        }
        catch (Exception error) when (error is COMException or InvalidCastException or InvalidComObjectException or MissingMethodException) { return false; }
        finally { if (shell is not null) Marshal.ReleaseComObject(shell); }
    }

    private static nint Find(IVirtualDesktopManagerInternal desktops, Guid space) => desktops.FindDesktop(ref space, out nint found) >= 0 ? found : 0;

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint window, out int current);
        [PreserveSig] int GetWindowDesktopId(nint window, out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(nint window, ref Guid desktop);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
    }

    [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationViewCollection
    {
        [PreserveSig] int GetViews(out nint views);
        [PreserveSig] int GetViewsByZOrder(out nint views);
        [PreserveSig] int GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out nint views);
        [PreserveSig] int GetViewForHwnd(nint window, out nint view);
    }

    [ComImport, Guid("53F5CA0B-158F-4124-900C-057158060B27"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManagerInternal
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int MoveViewToDesktop(nint view, nint desktop);
        [PreserveSig] int CanViewMoveDesktops(nint view, out int movable);
        [PreserveSig] int GetCurrentDesktop(out nint desktop);
        [PreserveSig] int GetDesktops(out nint desktops);
        [PreserveSig] int GetAdjacentDesktop(nint from, int direction, out nint desktop);
        [PreserveSig] int SwitchDesktop(nint desktop);
        [PreserveSig] int SwitchDesktopAndMoveForegroundView(nint desktop);
        [PreserveSig] int CreateDesktop(out nint desktop);
        [PreserveSig] int MoveDesktop(nint desktop, int index);
        [PreserveSig] int RemoveDesktop(nint desktop, nint fallback);
        [PreserveSig] int FindDesktop(ref Guid id, out nint desktop);
    }
}
