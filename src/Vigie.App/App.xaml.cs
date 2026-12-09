using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Vigie.App.Localization;
using Vigie.App.Services;

namespace Vigie.App;

public partial class App : Application
{
    private const string InstanceMutex = @"Local\Vigie.App.SingleInstance";
    private const string ShowEvent = @"Local\Vigie.App.Show";
    private Mutex? _mutex;
    private EventWaitHandle? _show;

    public static TrayService? Tray { get; private set; }

    public static AlertService? Alerts { get; private set; }

    /// <summary>True once the user chose to quit (or Windows is closing the session): the window really closes.</summary>
    public static bool Exiting { get; private set; }

    public static void ExitApp()
    {
        Exiting = true;
        Current.Shutdown();
    }

    /// <summary>
    /// Hand cursor on everything that acts on click, set once as the default of the base classes so it also reaches
    /// buttons inside control templates (navigation items, card and expander headers, toggles, check boxes, lists to
    /// open). Disabled controls do not receive the mouse, so they keep the arrow. Scroll bar arrows keep it too.
    /// </summary>
    static App()
    {
        FrameworkElement.CursorProperty.OverrideMetadata(typeof(ButtonBase), new FrameworkPropertyMetadata(Cursors.Hand));
        FrameworkElement.CursorProperty.OverrideMetadata(typeof(RepeatButton), new FrameworkPropertyMetadata(null));
        FrameworkElement.CursorProperty.OverrideMetadata(typeof(ComboBox), new FrameworkPropertyMetadata(Cursors.Hand));

        // A list or text box inside a page must never trap the wheel: at its end, the page scrolls instead.
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(PassWheelAtEdge));
    }

    private static void PassWheelAtEdge(object sender, MouseWheelEventArgs e)
    {
        // Only the scroll area closest to the mouse decides; the wheel event tunnels through every outer one first.
        if (e.Handled || sender is not ScrollViewer viewer || ClosestScrollViewer(e.OriginalSource as DependencyObject) != viewer)
        {
            return;
        }

        if (CanScroll(viewer, e.Delta))
        {
            return;
        }

        // Hand the wheel straight to the first outer area that can still move (a full-height page area in between
        // would swallow a bubbling event without scrolling).
        for (var node = VisualTreeHelper.GetParent(viewer); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollViewer outer && CanScroll(outer, e.Delta))
            {
                e.Handled = true;
                outer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = outer });
                return;
            }
        }
    }

    private static bool CanScroll(ScrollViewer viewer, int delta) =>
        delta > 0 ? viewer.VerticalOffset > 0 : viewer.VerticalOffset < viewer.ScrollableHeight;

    private static ScrollViewer? ClosestScrollViewer(DependencyObject? node)
    {
        while (node is not null and not ScrollViewer)
        {
            node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }

        return node as ScrollViewer;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
#if DEBUG
        var capture = PageCapture.Folder(e.Args);
#else
        string? capture = null;
#endif
        _mutex = new Mutex(true, capture is null ? InstanceMutex : InstanceMutex + ".Capture", out var first);
        if (!first)
        {
            // Already running: bring that window forward instead of opening a second Vigie.
            try
            {
                EventWaitHandle.OpenExisting(ShowEvent).Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }

            Shutdown();
            return;
        }

        _show = new EventWaitHandle(false, EventResetMode.AutoReset, capture is null ? ShowEvent : ShowEvent + ".Capture");
        new Thread(() =>
        {
            while (_show.WaitOne())
            {
                Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.BringToFront());
            }
        }) { IsBackground = true, Name = "Vigie show request" }.Start();

        DispatcherUnhandledException += OnUnhandled;
        SessionEnding += (_, _) => Exiting = true;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log("Erreur fatale", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            Log("Tâche non observée", a.Exception);
            a.SetObserved();
        };

        var services = AppServices.Current;
        Loc.Culture = CultureInfo.GetCultureInfo(services.Settings.Language);
        Thread.CurrentThread.CurrentUICulture = Loc.Culture;
        CultureInfo.DefaultThreadCurrentUICulture = Loc.Culture;

        base.OnStartup(e);
        services.ServiceClient.Start();
        services.Monitor.Start();

        var window = new MainWindow();
        MainWindow = window;
#if DEBUG
        if (capture is not null)
        {
            PageCapture.Prepare(window);
            window.Loaded += async (_, _) => await PageCapture.RunAsync(window, capture);
            window.Show();
            return;
        }
#endif
        try
        {
            Tray = new TrayService(window.ShowFromTray, ExitApp);
            Alerts = new AlertService(services, Tray);
            Alerts.Start();
        }
        catch (Exception ex)
        {
            // Without the notification area Vigie still works as a normal window.
            Log("Zone de notification", ex);
        }

        // Started with Windows: stay in the notification area, no analysis while the session opens.
        var startedHidden = Tray is not null && e.Args.Contains(Vigie.Operations.Ops.VigieAutostartOperation.TrayArgument);
        if (!startedHidden)
        {
            window.Show();
        }

        if (services.Settings.AnalyzeOnStart && !startedHidden)
        {
            _ = services.Analysis.AnalyzeAsync().ContinueWith(t => Log("Analyse au démarrage", t.Exception), TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Alerts?.Dispose();
            Tray?.Dispose();
            AppServices.Current.Dispose();
        }
        catch (Exception ex)
        {
            Log("Fermeture", ex);
        }

        _mutex?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("Erreur d'interface", e.Exception);
        e.Handled = true;
        System.Windows.MessageBox.Show(
            $"Une erreur inattendue s'est produite : {e.Exception.Message}\n\nAucune modification n'est appliquée sans votre confirmation. Le détail est enregistré dans le journal de Vigie.",
            "Vigie", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static void Log(string context, Exception? ex)
    {
        if (ex is null)
        {
            return;
        }

        try
        {
            var dir = AppServices.Current.Paths.Logs;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, $"vigie-{DateTime.Now:yyyyMMdd}.log"),
                $"{DateTimeOffset.Now:O} [{context}] {ReportExporter.Mask(ex.ToString(), false)}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Logging must never crash the app.
        }
    }
}
