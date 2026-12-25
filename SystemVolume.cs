using System;
using System.Runtime.InteropServices;

namespace Midna;

/// <summary>Reads and sets the volume of the current audio output, or of the current microphone. Use it from one thread at a time.</summary>
internal sealed class SystemVolume(bool microphone = false) : IDisposable
{
    internal readonly record struct State(float Level, bool Muted, string Device);

    private const int RefreshDelay = 1000;
    private IEndpointVolume? endpoint;
    private string device = "";
    private long openedAt;

    /// <summary>The volume from 0 to 1, with 0 while muted, or null without a device.</summary>
    internal float? Read() => ReadState() is { } state ? state.Muted ? 0 : state.Level : null;

    /// <summary>The volume, whether it is muted, and the id of the device it belongs to, or null without a device.</summary>
    internal State? ReadState() => Use(volume =>
        volume.GetMasterVolumeLevelScalar(out float level) >= 0 && volume.GetMute(out int muted) >= 0
            ? new State(level, muted != 0, device) : (State?)null);

    internal bool SetLevel(double level) => Change(volume => volume.SetMasterVolumeLevelScalar((float)Math.Clamp(level, 0, 1), 0));

    internal bool SetMuted(bool muted) => Change(volume => volume.SetMute(muted ? 1 : 0, 0));

    /// <summary>Does what Windows does for a volume key: two percent at a time, and turning it up also unmutes.</summary>
    internal bool Step(bool up)
    {
        if (ReadState() is not { } state) return false;
        return (!up || !state.Muted || SetMuted(false)) && SetLevel((Math.Round(state.Level * 50) + (up ? 1 : -1)) / 50);
    }

    private bool Change(Func<IEndpointVolume, int> change) => Use(volume => change(volume) >= 0 ? true : (bool?)null) == true;

    private T? Use<T>(Func<IEndpointVolume, T?> action) where T : struct
    {
        try
        {
            // The default device can change at any time, so look it up again now and then.
            if (endpoint is null || Environment.TickCount64 - openedAt > RefreshDelay) Open();
            if (endpoint is null) return null;
            var result = action(endpoint);
            if (result is null) Close();
            return result;
        }
        catch (Exception error) when (error is COMException or InvalidCastException) { Close(); return null; }
    }

    private void Open()
    {
        openedAt = Environment.TickCount64;
        var enumerator = (IDeviceEnumerator)AudioDevices.Open();
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(microphone ? 1 : 0, 1, out var found) < 0) { Close(); return; }
            try
            {
                if (found.GetId(out var id) < 0 || id is null) { Close(); return; }
                if (endpoint is not null && id == device) return;
                Close();
                var type = typeof(IEndpointVolume).GUID;
                if (found.Activate(ref type, 23, 0, out object volume) >= 0) (endpoint, device) = (volume as IEndpointVolume, id);
            }
            finally { Marshal.ReleaseComObject(found); }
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
        [PreserveSig] int OpenPropertyStore(uint access, out nint properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        void RegisterControlChangeNotify();
        void UnregisterControlChangeNotify();
        void GetChannelCount();
        void SetMasterVolumeLevel();
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, nint context);
        void GetMasterVolumeLevel();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel();
        void SetChannelVolumeLevelScalar();
        void GetChannelVolumeLevel();
        void GetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute(int muted, nint context);
        [PreserveSig] int GetMute(out int muted);
    }
}
