#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        typeof(DashboardPage), typeof(OptimizePage), typeof(HardwarePage), typeof(DiagnosticsPage), typeof(StartupPage), typeof(GamingPage),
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

        foreach (var type in Pages)
        {
            try
            {
                window.NavigateTo(type);
                await Task.Delay(type == typeof(StartupPage) || type == typeof(GamingPage) || type == typeof(SecurityPage) ? 6000 : 2500);
                window.UpdateLayout();
                Save(Render(window, window.ActualWidth, window.ActualHeight, null), Path.Combine(folder, type.Name + ".png"));

                if (Find<ScrollViewer>(window, s => s.Content is FrameworkElement && s.Name != "PART_ContentScrollViewer" && s.ExtentHeight > s.ViewportHeight) is { Content: FrameworkElement content })
                {
                    Save(Render(content, content.ActualWidth, content.ActualHeight, (Brush)new BrushConverter().ConvertFrom("#202020")!),
                        Path.Combine(folder, type.Name + "-full.png"));
                }

                // Every clickable control that can be used must show the hand cursor.
                var clickable = All<Control>(window, c => (c is ButtonBase and not RepeatButton or ComboBox) && c.IsVisible && c.IsEnabled).ToList();
                var arrow = clickable.Where(c => c.Cursor != Cursors.Hand).Select(c => c.GetType().Name).Distinct().ToList();
                report.Add($"{type.Name} : OK ({clickable.Count} cliquables, {(arrow.Count == 0 ? "tous avec la main" : "SANS MAIN : " + string.Join(", ", arrow))})");
            }
            catch (Exception ex)
            {
                report.Add($"{type.Name} : ERREUR {ex}");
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
