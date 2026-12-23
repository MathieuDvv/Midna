using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Midna;

internal sealed partial class DesktopShell
{
    private SnapHotkeys? snapHotkeys;
    private WindowManager? windowManager;
    private bool checkingOldManager, oldManagerChecked;

    /// <summary>Midna either arranges every window itself or, with that off, snaps the active one on request.</summary>
    private void ConfigureWindows()
    {
        bool arrange = !preview && running && preferences.TileWindows;
        if (!arrange)
        {
            windowManager?.Dispose();
            windowManager = null;
        }
        else if (!oldManagerChecked) CheckOldManager();
        else if (windowManager is null)
        {
            windowManager = new WindowManager(new WindowSystem { Excludes = overlayApps.Excludes },
                Path.Combine(Path.GetDirectoryName(settingsFile)!, "window-layout.json")) { Paused = DesktopLocked };
            windowManager.Start(WantsWindowShortcuts, preferences.KeyboardBar);
        }
        else windowManager.UseShortcuts(WantsWindowShortcuts, preferences.KeyboardBar);
        keyboard?.SetCarry(windowManager is null ? null : point => windowManager is { } manager && manager.TryCarry(Native.RootWindowAt(point)),
            () => windowManager?.EndCarry());

        bool snap = !preview && running && preferences.WindowSnapping && !arrange;
        WindowSnapping.Available = snap;
        if (snap == snapHotkeys is not null) return;
        if (snap) snapHotkeys = new SnapHotkeys(() => running && !lockScreen.IsLocked);
        else
        {
            snapHotkeys!.Dispose();
            snapHotkeys = null;
        }
    }

    // Games use Alt with letters too.
    private bool WantsWindowShortcuts => preferences.WindowShortcuts && gamingMonitors.Count == 0;

    /// <summary>
    /// Earlier versions of Midna installed GlazeWM. Two window managers would fight over every window, so ask once to
    /// retire it, and leave the windows to it if the user would rather keep it.
    /// </summary>
    private async void CheckOldManager()
    {
        if (checkingOldManager) return;
        checkingOldManager = true;
        bool retired = await Task.Run(() =>
        {
            if (!OldManager.InUse) return true;
            var answer = MessageBox.Show("Midna now arranges windows itself and no longer needs GlazeWM, which would move the same windows.\n\n" +
                "Close GlazeWM and stop it from starting when you sign in? It stays installed, and you can remove it in Windows Settings.\n\n" +
                "Choose No to keep using GlazeWM. Midna will then leave your windows alone.",
                "Midna", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes, MessageBoxOptions.DefaultDesktopOnly);
            return answer == MessageBoxResult.Yes && OldManager.Retire();
        });
        checkingOldManager = false;
        if (disposed || !running) return;
        oldManagerChecked = retired;
        if (!retired)
        {
            preferences.TileWindows = false;
            Save(); // Configures the windows again, now without arranging them.
        }
        else ConfigureWindows();
    }

    private static class OldManager
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Entry = "GlazeWM";

        private static bool Running
        {
            get
            {
                var found = Process.GetProcessesByName("glazewm");
                foreach (var process in found) process.Dispose();
                return found.Length > 0;
            }
        }

        internal static bool InUse
        {
            get
            {
                using var run = Registry.CurrentUser.OpenSubKey(Run);
                return run?.GetValue(Entry) is not null || Running;
            }
        }

        internal static bool Retire()
        {
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(Run, writable: true)) run?.DeleteValue(Entry, throwOnMissingValue: false);
                if (!Running) return true;
                // Its own exit command also brings back the windows it has hidden on other workspaces.
                string command = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "glzr.io", "GlazeWM", "cli", "glazewm.exe");
                if (!File.Exists(command)) return false;
                var start = new ProcessStartInfo(command) { UseShellExecute = false, CreateNoWindow = true };
                foreach (string part in new[] { "command", "wm-exit" }) start.ArgumentList.Add(part);
                using (var exit = Process.Start(start)) exit?.WaitForExit(5000);
                for (int wait = 0; wait < 50 && Running; wait++) System.Threading.Thread.Sleep(100);
                return !Running;
            }
            catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
        }
    }
}
