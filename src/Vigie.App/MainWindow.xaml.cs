using System.Windows;
using System.Windows.Media;
using Vigie.App.Pages;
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
            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, false);
            ApplicationAccentColorManager.Apply(Color.FromRgb(0x14, 0xB8, 0xA6), ApplicationTheme.Dark);
            Nav.Navigate(typeof(DashboardPage));
        };
    }

    public static MainWindow? Instance => Application.Current?.MainWindow as MainWindow;

    public void NavigateTo(Type page) => Nav.Navigate(page);

    public void BringToFront()
    {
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
