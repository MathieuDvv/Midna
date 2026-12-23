using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;

namespace Midna.Setup;

public partial class SetupWindow : Window
{
    private const string ProgressPrefix = "MIDNA_PROGRESS:";
    private const string ErrorPrefix = "MIDNA_ERROR:";
    private const string WarningPrefix = "MIDNA_WARNING:";
    private readonly string destination;
    private bool installing;
    private bool complete;

    public SetupWindow()
    {
        InitializeComponent();
        string adjacent = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        destination = File.Exists(Path.Combine(adjacent, "Midna.exe")) && File.Exists(Path.Combine(adjacent, "Settings", "Midna.Settings.exe"))
            ? adjacent
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Midna");
        InstallPath.Text = destination;
        InstallPath.ToolTip = destination;
        if (File.Exists(Path.Combine(destination, "Midna.exe")))
        {
            Heading.Text = "Update Midna";
            Description.Text = "Refresh your desktop with the latest version of Midna.";
            Primary.Content = "_Update and open Midna";
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = installing;
        base.OnClosing(e);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private async void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (complete) { Close(); return; }
        if (installing) return;

        installing = true;
        Primary.IsEnabled = CloseButton.IsEnabled = false;
        InstallProgress.Visibility = Visibility.Visible;
        Announce("Preparing Midna");
        try
        {
            string? warning = await InstallAsync();
            complete = true;
            Heading.Text = "You’re all set.";
            Description.Text = "Midna is running on your desktop.";
            Announce(warning ?? "Open Midna again from the Start menu.");
            Primary.Content = "_Done";
        }
        catch (Exception error)
        {
            Heading.Text = "Setup stopped";
            Description.Text = "Windows couldn’t finish installing Midna.";
            Announce(error.Message);
            Primary.Content = "_Try again";
        }
        finally
        {
            installing = false;
            InstallProgress.Visibility = Visibility.Collapsed;
            Primary.IsEnabled = CloseButton.IsEnabled = true;
            Primary.Focus();
        }
    }

    private async Task<string?> InstallAsync()
    {
        // The lock spans extraction and deployment, including setup copies opened in another session.
        string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        await using var installLock = OpenInstallLock(localData);
        string stage = Directory.CreateTempSubdirectory("MidnaSetup-").FullName;
        try
        {
            string script = Path.Combine(stage, "Update-Midna.ps1");
            string archive = Path.Combine(stage, "MidnaPayload.zip");
            await ExtractAsync("Update-Midna.ps1", script);
            await ExtractAsync("MidnaPayload.zip", archive);

            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = stage
            };
            foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
                                                "-InstallPackage", archive, "-InstallDirectory", destination })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows could not start the installation.");
            Task<string> errors = process.StandardError.ReadToEndAsync();
            string? failure = null;
            string? warning = null;
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.StartsWith(ProgressPrefix, StringComparison.Ordinal)) Announce(line[ProgressPrefix.Length..]);
                else if (line.StartsWith(ErrorPrefix, StringComparison.Ordinal)) failure = line[ErrorPrefix.Length..];
                else if (line.StartsWith(WarningPrefix, StringComparison.Ordinal)) warning = line[WarningPrefix.Length..];
            }
            await process.WaitForExitAsync();
            string diagnostics = await errors;
            if (process.ExitCode != 0)
            {
                string log = Path.Combine(localData, "MidnaSetup.log");
                try { await File.WriteAllTextAsync(log, diagnostics); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { log = ""; }
                string details = log.Length == 0 ? "" : $" Details are in {log}.";
                throw new InvalidOperationException(failure ?? $"Setup exited with code {process.ExitCode}.{details}");
            }
            return warning;
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static FileStream OpenInstallLock(string localData)
    {
        try { return new FileStream(Path.Combine(localData, "MidnaSetup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("Another copy of Midna Setup is using the installation. Close it and try again.", error); }
    }

    private static async Task ExtractAsync(string name, string target)
    {
        using Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("This installer is missing its application files. Build a new copy with Build-MidnaSetup.ps1.");
        await using FileStream output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(output);
    }

    private void Announce(string message)
    {
        Status.Text = message;
        UIElementAutomationPeer.FromElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
