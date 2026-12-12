using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Midna;

internal sealed class RupeeWindow : Overlay
{
    private const double PanelWidth = 374;
    private const int EdgeInsetPixels = 5;
    private readonly Errands errands;
    private readonly TextBox prompt, result, time, target;
    private readonly TextBlock targetHint;
    private readonly Grid targetField;
    private readonly TextBlock placeholder, status, attachmentLabel, contextLabel, resultTitle, resultStatus, resultAttachment;
    private readonly TextBlock resultGlyph, micGlyph;
    private readonly Button done, copy, setup, retry, removeRoutine, mic;
    private readonly System.Collections.Generic.Dictionary<Guid, string> runAttachments = [];
    private readonly DispatcherTimer copied = new() { Interval = TimeSpan.FromMilliseconds(1400) };
    private readonly DispatcherTimer voiceLimit = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly ComboBox cadence, weekday;
    private readonly ListBox history, routines;
    private readonly StackPanel frame;
    private readonly StackPanel answerFrame;
    private readonly Overlay answerWindow;
    private readonly Border composer, answer;
    private readonly StackPanel resultPanel, historyPanel, schedulePanel, attachmentRow, contextRow;
    private readonly ContextMenu menu;
    private readonly DispatcherTimer motion = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private int anchorRight, anchorY;
    private double positionOffset;
    private long motionStart;
    private bool closing;
    private bool closingAnswer;
    private bool answerClosed;
    private Guid? reportedSelection;
    private (Guid Id, ErrandStatus Status)? resultState;
    private ErrandAttachment? attachment;
    private ErrandContext? context;
    private VoiceRecorder? recorder;
    private Task? voiceStart;
    private CancellationTokenSource? voiceWork;
    private bool transcribing, voiceSetup;
    private long micDown;
    private Guid? selectedRun, latestRun;
    private bool updating, pickingFile;
    private string? message;
    private MenuBar? bar;
    private Action? dismissWatch;
    internal Guid? SelectedRunId => selectedRun;
    internal event Action? SelectionChanged;

    internal RupeeWindow(Errands errands) : base("Rupee", false)
    {
        this.errands = errands;
        Width = PanelWidth;
        SizeToContent = SizeToContent.Height;
        ShowActivated = true;
        SourceInitialized += (_, _) => Native.AllowActivation(Native.Handle(this), true);
        motion.Tick += (_, _) => MoveFrame();
        SizeChanged += (_, _) => { if (IsVisible) Position(positionOffset); };
        frame = new StackPanel();
        answerFrame = new StackPanel();
        answerWindow = new AnswerOverlay { Content = answerFrame, SizeToContent = SizeToContent.Height };
        answerWindow.SizeChanged += (_, _) => { if (answerWindow.IsVisible) PositionAnswer(); };
        var inputPanel = new StackPanel();
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        composer = new Border { Child = inputPanel };
        answer = new Border { Child = panel };
        Content = frame;
        frame.Children.Add(composer);

        var input = new Grid { MinHeight = 40, Margin = new Thickness(9, 0, 17, 0) };
        input.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        input.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var bot = Icons.Brand(BrandGlyphs.Pebble, 20, Theme.Text);
        bot.Margin = new Thickness(0, 0, 7, 0);
        input.Children.Add(bot);
        prompt = TextField("Type an errand", Errands.PromptLimit);
        prompt.FontSize = 15;
        prompt.Padding = new Thickness(0, 0, 2, 0);
        prompt.Background = Brushes.Transparent;
        prompt.VerticalAlignment = VerticalAlignment.Center;
        prompt.VerticalContentAlignment = VerticalAlignment.Center;
        prompt.BorderThickness = new Thickness(0);
        prompt.TextWrapping = TextWrapping.Wrap;
        prompt.MaxHeight = 92;
        prompt.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.Children.Add(prompt);
        Grid.SetColumn(prompt, 1);
        placeholder = Theme.Label("Type an errand", 15);
        placeholder.Foreground = Theme.Muted;
        placeholder.Margin = new Thickness(3, 0, 0, 0);
        placeholder.IsHitTestVisible = false;
        input.Children.Add(placeholder);
        Grid.SetColumn(placeholder, 1);
        // Push-to-talk: hold to record and release to transcribe, or click once to start and again to stop.
        input.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        micGlyph = Theme.Symbol("\uE720", 13, Theme.Muted);
        mic = Theme.Button(micGlyph, "Voice input");
        mic.ToolTip = "Hold to talk, or click to start and stop";
        mic.VerticalAlignment = VerticalAlignment.Center;
        mic.Margin = new Thickness(4, 0, -9, 0);
        input.Children.Add(mic);
        Grid.SetColumn(mic, 2);
        mic.PreviewMouseLeftButtonDown += (_, args) =>
        {
            args.Handled = true;
            mic.CaptureMouse();
            if (recorder is null) { micDown = Environment.TickCount64; StartVoice(); }
            else micDown = 0;
        };
        mic.PreviewMouseLeftButtonUp += (_, args) =>
        {
            args.Handled = true;
            mic.ReleaseMouseCapture();
            if (recorder is not null && (micDown == 0 || Environment.TickCount64 - micDown > 400)) _ = FinishVoice();
        };
        mic.Click += (_, _) =>
        {
            if (recorder is null) StartVoice();
            else _ = FinishVoice();
        };
        voiceLimit.Tick += (_, _) => { voiceLimit.Stop(); _ = FinishVoice(); };
        inputPanel.Children.Add(input);
        prompt.TextChanged += (_, _) =>
            placeholder.Visibility = prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        answer.Visibility = Visibility.Collapsed;
        answerFrame.Children.Add(answer);

        attachmentRow = Row();
        attachmentRow.Margin = new Thickness(15, 0, 15, 6);
        attachmentLabel = Theme.Label("", 11);
        attachmentLabel.MaxWidth = 300;
        attachmentRow.Children.Add(attachmentLabel);
        attachmentRow.Children.Add(Button("Remove", () => SetAttachment(null)));
        attachmentRow.Visibility = Visibility.Collapsed;
        inputPanel.Children.Add(attachmentRow);

        // The window the errand is about, so "summarize this" or "translate the selection" has a target.
        contextRow = Row();
        contextRow.Margin = new Thickness(15, 0, 15, 6);
        var contextGlyph = Theme.Symbol("\uE7C4", 10, Theme.Muted);
        contextGlyph.Margin = new Thickness(0, 1, 5, 0);
        contextRow.Children.Add(contextGlyph);
        contextLabel = Theme.Label("", 11);
        contextLabel.Foreground = Theme.Muted;
        contextLabel.MaxWidth = 270;
        contextLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        contextRow.Children.Add(contextLabel);
        var ignore = Button("Ignore", () => SetContext(null));
        ignore.ToolTip = "Don’t let Rupee read this window";
        ignore.Margin = new Thickness(6, 0, 0, 0);
        contextRow.Children.Add(ignore);
        contextRow.Visibility = Visibility.Collapsed;
        inputPanel.Children.Add(contextRow);

        status = Theme.Label("", 11);
        status.Foreground = Theme.Muted;
        status.TextWrapping = TextWrapping.Wrap;
        status.Margin = new Thickness(17, 0, 17, 10);
        panel.Children.Add(status);
        setup = Button("", SetupModel);
        setup.HorizontalAlignment = HorizontalAlignment.Left;
        setup.Margin = new Thickness(12, 0, 12, 6);
        setup.Visibility = Visibility.Collapsed;
        panel.Children.Add(setup);
        retry = Button("Retry errand", errands.RetrySetup);
        retry.HorizontalAlignment = HorizontalAlignment.Left;
        retry.Margin = new Thickness(12, 0, 12, 6);
        panel.Children.Add(retry);

        resultPanel = new StackPanel { Margin = new Thickness(16, 0, 16, 8) };
        // The header names the errand that owns this result and pairs its status color with a word and a glyph.
        var resultHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 5), LastChildFill = true };
        resultGlyph = Theme.Symbol("", 11, Theme.Muted);
        resultGlyph.Margin = new Thickness(0, 1, 6, 0);
        resultHeader.Children.Add(resultGlyph);
        resultStatus = Theme.Label("", 12, true);
        resultStatus.Margin = new Thickness(0, 0, 6, 0);
        resultHeader.Children.Add(resultStatus);
        resultTitle = Theme.Label("", 12, true);
        resultTitle.Foreground = Theme.Muted;
        resultHeader.Children.Add(resultTitle);
        resultPanel.Children.Add(resultHeader);
        resultAttachment = Theme.Label("", 11);
        resultAttachment.Foreground = Theme.Muted;
        resultAttachment.Margin = new Thickness(0, -2, 0, 5);
        resultAttachment.Visibility = Visibility.Collapsed;
        resultPanel.Children.Add(resultAttachment);
        result = TextField("Errand result", 0);
        result.IsReadOnly = true;
        result.Background = Brushes.Transparent;
        result.BorderThickness = new Thickness(0);
        result.Padding = new Thickness(0, 1, 0, 1);
        result.FontSize = 14;
        result.TextWrapping = TextWrapping.Wrap;
        result.MaxHeight = 220;
        result.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        resultPanel.Children.Add(result);
        // Done is the primary action and always sits at the right edge; Copy sits beside it.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 7, 0, 0) };
        copy = Button("Copy", CopyResult);
        copy.ToolTip = "Copy this result";
        copy.Margin = new Thickness(0, 0, 4, 0);
        actions.Children.Add(copy);
        done = Button("Done", Acknowledge);
        done.ToolTip = "Acknowledge this errand (Ctrl+Enter)";
        actions.Children.Add(done);
        resultPanel.Children.Add(actions);
        copied.Tick += (_, _) => { copied.Stop(); ShowCopied(false); };
        panel.Children.Add(resultPanel);

        historyPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(16, 0, 16, 10) };
        historyPanel.Children.Add(Theme.Label("Recent errands", 12, true));
        history = List("Recent errands");
        history.SelectionChanged += (_, _) =>
        {
            if (updating || history.SelectedItem is not ListBoxItem { Tag: Guid id }) return;
            selectedRun = id;
            Refresh();
        };
        historyPanel.Children.Add(history);
        panel.Children.Add(historyPanel);

        schedulePanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(16, 0, 16, 10) };
        var controls = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        // Choices map to ErrandCadence after Once: scheduled times first, then events.
        cadence = Choice("Repeat", "Daily", "Weekdays", "Weekly", "When an app opens", "When a drive connects",
            "When a network connects", "When I unlock the PC");
        cadence.Margin = new Thickness(0, 0, 5, 4);
        controls.Children.Add(cadence);
        weekday = Choice("Day of week", Enum.GetNames<DayOfWeek>());
        weekday.SelectedIndex = (int)DateTime.Now.DayOfWeek;
        weekday.Margin = new Thickness(0, 0, 5, 4);
        weekday.Visibility = Visibility.Collapsed;
        controls.Children.Add(weekday);
        time = TextField("Local time, 24-hour HH:mm", 5);
        time.Width = 55;
        time.Text = "08:00";
        time.Margin = new Thickness(0, 0, 5, 4);
        time.ToolTip = "Local time (HH:mm)";
        controls.Children.Add(time);
        target = TextField("Name to match", 80);
        target.Width = 128;
        targetHint = Theme.Label("", 11);
        targetHint.Foreground = Theme.Muted;
        targetHint.Margin = new Thickness(6, 0, 0, 0);
        targetHint.VerticalAlignment = VerticalAlignment.Center;
        targetHint.IsHitTestVisible = false;
        targetField = new Grid { Margin = new Thickness(0, 0, 5, 4), Visibility = Visibility.Collapsed };
        targetField.Children.Add(target);
        targetField.Children.Add(targetHint);
        target.TextChanged += (_, _) => targetHint.Visibility = target.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        controls.Children.Add(targetField);
        cadence.SelectionChanged += (_, _) =>
        {
            int index = cadence.SelectedIndex;
            weekday.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
            time.Visibility = index <= 2 ? Visibility.Visible : Visibility.Collapsed;
            targetField.Visibility = index is >= 3 and <= 5 ? Visibility.Visible : Visibility.Collapsed;
            targetHint.Text = index switch { 3 => "Any app", 4 => "Any drive", _ => "Any network" };
            target.ToolTip = index switch
            {
                3 => "Part of the app’s name, such as Spotify. Leave empty for any app.",
                4 => "A drive letter or label, such as E: or Backup. Leave empty for any drive.",
                _ => "Part of the Wi-Fi or network name. Leave empty for any network."
            };
            AutomationProperties.SetName(target, targetHint.Text);
        };
        var add = Button("Add routine", AddRoutine);
        add.Margin = new Thickness(0, 0, 0, 4);
        controls.Children.Add(add);
        schedulePanel.Children.Add(controls);
        routines = List("Scheduled routines");
        schedulePanel.Children.Add(routines);
        removeRoutine = Button("Remove routine", () =>
        {
            if (routines.SelectedItem is ListBoxItem { Tag: Guid id }) errands.RemoveRoutine(id);
        });
        removeRoutine.HorizontalAlignment = HorizontalAlignment.Left;
        routines.SelectionChanged += (_, _) => removeRoutine.IsEnabled = routines.SelectedItem is not null;
        schedulePanel.Children.Add(removeRoutine);
        panel.Children.Add(schedulePanel);
        menu = Theme.Menu(frame, below: true);
        frame.ContextMenuOpening += (_, _) => FillMenu();
        answerFrame.ContextMenuOpening += (_, _) => FillMenu();
        frame.ContextMenu = prompt.ContextMenu = result.ContextMenu = menu;

        void HandleKey(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.Escape && recorder is not null)
            { args.Handled = true; DiscardVoice(); }
            else if (args.Key == Key.Escape && !cadence.IsDropDownOpen && !weekday.IsDropDownOpen)
            { args.Handled = true; Dismiss(); }
            else if (args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && SelectedRun()?.NeedsAcknowledgement == true)
            { args.Handled = true; Acknowledge(); }
            else if (args.Key == Key.Enter && prompt.IsKeyboardFocusWithin)
            {
                args.Handled = true;
                Submit();
            }
        }
        PreviewKeyDown += HandleKey;
        answerWindow.PreviewKeyDown += HandleKey;
        answerWindow.Closing += (_, args) =>
        {
            if (closingAnswer) return;
            args.Cancel = true;
            Dismiss();
        };
        answerWindow.Closed += (_, _) => answerClosed = true;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            motion.Stop();
            closing = false;
            frame.BeginAnimation(OpacityProperty, null);
            answerFrame.BeginAnimation(OpacityProperty, null);
            if (answerWindow.IsVisible) answerWindow.Hide();
            menu.IsOpen = false;
            historyPanel.Visibility = schedulePanel.Visibility = Visibility.Collapsed;
            DiscardVoice();
            dismissWatch?.Invoke();
            dismissWatch = null;
        };
        Closed += (_, _) =>
        {
            motion.Stop();
            closingAnswer = true;
            if (!answerClosed) answerWindow.Close();
            errands.Changed -= Refresh;
        };
        errands.Changed += Refresh;
    }

    private sealed class AnswerOverlay : Overlay
    {
        internal AnswerOverlay() : base("Rupee answer", false) =>
            SourceInitialized += (_, _) => Native.AllowActivation(Native.Handle(this), true);
    }

    private static void ApplyMaterial(Window surface)
    {
        surface.Background = HwndSource.FromHwnd(Native.Handle(surface)) is { } source && Native.ApplySystemBackdrop(source, 2)
            ? Brushes.Transparent : Theme.PopupSurface;
    }

    internal static Brush StatusBrush(ErrandStatus? value, Brush neutral) => value switch
    {
        ErrandStatus.Running => Theme.Brush("#FFD65A"),
        ErrandStatus.Done => Theme.Brush("#72E89A"),
        ErrandStatus.Failed => Theme.Brush("#FF767B"),
        _ => neutral
    };

    internal void Present(MenuBar target, bool toggle, Guid? selection = null)
    {
        if (toggle && ReferenceEquals(bar, target) && IsVisible && !closing)
        {
            Dismiss();
            return;
        }
        if (selection is not null && IsVisible && !closing && ReferenceEquals(bar, target))
        {
            selectedRun = selection;
            latestRun = errands.Runs.FirstOrDefault()?.Id;
            Refresh();
            Activate();
            prompt.Focus();
            return;
        }
        bool reveal = !IsVisible || closing;
        motion.Stop();
        closing = false;
        bar = target;
        var display = target.Display;
        Width = Math.Min(PanelWidth, display.Dips(display.Bounds.Width) - 16);
        answerWindow.Width = Width;
        if (selection is not null)
        {
            selectedRun = selection;
            latestRun = errands.Runs.FirstOrDefault()?.Id;
        }
        Refresh();
        var barBounds = PopupDismissal.ElementBounds(target);
        anchorRight = display.Bounds.Right - EdgeInsetPixels;
        int belowBar = barBounds?.Bottom ?? display.Bounds.Top + display.Pixels(MenuBar.HeightDip);
        anchorY = belowBar + EdgeInsetPixels;
        new WindowInteropHelper(this).EnsureHandle();
        bool animate = reveal && SystemParameters.ClientAreaAnimation;
        Position(animate ? -7 : 0);
        if (!IsVisible) Show();
        ApplyMaterial(this);
        Position(animate ? -7 : 0);
        PresentAnswer();
        if (animate)
        {
            Theme.Reveal(frame);
            motionStart = Environment.TickCount64;
            motion.Start();
        }
        Activate();
        prompt.Focus();
        dismissWatch?.Invoke();
        var watchComposer = PopupDismissal.Watch(() => PopupDismissal.ElementBounds(composer),
            () => PopupDismissal.ElementBounds(target.RupeeAnchor), () =>
        {
            if (!pickingFile && !menu.IsOpen && !cadence.IsDropDownOpen && !weekday.IsDropDownOpen) Dismiss();
        });
        var watchAnswer = PopupDismissal.Watch(() => PopupDismissal.ElementBounds(answerFrame), () => null, null);
        dismissWatch = () => { watchComposer(); watchAnswer(); };
    }

    private void Position(double offset)
    {
        if (bar is null) return;
        positionOffset = offset;
        PlaceAtRight(this, anchorY + bar.Display.Pixels(offset), bar.Display);
        PositionAnswer();
    }

    private void PositionAnswer()
    {
        if (bar is null || Native.Handle(answerWindow) == 0) return;
        var display = bar.Display;
        int y = anchorY + display.Pixels(ActualHeight + 7 + positionOffset);
        PlaceAtRight(answerWindow, y, display);
    }

    private void PlaceAtRight(Window surface, int y, Native.Display display)
    {
        var handle = Native.Handle(surface);
        int width = surface.IsVisible && Native.GetWindowRect(handle, out var bounds) && bounds.Width > 0
            ? bounds.Width : display.Pixels(surface.Width);
        Native.SetWindowPos(handle, Native.Topmost, anchorRight - width, y,
            0, 0, 0x0001 | 0x0010 | 0x0200);
    }

    private void PresentAnswer()
    {
        if (!IsVisible || answer.Visibility != Visibility.Visible)
        {
            if (answerWindow.IsVisible) answerWindow.Hide();
            return;
        }
        new WindowInteropHelper(answerWindow).EnsureHandle();
        PositionAnswer();
        if (!answerWindow.IsVisible)
        {
            answerWindow.Show();
            ApplyMaterial(answerWindow);
            PositionAnswer();
            Theme.Reveal(answerFrame);
        }
    }

    private void Dismiss()
    {
        if (!IsVisible || closing) return;
        if (!SystemParameters.ClientAreaAnimation) { Hide(); return; }
        closing = true;
        motionStart = Environment.TickCount64;
        frame.BeginAnimation(OpacityProperty,
            new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(110) });
        answerFrame.BeginAnimation(OpacityProperty,
            new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(110) });
        motion.Start();
    }

    private void MoveFrame()
    {
        double progress = Math.Clamp((Environment.TickCount64 - motionStart) / (closing ? 110d : 165d), 0, 1);
        Position(closing ? -6 * progress : -7 * Math.Pow(1 - progress, 3));
        if (progress < 1) return;
        motion.Stop();
        if (closing) Hide();
    }

    internal void ShowDraft(string text)
    {
        prompt.Text = text.Length > Errands.PromptLimit ? text[..Errands.PromptLimit] : text;
        message = text.Length > Errands.PromptLimit ? "Rupee can take up to 2,000 characters." : "The queue is full. Try again when an errand finishes.";
        Refresh();
    }

    internal void DismissFor(MenuBar target)
    {
        if (ReferenceEquals(bar, target)) { Hide(); bar = null; }
    }

    private void Submit()
    {
        if (string.IsNullOrWhiteSpace(prompt.Text)) return;
        message = null;
        voiceSetup = false;
        string? attached = string.Join(" · ", new[] { attachment is null ? null : "Attached: " + attachment.Name, context is null ? null : "Window: " + context.App }.OfType<string>());
        if (attached.Length == 0) attached = null;
        if (errands.Submit(prompt.Text, attachment, context?.Alive == true ? context : null))
        {
            // Remember what the errand ran with, so its result can still show it after the composer clears.
            if (attached is not null && errands.Runs.FirstOrDefault() is { } submitted) runAttachments[submitted.Id] = attached;
            historyPanel.Visibility = schedulePanel.Visibility = Visibility.Collapsed;
            prompt.Clear();
            SetAttachment(null);
        }
        else { message = "The queue is full. Try again when an errand finishes."; Refresh(); }
    }

    private void AddRoutine()
    {
        if (attachment is not null) message = "Remove the attachment before scheduling a routine.";
        else if (string.IsNullOrWhiteSpace(prompt.Text)) message = "Enter instructions for the routine.";
        else if (cadence.SelectedIndex >= 3)
        {
            if (errands.ScheduleTrigger(prompt.Text, (ErrandCadence)(cadence.SelectedIndex + 1), target.Text))
            {
                message = "Routine added. It runs while Midna is running and the PC is unlocked.";
                prompt.Clear();
                target.Clear();
            }
            else message = "Rupee couldn’t add another routine.";
        }
        else if (!TimeOnly.TryParseExact(time.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            message = "Enter the local time as HH:mm.";
        else if (errands.Schedule(prompt.Text, (ErrandCadence)(cadence.SelectedIndex + 1), local, (DayOfWeek)weekday.SelectedIndex))
        {
            message = "Routine scheduled.";
            prompt.Clear();
        }
        else message = "Rupee couldn’t add another routine.";
        Refresh();
    }

    private void ToggleSection(StackPanel section)
    {
        bool open = section.Visibility != Visibility.Visible;
        historyPanel.Visibility = schedulePanel.Visibility = Visibility.Collapsed;
        if (open) section.Visibility = Visibility.Visible;
        if (open && section == historyPanel && selectedRun is null) selectedRun = errands.Runs.FirstOrDefault()?.Id;
        Refresh();
    }

    private void FillMenu()
    {
        menu.Items.Clear();
        void Add(string label, Action action) => Theme.Add(menu, new MenuEntry(label, action));
        if (prompt.SelectionLength > 0) Add("Copy selection", prompt.Copy);
        Add("Paste", prompt.Paste);
        Add("Attach text file…", PickFile);
        Add("Attach clipboard text", AttachClipboard);
        Add("History", () => ToggleSection(historyPanel));
        Add("Schedule", () => ToggleSection(schedulePanel));
        if (SelectedRun() is { Result.Length: > 0 } run)
        {
            Add("Copy result", CopyResult);
            Add("Use prompt", () => { prompt.Text = run.Prompt; prompt.Focus(); prompt.CaretIndex = prompt.Text.Length; });
        }
        if (Directory.Exists(errands.NotesFolder)) Add("Open notes", () => DesktopApps.Launch(errands.NotesFolder));
        if (errands.Busy || errands.Inbox.Any(run => run.Pending)) Add("Stop errands", errands.Stop);
    }

    private void Acknowledge()
    {
        if (SelectedRun() is not { NeedsAcknowledgement: true } run) return;
        selectedRun = null;
        message = null;
        errands.Acknowledge(run.Id);
        prompt.Focus();
    }

    private void SetupModel()
    {
        if (voiceSetup) { _ = InstallVoice(); return; }
        if (errands.Setup == RupeeSetup.Runtime) DesktopApps.Launch("https://ollama.com/download/windows");
        else if (errands.Setup == RupeeSetup.Model) _ = errands.DownloadModel();
    }

    private void Refresh()
    {
        if (!IsVisible && !IsLoaded && bar is null) return;
        var inbox = errands.Inbox.Reverse().ToArray();
        var latest = errands.Runs.FirstOrDefault()?.Id;
        if (latest != latestRun)
        {
            latestRun = latest;
            if (inbox.LastOrDefault()?.Id == latest) selectedRun = latest;
        }
        if (historyPanel.Visibility != Visibility.Visible && !inbox.Any(run => run.Id == selectedRun))
            selectedRun = inbox.LastOrDefault()?.Id;
        if (selectedRun != reportedSelection)
        {
            reportedSelection = selectedRun;
            SelectionChanged?.Invoke();
        }
        var run = SelectedRun();
        string text = message ?? errands.StorageError ?? "";
        bool setupRun = run is { Status: ErrandStatus.Failed, NeedsAcknowledgement: true } && run.Id == latestRun;
        if (text.Length == 0 && (setupRun || run?.Pending != true && errands.Busy)) text = errands.Stage;
        status.Text = text;
        status.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        retry.Visibility = setupRun && errands.CanRetrySetup ? Visibility.Visible : Visibility.Collapsed;
        setup.Visibility = voiceSetup && !errands.Voice.Installing || setupRun && !errands.Busy && errands.Setup != RupeeSetup.None
            ? Visibility.Visible : Visibility.Collapsed;
        string setupText = voiceSetup ? $"Download voice input · {RupeeVoice.DownloadSize}"
            : errands.Setup == RupeeSetup.Runtime ? "Get Ollama for Windows" : "Download local model";
        mic.Visibility = errands.VoiceEnabled || recorder is not null ? Visibility.Visible : Visibility.Collapsed;
        mic.IsEnabled = !transcribing;
        if (setup.Visibility == Visibility.Visible)
        {
            setup.Content = Theme.Label(setupText, 11);
            AutomationProperties.SetName(setup, setupText);
        }
        UpdateResult(run);
        bool showAnswer = resultPanel.Visibility == Visibility.Visible || status.Visibility == Visibility.Visible ||
            setup.Visibility == Visibility.Visible || retry.Visibility == Visibility.Visible ||
            historyPanel.Visibility == Visibility.Visible || schedulePanel.Visibility == Visibility.Visible;
        bool revealAnswer = showAnswer && answer.Visibility != Visibility.Visible && IsVisible;
        answer.Visibility = showAnswer ? Visibility.Visible : Visibility.Collapsed;
        if (revealAnswer) Theme.Reveal(answer);
        PresentAnswer();

        updating = true;
        if (historyPanel.Visibility == Visibility.Visible)
        {
            history.Items.Clear();
            foreach (var entry in errands.Runs)
            {
                var item = ListItem($"{entry.Status}  ·  {Short(entry.Prompt, 64)}", entry.Id);
                history.Items.Add(item);
                if (entry.Id == selectedRun) history.SelectedItem = item;
            }
        }
        if (schedulePanel.Visibility == Visibility.Visible)
        {
            var selected = (routines.SelectedItem as ListBoxItem)?.Tag;
            routines.Items.Clear();
            foreach (var routine in errands.Routines)
            {
                var item = ListItem($"{routine.Describe()}  ·  {Short(routine.Prompt, 54)}", routine.Id);
                routines.Items.Add(item);
                if (Equals(selected, routine.Id)) routines.SelectedItem = item;
            }
            removeRoutine.IsEnabled = routines.SelectedItem is not null;
        }
        updating = false;
    }

    private ErrandRun? SelectedRun() => errands.Runs.FirstOrDefault(run => run.Id == selectedRun);

    private void UpdateResult(ErrandRun? run)
    {
        if (run is null || schedulePanel.Visibility == Visibility.Visible)
        {
            resultPanel.Visibility = Visibility.Collapsed;
            resultState = null;
            return;
        }
        var state = (run.Id, run.Status);
        string text = run.Status switch
        {
            ErrandStatus.Queued => "Queued",
            ErrandStatus.Running => errands.Stage,
            _ => run.Result
        };
        if (run.Status == ErrandStatus.Queued) text = "Waiting for the current errand to finish.";
        resultPanel.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var (glyph, word) = run.Status switch
        {
            ErrandStatus.Queued => ("\uE823", "Queued"),
            ErrandStatus.Running => ("\uE895", "Running"),
            ErrandStatus.Done => ("\uE73E", "Done"),
            ErrandStatus.Failed => ("\uE783", "Failed"),
            _ => ("\uE71A", "Stopped")
        };
        resultGlyph.Text = glyph;
        resultGlyph.Foreground = StatusBrush(run.Status, Theme.Muted);
        resultStatus.Text = word;
        resultStatus.Foreground = Theme.Text;
        resultTitle.Text = "·  " + Short(run.Prompt, 56);
        resultTitle.ToolTip = run.Prompt;
        AutomationProperties.SetName(resultPanel, $"{word}: {run.Prompt}");
        bool hasAttachment = runAttachments.TryGetValue(run.Id, out var attachedName);
        resultAttachment.Text = hasAttachment ? attachedName : "";
        resultAttachment.Visibility = hasAttachment ? Visibility.Visible : Visibility.Collapsed;
        if (result.Text != text) result.Text = text;
        done.Visibility = run.NeedsAcknowledgement ? Visibility.Visible : Visibility.Collapsed;
        copy.Visibility = run.Pending || run.Result.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (resultState?.Id != run.Id) { copied.Stop(); ShowCopied(false); }
        if (resultState != state && IsVisible) Theme.Reveal(resultPanel);
        resultState = state;
    }

    private void PickFile()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Text documents (*.txt;*.md;*.csv;*.log)|*.txt;*.md;*.csv;*.log"
        };
        pickingFile = true;
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            using var reader = new StreamReader(dialog.FileName);
            var sample = new char[Errands.AttachmentLimit + 1];
            int count = reader.ReadBlock(sample, 0, sample.Length);
            SetAttachment(new(System.IO.Path.GetFileName(dialog.FileName), new string(sample, 0, Math.Min(count, Errands.AttachmentLimit))),
                count > Errands.AttachmentLimit);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { message = "Rupee couldn’t read the selected file."; Refresh(); }
        finally { pickingFile = false; }
    }

    private void AttachClipboard()
    {
        try
        {
            string value = Clipboard.GetText();
            if (!string.IsNullOrWhiteSpace(value))
                SetAttachment(new("Clipboard text", value[..Math.Min(value.Length, Errands.AttachmentLimit)]),
                    value.Length > Errands.AttachmentLimit);
            else { message = "The clipboard has no text."; Refresh(); }
        }
        catch (ExternalException) { message = "The clipboard is busy. Try again."; Refresh(); }
    }

    private async void StartVoice()
    {
        if (transcribing || recorder is not null) return;
        if (!errands.Voice.Ready)
        {
            voiceSetup = !errands.Voice.Installing;
            message = errands.Voice.Installing ? "Voice input is still downloading."
                : $"Voice input transcribes your speech on this PC with Whisper. It needs a one-time {RupeeVoice.DownloadSize} download.";
            Refresh();
            return;
        }
        var next = recorder = new VoiceRecorder();
        SetMic(true);
        voiceStart = next.Start();
        try
        {
            await voiceStart;
            voiceLimit.Start();
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            if (recorder == next) { recorder = null; SetMic(false); }
            next.Dispose();
            message = "Midna couldn’t use the microphone. In Windows Settings → Privacy & security → Microphone, let desktop apps use it.";
            Refresh();
        }
    }

    private async Task FinishVoice()
    {
        if (recorder is not { } active) return;
        recorder = null;
        voiceLimit.Stop();
        SetMic(false);
        try { if (voiceStart is { } starting) await starting; }
        catch (Exception) { active.Dispose(); return; } // StartVoice already reported it.
        transcribing = true;
        message = "Transcribing…";
        Refresh();
        using var work = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        voiceWork = work;
        try
        {
            await active.Finish();
            if (DateTime.UtcNow - active.Started < TimeSpan.FromMilliseconds(450))
            {
                message = "Hold the microphone while you talk.";
                return;
            }
            string text = await errands.Voice.Transcribe(active.File, work.Token);
            if (text.Length == 0) { message = "Rupee didn’t hear any speech."; return; }
            int caret = prompt.CaretIndex;
            string before = prompt.Text[..caret], after = prompt.Text[caret..];
            string insert = (before.Length > 0 && !char.IsWhiteSpace(before[^1]) ? " " : "") + text +
                (after.Length > 0 && !char.IsWhiteSpace(after[0]) ? " " : "");
            prompt.Text = (before + insert + after) is { Length: > Errands.PromptLimit } joined ? joined[..Errands.PromptLimit] : before + insert + after;
            prompt.CaretIndex = Math.Min(prompt.Text.Length, caret + insert.Length);
            message = null;
            prompt.Focus();
        }
        catch (OperationCanceledException) { message = "Transcription stopped."; }
        catch (RupeeException error) { message = error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or COMException)
        {
            Trace.WriteLine(error);
            message = "Midna couldn’t transcribe the recording.";
        }
        finally
        {
            transcribing = false;
            if (voiceWork == work) voiceWork = null;
            active.Dispose();
            Refresh();
        }
    }

    private void DiscardVoice()
    {
        if (recorder is not { } active) return;
        recorder = null;
        voiceLimit.Stop();
        SetMic(false);
        var starting = voiceStart;
        _ = Task.Run(async () =>
        {
            try { if (starting is not null) await starting; await active.Finish(); }
            catch (Exception error) { Trace.WriteLine(error); }
            finally { active.Dispose(); }
        });
    }

    private async Task InstallVoice()
    {
        if (errands.Voice.Installing) return;
        using var work = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        voiceWork = work;
        voiceSetup = false;
        message = "Downloading voice input…";
        Refresh();
        try
        {
            await errands.Voice.Install(stage => Dispatcher.BeginInvoke(() =>
            {
                if (errands.Voice.Installing) { message = stage; Refresh(); }
            }), work.Token);
            message = "Voice input is ready. Hold the microphone and talk.";
        }
        catch (OperationCanceledException) { message = "The voice input download stopped."; voiceSetup = true; }
        catch (RupeeException error) { message = error.Message; voiceSetup = true; }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Trace.WriteLine(error);
            message = "Midna couldn’t download voice input. Check the connection and try again.";
            voiceSetup = true;
        }
        finally
        {
            if (voiceWork == work) voiceWork = null;
            Refresh();
        }
    }

    private void SetMic(bool recording)
    {
        micGlyph.Text = recording ? "\uE71A" : "\uE720";
        micGlyph.Foreground = recording ? StatusBrush(ErrandStatus.Failed, Theme.Text) : Theme.Muted;
        AutomationProperties.SetName(mic, recording ? "Stop recording" : "Voice input");
        placeholder.Text = recording ? "Listening… release or click to finish" : "Type an errand";
        if (recording) { voiceSetup = false; message = null; Refresh(); }
    }

    /// <summary>Offers Rupee the window that was in front when the composer opened; null hides the chip.</summary>
    internal void SetContext(ErrandContext? value)
    {
        context = value;
        contextRow.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        contextLabel.Text = value is null ? "" : value.Label;
        contextRow.ToolTip = value is null ? null : $"Rupee can read the title, selected text and visible text of {value.App} for this errand.";
    }

    private void SetAttachment(ErrandAttachment? value, bool clipped = false)
    {
        attachment = value;
        attachmentRow.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        attachmentLabel.Text = value is null ? "" : value.Name + (clipped ? $" · first {Errands.AttachmentLimit:N0} characters" : "");
        if (value is not null) { message = null; prompt.Focus(); }
        Refresh();
    }

    private void CopyResult()
    {
        try
        {
            if (result.Text.Length == 0) return;
            Clipboard.SetText(result.Text);
            // Local feedback on the button itself; it reverts on its own.
            ShowCopied(true);
            copied.Stop();
            copied.Start();
        }
        catch (ExternalException) { message = "The clipboard is busy. Try again."; Refresh(); }
    }

    private void ShowCopied(bool value)
    {
        if (value)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var check = Theme.Symbol("\uE73E", 10, StatusBrush(ErrandStatus.Done, Theme.Text));
            check.Margin = new Thickness(0, 1, 4, 0);
            content.Children.Add(check);
            content.Children.Add(Theme.Label("Copied", 11));
            copy.Content = content;
        }
        else copy.Content = Theme.Label("Copy", 11);
        AutomationProperties.SetName(copy, value ? "Copied" : "Copy");
    }

    private static string Short(string value, int length) => value.Length <= length ? value : value[..length] + "…";
    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };

    private static TextBox TextField(string name, int maxLength)
    {
        var field = new TextBox
        {
            FontSize = 13, Padding = new Thickness(5, 4, 5, 4), Foreground = Theme.Text, CaretBrush = Theme.Text,
            Background = Theme.PopupItem, BorderBrush = Theme.PopupStroke, MaxLength = maxLength
        };
        AutomationProperties.SetName(field, name);
        return field;
    }

    private static ComboBox Choice(string name, params string[] choices)
    {
        var choice = new ComboBox { ItemsSource = choices, SelectedIndex = 0, Margin = new Thickness(0, 0, 5, 0) };
        AutomationProperties.SetName(choice, name);
        return choice;
    }

    private static ListBox List(string name)
    {
        var list = new ListBox { MaxHeight = 112, Background = Theme.PopupSurface, BorderBrush = Theme.PopupStroke, Foreground = Theme.Text };
        AutomationProperties.SetName(list, name);
        return list;
    }

    private static ListBoxItem ListItem(string label, Guid id) => new() { Content = Theme.Label(label, 11), Tag = id };

    private static Button Button(string label, Action action)
    {
        var button = Theme.Button(Theme.Label(label, 11), label);
        button.Click += (_, _) => action();
        return button;
    }
}
