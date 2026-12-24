using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Midna;

internal sealed class CameraActivityMonitor : IDisposable
{
    private readonly ActivityCallback callback = new();
    private ISensorActivityMonitor? monitor;
    private bool mediaFoundationStarted;

    internal IReadOnlyCollection<uint> ActiveProcesses => callback.ActiveProcesses;

    internal static CameraActivityMonitor? Start()
    {
        var activity = new CameraActivityMonitor();
        try
        {
            const uint mediaFoundationVersion = 0x00020070;
            const uint noSockets = 1;
            if (MFStartup(mediaFoundationVersion, noSockets) >= 0)
            {
                activity.mediaFoundationStarted = true;
                if (MFCreateSensorActivityMonitor(activity.callback, out activity.monitor) >= 0 &&
                    activity.monitor is { } monitor && monitor.Start() >= 0) return activity;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or COMException) { }
        activity.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (monitor is { } current)
        {
            monitor = null;
            current.Stop();
            if (current is IMediaShutdown shutdown) shutdown.Shutdown();
            Marshal.ReleaseComObject(current);
        }
        if (mediaFoundationStarted)
        {
            mediaFoundationStarted = false;
            MFShutdown();
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class ActivityCallback : IActivitiesCallback
    {
        private volatile uint[] activeProcesses = [];
        internal IReadOnlyCollection<uint> ActiveProcesses => activeProcesses;

        public int OnActivitiesReport(IActivitiesReport reports)
        {
            if (reports.GetCount(out uint count) < 0) return 0;
            var active = new HashSet<uint>();
            for (uint device = 0; device < count; device++)
            {
                if (reports.GetActivityReport(device, out var report) < 0) continue;
                try
                {
                    if (report.GetProcessCount(out uint processes) < 0) continue;
                    for (uint process = 0; process < processes; process++)
                    {
                        if (report.GetProcessActivity(process, out var activity) < 0) continue;
                        try
                        {
                            if (activity.GetStreamingState(out int streaming) < 0 || streaming == 0) continue;
                            uint owner = activity.GetProcessId(out uint pid) >= 0 ? pid : 0;
                            // CaptureSignalMonitor samples capture cards every few seconds from this process.
                            if (owner != Environment.ProcessId) active.Add(owner);
                        }
                        finally { Marshal.ReleaseComObject(activity); }
                    }
                }
                finally { Marshal.ReleaseComObject(report); }
            }
            activeProcesses = [.. active];
            return 0;
        }
    }

    [ComImport, Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISensorActivityMonitor
    {
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
    }

    [ComImport, Guid("DE5072EE-DBE3-46DC-8A87-B6F631194751"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivitiesCallback
    {
        [PreserveSig] int OnActivitiesReport(IActivitiesReport reports);
    }

    [ComImport, Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivitiesReport
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetActivityReport(uint index, out IActivityReport report);
    }

    [ComImport, Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivityReport
    {
        [PreserveSig] int GetFriendlyName(nint name, uint length, out uint written);
        [PreserveSig] int GetSymbolicLink(nint link, uint length, out uint written);
        [PreserveSig] int GetProcessCount(out uint count);
        [PreserveSig] int GetProcessActivity(uint index, out IProcessActivity activity);
    }

    [ComImport, Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProcessActivity
    {
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int GetStreamingState(out int streaming);
    }

    [ComImport, Guid("97EC2EA4-0E42-4937-97AC-9D6D328824E1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMediaShutdown
    {
        [PreserveSig] int Shutdown();
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfsensorgroup.dll")] private static extern int MFCreateSensorActivityMonitor(
        IActivitiesCallback callback, out ISensorActivityMonitor? monitor);
}
