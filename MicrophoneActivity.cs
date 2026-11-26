using System;
using System.Runtime.InteropServices;

namespace Midna;

internal static class MicrophoneActivity
{
    internal static bool IsActive()
    {
        try
        {
            var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            try
            {
                const int capture = 1;
                const uint activeEndpoint = 1;
                if (enumerator.EnumAudioEndpoints(capture, activeEndpoint, out var devices) < 0) return false;
                try
                {
                    if (devices.GetCount(out uint count) < 0) return false;
                    for (uint index = 0; index < count; index++)
                    {
                        if (devices.Item(index, out var device) < 0) continue;
                        try { if (HasActiveSession(device)) return true; }
                        finally { Marshal.ReleaseComObject(device); }
                    }
                }
                finally { Marshal.ReleaseComObject(devices); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (COMException) { }
        return false;
    }

    private static bool HasActiveSession(IDevice device)
    {
        Guid id = typeof(ISessionManager).GUID;
        const uint allContexts = 23;
        if (device.Activate(ref id, allContexts, 0, out var manager) < 0) return false;
        try
        {
            if (manager.GetSessionEnumerator(out var sessions) < 0) return false;
            try
            {
                if (sessions.GetCount(out int count) < 0) return false;
                for (int index = 0; index < count; index++)
                {
                    if (sessions.GetSession(index, out var session) < 0) continue;
                    try
                    {
                        const int activeSession = 1;
                        if (session.GetState(out int state) >= 0 && state == activeSession) return true;
                    }
                    finally { Marshal.ReleaseComObject(session); }
                }
            }
            finally { Marshal.ReleaseComObject(sessions); }
        }
        finally { Marshal.ReleaseComObject(manager); }
        return false;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid id, uint context, nint parameters, out ISessionManager manager);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager
    {
        [PreserveSig] int GetAudioSessionControl(nint id, uint flags, out ISessionControl control);
        [PreserveSig] int GetSimpleAudioVolume(nint id, uint flags, out nint volume);
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out ISessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl
    {
        [PreserveSig] int GetState(out int state);
    }
}
