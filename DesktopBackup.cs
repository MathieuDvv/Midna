using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Midna;

internal sealed partial class DesktopShell
{
    private long nextBackupCheck;
    private Task? dailyBackup;

    /// <summary>Saves the day's backup to the chosen folder, checking about once an hour.</summary>
    private void BackUpDaily()
    {
        string folder = preferences.BackupFolder;
        long tick = Environment.TickCount64;
        if (folder.Length == 0 || tick < nextBackupCheck || dailyBackup is { IsCompleted: false }) return;
        nextBackupCheck = tick + 3_600_000;
        string midna = Path.GetDirectoryName(settingsFile)!;
        dailyBackup = Task.Run(() =>
        {
            try { MidnaBackup.CreateDaily(midna, folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { Trace.WriteLine(error); }
        });
    }
}
