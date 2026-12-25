using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Midna;

internal sealed record DesktopNotification(uint Id, string AppId, string App, string Title, string Body, DateTimeOffset Time);

/// <summary>
/// The notifications Windows keeps. Windows announces new ones only to packaged apps, so this looks for them every few seconds.
/// Their content stays in memory. Use it on the UI thread.
/// </summary>
internal sealed class NotificationFeed : IDisposable
{
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    private readonly Func<string, (string? Name, ImageSource? Icon)> resolveApp;
    private readonly Dictionary<string, (string? Name, ImageSource? Icon)> resolved = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<uint>? seen;
    private bool reading, disposed;

    internal NotificationFeed(Func<string, (string? Name, ImageSource? Icon)> resolveApp)
    {
        this.resolveApp = resolveApp;
        timer.Tick += (_, _) => _ = Refresh();
        timer.Start();
        _ = Refresh();
    }

    /// <summary>Newest first.</summary>
    internal IReadOnlyList<DesktopNotification> Items { get; private set; } = [];
    /// <summary>False when Windows does not let Midna read notifications.</summary>
    internal bool Allowed { get; private set; } = true;
    internal bool Unread => seen is not null && Items.Any(item => !seen.Contains(item.Id));
    internal event Action? Changed;

    internal bool Paused { set { if (timer.IsEnabled == value) timer.IsEnabled = !value; } }

    internal void MarkSeen()
    {
        bool before = Unread;
        seen = Items.Select(item => item.Id).ToHashSet();
        if (before) Changed?.Invoke();
    }

    internal async Task Refresh()
    {
        if (reading || disposed) return;
        reading = true;
        try
        {
            var found = await Task.Run(Read);
            if (disposed) return;
            bool allowed = found is not null;
            var items = found ?? [];
            if (allowed == Allowed && seen is not null && items.SequenceEqual(Items)) return;
            Allowed = allowed;
            Items = items;
            // What was already there when Midna started is not news.
            seen ??= items.Select(item => item.Id).ToHashSet();
            Changed?.Invoke();
        }
        finally { reading = false; }
    }

    internal async Task Remove(IReadOnlyCollection<uint> ids)
    {
        Items = Items.Where(item => !ids.Contains(item.Id)).ToArray();
        Changed?.Invoke();
        await Task.Run(() =>
        {
            foreach (uint id in ids)
            {
                try { UserNotificationListener.Current.RemoveNotification(id); }
                catch (Exception error) when (Expected(error)) { } // It went away by itself.
            }
        });
        await Refresh();
    }

    internal static async Task RequestAccess()
    {
        try { if (await UserNotificationListener.Current.RequestAccessAsync() == UserNotificationListenerAccessStatus.Allowed) return; }
        catch (Exception error) when (Expected(error)) { }
        DesktopApps.Launch("ms-settings:privacy-notifications");
    }

    internal (string Name, ImageSource? Icon) App(DesktopNotification item)
    {
        if (!resolved.TryGetValue(item.AppId, out var app)) resolved[item.AppId] = app = resolveApp(item.AppId);
        return (item.App.Length > 0 ? item.App : app.Name ?? "Windows", app.Icon);
    }

    private static async Task<DesktopNotification[]?> Read()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return null;
            return (await listener.GetNotificationsAsync(NotificationKinds.Toast)).Select(Describe).OfType<DesktopNotification>()
                .OrderByDescending(item => item.Time).ToArray();
        }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    private static DesktopNotification? Describe(UserNotification source)
    {
        string id = "", name = "";
        try { (id, name) = (source.AppInfo.AppUserModelId ?? "", source.AppInfo.DisplayInfo.DisplayName ?? ""); }
        catch (Exception error) when (Expected(error)) { } // The app was uninstalled, or never registered a name.
        try
        {
            var lines = source.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements()
                .Select(line => line.Text?.Trim() ?? "").Where(line => line.Length > 0).ToArray() ?? [];
            return new(source.Id, id, name, lines.FirstOrDefault() ?? "New notification", string.Join("\n", lines.Skip(1)), source.CreationTime);
        }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    private static bool Expected(Exception error) =>
        error is COMException or UnauthorizedAccessException or InvalidOperationException or NullReferenceException or ArgumentException;

    public void Dispose()
    {
        disposed = true;
        timer.Stop();
    }
}
