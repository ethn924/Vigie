using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Vigie.App.Pages;
using Vigie.App.Services;
using Vigie.Operations.Engine;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Vigie.App;

public partial class MainWindow : FluentWindow
{
    public MainWindow()
    {
        InitializeComponent();
        Nav.SetPageProviderService(new PageProvider());
        Loaded += (_, _) =>
        {
            // Vigie's palette is designed for the dark theme; the accent is the brand teal, not the Windows accent.
            // Its own background (ink and teal glow) instead of the wallpaper-tinted Mica, so Vigie looks the same everywhere.
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.None, false);
            ApplicationAccentColorManager.Apply(Color.FromRgb(0x14, 0xB8, 0xA6), ApplicationTheme.Dark);
            Background = (Brush)FindResource("AppBackgroundBrush");
            Nav.Navigate(typeof(DashboardPage));
        };
    }

    public static MainWindow? Instance => Application.Current?.MainWindow as MainWindow;

    public void NavigateTo(Type page) => Nav.Navigate(page);

    /// <summary>From the notification area: shows the window, on the page an alert is about.</summary>
    public void ShowFromTray(AlertTarget? target)
    {
        BringToFront();
        if (target is { } t)
        {
            NavigateTo(t switch
            {
                AlertTarget.Storage => typeof(StoragePage),
                AlertTarget.Maintenance => typeof(MaintenancePage),
                AlertTarget.Optimize => typeof(OptimizePage),
                AlertTarget.Updates => typeof(UpdatesPage),
                _ => typeof(DashboardPage),
            });
        }
    }

    /// <summary>Closing keeps Vigie in the notification area (when the setting says so), where it keeps watching.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        var settings = AppServices.Current.Settings;
        if (!App.Exiting && settings.KeepInTray && App.Tray is { } tray)
        {
            e.Cancel = true;
            Hide();
            if (!settings.TrayHintShown)
            {
                tray.Notify("Vigie continue de veiller", "Vigie reste dans la zone de notification et vous alerte en cas de surchauffe, de disque plein ou de disque en mauvaise santé. Clic droit sur l'icône pour quitter.", null, warning: false);
                settings.TrayHintShown = true;
                AppServices.Current.SaveSettings();
            }

            return;
        }

        base.OnClosing(e);
    }

    public void BringToFront()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>One instance per page: pages keep their state while the user moves around.</summary>
    private sealed class PageProvider : INavigationViewPageProvider
    {
        private readonly Dictionary<Type, object> _pages = [];

        public object? GetPage(Type pageType)
        {
            if (!_pages.TryGetValue(pageType, out var page))
            {
                page = Activator.CreateInstance(pageType)!;
                _pages[pageType] = page;
            }

            return page;
        }
    }
}
