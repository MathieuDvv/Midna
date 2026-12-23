using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Radios;

namespace Midna.Settings;

public sealed partial class LauncherWindow
{
    private static readonly Regex FocusDuration = new(@"^start focus timer\s+(\d{1,3})\s*(?:m|min|minutes)?$", RegexOptions.IgnoreCase);
    private static readonly Regex Workspace = new(@"^(move to|focus|go to) (?:workspace|space) ([1-9])$", RegexOptions.IgnoreCase);
    private (string Query, LauncherScope Scope, bool Browsing)? toolReturn;
    private bool changingTool;

    private async Task<bool> SearchSpecial(string query, CancellationToken token)
    {
        LauncherScope mode = scope;
        string input = query;
        var pieces = query.Split(' ', 2, StringSplitOptions.TrimEntries);
        string term = pieces[0].ToLowerInvariant();
        bool bare = pieces.Length == 1;
        if (rupeeEnabled && toolReturn is null && mode is LauncherScope.All or LauncherScope.Commands &&
            term is "rupee" or "rupee:" or "errand" or "errand:" or "errands" or "/errand")
        {
            string instructions = bare ? "" : pieces[1];
            SetClipboardLayout(false);
            SetActivity("");
            Render([instructions.Length == 0 ? BuiltInActions.First(item => item.Kind == LauncherKind.Errand) :
                new("Send to Rupee", instructions, instructions, LauncherKind.Errand)], keepSelection: false, "");
            return true;
        }
        if (toolReturn is null && mode is LauncherScope.All or LauncherScope.Commands)
        {
            string? target = query.ToLowerInvariant() switch
            {
                "clipboard history" => "scope:Clipboard",
                "emoji" or "symbol" or "symbols" or "emoji and symbols" => "scope:Emoji",
                "snippet" or "snippets" => "scope:Snippets",
                "menu" or "search menu items" => "scope:Menus",
                "window" or "windows" or "switch windows" => "scope:Windows",
                "kill process" => "scope:Processes",
                "winget" or "search winget" => "scope:winget",
                "audio output" or "switch audio output" => "scope:audio-output",
                "power plan" or "switch power plan" => "scope:power-plan",
                _ => null
            };
            if (target is not null)
            {
                SetClipboardLayout(false);
                SetActivity("");
                Render([BuiltInActions.First(item => item.Target == target)], keepSelection: false, "");
                return true;
            }
        }
        if (mode == LauncherScope.All)
        {
            mode = term switch
            {
                "menu" => LauncherScope.Menus, "window" => LauncherScope.Windows,
                "clipboard" when !bare &&
                    !"settings".StartsWith(pieces[1], StringComparison.OrdinalIgnoreCase) &&
                    !"history".StartsWith(pieces[1], StringComparison.OrdinalIgnoreCase) => LauncherScope.Clipboard,
                "emoji" or "symbol" => LauncherScope.Emoji,
                "snippet" or "snippets" => LauncherScope.Snippets,
                "kill" when !bare => LauncherScope.Processes, _ => mode
            };
            if (mode != LauncherScope.All)
                input = bare ? "" : pieces[1];
        }
        SetClipboardLayout(mode == LauncherScope.Clipboard);

        void Show(IEnumerable<LauncherResult> rows, string status = "", string empty = "No matches", bool pending = false)
        {
            token.ThrowIfCancellationRequested();
            SetActivity(status);
            Render(rows, keepSelection: true, empty, pending);
        }
        IEnumerable<LauncherResult> Match(IEnumerable<LauncherResult> rows)
        {
            if (input.Length == 0) return rows;
            string[] words = LauncherSearch.Words(input);
            return rows.Select(item => (Item: item, Score: MatchScore(item, input, words)))
                .Where(match => match.Score > 0).OrderByDescending(match => match.Score).Select(match => match.Item);
        }

        switch (mode)
        {
            case LauncherScope.Windows:
                Show(Match(searchContext.Where(item => item.Kind == LauncherKind.Window)), "↓ then hold Space to preview", "No open windows match");
                return true;
            case LauncherScope.Menus:
                if (!menuRequested)
                {
                    menuRequested = true;
                    if (SendToShell is { } send) send(new(searchSession, "search-menus"));
                    else menuLoaded = true;
                }
                Show(Match(appMenus), menuLoaded ? foregroundName : "Reading app menus…", "No menu commands match", !menuLoaded);
                return true;
            case LauncherScope.Clipboard:
                if (!clipboardRequested)
                {
                    clipboardRequested = true;
                    if (SendToShell is { } send) send(new(searchSession, "search-clipboard"));
                    else clipboardLoaded = true;
                }
                Show(Match(clipboard), clipboardLoaded ? "Ctrl+K for pin and clear actions" : "Reading clipboard history…",
                    "Clipboard history is empty or no items match", !clipboardLoaded);
                return true;
            case LauncherScope.Snippets:
                Show(Match((configuration.Snippets ?? []).Where(entry => entry.Value is not null)
                    .Select(entry => new LauncherResult(";" + entry.Key.TrimStart(';'), "Expand saved text", entry.Key, LauncherKind.Snippet)
                    { Argument = entry.Value })), empty: "No saved snippets match");
                return true;
            case LauncherScope.Emoji:
                Show(Match(Emoji), empty: "No emoji or symbols match");
                return true;
            case LauncherScope.Processes:
                Show([], "Reading processes…", pending: true);
                await Task.Delay(140, token);
                var processes = await Task.Run(() => LauncherProviders.Processes(input, token), token);
                Show(processes, empty: "No running processes match");
                return true;
        }

        if (mode is not (LauncherScope.All or LauncherScope.Commands)) return false;
        if (term == "winget")
        {
            if (bare || pieces[1].Length < 2)
            {
                Show([], empty: "Type winget followed by a package name");
                return true;
            }
            Show([], "Searching WinGet…", pending: true);
            await Task.Delay(300, token);
            Show(await Task.Run(() => LauncherProviders.Packages(pieces[1], token), token), "Ctrl+K to update a package",
                "No packages found. Check that WinGet and its source are available.");
            return true;
        }
        if (query.Equals("power plan", StringComparison.OrdinalIgnoreCase))
        {
            Show([], "Reading power plans…", pending: true);
            Show(await Task.Run(() => LauncherProviders.PowerPlans(token), token), empty: "No power plans are available");
            return true;
        }
        if (query.Equals("audio output", StringComparison.OrdinalIgnoreCase) ||
            query.StartsWith("audio output ", StringComparison.OrdinalIgnoreCase))
        {
            input = query[12..].Trim();
            if (!audioRequested)
            {
                audioRequested = true;
                if (SendToShell is { } send) send(new(searchSession, "search-audio"));
                else audioLoaded = true;
            }
            Show(Match(audioOutputs), audioLoaded ? "" : "Reading audio outputs…", "No audio outputs match", !audioLoaded);
            return true;
        }
        if (query.StartsWith(';'))
        {
            Show(Match((configuration.Snippets ?? []).Where(entry => entry.Value is not null)
                .Select(entry => new LauncherResult(";" + entry.Key.TrimStart(';'), "Expand saved text", entry.Key, LauncherKind.Snippet)
                    { Argument = entry.Value })), empty: "No saved snippets match");
            return true;
        }
        if (FocusDuration.Match(query) is { Success: true } duration &&
            int.TryParse(duration.Groups[1].Value, out int minutes) && minutes is >= 1 and <= 180)
        {
            Show([new($"Start focus timer · {minutes} min", "", "focus-timer", LauncherKind.Shell) { Number = minutes }]);
            return true;
        }
        if (layoutAvailable && Workspace.Match(query) is { Success: true } workspace)
        {
            Show([new(query, "Window layout", (workspace.Groups[1].Value.Equals("move to", StringComparison.OrdinalIgnoreCase) ?
                "move" : "focus") + " --space " + workspace.Groups[2].Value, LauncherKind.Layout)]);
            return true;
        }
        if (!bare && configuration.Quicklinks?.FirstOrDefault(entry => entry.Key.Equals(term, StringComparison.OrdinalIgnoreCase)).Value
            is { Template: { Length: > 0 }, Title: { Length: > 0 } } quicklink)
        {
            var template = Environment.ExpandEnvironmentVariables(quicklink.Template);
            bool web = template.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || template.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            string target = template.Replace("{query}", web ? Uri.EscapeDataString(pieces[1]) : pieces[1], StringComparison.Ordinal);
            if (web && Uri.TryCreate(target, UriKind.Absolute, out _) || Path.IsPathFullyQualified(target))
            {
                Show([new(quicklink.Title, target, target, LauncherKind.Web) { Argument = quicklink.App ?? "" }]);
                return true;
            }
        }
        return false;
    }

    private static string PrimaryAction(LauncherResult item) => item.Kind switch
    {
        LauncherKind.Calculation or LauncherKind.Clipboard or LauncherKind.Pinned or LauncherKind.Emoji => "Copy",
        LauncherKind.Snippet => "Paste",
        LauncherKind.Window or LauncherKind.Audio => "Switch",
        LauncherKind.Errand => item.Target.Length == 0 ? "Open" : "Send errand",
        LauncherKind.Menu or LauncherKind.Shell or LauncherKind.Layout or LauncherKind.Script => "Run",
        LauncherKind.Process => "End process",
        LauncherKind.Package => "Install",
        _ => "Open"
    };

    private void AddSearchActions(LauncherResult item, Action<string, Action> add)
    {
        if (item.Kind is LauncherKind.File or LauncherKind.Window)
            add("Hold Space to preview", () =>
            {
                Query.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                previewArmed = true;
                SetActivity("Hold Space to preview");
            });
        if (item.Kind is LauncherKind.Clipboard or LauncherKind.Pinned)
        {
            add(item.Kind == LauncherKind.Pinned ? "Unpin" : "Pin", () => ClipboardAction(item, "pin"));
            add("Remove item", () => ClipboardAction(item, "delete"));
            add("Clear unpinned history", () => ClipboardAction(item, "clear"));
        }
        if (item.Kind == LauncherKind.Stream && item.Target.StartsWith("capture:", StringComparison.Ordinal) &&
            SendToShell is { } send)
            add("Rename capture card…", () =>
            {
                if (shellProcess != 0) AllowSetForegroundWindow(shellProcess);
                Hide();
                send(new(searchSession, "search-rename-capture", Text: item.Target));
            });
        if (item.Kind == LauncherKind.Package) add("Update", () => _ = ConfirmFeature(item, "upgrade"));
        if (item.Kind == LauncherKind.Script && item.Argument.Length > 0)
            add("Run with arguments…", () => _ = ConfirmFeature(item, "arguments"));
    }

    private void ClipboardAction(LauncherResult item, string action)
    {
        SendToShell?.Invoke(new(searchSession, "search-clipboard-action", Text: item.Target, Kind: action));
    }

    private bool RunSearchFeature(LauncherResult item)
    {
        switch (item.Kind)
        {
            case LauncherKind.Clipboard or LauncherKind.Pinned:
                ClipboardAction(item, "copy");
                return true;
            case LauncherKind.Emoji:
                Copy(item.Target);
                return true;
            case LauncherKind.Snippet:
                _ = PasteSnippet(item.Argument);
                return true;
            case LauncherKind.Errand:
                if (!rupeeEnabled) return true;
                if (SendToShell is not { } send) { SetActivity("Open Search from the Midna shell to use Rupee."); return true; }
                if (shellProcess != 0) AllowSetForegroundWindow(shellProcess);
                Hide();
                send(new(searchSession, "search-errand", Text: item.Target));
                return true;
            case LauncherKind.Window or LauncherKind.Menu or LauncherKind.Shell or LauncherKind.Layout or LauncherKind.Audio or LauncherKind.Stream:
                if (SendToShell is null) { SetActivity("Open Search from the Midna shell to run this command."); return true; }
                if (shellProcess != 0) AllowSetForegroundWindow(shellProcess);
                SendToShell(new(searchSession, "search-run", Width: item.Number, Kind: item.Kind.ToString(), Text: item.Target));
                usage.Record(item);
                Hide();
                return true;
            case LauncherKind.System:
                _ = RunSystemAction(item);
                return true;
            case LauncherKind.Package:
                _ = ConfirmFeature(item, "install");
                return true;
            case LauncherKind.Process:
                _ = ConfirmFeature(item, "kill");
                return true;
            case LauncherKind.Script:
                if (item.Argument.Length > 0) _ = ConfirmFeature(item, "arguments");
                else StartScript(item, null);
                return true;
            case LauncherKind.Web when item.Argument.Length > 0:
                try
                {
                    using var process = Process.Start(LauncherProviders.StartInfo(Environment.ExpandEnvironmentVariables(item.Argument), [item.Target]));
                    Hide();
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
                { SetActivity("Windows couldn’t open this quicklink."); }
                return true;
            default:
                return false;
        }
    }

    private async Task PasteSnippet(string template)
    {
        if (SendToShell is { } send)
        {
            if (shellProcess != 0) AllowSetForegroundWindow(shellProcess);
            send(new(searchSession, "search-run", Kind: "Snippet", Text: template));
            Hide();
            return;
        }
        try
        {
            string clipboardText = "";
            if (template.Contains("{clipboard}", StringComparison.Ordinal))
            {
                var current = Clipboard.GetContent();
                if (current.Contains(StandardDataFormats.Text)) clipboardText = await current.GetTextAsync();
            }
            Copy(SearchConfiguration.Expand(template, () => clipboardText));
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { SetActivity("The clipboard is unavailable."); }
    }

    private void OpenTool(LauncherResult item)
    {
        toolReturn ??= (Query.Text, scope, browsing);
        UpdateToolNavigation(item.Target[6..]);
        string name = item.Target[6..];
        bool hasScope = Enum.TryParse<LauncherScope>(name, out var next);
        string text = hasScope ? "" : name.Replace('-', ' ') + " ";
        SwitchToolQuery(text, hasScope ? next : LauncherScope.All, browse: true);
    }

    private bool LeaveTool()
    {
        if (toolReturn is not { } previous) return false;
        UpdateToolNavigation(null);
        SwitchToolQuery(previous.Query, previous.Scope, previous.Browsing);
        return true;
    }

    private void UpdateToolNavigation(string? tool)
    {
        if (tool is null) toolReturn = null;
        BackToSearch.Visibility = tool is null ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        SearchGlyph.Visibility = tool is null ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        Query.PlaceholderText = tool switch
        {
            "Clipboard" => "Search clipboard history",
            "Emoji" => "Search emoji and symbols",
            "Snippets" => "Search snippets",
            "Menus" => "Search app menus",
            "Windows" => "Search open windows",
            "Processes" => "Find a process",
            _ => "Search apps, files, and commands"
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Query, Query.PlaceholderText);
    }

    private void SwitchToolQuery(string query, LauncherScope next, bool browse)
    {
        StopPreview();
        preferredResult = null;
        changingTool = true;
        try
        {
            scope = next;
            ScopeName.Text = next.ToString();
            browsing = browse;
            Query.Text = query;
            Query.SelectionStart = Query.Text.Length;
        }
        finally { changingTool = false; }
        Query.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        Refresh();
    }

    private async Task RunSystemAction(LauncherResult item)
    {
        if (item.OpensTool)
        {
            OpenTool(item);
            return;
        }
        try
        {
            switch (item.Target)
            {
                case "search-config" or "search-scripts":
                    Directory.CreateDirectory(SearchConfiguration.ScriptPath);
                    if (item.Target == "search-config")
                    {
                        SearchConfiguration.CreateExample();
                        using var editor = Process.Start(LauncherProviders.StartInfo("notepad.exe", [SearchConfiguration.FilePath]));
                    }
                    else LaunchShellAction(SearchConfiguration.ScriptPath, "open");
                    break;
                case "wifi" or "bluetooth":
                    var kind = item.Target == "wifi" ? RadioKind.WiFi : RadioKind.Bluetooth;
                    if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed ||
                        (await Radio.GetRadiosAsync()).FirstOrDefault(radio => radio.Kind == kind &&
                            radio.State is RadioState.On or RadioState.Off) is not { } radio ||
                        await radio.SetStateAsync(radio.State == RadioState.On ? RadioState.Off : RadioState.On) != RadioAccessStatus.Allowed)
                    {
                        LaunchShellAction(kind == RadioKind.WiFi ? "ms-settings:network-wifi" : "ms-settings:bluetooth", "open");
                        return;
                    }
                    break;
                case "dark":
                    const string path = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
                    int light = Microsoft.Win32.Registry.GetValue(path, "AppsUseLightTheme", 1) is 0 ? 1 : 0;
                    Microsoft.Win32.Registry.SetValue(path, "AppsUseLightTheme", light);
                    Microsoft.Win32.Registry.SetValue(path, "SystemUsesLightTheme", light);
                    SendNotifyMessage(new nint(0xFFFF), 0x001A, 0, "ImmersiveColorSet");
                    break;
                case "power-plan":
                    if (!Guid.TryParse(item.Argument, out var plan) || LauncherProviders.PowerSetActiveScheme(0, ref plan) != 0)
                    { SetActivity("Windows couldn’t switch power plans."); return; }
                    break;
            }
            usage.Record(item);
            Hide();
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException or
            System.Security.SecurityException or IOException or Win32Exception)
        { SetActivity("Windows couldn’t complete this action."); }
    }

    private async Task ConfirmFeature(LauncherResult item, string action)
    {
        if (confirmingRemoval) return;
        confirmingRemoval = true;
        search?.Cancel();
        ResizeSurface(6);
        try
        {
            var field = action == "arguments" ? new TextBox { PlaceholderText = item.Argument } : null;
            string label = action switch { "kill" => "End process", "install" => "Install", "upgrade" => "Update", _ => "Run" };
            var dialog = new ContentDialog
            {
                XamlRoot = Layout.XamlRoot, Title = $"{label} {item.Name}?",
                Content = (object?)field ?? (action == "kill" ? $"{item.Detail}\nUnsaved work may be lost." : $"Package ID {item.Target}"),
                PrimaryButtonText = label, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (action == "kill")
            {
                LauncherProviders.Kill(item);
                Refresh();
            }
            else if (field is not null) StartScript(item, field.Text);
            else
            {
                using var process = Process.Start(LauncherProviders.StartInfo("winget.exe",
                    [action, "--id", item.Target, "--exact", "--source", "winget"]));
                Hide();
            }
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
        { SetActivity($"Windows couldn’t complete the action for {item.Name}."); }
        finally
        {
            confirmingRemoval = false;
            if (visible) ResizeSurface(6);
        }
    }

    private void StartScript(LauncherResult item, string? argument)
    {
        try
        {
            bool powershell = Path.GetExtension(item.Target).Equals(".ps1", StringComparison.OrdinalIgnoreCase);
            string[] args = powershell ? ["-NoProfile", "-File", item.Target] : [item.Target];
            if (argument is not null) args = [.. args, argument];
            var info = LauncherProviders.StartInfo(powershell ?
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe") : "python.exe", args);
            info.WorkingDirectory = Path.GetDirectoryName(item.Target)!;
            using var process = Process.Start(info);
            usage.Record(item);
            Hide();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
        { SetActivity("Windows couldn’t start the script."); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SendNotifyMessage(nint window, uint message, nint wParam, string value);
}
