using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Security.Credentials.UI;

namespace Midna;

internal static class LockClock
{
    /// <summary>The time without AM/PM, as the macOS lock screen shows it.</summary>
    internal static string Time(DateTime now)
    {
        var pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Replace("tt", "").Replace("t", "").Trim();
        if (pattern.StartsWith("hh", StringComparison.Ordinal)) pattern = pattern[1..];
        return now.ToString(pattern, CultureInfo.CurrentCulture);
    }

    internal static string Date(DateTime now)
    {
        var culture = CultureInfo.CurrentCulture;
        string text = now.ToString("dddd", culture) + ", " + now.ToString(culture.DateTimeFormat.MonthDayPattern, culture);
        return text.Length > 0 ? char.ToUpper(text[0], culture) + text[1..] : text;
    }
}

/// <summary>
/// Midna's own lock screen in the style of macOS: the wallpaper, the date and time, up to two widgets, and the account picture with a
/// password field. It covers every display and holds the keyboard until the Windows password or Windows Hello unlocks it.
/// </summary>
internal sealed class LockScreen : IDisposable
{
    /// <summary>Off while the feature is hidden: locking goes to Windows. To bring it back, also show the Lock Screen page in Settings/MainWindow.xaml.</summary>
    internal static readonly bool Available = false;

    private readonly Preferences preferences;
    private readonly List<LockWindow> windows = [];
    private readonly DispatcherTimer guard = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private KeyboardBlock? keyboard;
    private string displayKey = "";
    private bool windowsUnlockPending;

    internal LockScreen(Preferences preferences)
    {
        this.preferences = preferences;
        guard.Tick += (_, _) => Guard();
    }

    internal bool IsLocked => windows.Count > 0;

    private bool verifying;

    /// <summary>True while Windows Hello's prompt is open; the lock screen steps out of the topmost band so the prompt shows above it.</summary>
    internal bool Verifying
    {
        get => verifying;
        set
        {
            verifying = value;
            foreach (var window in windows) window.Raise(above: !value);
        }
    }

    /// <summary>Called after the Windows lock screen took over and the user unlocked it, so Midna can take Win+L back.</summary>
    internal Action? WindowsSignInFinished { get; set; }
    internal event Action? Unlocked;

    internal void Lock()
    {
        if (IsLocked) return;
        Build();
        keyboard = new KeyboardBlock();
        SystemEvents.SessionSwitch += SessionSwitched;
        guard.Start();
    }

    private void Build()
    {
        var displays = Native.Displays();
        displayKey = Key(displays);
        var primary = displays.FirstOrDefault(display => display.IsPrimary) ?? displays.FirstOrDefault();
        var widgets = preferences.LockScreenWidgets.Take(2).ToList();
        foreach (var display in displays)
        {
            var window = new LockWindow(this, display, display == primary ? widgets : null);
            windows.Add(window);
            window.Show();
        }
        windows.FirstOrDefault(window => window.HasSignIn)?.TakeFocus();
    }

    private static string Key(IReadOnlyList<Native.Display> displays) => string.Join("|", displays.Select(display => $"{display.Device}{display.Bounds}{display.Dpi}"));

    internal void Update(DateTime now)
    {
        foreach (var window in windows) window.Update(now);
    }

    internal void Unlock()
    {
        if (!IsLocked) return;
        guard.Stop();
        keyboard?.Dispose();
        keyboard = null;
        windowsUnlockPending = false;
        SystemEvents.SessionSwitch -= SessionSwitched;
        var closing = windows.ToArray();
        windows.Clear();
        foreach (var window in closing) window.Dismiss();
        Unlocked?.Invoke();
    }

    /// <summary>Falls back to the Windows lock screen; unlocking Windows then unlocks Midna too.</summary>
    internal void UseWindowsSignIn()
    {
        windowsUnlockPending = true;
        // Win+L may be handed to Midna, which turns Windows' own lock off; turn it back on for this.
        WindowsLockShortcut.RestorePolicy();
        LockWorkStation();
    }

    private void SessionSwitched(object? sender, SessionSwitchEventArgs args)
    {
        if (args.Reason != SessionSwitchReason.SessionUnlock || !windowsUnlockPending) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            Unlock();
            WindowsSignInFinished?.Invoke();
        });
    }

    private void Guard()
    {
        if (!IsLocked) return;
        var displays = Native.Displays();
        if (Key(displays) != displayKey)
        {
            foreach (var window in windows) window.Dismiss(animate: false);
            windows.Clear();
            Build();
            return;
        }
        if (Verifying) return;
        // Stay above everything, including overlay apps that Midna itself keeps topmost.
        foreach (var window in windows) window.Raise();
        var foreground = Native.GetForegroundWindow();
        if (windows.Any(window => window.Handle == foreground)) return;
        windows.FirstOrDefault(window => window.HasSignIn)?.TakeFocus();
    }

    public void Dispose()
    {
        guard.Stop();
        keyboard?.Dispose();
        SystemEvents.SessionSwitch -= SessionSwitched;
        foreach (var window in windows) window.Dismiss(animate: false);
        windows.Clear();
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();

    /// <summary>Swallows the Windows key and window-switching shortcuts while the screen is locked.</summary>
    private sealed class KeyboardBlock : IDisposable
    {
        private readonly HookProcedure callback;
        private nint hook;

        internal KeyboardBlock()
        {
            callback = Handle;
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        }

        private nint Handle(int code, nint wParam, nint lParam)
        {
            if (code >= 0)
            {
                var key = Marshal.PtrToStructure<KeyInfo>(lParam);
                bool alt = (key.Flags & 0x20) != 0;
                bool control = (GetAsyncKeyState(0x11) & 0x8000) != 0;
                bool blocked = key.Key switch
                {
                    0x5B or 0x5C or 0x5D => true, // Windows keys and the menu key.
                    0x09 => alt, // Alt+Tab.
                    0x1B => alt || control, // Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc.
                    0x73 => alt, // Alt+F4.
                    _ => false
                };
                if (blocked) return 1;
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook == 0) return;
            UnhookWindowsHookEx(hook);
            hook = 0;
        }

        [StructLayout(LayoutKind.Sequential)] private struct KeyInfo { public uint Key, Scan, Flags, Time; public nint Extra; }
        private delegate nint HookProcedure(int code, nint wParam, nint lParam);
        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")] private static extern nint SetWindowsHookEx(int kind, HookProcedure callback, nint module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
        [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    }
}

/// <summary>
/// Hands Win+L to Midna. Windows handles Win+L before any app sees it, so the only way in is the DisableLockWorkstation policy:
/// while it is set Win+L does nothing in Windows and Midna shows its own lock screen. Midna keeps the original value and puts it back
/// when this is turned off and when Midna quits.
/// </summary>
internal sealed class WindowsLockShortcut : IDisposable
{
    private const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string SavedKey = @"Software\WinOS";
    private const string Value = "DisableLockWorkstation", Saved = "SavedDisableLockWorkstation";
    private readonly Dispatcher owner;
    private readonly Action pressed;
    private readonly HookProcedure callback;
    private readonly Thread thread;
    private Dispatcher? input;
    private nint hook;

    internal WindowsLockShortcut(Dispatcher owner, Action pressed)
    {
        this.owner = owner;
        this.pressed = pressed;
        callback = Handle;
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            input = Dispatcher.CurrentDispatcher;
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            ready.Set();
            if (hook == 0) return;
            try { Dispatcher.Run(); }
            finally { UnhookWindowsHookEx(hook); hook = 0; }
        }) { IsBackground = true, Name = "Midna Win+L" };
        thread.Start();
        ready.Wait();
    }

    /// <summary>Turns Windows' own lock off so Win+L reaches Midna. Returns false when Windows doesn't allow the change.</summary>
    internal static bool DisablePolicy()
    {
        try
        {
            using var policy = Registry.CurrentUser.CreateSubKey(PolicyKey);
            using var saved = Registry.CurrentUser.CreateSubKey(SavedKey);
            if (saved.GetValue(Saved) is null) saved.SetValue(Saved, policy.GetValue(Value) is int original ? original : -1, RegistryValueKind.DWord);
            policy.SetValue(Value, 1, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return false; }
    }

    /// <summary>Puts Windows' lock setting back as Midna found it.</summary>
    internal static void RestorePolicy()
    {
        try
        {
            using var saved = Registry.CurrentUser.OpenSubKey(SavedKey, writable: true);
            if (saved?.GetValue(Saved) is not int original) return;
            using var policy = Registry.CurrentUser.CreateSubKey(PolicyKey);
            if (original < 0) policy.DeleteValue(Value, throwOnMissingValue: false);
            else policy.SetValue(Value, original, RegistryValueKind.DWord);
            saved.DeleteValue(Saved, throwOnMissingValue: false);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    private nint Handle(int code, nint message, nint data)
    {
        if (code >= 0 && (message == 0x0100 || message == 0x0104))
        {
            var key = Marshal.PtrToStructure<KeyInfo>(data);
            // Let L through: with Windows' lock off it does nothing, and the Windows-key hook sees a chord rather than a tap.
            if (key.Key == 0x4C && (key.Flags & 0x10) == 0 && (Held(0x5B) || Held(0x5C)) && !Held(0x10) && !Held(0x11) && !Held(0x12))
                owner.BeginInvoke(DispatcherPriority.Input, pressed);
        }
        return CallNextHookEx(0, code, message, data);
    }

    private static bool Held(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        input?.BeginInvokeShutdown(DispatcherPriority.Send);
        thread.Join(TimeSpan.FromMilliseconds(400));
    }

    [StructLayout(LayoutKind.Sequential)] private struct KeyInfo { public uint Key, Scan, Flags, Time; public nint Extra; }
    private delegate nint HookProcedure(int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowsHookExW")] private static extern nint SetWindowsHookEx(int kind, HookProcedure callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}

/// <summary>The lock screen on one display. Only the primary display shows the clock, widgets and sign-in.</summary>
internal sealed class LockWindow : Window
{
    private readonly LockScreen owner;
    private readonly Native.Display display;
    private readonly Grid root = new() { ClipToBounds = true };
    private readonly Image wallpaper = new() { Stretch = Stretch.UniformToFill };
    private readonly List<GlassWidget> widgets = [];
    private readonly TextBlock date = new(), time = new();
    private readonly StackPanel stage = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel upper = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private readonly StackPanel lower = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TranslateTransform shake = new();
    private PasswordBox? password;
    private TextBlock? placeholder;
    private Button? submit;
    private Button? hint;
    private Button? fallback;
    private bool closingAllowed, checking, helloAvailable;
    private int failures;

    internal LockWindow(LockScreen owner, Native.Display display, IReadOnlyList<string>? content)
    {
        this.owner = owner;
        this.display = display;
        Title = "Midna Lock Screen";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        FontFamily = Theme.UiFont;
        UseLayoutRounding = true;
        Left = -32000;
        Width = Height = 10;
        HasSignIn = content is not null;
        RefreshWallpaper();
        RenderOptions.SetBitmapScalingMode(wallpaper, BitmapScalingMode.HighQuality);
        root.Children.Add(wallpaper);
        if (content is not null)
        {
            // Darken the top and bottom a touch so white text reads on any wallpaper.
            root.Children.Add(new Border { Background = Shade(true), Height = 260, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false });
            root.Children.Add(new Border { Background = Shade(false), Height = 300, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false });
            BuildClock();
            foreach (var id in content)
                if (GlassWidget.Create(id) is { } widget) { widgets.Add(widget); widget.View.Margin = new Thickness(0, 7, 0, 7); stage.Children.Add(widget.View); }
            root.Children.Add(stage);
            BuildSignIn();
            root.Children.Add(Status());
            _ = CheckHello();
        }
        Content = root;
        Update(DateTime.Now);
        SourceInitialized += (_, _) =>
        {
            int exempt = 1;
            Native.DwmSetWindowAttribute(Handle, 12, ref exempt, sizeof(int)); // Leave out of Aero Peek.
            Native.Place(Handle, display.Bounds);
        };
        Loaded += (_, _) => { Wallpaper.Changed += RefreshWallpaper; Native.Place(Handle, display.Bounds); Arrive(); };
        Unloaded += (_, _) => Wallpaper.Changed -= RefreshWallpaper;
        root.SizeChanged += (_, _) => Arrange();
        Closing += (_, args) => args.Cancel = !closingAllowed;
        PreviewKeyDown += (_, args) => { if (args.Key == Key.System && args.SystemKey == Key.F4) args.Handled = true; };
    }

    internal bool HasSignIn { get; }
    internal nint Handle => Native.Handle(this);

    private void RefreshWallpaper() => wallpaper.Source = Wallpaper.Full(display.Bounds);

    private static Brush Shade(bool top)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, top ? 0 : 1), EndPoint = new Point(0, top ? 1 : 0) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(70, 0, 0, 0), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        return brush;
    }

    private void BuildClock()
    {
        date.FontWeight = FontWeights.SemiBold;
        date.Foreground = Theme.Brush("#EBFFFFFF");
        date.HorizontalAlignment = HorizontalAlignment.Center;
        time.FontWeight = FontWeights.SemiBold;
        time.Foreground = Theme.Brush("#E6FFFFFF");
        time.HorizontalAlignment = HorizontalAlignment.Center;
        var glow = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 0, Opacity = .22, Color = Colors.Black };
        date.Effect = glow;
        time.Effect = glow;
        upper.Children.Add(date);
        upper.Children.Add(time);
        root.Children.Add(upper);
    }

    private void BuildSignIn()
    {
        var avatar = Avatar(76);
        var avatarButton = Theme.Button(avatar, "Unlock with Windows Hello", ButtonLook.Plain);
        avatarButton.Padding = new Thickness(0);
        avatarButton.HorizontalAlignment = HorizontalAlignment.Center;
        avatarButton.Click += (_, _) => { if (helloAvailable) _ = Hello(); else password?.Focus(); };
        lower.Children.Add(avatarButton);
        var name = new TextBlock
        {
            Text = Account.DisplayName(), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 12), Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = .35 }
        };
        lower.Children.Add(name);

        // A glass pill like macOS's password field, with an arrow once there is something to submit.
        var field = new Grid { Width = 208, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, RenderTransform = shake };
        field.Children.Add(new GlassSurface(16));
        placeholder = new TextBlock
        {
            Text = "Enter Password", FontSize = 13, Foreground = Theme.Brush("#B3FFFFFF"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 1), IsHitTestVisible = false
        };
        field.Children.Add(placeholder);
        password = new PasswordBox
        {
            Background = Brushes.Transparent, Foreground = Brushes.White, CaretBrush = Brushes.White, BorderThickness = new Thickness(0), FontSize = 13,
            Padding = new Thickness(12, 0, 34, 0), VerticalContentAlignment = VerticalAlignment.Center, Template = PasswordTemplate(),
            SelectionBrush = Theme.Brush("#80FFFFFF"), PasswordChar = '●'
        };
        System.Windows.Automation.AutomationProperties.SetName(password, "Password");
        password.PasswordChanged += (_, _) => Typed();
        password.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; _ = Submit(); } };
        field.Children.Add(password);
        var arrow = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderBrush = Theme.Brush("#8CFFFFFF"), BorderThickness = new Thickness(1.2),
            Child = Theme.Symbol("", 10, Brushes.White)
        };
        submit = Theme.Button(arrow, "Unlock", ButtonLook.Plain);
        submit.Padding = new Thickness(0);
        submit.HorizontalAlignment = HorizontalAlignment.Right;
        submit.Margin = new Thickness(0, 0, 5, 0);
        submit.Visibility = Visibility.Collapsed;
        submit.Click += (_, _) => _ = Submit();
        field.Children.Add(submit);
        lower.Children.Add(field);

        hint = Theme.Button(new TextBlock { Text = "Enter Password", FontSize = 12, Foreground = Theme.Brush("#C7FFFFFF") }, "Unlock with Windows Hello", ButtonLook.Plain);
        hint.Padding = new Thickness(4, 2, 4, 2);
        hint.Margin = new Thickness(0, 10, 0, 0);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.IsHitTestVisible = false;
        hint.Click += (_, _) => _ = Hello();
        lower.Children.Add(hint);

        fallback = Theme.Button(new TextBlock { Text = "Use the Windows lock screen instead", FontSize = 11.5, Foreground = Theme.Brush("#A6FFFFFF"), TextDecorations = TextDecorations.Underline },
            "Use the Windows lock screen instead", ButtonLook.Plain);
        fallback.Padding = new Thickness(4, 2, 4, 2);
        fallback.Margin = new Thickness(0, 4, 0, 0);
        fallback.HorizontalAlignment = HorizontalAlignment.Center;
        fallback.Visibility = Visibility.Collapsed;
        fallback.Click += (_, _) => owner.UseWindowsSignIn();
        lower.Children.Add(fallback);
        root.Children.Add(lower);
    }

    private static ControlTemplate PasswordTemplate()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(UIElement.FocusableProperty, false);
        host.SetBinding(FrameworkElement.MarginProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new ControlTemplate(typeof(PasswordBox)) { VisualTree = host };
    }

    private FrameworkElement Status()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 18, 0) };
        string language;
        try { language = System.Windows.Forms.InputLanguage.CurrentInputLanguage.Culture.TwoLetterISOLanguageName.ToUpperInvariant(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { language = ""; }
        if (language.Length > 0) row.Children.Add(new TextBlock { Text = language, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        if (!power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) && power.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.Unknown)
        {
            int level = (int)Math.Clamp(Math.Round(power.BatteryLifePercent * 10), 0, 10);
            bool charging = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            row.Children.Add(Theme.Symbol(((char)((charging ? 0xEBAB : 0xEBA0) + level)).ToString(), 16, Brushes.White));
        }
        row.Effect = Theme.TextShadow();
        return row;
    }

    private Grid Avatar(double size)
    {
        var grid = new Grid { Width = size, Height = size };
        var picture = Account.Picture();
        if (picture is not null)
            grid.Children.Add(new Ellipse { Fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill } });
        else
        {
            grid.Children.Add(new Ellipse { Fill = new LinearGradientBrush(Color.FromRgb(160, 168, 184), Color.FromRgb(104, 112, 128), 90) });
            string initials = new(Account.DisplayName().Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(word => char.ToUpper(word[0], CultureInfo.CurrentCulture)).ToArray());
            grid.Children.Add(new TextBlock { Text = initials, FontSize = size * .38, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = Theme.UiFont });
        }
        grid.Children.Add(new Ellipse { Stroke = Theme.Brush("#59FFFFFF"), StrokeThickness = 1.5 });
        grid.Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Direction = 270, Opacity = .3 };
        return grid;
    }

    private void Arrange()
    {
        double height = root.ActualHeight;
        if (height <= 0) return;
        double scale = Math.Clamp(height / 1080, .7, 1.25);
        date.FontSize = Math.Round(24 * scale);
        time.FontSize = Math.Round(124 * scale);
        time.Margin = new Thickness(0, -14 * scale, 0, 0);
        upper.Margin = new Thickness(0, height * .065, 0, 0);
        lower.Margin = new Thickness(0, 0, 0, height * .075);
        // Widgets fill the middle, between the clock and the sign-in.
        stage.Margin = new Thickness(0, 60 * scale, 0, 0);
        stage.LayoutTransform = scale < .95 ? new ScaleTransform(Math.Max(.78, scale), Math.Max(.78, scale)) : Transform.Identity;
    }

    internal void Update(DateTime now)
    {
        date.Text = LockClock.Date(now);
        time.Text = LockClock.Time(now);
        foreach (var widget in widgets) widget.Update(now);
    }

    internal void Raise(bool above = true) => Native.SetWindowPos(Handle, above ? Native.Topmost : Native.NotTopmost, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);

    internal void TakeFocus()
    {
        if (Handle == 0) return;
        var foreground = Native.GetForegroundWindow();
        uint other = Native.GetWindowThreadProcessId(foreground, out _), mine = GetCurrentThreadId();
        bool attached = foreground != 0 && other != mine && AttachThreadInput(mine, other, true);
        Native.SetForegroundWindow(Handle);
        BringWindowToTop(Handle);
        if (attached) AttachThreadInput(mine, other, false);
        Activate();
        if (password is not null) { password.Focus(); Keyboard.Focus(password); }
    }

    private void Arrive()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        foreach (var (element, delay) in new (FrameworkElement, int)[] { (upper, 60), (stage, 120), (lower, 160) })
        {
            var shift = new TranslateTransform(0, 18);
            element.RenderTransform = shift;
            element.Opacity = 0;
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = ease });
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { BeginTime = TimeSpan.FromMilliseconds(delay) });
        }
    }

    /// <summary>Closes the window; the sign-in content lifts away first.</summary>
    internal void Dismiss(bool animate = true)
    {
        foreach (var widget in widgets) widget.Stop();
        closingAllowed = true;
        if (!animate || !SystemParameters.ClientAreaAnimation) { Close(); return; }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        foreach (var element in new FrameworkElement[] { upper, stage, lower })
        {
            var shift = new TranslateTransform();
            element.RenderTransform = shift;
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -24, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase() });
            element.BeginAnimation(OpacityProperty, fade);
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(210) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        timer.Start();
    }

    private void Typed()
    {
        if (password is null || placeholder is null || submit is null) return;
        bool any = password.SecurePassword.Length > 0;
        placeholder.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        submit.Visibility = any && !checking ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task Submit()
    {
        if (password is null || checking || password.SecurePassword.Length == 0) return;
        checking = true;
        password.IsEnabled = false;
        Typed();
        string attempt = password.Password;
        bool valid = await Task.Run(() => Account.Verify(attempt));
        checking = false;
        password.IsEnabled = true;
        if (valid) { owner.Unlock(); return; }
        failures++;
        password.Clear();
        Typed();
        password.Focus();
        Shake();
        if (failures >= 2 && fallback is not null) fallback.Visibility = Visibility.Visible;
    }

    private void Shake()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var frames = new DoubleAnimationUsingKeyFrames();
        double[] offsets = [0, -14, 12, -9, 7, -4, 2, 0];
        for (int index = 0; index < offsets.Length; index++)
            frames.KeyFrames.Add(new EasingDoubleKeyFrame(offsets[index], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(index * 55)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
        shake.BeginAnimation(TranslateTransform.XProperty, frames);
    }

    private async Task CheckHello()
    {
        try { helloAvailable = await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { helloAvailable = false; }
        if (!helloAvailable || hint is null) return;
        // The PIN is not the password: point people who sign in with a PIN at Windows Hello.
        ((TextBlock)hint.Content).Text = "Use your PIN or Windows Hello";
        ((TextBlock)hint.Content).TextDecorations = TextDecorations.Underline;
        hint.IsHitTestVisible = true;
        hint.Cursor = Cursors.Hand;
    }

    private async Task Hello()
    {
        if (!helloAvailable || owner.Verifying) return;
        owner.Verifying = true;
        try
        {
            var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(Handle, "Unlock Midna");
            if (result == UserConsentVerificationResult.Verified) { owner.Unlock(); return; }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or InvalidOperationException) { }
        finally { owner.Verifying = false; }
        TakeFocus();
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool join);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint window);
}

/// <summary>The signed-in Windows account: its name, picture and password check.</summary>
internal static class Account
{
    private static string? name;
    private static (bool Read, ImageSource? Image) picture;

    internal static string DisplayName()
    {
        if (name is not null) return name;
        name = Environment.UserName;
        try
        {
            if (NetUserGetInfo(null, Environment.UserName, 10, out nint buffer) == 0 && buffer != 0)
            {
                try
                {
                    var info = Marshal.PtrToStructure<UserInfo10>(buffer);
                    if (!string.IsNullOrWhiteSpace(info.FullName)) name = info.FullName.Trim();
                }
                finally { NetApiBufferFree(buffer); }
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        return name;
    }

    internal static ImageSource? Picture()
    {
        if (picture.Read) return picture.Image;
        picture = (true, null);
        var candidates = new List<string>();
        try
        {
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            using var key = sid is null ? null : Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
            foreach (var size in new[] { "Image448", "Image424", "Image240", "Image208", "Image192", "Image1080" })
                if (key?.GetValue(size) is string path) candidates.Add(path);
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        var shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "User Account Pictures");
        candidates.Add(Path.Combine(shared, "user-192.png"));
        candidates.Add(Path.Combine(shared, "user.png"));
        foreach (var path in candidates.Where(File.Exists))
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 192;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
                picture = (true, image);
                // The generic Windows silhouette reads worse than initials.
                if (path.StartsWith(shared, StringComparison.OrdinalIgnoreCase)) picture = (true, null);
                return picture.Image;
            }
            catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException) { }
        }
        return null;
    }

    /// <summary>Checks <paramref name="password"/> against the signed-in Windows account.</summary>
    internal static bool Verify(string password)
    {
        // A Microsoft account signs in as MicrosoftAccount\email, not by its local folder name. Make exactly one attempt:
        // every failed sign-in counts toward Windows' account lockout.
        var (user, domain) = MicrosoftAccount() is { } email ? (email, "MicrosoftAccount") : (Environment.UserName, Environment.UserDomainName);
        if (!LogonUser(user, domain, password, 2, 0, out nint token)) return false;
        CloseHandle(token);
        return true;
    }

    /// <summary>The email of the Microsoft account this Windows account signs in with, if it has one.</summary>
    internal static string? MicrosoftAccount()
    {
        try
        {
            if (NetUserGetInfo(null, Environment.UserName, 24, out nint buffer) != 0 || buffer == 0) return null;
            try
            {
                var info = Marshal.PtrToStructure<UserInfo24>(buffer);
                return info.Internet != 0 && !string.IsNullOrWhiteSpace(info.Principal) ? info.Principal.Trim() : null;
            }
            finally { NetApiBufferFree(buffer); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo10
    {
        public string Name, Comment, UserComment, FullName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo24
    {
        public int Internet;
        public uint Flags;
        public string Provider, Principal;
        public nint Sid;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserGetInfo(string? server, string user, int level, out nint buffer);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(nint buffer);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LogonUser(string user, string domain, string password, int kind, int provider, out nint token);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
