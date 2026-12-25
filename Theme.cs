using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace Midna;

internal enum ButtonLook { Rounded, Pill, Plain, MenuBar }
internal enum StatusKind { Info, Loading, Empty, Unavailable, Failed }

internal static class Theme
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Brush> BrushesByColor = new();
    private static volatile bool isDark = ReadDark();
    internal static bool IsDark => isDark;
    internal static Color SystemAccent
    {
        get
        {
            var color = SystemParameters.WindowGlassColor;
            return Color.FromRgb(color.R, color.G, color.B);
        }
    }

    static Theme()
    {
        SystemEvents.UserPreferenceChanged += (_, args) =>
        {
            if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                isDark = ReadDark();
        };
    }

    private static bool ReadDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is not 1; }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }
    internal static Brush Brush(string hex) => BrushesByColor.GetOrAdd(hex, value =>
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    });
    internal static Brush Surface => SystemParameters.HighContrast ? SystemColors.WindowBrush : Brush(IsDark ? "#242830" : "#F5F7FB");
    internal static Brush PopupSurface => SystemParameters.HighContrast ? SystemColors.WindowBrush : Brush(IsDark ? "#222429" : "#F9FAFC");
    internal static Brush PopupStroke => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brush(IsDark ? "#454A54" : "#CCD2DB");
    internal static Brush PopupItem => SystemParameters.HighContrast ? SystemColors.ControlBrush : Brush(IsDark ? "#333740" : "#E9EDF3");
    internal static Brush PopupSelection => SystemParameters.HighContrast ? SystemColors.HighlightBrush : Brush(IsDark ? "#3A495D" : "#DFE9F8");
    internal static Brush PopupFocus => SystemParameters.HighContrast ? SystemColors.HighlightBrush : Brush(IsDark ? "#91B9F1" : "#416DAC");
    internal static Brush Text => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brush(IsDark ? "#F0F3F9" : "#182232");
    internal static Brush Muted => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brush(IsDark ? "#B8C2D0" : "#526278");
    internal static Brush Line => Brush(IsDark ? "#4561718B" : "#35485C78");
    internal static Brush ShellAcrylicOverlay => Brush(IsDark ? "#24202630" : "#24F3F6FA");
    internal static Color GlassColor(bool menu)
    {
        var tint = Icons.Mix(Icons.Color(IsDark ? "#20242C" : "#E9EEF7"), SystemAccent, Native.AcrylicStrength * (menu ? .30 : .7));
        int start = menu ? 211 : 37;
        int end = menu ? 240 : 119;
        tint.A = (byte)Math.Round(start + (end - start) * Native.AcrylicStrength);
        return tint;
    }

    internal static Brush GlassTint(bool menu = false)
    {
        if (SystemParameters.HighContrast) return SystemColors.WindowBrush;
        var color = GlassColor(menu);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
    private const string Inter = "./Midna;component/Assets/Fonts/#Inter";
    private const string Geist = "./Midna;component/Assets/Fonts/#Geist";
    private static readonly Uri FontSource = System.IO.Packaging.PackUriHelper.Create(new Uri("application:///"));
    internal static FontFamily UiFont { get; private set; } = new(FontSource, Inter + ", " + Geist);
    internal static void SelectFont(bool useGeist) =>
        UiFont = new FontFamily(FontSource, useGeist ? Geist + ", " + Inter : Inter + ", " + Geist);
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Lazy<ResourceDictionary> Menus = new(() => new ResourceDictionary
    {
        Source = new Uri("pack://application:,,,/Midna;component/MenuStyles.xaml")
    });

    internal static TextBlock Label(string text, double size = 13, bool bold = false) => new()
    {
        Text = text, FontFamily = UiFont, FontSize = size, Foreground = Text, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis
    };

    internal static TextBlock Symbol(string glyph, double size, Brush foreground) => new()
    {
        Text = glyph, FontFamily = IconFont, FontSize = size, Foreground = foreground,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    internal static Geometry SymbolOutline(string glyph, double size)
    {
        var text = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(IconFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.Black, 1);
        var outline = text.BuildGeometry(new Point());
        outline.Freeze();
        return outline;
    }

    internal static void Reveal(FrameworkElement element, TranslateTransform? offset = null)
    {
        if (!Motion.Enabled) return;
        var duration = TimeSpan.FromMilliseconds(Motion.SurfaceMilliseconds);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
        offset?.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Motion.EntranceOffset, 0, duration) { EasingFunction = Motion.EaseOut, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>
    /// One treatment for loading, empty, unavailable, and failed states across Midna surfaces:
    /// a muted glyph paired with muted text, so the state never relies on color alone.
    /// </summary>
    internal static StackPanel StatusLine(StatusKind kind, string text, double size = 11)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var glyph = Symbol(StatusGlyph(kind), size, Muted);
        glyph.Margin = new Thickness(0, 1, 5, 0);
        line.Children.Add(glyph);
        var label = Label(text, size);
        label.Foreground = Muted;
        line.Children.Add(label);
        AutomationProperties.SetName(line, text);
        return line;
    }

    internal static string StatusGlyph(StatusKind kind) => kind switch
    {
        StatusKind.Loading => "",     // Stopwatch
        StatusKind.Empty => "",       // Page
        StatusKind.Unavailable => "", // Unavailable (prohibited)
        StatusKind.Failed => "",      // Error
        _ => ""                       // Info
    };

    internal static Button Button(object content, string accessibleName, bool overlay = false) =>
        Button(content, accessibleName, overlay ? ButtonLook.Pill : ButtonLook.Rounded);

    internal static Button Button(object content, string accessibleName, ButtonLook look)
    {
        bool pill = look is ButtonLook.Pill or ButtonLook.MenuBar;
        bool overlay = pill || look == ButtonLook.Plain;
        var button = new Button
        {
            Content = content, Padding = pill ? new Thickness(9, 0, 9, 0) : new Thickness(8, 2, 8, 2),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = overlay ? Brush("#01000000") : Brushes.Transparent,
            BorderThickness = new Thickness(0), Foreground = overlay ? Brushes.White : Text,
            Focusable = !overlay, Template = ButtonTemplate(look), HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        if (pill) button.Margin = new Thickness(1, 2, 1, 2);
        AutomationProperties.SetName(button, accessibleName);
        return button;
    }

    private static readonly System.Collections.Generic.Dictionary<(ButtonLook, bool, bool), ControlTemplate> Templates = new();

    internal static ControlTemplate ButtonTemplate(ButtonLook look)
    {
        // Keyed by the animation setting too, so turning animations off takes effect on the next template.
        if (Templates.TryGetValue((look, IsDark, Motion.Enabled), out var cached)) return cached;
        var radius = new CornerRadius(look == ButtonLook.Plain ? 10 : 7);
        var root = new FrameworkElementFactory(typeof(Grid));
        var back = new FrameworkElementFactory(typeof(Border), "Back");
        SetRadius(back);
        back.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        root.AppendChild(back);

        void SetRadius(FrameworkElementFactory border)
        {
            if (look is ButtonLook.Pill or ButtonLook.MenuBar)
                border.SetBinding(Border.CornerRadiusProperty, new System.Windows.Data.Binding(nameof(FrameworkElement.ActualHeight))
                    { RelativeSource = System.Windows.Data.RelativeSource.Self, Converter = new HalfHeight() });
            else border.SetValue(Border.CornerRadiusProperty, radius);
        }
        var hover = new FrameworkElementFactory(typeof(Border), "Hover");
        SetRadius(hover);
        hover.SetValue(UIElement.OpacityProperty, 0.0);
        if (look == ButtonLook.MenuBar) UseForeground(hover);
        else hover.SetValue(Border.BackgroundProperty, look switch
        {
            ButtonLook.Pill => Brush("#4DFFFFFF"),
            ButtonLook.Plain => Brush("#00FFFFFF"),
            _ => Brush(IsDark ? "#30FFFFFF" : "#1E15365E")
        });
        root.AppendChild(hover);
        if (look == ButtonLook.MenuBar)
        {
            var pressed = new FrameworkElementFactory(typeof(Border), "Pressed");
            SetRadius(pressed);
            UseForeground(pressed);
            pressed.SetValue(UIElement.OpacityProperty, 0.0);
            root.AppendChild(pressed);
        }
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, false);
        presenter.SetBinding(FrameworkElement.MarginProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        presenter.SetBinding(FrameworkElement.HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        presenter.SetBinding(FrameworkElement.VerticalAlignmentProperty, new System.Windows.Data.Binding("VerticalContentAlignment") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        root.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
        var over = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        over.EnterActions.Add(Fade("Hover", look == ButtonLook.MenuBar ? .13 : 1, Motion.HoverMilliseconds));
        over.ExitActions.Add(Fade("Hover", 0, Motion.HoverMilliseconds));
        var down = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        if (look == ButtonLook.MenuBar) down.Setters.Add(new Setter(UIElement.OpacityProperty, .13, "Pressed"));
        else down.Setters.Add(new Setter(Border.BackgroundProperty, look switch
        {
            ButtonLook.Pill => Brush("#70FFFFFF"),
            ButtonLook.Plain => Brush("#00FFFFFF"),
            _ => Brush(IsDark ? "#4AFFFFFF" : "#3415365E")
        }, "Hover"));
        if (look == ButtonLook.Plain) down.Setters.Add(new Setter(UIElement.OpacityProperty, .72));
        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .45));
        template.Triggers.Add(over);
        template.Triggers.Add(down);
        template.Triggers.Add(disabled);
        template.Seal();
        Templates[(look, IsDark, Motion.Enabled)] = template;
        return template;

        static void UseForeground(FrameworkElementFactory border) =>
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground))
                { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
    }

    private sealed class HalfHeight : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => new CornerRadius((double)value / 2);
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private static BeginStoryboard Fade(string target, double to, int milliseconds)
    {
        var animation = new System.Windows.Media.Animation.DoubleAnimation(to, Motion.Length(milliseconds)) { EasingFunction = Motion.EaseOut };
        System.Windows.Media.Animation.Storyboard.SetTargetName(animation, target);
        System.Windows.Media.Animation.Storyboard.SetTargetProperty(animation, new PropertyPath(UIElement.OpacityProperty));
        var storyboard = new System.Windows.Media.Animation.Storyboard();
        storyboard.Children.Add(animation);
        return new BeginStoryboard { Storyboard = storyboard };
    }

    /// <summary>System accent, lifted so it reads on Acrylic.</summary>
    internal static Color Accent
    {
        get
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
            {
                var color = Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
                return Icons.Mix(color, Colors.White, IsDark ? .35 : .1);
            }
            return Color.FromRgb(0x60, 0xB4, 0xFF);
        }
    }

    /// <summary>An Acrylic name label, used for dock and menu bar hints.</summary>
    internal static ToolTip Tip(FrameworkElement target, string text, PlacementMode placement = PlacementMode.Top, double offset = 10)
    {
        var tip = new ToolTip
        {
            Content = text, PlacementTarget = target, HasDropShadow = false, Placement = PlacementMode.Custom,
            Template = TipTemplate, Background = Surface, Foreground = Text, FontFamily = UiFont, FontSize = 12,
            CustomPopupPlacementCallback = (size, area, _) =>
                [new CustomPopupPlacement(new Point((area.Width - size.Width) / 2, placement == PlacementMode.Top ? -size.Height - offset : area.Height + offset), PopupPrimaryAxis.Horizontal)]
        };
        PopupMaterial.Attach(tip);
        target.ToolTip = tip;
        ToolTipService.SetInitialShowDelay(target, 300);
        ToolTipService.SetBetweenShowDelay(target, 60);
        return tip;
    }

    private static ControlTemplate? tipTemplate;
    private static ControlTemplate TipTemplate
    {
        get
        {
            if (tipTemplate is not null) return tipTemplate;
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetValue(Border.PaddingProperty, new Thickness(9, 4, 9, 5));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.BorderBrushProperty, Line);
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            border.AppendChild(presenter);
            return tipTemplate = new ControlTemplate(typeof(ToolTip)) { VisualTree = border };
        }
    }

    internal static DropShadowEffect TextShadow() => new() { Color = Colors.Black, BlurRadius = 5, ShadowDepth = 1, Opacity = 1, Direction = 270 };

    internal static ContextMenu Menu(FrameworkElement anchor, bool below, bool toggleAnchor = false)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (size, target, _) =>
            [new CustomPopupPlacement(new Point(0, below ? target.Height + 7 : -size.Height - 8), PopupPrimaryAxis.Horizontal)],
            Background = PopupSurface, Foreground = Text, BorderBrush = PopupStroke, StaysOpen = false,
            Cursor = System.Windows.Input.Cursors.Arrow,
            Template = (ControlTemplate)Menus.Value["MidnaMenu"],
            BorderThickness = new Thickness(1), Padding = new Thickness(4), MinWidth = 155, FontFamily = UiFont, FontSize = 13
        };
        menu.Resources["MidnaMenuSurface"] = PopupSurface;
        menu.Resources["MidnaMenuBorder"] = PopupStroke;
        var highlight = SystemAccent;
        highlight.A = IsDark ? (byte)56 : (byte)44;
        menu.Resources["MidnaMenuHighlight"] = new SolidColorBrush(highlight);
        menu.Resources["MidnaMenuFocus"] = PopupFocus;
        PopupMaterial.Attach(menu, toggleAnchor);
        menu.Opened += (_, _) =>
        {
            FitIconColumn(menu);
            // The surface is already placed and sized; this only eases it in from the anchor side.
            Motion.Enter(menu, fromAbove: below);
        };
        return menu;
    }

    /// <summary>
    /// Reserves the icon column only when a row in the menu shows an icon, so text-first menus
    /// stay aligned without an empty gutter.
    /// </summary>
    internal static void FitIconColumn(ItemsControl menu)
    {
        bool icons = false;
        foreach (var item in menu.Items)
            if (item is MenuItem { Icon: not null, Visibility: Visibility.Visible }) { icons = true; break; }
        menu.Resources["MidnaMenuIconColumn"] = new GridLength(icons ? 24 : 0);
    }

    /// <summary>Marks the keyboard focus on a rounded panel control.</summary>
    internal static Style PanelFocus(double radius)
    {
        var ring = new FrameworkElementFactory(typeof(Border));
        ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        ring.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        ring.SetValue(Border.BorderBrushProperty, PopupFocus);
        var style = new Style();
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate { VisualTree = ring }));
        return style;
    }

    internal static ControlTemplate PopupList => (ControlTemplate)Menus.Value["MidnaPopupList"];
    internal static Style PopupScrollBar => (Style)Menus.Value["MidnaPopupScrollBar"];
    internal static ControlTemplate PopupListItem => (ControlTemplate)Menus.Value["MidnaPopupListItem"];

    internal static MenuItem? Add(ItemsControl menu, MenuEntry entry)
    {
        if (entry == MenuEntry.Separator) { menu.Items.Add(new Separator { Template = (ControlTemplate)Menus.Value["MidnaMenuSeparator"] }); return null; }
        var item = new MenuItem
        {
            Header = MenuAppearance.Capitalize(entry.Label).Replace("_", "__"), IsEnabled = entry.Enabled, Foreground = Text,
            Template = (ControlTemplate)Menus.Value["MidnaMenuItem"],
            FocusVisualStyle = (Style)Menus.Value["MidnaMenuFocusVisual"]
        };
        string glyph = entry.Glyph ?? MenuAppearance.Icon(entry.Label, entry.Loader is not null || entry.Children is { Count: > 0 });
        item.Icon = entry.Image is { } image
            ? new Image { Source = image, Width = 16, Height = 16 }
            : glyph.Length == 0 ? null : Symbol(glyph, 15, Muted);
        if (entry.Shortcut is { Length: > 0 } shortcut)
        {
            item.InputGestureText = shortcut;
            AutomationProperties.SetAcceleratorKey(item, shortcut);
        }
        if (entry.Loader is { } loader)
        {
            CancellationTokenSource? submenuLoad = null;
            var status = new MenuItem { Header = "Loading…", IsEnabled = false };
            item.Items.Add(status);
            item.SubmenuOpened += async (_, args) =>
            {
                if (args.Source != item) return;
                if (loader.Cached is { } cached)
                {
                    ShowCommands(cached);
                    return;
                }
                using var request = new CancellationTokenSource();
                submenuLoad?.Cancel();
                submenuLoad = request;
                item.Items.Clear();
                status.Header = "Loading…";
                item.Items.Add(status);
                try
                {
                    var commands = await Task.Run(() => loader.Load(request.Token));
                    if (request.IsCancellationRequested || !item.IsSubmenuOpen) return;
                    if (commands.Count == 0) status.Header = "No commands available";
                    else ShowCommands(commands);
                }
                catch (Exception error) when (AppMenus.Unavailable(error)) { status.Header = "No commands available"; }
                finally { if (submenuLoad == request) submenuLoad = null; }
            };
            item.SubmenuClosed += (_, args) => { if (args.Source == item) submenuLoad?.Cancel(); };
            item.Loaded += ConnectSubmenu;

            void ShowCommands(IReadOnlyList<MenuEntry> commands)
            {
                item.Items.Clear();
                foreach (var command in commands) Add(item, command);
            }
        }
        else if (entry.Children is { } children)
        {
            foreach (var child in children) Add(item, child);
            item.Loaded += ConnectSubmenu;
        }
        if (entry.Action is { } action) item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;

        static void ConnectSubmenu(object sender, RoutedEventArgs args)
        {
            var parent = (MenuItem)sender;
            parent.Loaded -= ConnectSubmenu;
            parent.ApplyTemplate();
            if (parent.Template.FindName("PART_Popup", parent) is Popup popup && popup.Child is Border frame)
            {
                PopupMaterial.Attach(popup, frame, submenu: true);
                popup.Opened += (_, _) => Motion.Enter(frame, fromAbove: false);
                parent.SubmenuOpened += (_, args) => { if (args.Source == parent) FitIconColumn(parent); };
            }
        }
    }
}
