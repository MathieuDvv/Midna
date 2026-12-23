using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Midna;

/// <summary>A small Acrylic-styled dialog that asks for one line of text.</summary>
internal sealed class TextPrompt : Window
{
    private readonly TextBox input;

    private TextPrompt(string title, string label, string initial, int maxLength)
    {
        Title = title;
        Width = 340;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = Theme.Surface;
        Foreground = Theme.Text;
        FontFamily = Theme.UiFont;
        var content = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        content.Children.Add(Theme.Label(title, 17, true));
        var caption = Theme.Label(label, 12);
        caption.Foreground = Theme.Muted;
        caption.Margin = new Thickness(0, 10, 0, 4);
        content.Children.Add(caption);
        input = new TextBox
        {
            Text = initial, MaxLength = maxLength, Padding = new Thickness(7, 5, 7, 5), Foreground = Theme.Text, CaretBrush = Theme.Text,
            Background = Theme.Brush(Theme.IsDark ? "#2E3541" : "#E8EDF4"), BorderBrush = Theme.Line, FontSize = 13
        };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        content.Children.Add(input);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = Theme.Button(Theme.Label("Cancel"), "Cancel");
        cancel.Padding = new Thickness(16, 6, 16, 6);
        cancel.Click += (_, _) => DialogResult = false;
        var ok = Theme.Button(Theme.Label("OK", 13, true), "OK");
        ok.Padding = new Thickness(22, 6, 22, 6);
        ok.Margin = new Thickness(6, 0, 0, 0);
        ok.Background = Theme.Brush(Theme.IsDark ? "#374A66" : "#DCEAFF");
        ok.Click += (_, _) => DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(ok);
        content.Children.Add(actions);
        Content = content;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Enter) DialogResult = true;
            else if (args.Key == System.Windows.Input.Key.Escape) DialogResult = false;
        };
        Loaded += (_, _) => { Activate(); input.Focus(); input.SelectAll(); };
    }

    internal static string? Ask(string title, string label, string initial, int maxLength = 0)
    {
        var prompt = new TextPrompt(title, label, initial, maxLength);
        return prompt.ShowDialog() == true && prompt.input.Text.Trim() is { Length: > 0 } value ? value : null;
    }
}
