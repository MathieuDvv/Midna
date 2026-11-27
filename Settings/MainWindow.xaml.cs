using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Midna.Settings;

public sealed partial class MainWindow : Window
{
    private readonly App.Launch launch;
    private readonly SettingsStore store;
    private string current = "general";

    internal MainWindow(App.Launch launch)
    {
        this.launch = launch;
        InitializeComponent();
        RupeeNavigation.Resources["NavigationViewItemOnLeftIconBoxHeight"] = BrandIcons.RupeeOutlineSize;
        RupeeNavigation.Icon = BrandIcons.RupeeOutline();
        MidnaNavigation.Icon = BrandIcons.Create(BrandGlyphs.Midna);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Midna.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(1040 * scale), (int)(760 * scale)));
        if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary) is { } area)
            AppWindow.Move(new PointInt32(area.WorkArea.X + (area.WorkArea.Width - AppWindow.Size.Width) / 2, area.WorkArea.Y + (area.WorkArea.Height - AppWindow.Size.Height) / 2));
        store = new SettingsStore(launch.SettingsFile, DispatcherQueue);
        store.Changed += () => Show(current, keepScroll: true);
        Pages.Refreshed += () => Show(current, keepScroll: true);
        Closed += (_, _) => store.Dispose();
        Select(launch.Page ?? "general");
    }

    /// <summary>Brings the window forward, on <paramref name="page"/> when given.</summary>
    internal void Present(string? page)
    {
        if (page is not null) Select(page);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void Select(string tag)
    {
        var item = Navigation.MenuItems.Concat(Navigation.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(entry => (string)entry.Tag == tag)
            ?? (NavigationViewItem)Navigation.MenuItems[0];
        if (ReferenceEquals(Navigation.SelectedItem, item)) Show(tag, keepScroll: false);
        else Navigation.SelectedItem = item;
    }

    private void OnNavigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag }) Show(tag, keepScroll: false);
    }

    private void OnPageLayoutSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Page is not null) Page.Width = Math.Min(args.NewSize.Width, 1000);
    }

    private void Show(string tag, bool keepScroll)
    {
        current = tag;
        double offset = Scroller.VerticalOffset;
        Page.Content = tag switch
        {
            "dock" => Pages.Dock(store, this),
            "widgets" => Pages.Widgets(store, this),
            "overlays" => Pages.Overlays(store),
            "search" => FeaturePages.Search(store),
            "rupee" => FeaturePages.Rupee(store),
            "lockscreen" => Pages.LockScreen(store),
            "about" => Pages.About(store, launch),
            _ => Pages.General(store, launch)
        };
        if (keepScroll) DispatcherQueue.TryEnqueue(() => Scroller.ChangeView(null, offset, null, true));
        else Scroller.ChangeView(null, 0, null, true);
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
}
