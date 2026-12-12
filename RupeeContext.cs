using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Midna;

/// <summary>The window the user was in when they started an errand, so Rupee can act on "this".</summary>
internal sealed record ErrandContext(nint Window, uint Process, uint Thread, string App, string Title)
{
    internal static ErrandContext? From(DesktopWindow? window) =>
        window is null || !Native.IsWindow(window.Handle) || AppMenus.IsMidnaSettings(window) ? null
            : new(window.Handle, window.OwnerProcess, window.OwnerThread, window.Name, window.Title);

    /// <summary>The handle still names the same window, not a recycled one.</summary>
    internal bool Alive => Native.IsWindow(Window) && (Thread == 0 ||
        Native.GetWindowThreadProcessId(Window, out uint process) == Thread && process == Process);

    internal string Label => Title.Length == 0 || Title == App ? App : $"{App} · {(Title.Length > 40 ? Title[..40] + "…" : Title)}";
}

/// <summary>Reads text from another app's window through UI Automation. Password fields are never read.</summary>
internal static class ScreenText
{
    internal const int Limit = 3000;
    private const int MaxElements = 600;
    private static readonly Condition TextElements = new AndCondition(
        new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true),
        new PropertyCondition(AutomationElement.IsPasswordProperty, false));
    private static readonly Condition VisibleLabels = new AndCondition(
        new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
        new PropertyCondition(AutomationElement.IsPasswordProperty, false),
        new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Header),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.HeaderItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)));

    /// <summary>The text selected in the window, or null when nothing is selected or it can't be read.</summary>
    internal static string? Selection(ErrandContext context, CancellationToken token)
    {
        try
        {
            foreach (var element in TextControls(context.Window, token))
            {
                token.ThrowIfCancellationRequested();
                if (element.GetCurrentPattern(TextPattern.Pattern) is not TextPattern pattern) continue;
                var text = string.Join("\n", pattern.GetSelection().Select(range => range.GetText(Limit + 1))
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                if (text.Trim().Length > 0) return text;
            }
        }
        catch (Exception error) when (IsAutomationError(error)) { Trace.WriteLine(error); }
        return null;
    }

    /// <summary>The text currently visible in the window: its documents first, otherwise its labels and fields.</summary>
    internal static string? Visible(ErrandContext context, CancellationToken token)
    {
        try
        {
            var documents = new StringBuilder();
            foreach (var element in TextControls(context.Window, token))
            {
                token.ThrowIfCancellationRequested();
                if (element.GetCurrentPattern(TextPattern.Pattern) is not TextPattern pattern) continue;
                TextPatternRange[] ranges;
                try { ranges = pattern.GetVisibleRanges(); }
                catch (Exception error) when (IsAutomationError(error)) { ranges = [pattern.DocumentRange]; }
                foreach (var range in ranges)
                {
                    Append(documents, range.GetText(Limit + 1));
                    if (documents.Length > Limit) return documents.ToString();
                }
            }
            if (documents.ToString().Trim().Length >= 40) return documents.ToString();

            var labels = new StringBuilder(documents.ToString());
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var root = AutomationElement.FromHandle(context.Window);
            var found = root.FindAll(TreeScope.Descendants, VisibleLabels);
            int count = 0;
            foreach (AutomationElement element in found)
            {
                token.ThrowIfCancellationRequested();
                if (++count > MaxElements || labels.Length > Limit) break;
                string value = element.Current.Name;
                if (element.Current.ControlType == ControlType.Edit &&
                    element.TryGetCurrentPattern(ValuePattern.Pattern, out var valuePattern))
                    value = ((ValuePattern)valuePattern).Current.Value;
                value = value.Trim();
                if (value.Length > 0 && seen.Add(value)) Append(labels, value);
            }
            string result = labels.ToString().Trim();
            return result.Length == 0 ? null : result;
        }
        catch (Exception error) when (IsAutomationError(error)) { Trace.WriteLine(error); }
        return null;
    }

    /// <summary>Elements with text patterns, focused ones first, then documents.</summary>
    private static IEnumerable<AutomationElement> TextControls(nint window, CancellationToken token)
    {
        var root = AutomationElement.FromHandle(window);
        var candidates = new List<AutomationElement>();
        if (root.TryGetCurrentPattern(TextPattern.Pattern, out _)) candidates.Add(root);
        token.ThrowIfCancellationRequested();
        foreach (AutomationElement element in root.FindAll(TreeScope.Descendants, TextElements))
        {
            candidates.Add(element);
            if (candidates.Count >= 40) break;
        }
        return candidates.OrderByDescending(Focused).ThenByDescending(element => Is(element, ControlType.Document));

        static bool Focused(AutomationElement element)
        {
            try { return element.Current.HasKeyboardFocus; }
            catch (Exception error) when (IsAutomationError(error)) { return false; }
        }
        static bool Is(AutomationElement element, ControlType type)
        {
            try { return element.Current.ControlType == type; }
            catch (Exception error) when (IsAutomationError(error)) { return false; }
        }
    }

    private static void Append(StringBuilder text, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (text.Length > 0) text.Append('\n');
        text.Append(value.Trim());
    }

    private static bool IsAutomationError(Exception error) => error is ElementNotAvailableException or ElementNotEnabledException
        or InvalidOperationException or ArgumentException or COMException or TimeoutException or NotSupportedException;
}
