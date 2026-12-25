using System;
using System.Runtime.InteropServices;

namespace Midna;

/// <summary>Windows' Do Not Disturb. Windows has no documented way to change it, so this asks the object its own settings use.</summary>
internal static class DoNotDisturb
{
    private const string Off = "Microsoft.QuietHoursProfile.Unrestricted", On = "Microsoft.QuietHoursProfile.PriorityOnly";

    /// <summary>Whether it is on, or null when Windows does not say.</summary>
    internal static bool? Read() => Use(settings => settings.GetUserSelectedProfile(out var profile) >= 0 && profile is not null
        ? !profile.Equals(Off, StringComparison.OrdinalIgnoreCase) : (bool?)null);

    internal static bool Set(bool on) => Use(settings => settings.SetUserSelectedProfile(on ? On : Off) >= 0 ? true : (bool?)null) == true;

    internal static bool Toggle() => Read() is { } on && Set(!on);

    private static bool? Use(Func<IQuietHoursSettings, bool?> action)
    {
        object? found = null;
        try
        {
            found = Activator.CreateInstance(Type.GetTypeFromCLSID(new("F53321FA-34F8-4B7F-B9A3-361877CB94CF"))!);
            return found is IQuietHoursSettings settings ? action(settings) : null;
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException) { return null; }
        finally { if (found is not null) Marshal.ReleaseComObject(found); }
    }

    [ComImport, Guid("6BFF4732-81EC-4FFB-AE67-B6C1BC29631F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IQuietHoursSettings
    {
        [PreserveSig] int GetUserSelectedProfile([MarshalAs(UnmanagedType.LPWStr)] out string? profile);
        [PreserveSig] int SetUserSelectedProfile([MarshalAs(UnmanagedType.LPWStr)] string profile);
    }
}
