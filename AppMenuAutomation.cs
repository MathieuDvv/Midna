using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Rect = System.Windows.Rect;

namespace Midna;

internal static class AppMenuAutomation
{
    [ThreadStatic] internal static nint SearchWindow;
    private static readonly object PopupLock = new();
    private static readonly Condition PopupTypes = new OrCondition(
        TypeIs(ControlType.Menu), TypeIs(ControlType.Window), TypeIs(ControlType.Pane));
    private static readonly Condition VisibleMenus = new AndCondition(TypeIs(ControlType.Menu),
        new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
    private static readonly CacheRequest Snapshot = CreateSnapshot();

    internal static IReadOnlyList<MenuEntry> Read(DesktopWindow window, CancellationToken cancellation)
    {
        try
        {
            using var cache = Snapshot.Activate();
            var root = AutomationElement.FromHandle(window.Handle);
            var bounds = root.Cached.BoundingRectangle;
            double titleHeight = 54 * Math.Max(96u, Native.GetDpiForWindow(window.Handle)) / 96.0;
            var pending = new Queue<(AutomationElement Element, int Depth, bool Caption, bool Embedded)>();
            pending.Enqueue((root, 0, false, false));
            var timer = Stopwatch.StartNew();
            IReadOnlyList<MenuEntry> best = [];
            int bestScore = 0, visited = 0;
            MenuEntry? launcher = null, toolbar = null;

            while (pending.TryDequeue(out var branch) && !cancellation.IsCancellationRequested &&
                visited < 700 && timer.ElapsedMilliseconds < 1100)
            {
                try
                {
                    var parent = branch.Element.Cached;
                    var children = Children(branch.Element);
                    var siblingMenus = new List<AutomationElement>();
                    foreach (var child in children)
                    {
                        if (++visited > 700 || cancellation.IsCancellationRequested || timer.ElapsedMilliseconds >= 1100) break;
                        try
                        {
                            var info = child.Cached;
                            var type = info.ControlType;
                            bool caption = branch.Caption || type == ControlType.TitleBar;
                            bool embedded = branch.Embedded || type == ControlType.Document;
                            bool header = InHeader(bounds, info.BoundingRectangle, embedded ? titleHeight : null);
                            if (type == ControlType.MenuBar || !embedded && IsMenuBar(info))
                            {
                                if (!IsSystem(info) && (!embedded || header && !info.IsOffscreen))
                                    Consider(Nodes(child, allowButtons: true), 40);
                                continue;
                            }

                            if (header && !embedded)
                            {
                                // WPF's in-window Menu uses the Menu role and the same class name.
                                if (type == ControlType.Menu && info.ClassName == "Menu")
                                    Consider(Nodes(child, allowButtons: false), 30);
                                if (type == ControlType.MenuItem && !IsSystem(info)) siblingMenus.Add(child);
                                if (launcher is null && info.IsEnabled && IsMenuLauncher(info))
                                    launcher = Entry(child, (token, invoke) => UsePopup(window.Handle, root, child, token, invoke), submenu: true);
                                if (!caption && toolbar is null && IsToolbar(info))
                                {
                                    var commands = Entries(Nodes(child, allowButtons: true), window.Handle, root);
                                    if (commands.Count(entry => entry.Enabled && entry != MenuEntry.Separator) >= 2)
                                        toolbar = new MenuEntry(string.IsNullOrWhiteSpace(info.Name) ? "Tools" : info.Name.Trim(), Children: commands);
                                }
                            }

                            // Embedded app chrome can live inside a web document. Only follow its title-bar region.
                            bool descend = embedded
                                ? type == ControlType.Document ? !branch.Embedded && header : IsWrapper(type) && (header || info.BoundingRectangle.IsEmpty)
                                : IsBranch(type) && (header || info.BoundingRectangle.IsEmpty || parent.ControlType == ControlType.TitleBar);
                            if (branch.Depth < 20 && descend) pending.Enqueue((child, branch.Depth + 1, caption, embedded));
                        }
                        catch (Exception error) when (AppMenus.Unavailable(error)) { }
                    }
                    if (siblingMenus.Count >= 2) Consider(siblingMenus, 0);
                }
                catch (Exception error) when (AppMenus.Unavailable(error)) { }
            }

            if (best.Any(AppMenus.IsAppCommand)) return best;
            var fallback = launcher is not null ? launcher with { Label = "Menu" } : toolbar;
            if (fallback is null) return best;
            return best.Concat([fallback]).Concat(AppMenus.Shortcuts(window))
                .DistinctBy(entry => entry.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();

            void Consider(IEnumerable<AutomationElement> nodes, int score)
            {
                var entries = Entries(nodes, window.Handle, root);
                var useful = entries.Count(AppMenus.IsAppCommand);
                if (entries.Count == 0) return;
                score = useful == 0 ? 1 : score + useful * 10;
                if (score <= bestScore) return;
                best = entries;
                bestScore = score;
            }
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { return []; }
    }

    private static bool InHeader(Rect window, Rect control, double? height) =>
        !window.IsEmpty && !control.IsEmpty && control.Width > 0 && control.Height > 0 &&
        control.Top >= window.Top - 8 && control.Top <= window.Top + (height ?? Math.Min(260, Math.Max(100, window.Height * .3))) &&
        control.Right > window.Left && control.Left < window.Right;

    private static bool IsBranch(ControlType type) => type == ControlType.Window || type == ControlType.TitleBar ||
        type == ControlType.ToolBar || type == ControlType.Tab || type == ControlType.TabItem || IsWrapper(type);

    private static bool IsWrapper(ControlType type) =>
        type == ControlType.Pane || type == ControlType.Group || type == ControlType.Custom;

    private static Condition TypeIs(ControlType type) => new PropertyCondition(AutomationElement.ControlTypeProperty, type);

    private static CacheRequest CreateSnapshot()
    {
        var request = new CacheRequest { TreeFilter = Automation.RawViewCondition };
        foreach (var property in new[]
        {
            AutomationElement.ControlTypeProperty, AutomationElement.NameProperty, AutomationElement.AutomationIdProperty,
            AutomationElement.ClassNameProperty, AutomationElement.BoundingRectangleProperty, AutomationElement.IsOffscreenProperty,
            AutomationElement.IsEnabledProperty, AutomationElement.AcceleratorKeyProperty, AutomationElement.ProcessIdProperty,
            AutomationElement.IsExpandCollapsePatternAvailableProperty, AutomationElement.IsInvokePatternAvailableProperty,
            AutomationElement.IsTogglePatternAvailableProperty, AutomationElement.IsSelectionItemPatternAvailableProperty,
            ExpandCollapsePattern.ExpandCollapseStateProperty
        }) request.Add(property);
        return request;
    }

    private static IEnumerable<AutomationElement> Children(AutomationElement parent, Condition? condition = null) =>
        parent.FindAll(TreeScope.Children, condition ?? Condition.TrueCondition).Cast<AutomationElement>();

    private static bool IsMenuBar(AutomationElement.AutomationElementInformation info) =>
        info.ClassName.EndsWith("MenuBar", StringComparison.OrdinalIgnoreCase) ||
        info.AutomationId.Equals("MenuBar", StringComparison.OrdinalIgnoreCase);

    private static bool IsToolbar(AutomationElement.AutomationElementInformation info) =>
        info.ControlType == ControlType.ToolBar || info.ClassName.EndsWith("CommandBar", StringComparison.OrdinalIgnoreCase) ||
        info.AutomationId.Equals("CommandBar", StringComparison.OrdinalIgnoreCase);

    private static bool IsSystem(AutomationElement.AutomationElementInformation info) =>
        info.AutomationId.StartsWith("SystemMenu", StringComparison.OrdinalIgnoreCase);

    private static bool IsMenuLauncher(AutomationElement.AutomationElementInformation info)
    {
        if (info.IsOffscreen || IsSystem(info) ||
            (info.ControlType != ControlType.Button && info.ControlType != ControlType.SplitButton && info.ControlType != ControlType.MenuItem))
            return false;
        var name = info.Name.Trim().ToLowerInvariant();
        var id = info.AutomationId.ToLowerInvariant();
        return name is "menu" or "app menu" or "application menu" or "open application menu" or "settings and more" or
            "menu de l’application" or "ouvrir le menu de l’application" or "paramètres et plus" ||
            name.StartsWith("customize and control ", StringComparison.Ordinal) ||
            name.StartsWith("personnaliser et contrôler ", StringComparison.Ordinal) ||
            id is "appmenubutton" or "appmenu-button" or "applicationmenubutton";
    }

    private static bool Has(AutomationElement node, AutomationProperty property) => node.GetCachedPropertyValue(property) is true;

    // Skip layout wrappers while retaining the order and boundaries of actual commands.
    private static IEnumerable<AutomationElement> Nodes(AutomationElement parent, bool allowButtons, int depth = 0)
    {
        if (depth >= 4) yield break;
        foreach (var node in Children(parent).Take(80))
        {
            var info = node.Cached;
            var type = info.ControlType;
            if (type == ControlType.MenuItem || type == ControlType.Separator ||
                type == ControlType.Menu && Has(node, AutomationElement.IsExpandCollapsePatternAvailableProperty) ||
                allowButtons && (type == ControlType.Button || type == ControlType.SplitButton || type == ControlType.CheckBox ||
                    type == ControlType.RadioButton || type == ControlType.Hyperlink))
                yield return node;
            else if (type == ControlType.Menu || IsWrapper(type))
                foreach (var child in Nodes(node, allowButtons, depth + 1)) yield return child;
        }
    }

    private static IReadOnlyList<MenuEntry> Entries(IEnumerable<AutomationElement> nodes, nint window, AutomationElement root)
    {
        var entries = new List<MenuEntry>();
        foreach (var node in nodes.Take(60))
        {
            try { AddEntry(entries, node, () => Entry(node, (token, invoke) => UsePopup(window, root, node, token, invoke))); }
            catch (Exception error) when (AppMenus.Unavailable(error)) { }
        }
        return Trim(entries);
    }

    private static MenuEntry? Entry(AutomationElement node, PopupAction use, bool submenu = false)
    {
        var info = node.Cached;
        var (label, shortcut) = MenuAppearance.Text(info.Name, info.AcceleratorKey);
        if (label.Length == 0 || info.IsOffscreen || IsSystem(info)) return null;
        bool expands = Has(node, AutomationElement.IsExpandCollapsePatternAvailableProperty) &&
            node.GetCachedPropertyValue(ExpandCollapsePattern.ExpandCollapseStateProperty) is not ExpandCollapseState.LeafNode;
        bool invokes = Has(node, AutomationElement.IsInvokePatternAvailableProperty);
        if (expands || (submenu && invokes))
            return new MenuEntry(label, Enabled: info.IsEnabled, Shortcut: shortcut, Loader: new MenuLoader(token => use(token, false)));
        if (!invokes && !Has(node, AutomationElement.IsTogglePatternAvailableProperty) &&
            !Has(node, AutomationElement.IsSelectionItemPatternAvailableProperty)) return null;
        return new MenuEntry(label, () => AppMenus.RunAutomation(() => use(CancellationToken.None, true)),
            Enabled: info.IsEnabled, Shortcut: shortcut);
    }

    private delegate IReadOnlyList<MenuEntry> PopupAction(CancellationToken cancellation, bool invoke);

    private static void AddEntry(List<MenuEntry> entries, AutomationElement node, Func<MenuEntry?> read)
    {
        if (node.Cached.IsOffscreen) return;
        if (node.Cached.ControlType == ControlType.Separator)
        {
            if (entries.Count > 0 && entries[^1] != MenuEntry.Separator) entries.Add(MenuEntry.Separator);
        }
        else if (read() is { } entry) entries.Add(entry);
    }

    private static IReadOnlyList<MenuEntry> Trim(List<MenuEntry> entries)
    {
        if (entries.Count > 0 && entries[^1] == MenuEntry.Separator) entries.RemoveAt(entries.Count - 1);
        return entries;
    }

    // Menu elements may be destroyed when their popup closes. Reopen the same path before using a child.
    private readonly record struct MenuItemKey(string Id, string Name, ControlType Type, int Occurrence);
    private readonly record struct OpenMenu(AutomationElement Source, ExpandCollapsePattern? Expand, AutomationElement? VisiblePopup);

    private static IReadOnlyList<MenuEntry> UsePopup(nint window, AutomationElement root, AutomationElement source,
        CancellationToken cancellation, bool invoke, MenuItemKey[]? path = null, AutomationElement? retained = null)
    {
        lock (PopupLock)
        {
            if (cancellation.IsCancellationRequested || !OwnForeground(window)) return [];
            var opened = new List<OpenMenu>();
            try
            {
                using var cache = Snapshot.Activate();
                if (invoke && !WindowOwnsForeground(window, Native.GetForegroundWindow()))
                {
                    Native.Activate(window);
                    if (!WindowOwnsForeground(window, Native.GetForegroundWindow())) return [];
                }
                if (invoke && retained is not null && TryInvokeRetained(retained)) return [];

                path ??= [];
                AutomationElement current = source;
                foreach (var key in path)
                {
                    var items = Open(window, root, current, opened, cancellation);
                    var target = Keyed(items).FirstOrDefault(item => item.Key == key).Node;
                    if (target is null) return [];
                    current = target;
                }

                if (cancellation.IsCancellationRequested || !OwnForeground(window)) return [];
                if (invoke)
                {
                    if (current.Current.IsEnabled) TryInvoke(current);
                    return [];
                }

                var entries = new List<MenuEntry>();
                foreach (var (node, key) in Keyed(Open(window, root, current, opened, cancellation)))
                    AddEntry(entries, node, () => Entry(node, (token, execute) =>
                        UsePopup(window, root, source, token, execute, [.. path, key], node)));
                return Trim(entries);
            }
            catch (Exception error) when (AppMenus.Unavailable(error)) { return []; }
            finally
            {
                for (int i = opened.Count - 1; i >= 0; i--)
                {
                    var menu = opened[i];
                    try
                    {
                        if (menu.Expand is { } expand && expand.Current.ExpandCollapseState is
                            ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded) expand.Collapse();
                        else if (menu.Expand is null && menu.VisiblePopup is { } popup &&
                            WindowOwnsForeground(window, Native.GetForegroundWindow()) && !popup.Current.IsOffscreen)
                            Native.Shortcut(0x1B);
                    }
                    catch (Exception error) when (AppMenus.Unavailable(error)) { }
                }
            }
        }
    }

    private static bool OwnForeground(nint window)
    {
        var foreground = Native.GetForegroundWindow();
        if (!Native.IsWindow(window)) return false;
        if (WindowOwnsForeground(window, foreground) || SearchWindow != 0 && foreground == SearchWindow) return true;
        Native.GetWindowThreadProcessId(foreground, out uint process);
        return process == Environment.ProcessId;
    }

    private static bool WindowOwnsForeground(nint window, nint foreground)
    {
        const uint owner = 4; // GW_OWNER
        for (int depth = 0; foreground != 0 && depth < 8; depth++)
        {
            if (foreground == window) return true;
            foreground = Native.GetWindow(foreground, owner);
        }
        return false;
    }

    private static IEnumerable<(AutomationElement Node, MenuItemKey Key)> Keyed(IEnumerable<AutomationElement> nodes)
    {
        var occurrences = new Dictionary<(string, string, ControlType), int>();
        foreach (var node in nodes.Take(80))
        {
            var info = node.Cached;
            if (info.IsOffscreen) continue;
            var identity = (info.AutomationId, info.Name, info.ControlType);
            occurrences.TryGetValue(identity, out int occurrence);
            occurrences[identity] = occurrence + 1;
            yield return (node, new MenuItemKey(identity.AutomationId, identity.Name, identity.ControlType, occurrence));
        }
    }

    private static AutomationElement[] Open(nint window, AutomationElement root, AutomationElement source, List<OpenMenu> opened,
        CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested || !OwnForeground(window) || !source.Current.IsEnabled) return [];
        var direct = Nodes(source, allowButtons: true).Where(node => !node.Cached.IsOffscreen).ToArray();
        if (direct.Length > 0) return direct;

        var ancestors = Ancestors(root, source);
        var document = ancestors.FirstOrDefault(node => node.Cached.ControlType == ControlType.Document);
        var before = Popups(root, source, ancestors, document).ToHashSet();
        var expand = source.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern) ? (ExpandCollapsePattern)pattern : null;
        bool alreadyExpanded = false;
        if (expand is not null && expand.Current.ExpandCollapseState != ExpandCollapseState.LeafNode)
        {
            alreadyExpanded = expand.Current.ExpandCollapseState != ExpandCollapseState.Collapsed;
            if (!alreadyExpanded)
            {
                opened.Add(new OpenMenu(source, expand, null));
                expand.Expand();
            }
        }
        else if (source.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        {
            ((InvokePattern)invoke).Invoke();
            opened.Add(new OpenMenu(source, null, null));
        }
        else return [];

        for (int attempt = 0; attempt < 9; attempt++)
        {
            if (cancellation.IsCancellationRequested || (attempt > 0 && cancellation.WaitHandle.WaitOne(40)) ||
                !OwnForeground(window)) break;
            direct = Nodes(source, allowButtons: true).Where(node => !node.Cached.IsOffscreen).ToArray();
            AutomationElement? visiblePopup = direct.FirstOrDefault();
            if (direct.Length == 0)
                foreach (var popup in Popups(root, source, ancestors, document)
                    .Where(popup => !before.Contains(popup) || alreadyExpanded && NearSource(source, popup)))
                {
                    direct = Nodes(popup, allowButtons: true).Where(node => !node.Cached.IsOffscreen).ToArray();
                    if (direct.Length == 0) continue;
                    visiblePopup = popup;
                    break;
                }
            if (direct.Length == 0) continue;
            if (opened.Count > 0 && opened[^1].Source == source)
                opened[^1] = opened[^1] with { VisiblePopup = visiblePopup };
            return direct;
        }
        return [];
    }

    private static IReadOnlyList<AutomationElement> Ancestors(AutomationElement root, AutomationElement source)
    {
        var parents = new List<AutomationElement>();
        var current = source;
        for (int depth = 0; depth < 20; depth++)
        {
            var parent = TreeWalker.RawViewWalker.GetParent(current, Snapshot);
            if (parent is null || parent == root || parent == AutomationElement.RootElement) break;
            parents.Add(parent);
            if (parent.Cached.ControlType == ControlType.Document) break;
            current = parent;
        }
        return parents;
    }

    private static bool NearSource(AutomationElement source, AutomationElement popup)
    {
        var bounds = popup.Cached.BoundingRectangle;
        if (bounds.IsEmpty) return false;
        bounds.Inflate(36, 36);
        return bounds.IntersectsWith(source.Cached.BoundingRectangle);
    }

    private static IEnumerable<AutomationElement> Popups(AutomationElement root, AutomationElement source,
        IReadOnlyList<AutomationElement> ancestors, AutomationElement? document)
    {
        var process = new PropertyCondition(AutomationElement.ProcessIdProperty, source.Cached.ProcessId);
        var desktopCondition = new AndCondition(PopupTypes, process);
        // Some frameworks mount a flyout next to its anchor, while others create a separate popup HWND.
        var local = ancestors.Take(4).Prepend(root)
            .SelectMany(parent => Children(parent, PopupTypes).Take(24)).Where(node => node != source);
        IEnumerable<AutomationElement> desktop = Children(AutomationElement.RootElement, desktopCondition).Where(node => node != root);
        if (document is not null)
        {
            // Web renderers can mount a menu in a separate branch of the same UIA document.
            foreach (AutomationElement popup in document.FindAll(TreeScope.Descendants, VisibleMenus))
                if (NearSource(source, popup)) yield return popup;
        }
        foreach (var node in local.Concat(desktop.Take(20)))
        {
            if (node.Cached.IsOffscreen) continue;
            if (node.Cached.ControlType == ControlType.Menu) yield return node;
            else
            {
                foreach (var child in Children(node, TypeIs(ControlType.Menu)).Take(10))
                    if (!child.Cached.IsOffscreen) yield return child;
            }
        }
    }

    private static bool TryInvokeRetained(AutomationElement node)
    {
        try
        {
            var current = node.Current;
            var original = node.Cached;
            if (current.Name != original.Name || current.AutomationId != original.AutomationId ||
                current.ControlType != original.ControlType) return false;
            var parent = TreeWalker.RawViewWalker.GetParent(node);
            if (parent is null || parent == AutomationElement.RootElement) return false;
            return !current.IsEnabled || TryInvoke(node);
        }
        catch (Exception error) when (AppMenus.Unavailable(error)) { return false; }
    }

    internal static bool TryInvoke(AutomationElement node)
    {
        if (node.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) ((InvokePattern)invoke).Invoke();
        else if (node.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle)) ((TogglePattern)toggle).Toggle();
        else if (node.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select)) ((SelectionItemPattern)select).Select();
        else return false;
        return true;
    }
}
