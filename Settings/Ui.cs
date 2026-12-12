using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Midna.Settings;

/// <summary>Building blocks in the style of Windows Settings: page titles, section headers and setting cards.</summary>
internal static class Ui
{
    internal static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    internal static StackPanel Page(string title, string? subtitle = null)
    {
        var page = new StackPanel { Spacing = 4 };
        page.Children.Add(new TextBlock { Text = title, Style = Style("TitleTextBlockStyle"), Margin = new Thickness(0, 4, 0, subtitle is null ? 16 : 4) });
        if (subtitle is not null)
            page.Children.Add(new TextBlock { Text = subtitle, Style = Style("BodyTextBlockStyle"), Foreground = Resource("TextFillColorSecondaryBrush"), Margin = new Thickness(0, 0, 0, 16), TextWrapping = TextWrapping.Wrap });
        return page;
    }

    internal static TextBlock Section(string text) => new()
    {
        Text = text, Style = Style("BodyStrongTextBlockStyle"), Margin = new Thickness(1, 20, 0, 6)
    };

    internal static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>A setting card: icon, header and description on the left, its control on the right.</summary>
    internal static Border Card(string? glyph, string header, string? description, UIElement? action, UIElement? below = null,
        IconElement? brand = null)
    {
        var grid = new Grid { ColumnSpacing = 16, MinHeight = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = brand is null && glyph is null ? GridLength.Auto : new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (brand is not null)
        {
            brand.HorizontalAlignment = HorizontalAlignment.Center;
            brand.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(brand);
        }
        else if (glyph is not null) grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        words.Children.Add(new TextBlock { Text = header, Style = Style("BodyTextBlockStyle"), TextWrapping = TextWrapping.Wrap });
        if (description is not null)
            words.Children.Add(new TextBlock { Text = description, Style = Style("CaptionTextBlockStyle"), Foreground = Resource("TextFillColorSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (action is FrameworkElement control)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 2);
            grid.Children.Add(control);
        }
        UIElement content = grid;
        if (below is not null)
        {
            var stack = new StackPanel { Spacing = 12 };
            stack.Children.Add(grid);
            stack.Children.Add(below);
            content = stack;
        }
        return Frame(content, new Thickness(16, 12, 16, 12));
    }

    internal static Border Frame(UIElement content, Thickness padding) => new()
    {
        Background = Resource("CardBackgroundFillColorDefaultBrush"), BorderBrush = Resource("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = padding, Child = content, Margin = new Thickness(0, 0, 0, 4)
    };

    internal static ToggleSwitch Switch(bool value, Action<bool> changed, bool enabled = true)
    {
        var toggle = new ToggleSwitch { IsOn = value, IsEnabled = enabled, OnContent = "On", OffContent = "Off", MinWidth = 0 };
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    internal static void OnSettingsChanged(FrameworkElement owner, SettingsStore store, Action update)
    {
        owner.Loaded += (_, _) => { store.Changed += update; update(); };
        owner.Unloaded += (_, _) => store.Changed -= update;
    }

    internal static ToggleSwitch SettingSwitch(FrameworkElement owner, SettingsStore store, string key, bool fallback, bool enabled = true)
    {
        var toggle = Switch(store.Bool(key, fallback), value =>
        {
            if (value != store.Bool(key, fallback)) store.SetBool(key, value);
        }, enabled);
        OnSettingsChanged(owner, store, () => toggle.IsOn = store.Bool(key, fallback));
        return toggle;
    }

    internal static void SettingChoice(FrameworkElement owner, SettingsStore store, ComboBox picker, Func<int> read, Action<int> save)
    {
        picker.SelectedIndex = read();
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0 && picker.SelectedIndex != read()) save(picker.SelectedIndex);
        };
        OnSettingsChanged(owner, store, () => picker.SelectedIndex = read());
    }

    internal static Button Button(string text, Action click, bool accent = false, string? glyph = null)
    {
        object content = text;
        if (glyph is not null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
            row.Children.Add(new TextBlock { Text = text });
            content = row;
        }
        var button = new Button { Content = content };
        if (accent) button.Style = Style("AccentButtonStyle");
        button.Click += (_, _) => click();
        return button;
    }

    internal static Button IconButton(string glyph, string name, Action click, bool enabled = true)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Padding = new Thickness(9), IsEnabled = enabled,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0)
        };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    internal static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        uint value = Convert.ToUInt32(hex, 16);
        return Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    internal static SolidColorBrush Solid(string hex) => new(Hex(hex));

    internal static LinearGradientBrush Gradient(string from, string to, bool diagonal = true)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = diagonal ? new Windows.Foundation.Point(1, 1) : new Windows.Foundation.Point(0, 1) };
        brush.GradientStops.Add(new GradientStop { Color = Hex(from), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Hex(to), Offset = 1 });
        return brush;
    }

    internal static TextBlock Text(string text, double size, string color = "#FFFFFFFF", bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = Solid(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };
}
