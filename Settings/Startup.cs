using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;

namespace Midna.Settings;

internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "Midna";
    private const string LegacyRunName = "WinOS";
    private const int LogonTrigger = 9, ExecAction = 0, InteractiveToken = 3, CreateOrUpdate = 6;
    private const int AboveNormalPriority = 3;

    internal enum Mode { Off, Standard, Priority, Legacy }

    internal static bool IsRegistrationError(Exception error) =>
        error is COMException or IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException;

    internal static Mode Read()
    {
        var (_, folder, taskName, _) = Connect();
        dynamic? task = FindTask(folder, taskName);
        if (task is not null && (bool)task.Enabled) return Mode.Priority;
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue(RunName) is string) return Mode.Standard;
        return run?.GetValue(LegacyRunName) is string ? Mode.Legacy : Mode.Off;
    }

    internal static void Set(Mode mode, string executable)
    {
        if (mode != Mode.Off && !File.Exists(executable))
            throw new FileNotFoundException("Midna.exe could not be found.", executable);

        var (scheduler, folder, taskName, user) = Connect();
        bool taskExists = FindTask(folder, taskName) is not null;
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        string? previousRun = run.GetValue(RunName) as string;
        string? previousLegacy = run.GetValue(LegacyRunName) as string;
        try
        {
            WriteRun(RunName, mode == Mode.Standard ? $"\"{executable}\"" : null);
            WriteRun(LegacyRunName, null);

            if (mode == Mode.Priority) RegisterPriority(scheduler, folder, taskName, user, executable);
            else if (taskExists) folder.DeleteTask(taskName, 0);
        }
        catch (Exception error) when (IsRegistrationError(error))
        {
            WriteRun(RunName, previousRun);
            WriteRun(LegacyRunName, previousLegacy);
            throw;
        }

        void WriteRun(string name, string? command)
        {
            if (command is null) run.DeleteValue(name, throwOnMissingValue: false);
            else run.SetValue(name, command);
        }
    }

    private static (dynamic Service, dynamic Folder, string TaskName, string User) Connect()
    {
        using var identity = WindowsIdentity.GetCurrent();
        string user = identity.User?.Value ?? throw new InvalidOperationException("Windows could not identify the current user.");
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Windows Task Scheduler is unavailable.");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return (service, service.GetFolder(@"\"), $"Midna Startup ({user})", user);
    }

    private static dynamic? FindTask(dynamic folder, string taskName)
    {
        // An absent priority task is normal in Standard and Off modes.
        foreach (dynamic task in folder.GetTasks(0))
            if (string.Equals((string)task.Name, taskName, StringComparison.OrdinalIgnoreCase)) return task;
        return null;
    }

    private static void RegisterPriority(dynamic scheduler, dynamic folder, string taskName, string user, string executable)
    {
        dynamic task = scheduler.NewTask(0);
        task.RegistrationInfo.Description = "Starts Midna with above-normal priority when you sign in.";
        task.Principal.UserId = user;
        task.Principal.LogonType = InteractiveToken;
        task.Settings.Priority = AboveNormalPriority;
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;

        dynamic trigger = task.Triggers.Create(LogonTrigger);
        trigger.UserId = user;
        dynamic action = task.Actions.Create(ExecAction);
        action.Path = executable;
        action.WorkingDirectory = Path.GetDirectoryName(executable);
        folder.RegisterTaskDefinition(taskName, task, CreateOrUpdate, user, null, InteractiveToken, null);
    }
}
