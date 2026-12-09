#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vigie.App.ViewModels;
using Vigie.App.Pages;

namespace Vigie.App.Services;

/// <summary>
/// Debug builds only: "Vigie.exe --capture &lt;folder&gt;" opens the window off screen, waits for the analysis,
/// renders every page to PNG (visible part and full height) and exits. Lets the UI be checked without touching the desktop.
/// </summary>
internal static class PageCapture
{
    public const string Switch = "--capture";

    private static readonly Type[] Pages =
    [
        typeof(DashboardPage), typeof(OptimizePage), typeof(NewPcPage), typeof(ProcessesPage), typeof(StoragePage), typeof(HardwarePage), typeof(DiagnosticsPage), typeof(StartupPage), typeof(UpdatesPage), typeof(GamingPage),
        typeof(NetworkPage), typeof(MaintenancePage), typeof(SecurityPage), typeof(BenchmarksPage), typeof(CoveragePage), typeof(HistoryPage), typeof(SettingsPage),
    ];

    public static string? Folder(string[] args)
    {
        var i = Array.IndexOf(args, Switch);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static void Prepare(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = 0;
        window.Width = 1440;
        window.Height = 900;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
    }

    public static async Task RunAsync(MainWindow window, string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new List<string>();
        try
        {
            await AppServices.Current.Analysis.AnalyzeAsync();
            report.Add("Analyse : OK");
        }
        catch (Exception ex)
        {
            report.Add("Analyse : " + ex.Message);
        }

        // Every binding error (a button without its command, a field bound to nothing) is a defect.
        var bindings = new BindingErrors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;
        // The detector proves itself first: a binding to a property that does not exist must be caught.
        var probe = new TextBlock();
        probe.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("PropertyThatDoesNotExist") { Source = new object() });
        report.Add("Détecteur de liaisons : " + (bindings.Take().StartsWith("ERREUR", StringComparison.Ordinal) ? "opérationnel" : "INOPÉRANT"));

        // Three window sizes: the default one, a maximized full HD screen, a small window.
        foreach (var (tag, width, height) in new[] { ("", 1440.0, 900.0), ("-1080p", 1920.0, 1080.0), ("-petite", 1024.0, 700.0) })
        {
            window.Width = width;
            window.Height = height;
            report.Add($"--- Fenêtre {width}x{height}");
            foreach (var type in Pages)
            {
                try
                {
                    window.NavigateTo(type);
                    var slow = type == typeof(StartupPage) || type == typeof(UpdatesPage) || type == typeof(GamingPage) || type == typeof(SecurityPage);
                    await Task.Delay(tag.Length == 0 ? (slow ? 6000 : 2500) : 1200);
                    if (type == typeof(StoragePage) && Find<Page>(window, p => p is StoragePage) is { DataContext: StorageViewModel storage })
                    {
                        // A real scan of a small folder, so the result rows are drawn and checked too.
                        await storage.ScanAsync(AppServices.Current.Paths.Data);
                        await Task.Delay(300);
                    }

                    if (type == typeof(NewPcPage) && Find<Page>(window, p => p is NewPcPage) is { DataContext: NewPcViewModel newPc })
                    {
                        // This PC's own profile with one setting changed, every row shown: rows, badges and buttons are drawn and checked too.
                        var profile = await Task.Run(() => Vigie.Operations.Engine.ProfileService.CaptureAsync(AppServices.Current.System, Vigie.Collectors.Machine.SoftwareInventory.Startup(),
                            Vigie.Collectors.Machine.SoftwareInventory.Applications(), "capture", null, CancellationToken.None));
                        var alignment = profile.Preferences.FindIndex(x => x.Id == "taskbar.alignment");
                        if (alignment >= 0)
                        {
                            profile.Preferences[alignment] = profile.Preferences[alignment] with { Values = [profile.Preferences[alignment].Values[0] == "dword:0" ? "dword:1" : "dword:0"] };
                        }

                        newPc.HideSame = false;
                        await newPc.LoadAsync(profile);
                        await Task.Delay(300);
                    }

                    window.UpdateLayout();
                    Save(Render(window, window.ActualWidth, window.ActualHeight, null), Path.Combine(folder, type.Name + tag + ".png"));

                    if (tag.Length == 0 && Find<ScrollViewer>(window, s => s.Content is FrameworkElement && s.ExtentHeight > s.ViewportHeight + 1) is { Content: FrameworkElement content })
                    {
                        Save(Render(content, content.ActualWidth, content.ActualHeight, (Brush)new BrushConverter().ConvertFrom("#202020")!),
                            Path.Combine(folder, type.Name + "-full.png"));
                    }

                    // Every clickable control that can be used must show the hand cursor.
                    var clickable = All<Control>(window, c => (c is ButtonBase and not RepeatButton or ComboBox) && c.IsVisible && c.IsEnabled).ToList();
                    var arrow = clickable.Where(c => c.Cursor != Cursors.Hand).Select(c => c.GetType().Name).Distinct().ToList();
                    report.Add($"{type.Name} : OK ({clickable.Count} cliquables, {(arrow.Count == 0 ? "tous avec la main" : "SANS MAIN : " + string.Join(", ", arrow))})");
                    report.Add("    défilement : " + await WheelAsync(window, type));
                    report.Add("    largeur : " + Overflow(window, type));
                    report.Add("    liaisons : " + bindings.Take());
                }
                catch (Exception ex)
                {
                    report.Add($"{type.Name} : ERREUR {ex}");
                }
            }
        }

        File.WriteAllLines(Path.Combine(folder, "capture-report.txt"), report);
        Application.Current.Shutdown();
    }

    private static BitmapSource Render(FrameworkElement element, double width, double height, Brush? background)
    {
        width = Math.Max(1, Math.Ceiling(width));
        height = Math.Min(12000, Math.Max(1, Math.Ceiling(height)));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background ?? (Brush)new BrushConverter().ConvertFrom("#202020")!, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null,
                new Rect(0, 0, element.ActualWidth, Math.Min(height, element.ActualHeight)));
        }

        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>
    /// Turns the mouse wheel over a text near the top of the page, as Windows does (preview then bubbling event), and
    /// says whether the page moved. A page longer than the window that does not move is a defect.
    /// </summary>
    private static async Task<string> WheelAsync(Window window, Type pageType)
    {
        if (Find<Page>(window, p => p.GetType() == pageType) is not { } page)
        {
            return "page introuvable";
        }

        var target = All<TextBlock>(page, t => t.IsVisible && t.ActualHeight > 0).Skip(6).FirstOrDefault();
        if (target is null)
        {
            return "aucun élément sous la souris";
        }

        var text = await WheelOverAsync(window, () => target, 1);
        // Over a list that scrolls on its own: once at its end, the page must take over.
        // The mouse stays at one point over the list, as a real one does (rows under it change as it scrolls).
        if (All<DataGrid>(page, g => g.IsVisible && g.ActualHeight > 80).FirstOrDefault() is { } grid)
        {
            var point = new Point(grid.ActualWidth / 2, grid.ActualHeight * 0.7);
            text += " ; molette sur une liste : " + await WheelOverAsync(window, () => grid.InputHitTest(point) as FrameworkElement ?? grid, 400);
        }

        return text;
    }

    private static async Task<string> WheelOverAsync(Window window, Func<FrameworkElement> under, int notches)
    {
        var target = under();
        var viewers = new List<ScrollViewer>();
        for (var node = VisualTreeHelper.GetParent(target); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollViewer { IsVisible: true } v && v.ExtentHeight > v.ViewportHeight + 1)
            {
                viewers.Add(v);
            }
        }

        if (viewers.Count == 0)
        {
            return "page plus courte que la fenêtre (rien à faire défiler)";
        }

        var before = viewers.Select(v => v.VerticalOffset).ToList();
        // Turn until the outermost area moves (a long list needs many notches) or the notches run out.
        for (var i = 0; i < notches && viewers[^1].VerticalOffset <= before[^1]; i++)
        {
            var at = under();
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            at.RaiseEvent(args);
            if (!args.Handled)
            {
                args.RoutedEvent = UIElement.MouseWheelEvent;
                at.RaiseEvent(args);
            }

            window.UpdateLayout();
            await Task.Delay(20);
        }

        window.UpdateLayout();
        await Task.Delay(150);
        window.UpdateLayout();
        var moved = viewers.Where((v, i) => v.VerticalOffset > before[i]).ToList();
        // With several nested areas, the outermost (the page) must have moved too once the inner one reached its end.
        var ok = notches == 1 ? moved.Count > 0 : moved.Contains(viewers[^1]);
        var shape = string.Join(" ; ", viewers.Select((v, i) => $"{v.Name}{v.GetType().Name} {v.ViewportHeight:0}/{v.ExtentHeight:0} décalage {before[i]:0}->{v.VerticalOffset:0}"))
            + $" ; souris sur {target.GetType().Name} « {(target as TextBlock)?.Text} »";
        foreach (var v in viewers)
        {
            v.ScrollToTop();
        }

        window.UpdateLayout();
        return (ok ? "OK" : "BLOQUÉ") + " [" + shape + "]";
    }

    private sealed class BindingErrors : System.Diagnostics.TraceListener
    {
        private readonly List<string> _errors = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                lock (_errors)
                {
                    _errors.Add(message.Length > 220 ? message[..220] : message);
                }
            }
        }

        public string Take()
        {
            lock (_errors)
            {
                var text = _errors.Count == 0 ? "aucune erreur" : $"ERREUR DE LIAISON ({_errors.Count}) : " + string.Join(" || ", _errors.Distinct().Take(3));
                _errors.Clear();
                return text;
            }
        }
    }

    /// <summary>Cards, buttons and fields that stick out of the page (cut off on the right or the left).</summary>
    private static string Overflow(Window window, Type pageType)
    {
        if (Find<Page>(window, p => p.GetType() == pageType) is not { } page)
        {
            return "page introuvable";
        }

        var bad = All<FrameworkElement>(page, e => e is Border or ButtonBase or TextBox or ComboBox && e.IsVisible && e.ActualWidth > 0 && !InHorizontalScroller(e, page))
            .Where(e =>
            {
                var r = e.TransformToAncestor(page).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
                return r.Right > page.ActualWidth + 1 || r.Left < -1;
            })
            .Select(e => e.GetType().Name + (e.Name.Length > 0 ? "#" + e.Name : string.Empty))
            .Distinct()
            .Take(6)
            .ToList();
        return bad.Count == 0 ? "aucun débordement" : "DÉBORDEMENT : " + string.Join(", ", bad);
    }

    /// <summary>Inside a table that scrolls sideways on purpose (a wide data grid).</summary>
    private static bool InHorizontalScroller(DependencyObject element, DependencyObject page)
    {
        for (var node = VisualTreeHelper.GetParent(element); node is not null && node != page; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollViewer { HorizontalScrollBarVisibility: not ScrollBarVisibility.Disabled })
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<T> All<T>(DependencyObject root, Func<T, bool> match)
        where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>([root]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is T t && match(t))
            {
                yield return t;
            }

            for (var i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--)
            {
                stack.Push(VisualTreeHelper.GetChild(node, i));
            }
        }
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
        where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>([root]);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is T t && match(t) && (node as UIElement)?.IsVisible != false)
            {
                return t;
            }

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                queue.Enqueue(VisualTreeHelper.GetChild(node, i));
            }
        }

        return null;
    }
}
#endif
