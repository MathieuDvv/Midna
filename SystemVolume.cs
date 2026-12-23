using System;
using System.Runtime.InteropServices;

namespace Midna;

/// <summary>Reads the volume of the current audio output. Use it from one thread at a time.</summary>
internal sealed class SystemVolume : IDisposable
{
    private const int RefreshDelay = 5000;
    private IEndpointVolume? endpoint;
    private long openedAt;

    /// <summary>The volume from 0 to 1, with 0 while muted, or null without an audio output.</summary>
    internal float? Read()
    {
        try
        {
            // The default output can change at any time, so look it up again now and then.
            if (endpoint is null || Environment.TickCount64 - openedAt > RefreshDelay) Open();
            if (endpoint is null || endpoint.GetMasterVolumeLevelScalar(out float level) < 0 || endpoint.GetMute(out int muted) < 0)
            {
                Close();
                return null;
            }
            return muted != 0 ? 0 : level;
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { Close(); return null; }
    }

    private void Open()
    {
        Close();
        openedAt = Environment.TickCount64;
        var enumerator = (IDeviceEnumerator)AudioDevices.Open();
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out var device) < 0) return;
            try
            {
                var id = typeof(IEndpointVolume).GUID;
                if (device.Activate(ref id, 23, 0, out object found) >= 0) endpoint = found as IEndpointVolume;
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private void Close()
    {
        if (endpoint is not null) Marshal.ReleaseComObject(endpoint);
        endpoint = null;
    }

    public void Dispose() => Close();

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid id, uint context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object found);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        void RegisterControlChangeNotify();
        void UnregisterControlChangeNotify();
        void GetChannelCount();
        void SetMasterVolumeLevel();
        void SetMasterVolumeLevelScalar();
        void GetMasterVolumeLevel();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        void SetMute();
        [PreserveSig] int GetMute(out int muted);
    }
}
