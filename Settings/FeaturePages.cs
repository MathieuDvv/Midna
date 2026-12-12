using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Midna.Settings;

internal static class FeaturePages
{
    internal static UIElement Search(SettingsStore store)
    {
        var page = Ui.Page("Search");
        bool enabled = store.Bool("SearchEnabled", true);
        var shortcut = new ComboBox { IsEnabled = enabled, MinWidth = 152 };
        foreach (var choice in SearchShortcutChoice.Choices) shortcut.Items.Add(new ComboBoxItem { Content = choice.Name, Tag = choice });
        shortcut.SelectedIndex = Array.IndexOf(SearchShortcutChoice.Choices, SearchShortcutChoice.Resolve(store.Text("SearchHotkey")));
        var notice = Notice();
        var visible = Ui.SettingSwitch(page, store, "SearchInMenuBar", true, enabled);
        var toggle = Ui.SettingSwitch(page, store, "SearchEnabled", true);
        toggle.Toggled += (_, _) => visible.IsEnabled = shortcut.IsEnabled = toggle.IsOn;
        page.Children.Add(Ui.Card("\uE721", "Enable Midna Search", "Run the launcher, clipboard history, and Search shortcuts.", toggle));
        Ui.OnSettingsChanged(page, store, () =>
            shortcut.SelectedIndex = Array.IndexOf(SearchShortcutChoice.Choices, SearchShortcutChoice.Resolve(store.Text("SearchHotkey"))));
        page.Children.Add(Ui.Card("\uECAA", "Show in menu bar", "Show the Search icon next to Control Center.", visible));
        page.Children.Add(Ui.Card("\uE765", "Keyboard shortcut", "Choose how to open Search from anywhere.", shortcut));
        page.Children.Add(notice);
        shortcut.SelectionChanged += (_, _) =>
        {
            if (shortcut.SelectedItem is not ComboBoxItem { Tag: SearchShortcutChoice choice }) return;
            var previous = SearchShortcutChoice.Resolve(store.Text("SearchHotkey"));
            if (choice == previous) return;
            if (choice.Modifiers != 0 && !ShortcutAvailable(choice.Modifiers))
            {
                notice.Text = $"{choice.Name} is already in use.";
                shortcut.SelectedIndex = Array.IndexOf(SearchShortcutChoice.Choices, previous);
                return;
            }
            notice.Text = "";
            store.SetText("SearchHotkey", choice.Name);
        };
        return page;
    }

    internal static UIElement Rupee(SettingsStore store)
    {
        var page = Ui.Page("Rupee");
        bool enabled = store.Bool("RupeeEnabled", true);
        var runtime = new RupeeRuntime(Path.GetDirectoryName(store.Path)!);
        var notice = Notice();
        var picker = new ComboBox { MinWidth = 155, MaxWidth = 305 };
        var activeModel = RupeeModel.Resolve(store.Text("RupeeModelId"));
        foreach (var choice in RupeeModel.Choices.Concat(RupeeModel.HuggingFaceChoices).Concat(runtime.InstalledGgufs())
            .Append(activeModel).DistinctBy(model => model.Id, StringComparer.OrdinalIgnoreCase))
        {
            var item = new ComboBoxItem { Content = choice.Name, Tag = choice };
            picker.Items.Add(item);
            if (choice.Id == activeModel.Id) picker.SelectedItem = item;
        }
        var details = Notice();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var use = new Button();
        var remove = new Button { Content = "Remove download", Visibility = Visibility.Collapsed };
        var cancel = new Button { Content = "Cancel", Visibility = Visibility.Collapsed };
        CancellationTokenSource? download = null;
        bool loaded = true;
        actions.Children.Add(use);
        actions.Children.Add(remove);
        actions.Children.Add(cancel);
        var modelPanel = new StackPanel { Spacing = 8 };
        modelPanel.Children.Add(details);
        modelPanel.Children.Add(actions);
        modelPanel.Children.Add(notice);
        var visible = Ui.SettingSwitch(page, store, "RupeeInMenuBar", true, enabled);
        var toggle = Ui.SettingSwitch(page, store, "RupeeEnabled", true);
        toggle.Toggled += (_, _) => visible.IsEnabled = toggle.IsOn;
        page.Children.Add(Ui.Card(null, "Enable Rupee", "Run errands from Midna. Turning this off stops active errands.",
            toggle, brand: BrandIcons.RupeeOutline()));
        page.Children.Add(Ui.Card("\uECAA", "Show in menu bar", "Show the Rupee gem next to Search.", visible));
        page.Children.Add(Ui.Card("\uE720", "Voice input",
            "Hold the microphone in the composer to talk, or click it to start and stop. Speech is transcribed on this PC with Whisper " +
            "after a one-time 70 MB download.", Ui.SettingSwitch(page, store, "RupeeVoice", true, enabled)));
        page.Children.Add(Ui.Card("\uE7C4", "Window context",
            "When you open Rupee, it can read the title, selected text and visible text of the window you were using, for errands like " +
            "“summarize this page”. Select Ignore in the composer to leave a window out. After reading a window, Rupee won’t open apps " +
            "or change settings in that errand.", null));
        page.Children.Add(Ui.Section("Local model"));
        page.Children.Add(Ui.Card("\uE950", "Model", "Choose the model Rupee uses for new errands.", picker, modelPanel));
        var source = new TextBox { PlaceholderText = "https://huggingface.co/owner/model/blob/main/model.gguf" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(source, "Hugging Face GGUF link");
        var availableFiles = new ComboBox { PlaceholderText = "Choose a GGUF file", Visibility = Visibility.Collapsed };
        bool browsingModels = false;
        void SelectImport(RupeeModel unpacked)
        {
            var entry = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                item.Tag is RupeeModel existing && existing.Id.Equals(unpacked.Id, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                entry = new ComboBoxItem { Content = unpacked.Name, Tag = unpacked };
                picker.Items.Add(entry);
            }
            picker.SelectedItem = entry;
            notice.Text = $"{unpacked.Name} is selected in the model picker.";
        }
        availableFiles.SelectionChanged += (_, _) =>
        {
            if (availableFiles.SelectedItem is ComboBoxItem { Tag: RupeeModel model }) SelectImport(model);
        };
        var import = new Button { Content = "Import GGUF" };
        import.Click += async (_, _) =>
        {
            if (download is not null || browsingModels) return;
            availableFiles.Visibility = Visibility.Collapsed;
            if (RupeeModel.FromHuggingFace(source.Text) is { } unpacked) { SelectImport(unpacked); return; }
            if (RupeeModel.HuggingFaceRepository(source.Text) is not { } repository)
            {
                notice.Text = "Paste a public Hugging Face model page or a link to a single GGUF file on the main branch.";
                return;
            }
            browsingModels = true;
            import.IsEnabled = use.IsEnabled = false;
            notice.Text = "Checking the Hugging Face repository…";
            using var request = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                var choices = await RupeeRuntime.BrowseHuggingFace(repository, request.Token);
                if (!loaded) return;
                availableFiles.Items.Clear();
                foreach (var model in choices)
                    availableFiles.Items.Add(new ComboBoxItem { Content = $"{model.Name} · {model.Description}", Tag = model });
                availableFiles.Visibility = choices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (choices.Length == 1) availableFiles.SelectedIndex = 0;
                else notice.Text = choices.Length > 0 ? "Choose a GGUF file from this repository." : "No single-file GGUF model was found.";
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            { if (loaded) notice.Text = "The Hugging Face repository could not be read."; }
            finally { browsingModels = false; if (loaded) RefreshModel(); }
        };
        var importPanel = new StackPanel { Spacing = 8 };
        importPanel.Children.Add(source);
        importPanel.Children.Add(availableFiles);
        page.Children.Add(Ui.Card("\uE8B7", "Hugging Face", "Add a compatible GGUF file to the model picker.", import, importPanel));

        void RefreshModel()
        {
            if (picker.SelectedItem is not ComboBoxItem { Tag: RupeeModel choice }) return;
            bool active = choice == RupeeModel.Resolve(store.Text("RupeeModelId"));
            bool installed = runtime.HasPortableModel(choice.Id);
            details.Text = choice.Description + (active ? "  ·  In use" : "") + (installed ? "  ·  Downloaded" : "");
            bool ready = installed && (!choice.IsGguf || runtime.HasLlama);
            use.Content = ready ? "Use model" : runtime.IsPortable || choice.IsGguf ? "Download and use" : "Use or download";
            use.IsEnabled = download is null && !browsingModels && (!active || !ready);
            import.IsEnabled = download is null && !browsingModels;
            remove.Visibility = installed && (!active || !store.Bool("RupeeEnabled", true)) ? Visibility.Visible : Visibility.Collapsed;
            remove.IsEnabled = download is null;
        }

        Ui.OnSettingsChanged(page, store, () =>
        {
            var model = RupeeModel.Resolve(store.Text("RupeeModelId"));
            if (picker.Items.OfType<ComboBoxItem>().All(item => item.Tag is not RupeeModel choice || choice.Id != model.Id))
                picker.Items.Add(new ComboBoxItem { Content = model.Name, Tag = model });
            RefreshModel();
        });
        picker.SelectionChanged += (_, _) => { notice.Text = ""; RefreshModel(); };
        toggle.Toggled += (_, _) => RefreshModel();
        cancel.Click += (_, _) => download?.Cancel();
        use.Click += async (_, _) =>
        {
            if (download is not null || browsingModels || picker.SelectedItem is not ComboBoxItem { Tag: RupeeModel model }) return;
            using var request = new CancellationTokenSource(TimeSpan.FromHours(2));
            download = request;
            use.IsEnabled = picker.IsEnabled = import.IsEnabled = availableFiles.IsEnabled = false;
            remove.IsEnabled = false;
            cancel.Visibility = Visibility.Visible;
            notice.Text = "Checking model…";
            try
            {
                if (model.IsGguf && !runtime.HasLlama || !await runtime.HasModel(model.Id, request.Token))
                    await runtime.DownloadModel(model.Id, text => { if (loaded) notice.Text = text; }, request.Token);
                request.Token.ThrowIfCancellationRequested();
                store.SetText("RupeeModelId", model.Id);
                if (loaded) notice.Text = $"{model.Name} is ready.";
            }
            catch (OperationCanceledException) { if (loaded) notice.Text = "Model download stopped."; }
            catch (Exception error) when (error is RupeeException or HttpRequestException or IOException or UnauthorizedAccessException)
            {
                if (loaded) notice.Text = error is RupeeException ? error.Message : "The model could not be downloaded.";
            }
            finally
            {
                download = null;
                if (loaded)
                {
                    picker.IsEnabled = availableFiles.IsEnabled = true;
                    cancel.Visibility = Visibility.Collapsed;
                    RefreshModel();
                }
            }
        };
        remove.Click += async (_, _) =>
        {
            if (download is not null || picker.SelectedItem is not ComboBoxItem { Tag: RupeeModel model }) return;
            var confirm = new ContentDialog
            {
                Title = "Remove " + model.Name + "?",
                Content = "You can download this model again from Rupee settings.",
                PrimaryButtonText = "Remove download", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
                XamlRoot = page.XamlRoot
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || !loaded) return;
            using var request = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            download = request;
            picker.IsEnabled = availableFiles.IsEnabled = toggle.IsEnabled = use.IsEnabled = remove.IsEnabled = import.IsEnabled = false;
            notice.Text = "Removing model…";
            try
            {
                await runtime.RemoveModel(model.Id, request.Token);
                if (loaded) notice.Text = "Model download removed.";
            }
            catch (OperationCanceledException) { if (loaded) notice.Text = "Removing the model timed out."; }
            catch (Exception error) when (error is RupeeException or HttpRequestException or IOException or UnauthorizedAccessException)
            { if (loaded) notice.Text = error is RupeeException ? error.Message : "The model could not be removed."; }
            finally
            {
                download = null;
                if (loaded)
                {
                    picker.IsEnabled = availableFiles.IsEnabled = toggle.IsEnabled = true;
                    RefreshModel();
                }
            }
        };
        page.Unloaded += (_, _) => { loaded = false; download?.Cancel(); };
        RefreshModel();
        return page;
    }

    private static TextBlock Notice() => new()
    {
        TextWrapping = TextWrapping.Wrap, Foreground = Ui.Resource("TextFillColorSecondaryBrush"),
        Style = Ui.Style("CaptionTextBlockStyle")
    };

    private static bool ShortcutAvailable(uint modifiers)
    {
        const int id = 0x3AC0;
        if (!RegisterHotKey(0, id, modifiers | 0x4000, 0x20)) return false;
        UnregisterHotKey(0, id);
        return true;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}
