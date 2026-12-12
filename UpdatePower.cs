using System;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32.SafeHandles;

namespace Midna;

internal static class UpdatePower
{
    internal static bool RestartPending()
    {
        object? system = null;
        try
        {
            var type = Type.GetTypeFromProgID("Microsoft.Update.SystemInfo");
            return type is not null && (system = Activator.CreateInstance(type)) is not null &&
                type.InvokeMember("RebootRequired", BindingFlags.GetProperty, null, system, null) is true;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or TargetInvocationException or MissingMemberException) { return false; }
        finally { if (system is not null) Marshal.ReleaseComObject(system); }
    }

    internal static void Confirm(bool restart)
    {
        string title = restart ? "Update and Restart" : "Update and Shut Down";
        string next = restart ? "restart" : "shut down";
        if (MessageBox.Show($"Install pending Windows updates and {next} this PC?", title,
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        int result = Request(restart);
        if (result != 0) MessageBox.Show(new Win32Exception(result).Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static int Request(bool restart)
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out var token)) return Marshal.GetLastPInvokeError();
        using (token)
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid)) return Marshal.GetLastPInvokeError();
            var enable = new TokenPrivileges(1, luid, 2);
            if (!AdjustTokenPrivileges(token, false, ref enable, Marshal.SizeOf<TokenPrivileges>(), out var previous, out _))
                return Marshal.GetLastPInvokeError();
            int error = Marshal.GetLastPInvokeError();
            if (error != 0) return error;
            try
            {
                const uint installUpdates = 0x40, restartFlag = 0x04, powerOffFlag = 0x08, plannedInstallation = 0x80020002;
                return InitiateShutdown(null, null, 0, installUpdates | (restart ? restartFlag : powerOffFlag), plannedInstallation);
            }
            finally
            {
                if (previous.Count != 0) AdjustTokenPrivileges(token, false, ref previous, 0, 0, 0);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)] private record struct Luid(uint Low, int High);
    [StructLayout(LayoutKind.Sequential)] private record struct TokenPrivileges(uint Count, Luid Luid, uint Attributes);

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint rights, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupPrivilegeValue(string? machine, string name, out Luid luid);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token,
        bool disableAll, ref TokenPrivileges state, int length, out TokenPrivileges previous, out int returned);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token,
        bool disableAll, ref TokenPrivileges state, int length, nint previous, nint returned);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int InitiateShutdown(string? machine, string? message, uint delay, uint flags, uint reason);
}
