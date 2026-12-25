using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;

namespace Midna.Settings;

internal static class WidgetEditor
{
    private static readonly WidgetChoice[] Fits = [new(null, "Fill and crop"), new("fit", "Fit whole image")];

    internal static Button Button(SettingsStore store, Window window, WidgetKind kind, bool desktop)
    {
        var button = new Button { Content = "Customize", VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button,
            $"Customize {kind.Name} {(desktop ? "on the desktop" : "in the dock")}");
        button.Click += async (_, _) =>
        {
            var original = store.Options(kind.Id, desktop);
            var initial = original.Appearance ?? WidgetAppearance.Default;
            var fields = new StackPanel { Spacing = 10 };
            var choices = WidgetCustomization.Settings(kind, original, desktop).Select(setting =>
            {
                var picker = Choice(setting.Name, setting.Choices, setting.Get(original));
                fields.Children.Add(picker);
                return (setting, picker);
            }).ToArray();

            TextBox? path = null;
            ComboBox? fit = null;
            NumberBox? seconds = null;
            if (WidgetCatalog.IsImage(kind))
            {
                bool slideshow = kind == WidgetCatalog.Slideshow;
                path = new TextBox { Header = slideshow ? "Picture folder" : "Picture file", Text = original.ImagePath ?? "" };
                var browse = Ui.Button(slideshow ? "Choose folder…" : "Choose image…", async () =>
                {
                    nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
                    if (slideshow)
                    {
                        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
                        picker.FileTypeFilter.Add("*");
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
                        if (await picker.PickSingleFolderAsync() is { } folder) path.Text = folder.Path;
                    }
                    else
                    {
                        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
                        foreach (string extension in WidgetCatalog.ImageExtensions) picker.FileTypeFilter.Add(extension);
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
                        if (await picker.PickSingleFileAsync() is { } file) path.Text = file.Path;
                    }
                });
                fields.Children.Add(path);
                fields.Children.Add(browse);
                fields.Children.Add(fit = Choice("Image fit", Fits, original.ImageFit));
                if (slideshow) fields.Children.Add(seconds = Number("Seconds per image", 3, 600, original.SlideSeconds, "15"));
            }

            fields.Children.Add(new TextBlock { Text = "Appearance", Style = Ui.Style("SubtitleTextBlockStyle"), Margin = new Thickness(0, 8, 0, 0) });
            var surfaces = WidgetAppearance.Surfaces(desktop);
            var skin = Choice("Frame skin", WidgetAppearance.Skins, initial.Skin);
            var surface = Choice("Background", surfaces, initial.Surface);
            var color = new ColorField("Background color", initial.Color, "#28344B");
            var second = new ColorField("Second background color", initial.SecondColor, "#684578");
            var ink = new ColorField("Text color", initial.TextColor, "#FFFFFF", "Automatic");
            var outline = Choice("Outline", WidgetAppearance.Outlines, initial.Outline);
            var stroke = new ColorField("Outline color", initial.OutlineColor, "#FFFFFF");
            var width = Number("Outline width", .5, 8, initial.OutlineWidth, "1.5");
            var radius = Number("Corner radius", 0, 32, initial.Radius, "Widget default");
            foreach (var field in new FrameworkElement[] { skin, surface, color.View, second.View, ink.View, outline, stroke.View, width, radius })
                fields.Children.Add(field);
            fields.Children.Add(Ui.Button("Reset appearance", () =>
            {
                skin.SelectedIndex = surface.SelectedIndex = outline.SelectedIndex = 0;
                color.Clear();
                second.Clear();
                ink.Clear();
                stroke.Clear();
                width.Value = radius.Value = double.NaN;
            }));

            var preview = new Border { Height = 76, HorizontalAlignment = HorizontalAlignment.Stretch };
            var error = new InfoBar { Title = "Check widget settings", Severity = InfoBarSeverity.Error, IsClosable = false };
            var dialogContent = new StackPanel { Spacing = 10 };
            dialogContent.Children.Add(preview);
            dialogContent.Children.Add(error);
            dialogContent.Children.Add(new ScrollViewer { Content = fields, MaxHeight = 330 });
            var dialog = new ContentDialog
            {
                XamlRoot = button.XamlRoot, Title = kind.Name + (desktop ? " on the desktop" : " in the dock"),
                PrimaryButtonText = "Apply", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, Content = dialogContent
            };
            WidgetAppearance ReadAppearance() => new()
            {
                Skin = Selected(skin, WidgetAppearance.Skins), Surface = Selected(surface, surfaces),
                Color = color.Value, SecondColor = second.Value, TextColor = ink.Value,
                Outline = Selected(outline, WidgetAppearance.Outlines), OutlineColor = stroke.Value,
                OutlineWidth = Finite(width), Radius = Finite(radius)
            };
            void RefreshPreview()
            {
                var style = ReadAppearance();
                color.View.Visibility = Show(style.Surface is "solid" or "gradient" or "dynamic");
                second.View.Visibility = Show(style.Surface is "gradient" or "dynamic");
                stroke.View.Visibility = width.Visibility = Show(style.ReplacesOutline && style.Outline != "none");
                preview.Child = Sample(kind, style);
            }
            foreach (var combo in new[] { skin, surface, outline }) combo.SelectionChanged += (_, _) => RefreshPreview();
            foreach (var field in new[] { color, second, ink, stroke }) field.Changed += RefreshPreview;
            width.ValueChanged += (_, _) => RefreshPreview();
            radius.ValueChanged += (_, _) => RefreshPreview();
            RefreshPreview();

            string? imagePath = null;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                imagePath = path?.Text.Trim();
                string? message = new[] { color, second, ink, stroke }.Any(field => !field.Valid) ? "Enter colors as #RRGGBB or use the color picker."
                    : !string.IsNullOrEmpty(imagePath) && !Path.IsPathFullyQualified(imagePath) ? "Enter a full path or choose a file or folder."
                    : null;
                error.Message = message ?? "";
                error.IsOpen = args.Cancel = message is not null;
            };
            bool applied = await dialog.ShowAsync() == ContentDialogResult.Primary;
            // Return to the row the dialog came from, whether it was applied or cancelled.
            button.Focus(FocusState.Programmatic);
            if (!applied) return;
            var updated = store.Options(kind.Id, desktop);
            foreach (var (setting, picker) in choices)
                if (picker.SelectedIndex >= 0 && picker.SelectedIndex != setting.Selected(original))
                    updated = setting.Set(updated, setting.Choices[picker.SelectedIndex].Value);
            var draft = ReadAppearance();
            var latest = updated.Appearance ?? WidgetAppearance.Default;
            var merged = latest with
            {
                Skin = KeepLatest(initial.Skin, draft.Skin, latest.Skin),
                Surface = KeepLatest(initial.Surface, draft.Surface, latest.Surface),
                Color = KeepLatest(initial.Color, draft.Color, latest.Color),
                SecondColor = KeepLatest(initial.SecondColor, draft.SecondColor, latest.SecondColor),
                TextColor = KeepLatest(initial.TextColor, draft.TextColor, latest.TextColor),
                Outline = KeepLatest(initial.Outline, draft.Outline, latest.Outline),
                OutlineColor = KeepLatest(initial.OutlineColor, draft.OutlineColor, latest.OutlineColor),
                OutlineWidth = KeepLatest(initial.OutlineWidth, draft.OutlineWidth, latest.OutlineWidth),
                Radius = KeepLatest(initial.Radius, draft.Radius, latest.Radius)
            };
            updated = updated with { Appearance = merged == WidgetAppearance.Default ? null : merged };
            if (fit is not null)
            {
                int? slideSeconds = seconds is not null && Finite(seconds) is double value ? (int)Math.Round(value) : null;
                updated = updated with
                {
                    ImagePath = KeepLatest(original.ImagePath, string.IsNullOrEmpty(imagePath) ? null : imagePath, updated.ImagePath),
                    ImageFit = KeepLatest(original.ImageFit, Selected(fit, Fits), updated.ImageFit),
                    SlideSeconds = KeepLatest(original.SlideSeconds, slideSeconds, updated.SlideSeconds)
                };
            }
            store.SetOptions(kind.Id, desktop, updated);
            ShowSaved(button);
        };
        return button;
    }

    /// <summary>Confirms a save on the Customize button itself, then restores its label.</summary>
    private static async void ShowSaved(Button button)
    {
        var saved = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        saved.Children.Add(new FontIcon { Glyph = "", FontSize = 12 });
        saved.Children.Add(new TextBlock { Text = "Saved" });
        button.Content = saved;
        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(button)?
            .RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, "Saved", "WidgetSaved");
        await System.Threading.Tasks.Task.Delay(1800);
        if (ReferenceEquals(button.Content, saved)) button.Content = "Customize";
    }

    private static T KeepLatest<T>(T original, T draft, T latest) => Equals(original, draft) ? latest : draft;
    private static double? Finite(NumberBox box) => double.IsFinite(box.Value) ? box.Value : null;
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static NumberBox Number(string label, double minimum, double maximum, double? value, string placeholder) =>
        new() { Header = label, Minimum = minimum, Maximum = maximum, Value = value ?? double.NaN,
            PlaceholderText = placeholder, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };

    private static ComboBox Choice(string label, WidgetChoice[] choices, string? value) => new()
    {
        Header = label, ItemsSource = choices.Select(choice => choice.Label).ToArray(),
        SelectedIndex = Math.Max(0, Array.FindIndex(choices, choice => string.Equals(choice.Value, value, StringComparison.OrdinalIgnoreCase))),
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static string? Selected(ComboBox combo, WidgetChoice[] choices) => combo.SelectedIndex < 0 ? null : choices[combo.SelectedIndex].Value;

    private static FrameworkElement Sample(WidgetKind kind, WidgetAppearance style)
    {
        var corners = new CornerRadius(style.Corners(14));
        var outline = style.Outline is "solid" or "dashed" or "dotted" ? style.Width : 0;
        var sample = new Border
        {
            CornerRadius = corners,
            Background = style.Surface switch
            {
                "solid" => Ui.Solid(WidgetCatalog.Color(style.Color, "#28344B")),
                "gradient" or "dynamic" => Ui.Gradient(WidgetCatalog.Color(style.Color, "#28344B"), WidgetCatalog.Color(style.SecondColor, "#684578")),
                "clear" => null,
                "acrylic" => Ui.Solid("#603D5378"),
                _ => Ui.Solid(WidgetCatalog.IsImage(kind) ? kind.Shade : kind.Accent)
            },
            BorderBrush = Ui.Solid(WidgetCatalog.Color(style.OutlineColor, "#FFFFFF")),
            BorderThickness = new Thickness(outline),
            Child = new FontIcon { Glyph = kind.Glyph, FontSize = 23, Foreground = Ui.Solid(WidgetCatalog.Color(style.TextColor, "#FFFFFF")) }
        };
        if (!style.HasSkin) return sample;
        if (style.FrameArt is { } art)
        {
            sample.CornerRadius = new CornerRadius(0);
            return new WidgetFramePreview(art, sample);
        }
        var (light, dark, edge) = style.FrameColors;
        sample.CornerRadius = new CornerRadius(Math.Max(0, style.Corners(14) - style.FrameWidth));
        return new Border { CornerRadius = corners, Background = Ui.Gradient(light, dark), Padding = new Thickness(style.FrameWidth - 1),
            BorderBrush = Ui.Solid(edge), BorderThickness = new Thickness(1), Child = sample };
    }

    private sealed class ColorField
    {
        private readonly TextBox value;
        private readonly Border swatch;

        internal ColorField(string label, string? initial, string fallback, string? placeholder = null)
        {
            value = new TextBox { Header = label, Text = initial ?? "", PlaceholderText = placeholder ?? fallback, MaxLength = 7 };
            swatch = new Border { Width = 20, Height = 16, CornerRadius = new CornerRadius(3) };
            var picker = new ColorPicker { IsAlphaEnabled = false, IsHexInputVisible = true, IsMoreButtonVisible = false };
            var flyout = new Flyout { Content = picker };
            var button = new Button { Content = swatch, Flyout = flyout, VerticalAlignment = VerticalAlignment.Bottom };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Pick " + label.ToLowerInvariant());
            flyout.Opening += (_, _) => picker.Color = Ui.Hex(Value ?? fallback);
            picker.ColorChanged += (_, args) =>
            {
                if (!flyout.IsOpen) return;
                var c = args.NewColor;
                value.Text = string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}");
            };
            value.TextChanged += (_, _) => { swatch.Background = Ui.Solid(Value ?? fallback); Changed?.Invoke(); };
            swatch.Background = Ui.Solid(Value ?? fallback);
            var grid = new Grid { ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(value);
            Grid.SetColumn(button, 1);
            grid.Children.Add(button);
            View = grid;
        }

        internal FrameworkElement View { get; }
        internal string? Value => WidgetCatalog.Color(value.Text.Trim(), "") is { Length: > 0 } hex ? hex : null;
        internal bool Valid => string.IsNullOrWhiteSpace(value.Text) || Value is not null;
        internal event Action? Changed;
        internal void Clear() => value.Text = "";
    }
}
