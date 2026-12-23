using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Midna.Settings;

public partial class App : Application
{
    private const string InstanceName = "Local\\WinOS.SettingsApp";
    private Mutex? instance;
    private MainWindow? window;
    private DockMaterialWindow? dockMaterial;
    private FilePreviewWindow? filePreview;
    private LauncherWindow? launcher;
    private CaptureViewerWindow? captureViewer;

    public App() => InitializeComponent();

    internal static FontFamily UiFont => (FontFamily)Current.Resources["ContentControlThemeFontFamily"];

    /// <summary>settings.json, Midna.exe and the page to open, from Midna's command line.</summary>
    internal sealed record Launch(string SettingsFile, string? Midna, string? Page, bool Preview);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        if (commandLine is [_, "--launcher"])
        {
            var settings = Parse([]).SettingsFile;
            if (!SearchEnabled(settings)) { Exit(); return; }
            ApplyTypeface(settings);
            launcher = new LauncherWindow { ExitOnHide = true };
            launcher.Closed += (_, _) => Exit();
            launcher.ShowFromCursor();
            return;
        }
        if (commandLine is [_, "--capture", var device, var name, ..])
        {
            string settings = Parse(commandLine).SettingsFile;
            ApplyTypeface(settings);
            // One window per capture card: a second request leaves the open one to the shell, which focuses it.
            instance = new Mutex(true, "Local\\Midna.Capture." + Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(device.ToUpperInvariant())))[..16], out bool only);
            if (!only) { Exit(); return; }
            captureViewer = new CaptureViewerWindow(device, name.Length is > 0 and <= 80 ? name : "Capture card", settings);
            return;
        }
        if (commandLine is [_, "--file-preview-host", var pipe])
        {
            ApplyTypeface(Parse([]).SettingsFile);
            filePreview = new FilePreviewWindow(pipe);
            return;
        }
        if (commandLine is [_, "--dock-material", var owner, var handle] &&
            int.TryParse(owner, out int processId) && long.TryParse(handle, out long dockHandle))
        {
            try
            {
                if (!Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported()) { Exit(); return; }
                dockMaterial = new DockMaterialWindow(Process.GetProcessById(processId), (nint)dockHandle);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or
                System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception) { Exit(); }
            return;
        }
        var launch = Parse(commandLine);
        instance = new Mutex(true, InstanceName, out bool first);
        if (!first)
        {
            // Settings is already open: bring it forward, on the requested page.
            using var request = new EventWaitHandle(false, EventResetMode.AutoReset, launch.Page == "widgets" ? InstanceName + ".Widgets" : InstanceName + ".Show");
            request.Set();
            Exit();
            return;
        }
        ApplyTypeface(launch.SettingsFile);
        window = new MainWindow(launch);
        window.Activate();
        Listen(InstanceName + ".Show", null);
        Listen(InstanceName + ".Widgets", "widgets");
    }

    private static bool SearchEnabled(string settingsFile)
    {
        try
        {
            return !File.Exists(settingsFile) ||
                JsonNode.Parse(File.ReadAllText(settingsFile))?["SearchEnabled"] is not JsonValue enabled ||
                !enabled.TryGetValue(out bool value) || value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return true; }
    }

    private void ApplyTypeface(string settingsFile)
    {
        try
        {
            if (File.Exists(settingsFile) &&
                JsonNode.Parse(File.ReadAllText(settingsFile))?["UseGeistSans"] is JsonValue value &&
                value.TryGetValue<bool>(out bool useGeist) && useGeist)
                Resources["ContentControlThemeFontFamily"] = new FontFamily("ms-appx:///Assets/Fonts/Geist.ttf#Geist");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void Listen(string name, string? page)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        var thread = new Thread(() =>
        {
            while (signal.WaitOne()) window?.DispatcherQueue.TryEnqueue(() => window.Present(page));
        }) { IsBackground = true, Name = name };
        thread.Start();
    }

    private static Launch Parse(string[] args)
    {
        string? file = null, midna = null, page = null;
        bool preview = false;
        for (int index = 1; index < args.Length; index++)
        {
            string value = index + 1 < args.Length ? args[index + 1] : "";
            switch (args[index])
            {
                case "--file": file = value; index++; break;
                case "--winos":
                case "--midna": midna = value; index++; break;
                case "--page": page = value; index++; break;
                case "--preview": preview = true; break;
            }
        }
        // Started on its own: Midna keeps settings.json next to Midna.exe, one folder up.
        var parent = Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)) ?? AppContext.BaseDirectory;
        file ??= Path.Combine(parent, "settings.json");
        midna ??= File.Exists(Path.Combine(parent, "Midna.exe")) ? Path.Combine(parent, "Midna.exe") : null;
        return new Launch(file, midna, page, preview);
    }
}
