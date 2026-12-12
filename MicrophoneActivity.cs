using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Midna;

internal static class MicrophoneActivity
{
    internal static IReadOnlyCollection<uint> ActiveProcesses()
    {
        var active = new HashSet<uint>();
        try
        {
            var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            try
            {
                const int capture = 1;
                const uint activeEndpoint = 1;
                if (enumerator.EnumAudioEndpoints(capture, activeEndpoint, out var devices) < 0) return active;
                try
                {
                    if (devices.GetCount(out uint count) < 0) return active;
                    for (uint index = 0; index < count; index++)
                    {
                        if (devices.Item(index, out var device) < 0) continue;
                        try { ReadActiveSessions(device, active); }
                        finally { Marshal.ReleaseComObject(device); }
                    }
                }
                finally { Marshal.ReleaseComObject(devices); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (COMException) { }
        return active;
    }

    private static void ReadActiveSessions(IDevice device, HashSet<uint> active)
    {
        Guid id = typeof(ISessionManager).GUID;
        const uint allContexts = 23;
        if (device.Activate(ref id, allContexts, 0, out var manager) < 0) return;
        try
        {
            if (manager.GetSessionEnumerator(out var sessions) < 0) return;
            try
            {
                if (sessions.GetCount(out int count) < 0) return;
                for (int index = 0; index < count; index++)
                {
                    if (sessions.GetSession(index, out var session) < 0) continue;
                    try
                    {
                        const int activeSession = 1;
                        if (session.GetState(out int state) >= 0 && state == activeSession)
                            active.Add(session is ISessionControl2 owner && owner.GetProcessId(out uint pid) >= 0 ? pid : 0);
                    }
                    finally { Marshal.ReleaseComObject(session); }
                }
            }
            finally { Marshal.ReleaseComObject(sessions); }
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    internal static LauncherEntry[] PlaybackDevices()
    {
        var results = new List<LauncherEntry>();
        try
        {
            var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            try
            {
                const int render = 0, multimedia = 1;
                string? current = null;
                if (enumerator.GetDefaultAudioEndpoint(render, multimedia, out var defaultDevice) >= 0)
                {
                    try { defaultDevice.GetId(out current); }
                    finally { Marshal.ReleaseComObject(defaultDevice); }
                }
                if (enumerator.EnumAudioEndpoints(render, 1, out var devices) < 0) return [];
                try
                {
                    if (devices.GetCount(out uint count) < 0) return [];
                    for (uint index = 0; index < count; index++)
                    {
                        if (devices.Item(index, out var device) < 0) continue;
                        try
                        {
                            if (device.GetId(out var id) < 0 || id is null || device.OpenPropertyStore(0, out var properties) < 0) continue;
                            try
                            {
                                var key = new PropertyKey(new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
                                if (properties.GetValue(ref key, out var value) < 0) continue;
                                try
                                {
                                    if (value.Type == 31 && Marshal.PtrToStringUni(value.Value) is { } name)
                                        results.Add(new(name, id == current ? "Current audio output" : "Switch audio output", id, "Audio"));
                                }
                                finally { PropVariantClear(ref value); }
                            }
                            finally { Marshal.ReleaseComObject(properties); }
                        }
                        finally { Marshal.ReleaseComObject(device); }
                    }
                }
                finally { Marshal.ReleaseComObject(devices); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (COMException) { }
        return [.. results];
    }

    internal static bool SetPlaybackDevice(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfig();
            try { return policy.SetDefaultEndpoint(id, 0) >= 0 && policy.SetDefaultEndpoint(id, 1) >= 0; }
            finally { Marshal.ReleaseComObject(policy); }
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { return false; }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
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
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct PropertyKey(Guid Format, uint Id);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal nint Value;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropertyValue value);

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfig;

    // The default-endpoint policy interface is absent on some Windows builds.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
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

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl2
    {
        void GetState();
        void GetDisplayName();
        void SetDisplayName();
        void GetIconPath();
        void SetIconPath();
        void GetGroupingParam();
        void SetGroupingParam();
        void RegisterAudioSessionNotification();
        void UnregisterAudioSessionNotification();
        void GetSessionIdentifier();
        void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out uint pid);
    }
}
