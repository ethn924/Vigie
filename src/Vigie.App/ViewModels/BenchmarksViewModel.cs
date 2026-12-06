using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vigie.App.Services;
using Vigie.Collectors.Bench;
using Vigie.Core.Operations;

namespace Vigie.App.ViewModels;

/// <summary>Latest result of one test, compared with the previous run of the same test on this PC.</summary>
public sealed record BenchRow(string Label, string Value, string Previous, string Change, string Verdict, Brush Brush, string When, string Details);

public partial class BenchmarksViewModel : ObservableObject
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly AppServices _app = AppServices.Current;
    private CancellationTokenSource? _cts;

    public BenchmarksViewModel()
    {
        Drives = [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name[0])];
        _drive = Drives.FirstOrDefault(d => d == Path.GetPathRoot(Environment.SystemDirectory)![0]);
        DiskBench.DownloadFolder = Path.Combine(_app.Paths.Data, "tools");
        DiskSpdAvailable = DiskBench.ToolPath() is not null;
        PresentMonAvailable = FrameCapture.ToolPath() is not null;
        RefreshGames();
        Reload();
    }

    public IReadOnlyList<char> Drives { get; }

    public IReadOnlyList<int> Durations { get; } = [30, 60, 120];

    public ObservableCollection<BenchRow> Results { get; } = [];

    public ObservableCollection<string> RunningApps { get; } = [];

    [ObservableProperty]
    private bool _diskSpdAvailable;

    public bool PresentMonAvailable { get; }

    [ObservableProperty]
    private char _drive;

    [ObservableProperty]
    private string _tag = "avant";

    [ObservableProperty]
    private string? _game;

    [ObservableProperty]
    private int _duration = 60;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string _status = "Fermez les applications lourdes avant de mesurer : tout ce qui tourne en même temps fausse le résultat.";

    public void Reload()
    {
        Results.Clear();
        var all = _app.History.Benchmarks(limit: 2000);
        foreach (var g in all.GroupBy(b => (b.Kind, b.Label)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Label))
        {
            var last = g.First();
            var prev = g.Skip(1).FirstOrDefault();
            string change = "—", verdict = "Première mesure";
            var brush = "MutedBrush";
            if (prev is not null)
            {
                var pct = prev.Value == 0 ? 0 : (last.Value - prev.Value) / prev.Value * 100;
                change = $"{pct:+0.0;-0.0;0} %";
                (verdict, brush) = Stats.Compare(prev.Value, prev.Margin, last.Value, last.Margin, last.HigherIsBetter) switch
                {
                    Verdict.Better => ("Amélioration réelle", "GoodBrush"),
                    Verdict.Worse => ("Régression", "BadBrush"),
                    _ => ("Dans la marge d'erreur", "InfoBrush"),
                };
            }

            Results.Add(new BenchRow(
                last.Label,
                Format(last.Value, last.Margin, last.Unit),
                prev is null ? "—" : Format(prev.Value, prev.Margin, prev.Unit) + (string.IsNullOrEmpty(prev.Tag) ? string.Empty : $" ({prev.Tag})"),
                change,
                verdict,
                (Brush)Application.Current.Resources[brush],
                last.At.ToLocalTime().ToString("g", Fr) + (string.IsNullOrEmpty(last.Tag) ? string.Empty : $" · {last.Tag}"),
                last.Details ?? string.Empty));
        }
    }

    private static string Format(double value, double? margin, string unit)
    {
        var digits = value >= 100 ? "N0" : "N1";
        return value.ToString(digits, Fr) + (margin is { } m ? " ± " + m.ToString(digits, Fr) : string.Empty) + " " + unit;
    }

    private void Save(BenchResult r) =>
        _app.History.AddBenchmark(new BenchmarkRecord(0, DateTimeOffset.Now, r.Kind, r.Label, r.Value, r.Unit, r.Margin, r.HigherIsBetter, r.Details,
            string.IsNullOrWhiteSpace(Tag) ? null : Tag.Trim()));

    private async Task RunAsync(string what, Func<IProgress<string>, CancellationToken, Task<IReadOnlyList<BenchResult>>> work)
    {
        if (IsRunning)
        {
            return;
        }

        IsRunning = true;
        _cts = new CancellationTokenSource();
        var progress = new Progress<string>(s => Status = s);
        try
        {
            Status = what + "…";
            var results = await work(progress, _cts.Token);
            foreach (var r in results)
            {
                Save(r);
            }

            Status = $"{what} : terminé à {DateTime.Now:HH:mm}. Marge = intervalle de confiance à 95 % sur les passes.";
            Reload();
        }
        catch (OperationCanceledException ex)
        {
            Status = ex.Message.Length > 0 && !ex.Message.StartsWith("The operation", StringComparison.Ordinal) ? ex.Message : "Mesure interrompue.";
        }
        catch (Exception ex)
        {
            Status = "Mesure impossible : " + ex.Message;
            App.Log("Benchmark " + what, ex);
        }
        finally
        {
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private Task RunCpu() => RunAsync("Processeur", (p, ct) => Task.Run<IReadOnlyList<BenchResult>>(() =>
    {
        p.Report("Processeur, 1 thread (3 passes de 3 s)");
        var single = CpuBench.Run(false, 3, 3, ct);
        p.Report("Processeur, tous les threads (3 passes de 3 s)");
        return [single, CpuBench.Run(true, 3, 3, ct)];
    }, ct));

    [RelayCommand]
    private Task RunMemory() => RunAsync("Mémoire", (p, ct) => Task.Run<IReadOnlyList<BenchResult>>(() =>
    {
        p.Report("Mémoire : copie de 256 Mio (3 passes)");
        return [MemoryBench.Run(3, ct)];
    }, ct));

    [RelayCommand]
    private async Task RunDisk()
    {
        if (!DiskSpdAvailable && !await GetDiskSpdAsync())
        {
            return;
        }

        await RunAsync($"Stockage {Drive}:", (p, ct) => DiskBench.RunAsync(Drive, _app.Paths.Data, 3, 5, p, ct));
    }

    /// <summary>DiskSpd's licence forbids bundling it: it is fetched from Microsoft's own release, with the user's agreement.</summary>
    private async Task<bool> GetDiskSpdAsync()
    {
        var text = new System.Windows.Controls.TextBlock
        {
            Text = $"Le test de stockage utilise DiskSpd, l'outil de mesure de Microsoft. Sa licence n'autorise pas Vigie à l'inclure : Vigie va le télécharger "
                + $"depuis la page officielle de Microsoft sur GitHub ({DiskSpdDownloader.Size}) et vérifier son empreinte SHA-256. En l'utilisant, vous acceptez la licence de Microsoft (fichier DiskSpd-EULA.txt).",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
        };
        if (!await Dialogs.ConfirmAsync("Télécharger DiskSpd", text, "Télécharger"))
        {
            return false;
        }

        try
        {
            Status = "Téléchargement de DiskSpd…";
            await DiskSpdDownloader.DownloadAsync(DiskBench.DownloadFolder!, CancellationToken.None);
            DiskSpdAvailable = DiskBench.ToolPath() is not null;
            Status = "DiskSpd téléchargé et vérifié.";
            return DiskSpdAvailable;
        }
        catch (Exception ex)
        {
            Status = "Téléchargement de DiskSpd impossible : " + ex.Message;
            return false;
        }
    }

    [RelayCommand]
    private async Task RunAll()
    {
        await RunCpu();
        await RunMemory();
        await RunDisk();
    }

    [RelayCommand]
    private Task RunFrames()
    {
        if (Game is not { } g)
        {
            return Dialogs.InfoAsync("Images par seconde", "Lancez le jeu, puis choisissez-le dans la liste.");
        }

        return RunAsync($"Images par seconde de {g}", async (p, ct) =>
        {
            p.Report($"Mesure de {g} pendant {Duration} s : jouez normalement. Windows demande l'autorisation administrateur (traçage ETW).");
            var s = await FrameCapture.CaptureAsync(g, Duration, Path.Combine(_app.Paths.Data, "bench"), ct);
            var details = $"{s.Frames:N0} images en {s.Seconds:0} s · temps d'image moyen {s.AverageFrameTimeMs:0.00} ms, 99e centile {s.P99FrameTimeMs:0.00} ms · PresentMon";
            return
            [
                new BenchResult("frames", $"{g} : images par seconde", s.AverageFps, "i/s", s.MarginFps, true, 1, details),
                new BenchResult("frames", $"{g} : 1 % low", s.OnePercentLowFps, "i/s", null, true, 1, details),
            ];
        });
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void RefreshGames()
    {
        RunningApps.Clear();
        var self = Environment.ProcessId;
        foreach (var name in Process.GetProcesses()
                     .Select(p => WindowedName(p, self))
                     .OfType<string>()
                     .Where(FrameCapture.IsValidProcessName)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            RunningApps.Add(name);
        }
    }

    /// <summary>Executable name of a process that shows a window (a game does), or null.</summary>
    private static string? WindowedName(Process p, int self)
    {
        try
        {
            return p.Id != self && p.MainWindowHandle != IntPtr.Zero ? p.ProcessName + ".exe" : null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            p.Dispose();
        }
    }
}
