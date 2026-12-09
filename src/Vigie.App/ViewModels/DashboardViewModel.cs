using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vigie.App.Pages;
using Vigie.App.Services;
using Vigie.Core.Model;
using Vigie.Operations.Engine;

namespace Vigie.App.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly AppServices _app = AppServices.Current;

    public DashboardViewModel()
    {
        _app.Analysis.Changed += () => System.Windows.Application.Current.Dispatcher.BeginInvoke(Refresh);
        _app.Monitor.Updated += OnLive;
        Refresh();
    }

    public LiveTile Cpu { get; } = new("Processeur", 100) { Icon = "DeveloperBoard24" };

    public LiveTile Gpu { get; } = new("Carte graphique", 100) { Icon = "Video24" };

    public LiveTile Memory { get; } = new("Mémoire", 100) { Icon = "DataUsage24" };

    public LiveTile Disk { get; } = new("Disque", 100) { Icon = "HardDrive20" };

    public LiveTile Network { get; } = new("Réseau") { Icon = "Globe24" };

    public LiveTile Temperature { get; } = new("Températures", 100) { Icon = "Temperature24" };

    public ObservableCollection<HealthScore> Scores { get; } = [];

    public ObservableCollection<Finding> TopFindings { get; } = [];

    public ObservableCollection<string> Unavailable { get; } = [];

    [ObservableProperty]
    private int? _overall;

    [ObservableProperty]
    private string _overallLabel = "Analyse en cours…";

    [ObservableProperty]
    private string _machine = string.Empty;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private bool _isAnalyzing;

    [ObservableProperty]
    private bool _nothingToDo;

    [ObservableProperty]
    private string _unavailableText = string.Empty;

    [ObservableProperty]
    private string _uptimeText = string.Empty;

    [ObservableProperty]
    private bool _uptimeLong;

    [ObservableProperty]
    private bool _rebootPending;

    public string UptimeSource => Vigie.Collectors.Machine.SystemState.UptimeSource;

    public string RebootSource => Vigie.Collectors.Machine.SystemState.RebootSource;

    /// <summary>Uptime and pending restart: read again with each analysis.</summary>
    private void RefreshSystemState()
    {
        var up = Vigie.Collectors.Machine.SystemState.Uptime();
        UptimeLong = up.TotalDays >= 7;
        UptimeText = $"Allumé depuis {Vigie.Collectors.Machine.SystemState.Duration(up)}" + (UptimeLong ? " · un redémarrage complet rafraîchit Windows" : string.Empty);
        RebootPending = Vigie.Collectors.Machine.SystemState.RebootPending() == true;
    }

    private void Refresh()
    {
        RefreshSystemState();
        IsAnalyzing = _app.Analysis.IsRunning;
        var r = _app.Analysis.Latest;
        if (r is null)
        {
            OverallLabel = _app.Analysis.LastError is { } err ? "Analyse impossible : " + err : "Analyse en cours…";
            return;
        }

        Overall = RecommendationEngine.Overall(r.Scores);
        OverallLabel = new HealthScore(HealthDomain.System, Overall, []).Label;
        Scores.Clear();
        // A domain Vigie could not evaluate is left out rather than shown as an empty gauge.
        foreach (var s in r.Scores.Where(s => s.Score is not null))
        {
            Scores.Add(s);
        }

        TopFindings.Clear();
        foreach (var f in r.Findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Certainty).Where(f => f.Severity > Severity.Info).Take(4))
        {
            TopFindings.Add(f);
        }

        var hidden = _app.Settings.DismissedRecommendations.ToHashSet(StringComparer.Ordinal);
        var auto = r.Automatic.Count(x => !hidden.Contains(x.Id));
        var review = r.ToReview.Count(x => !hidden.Contains(x.Id));
        var ignored = r.Automatic.Concat(r.ToReview).Count(x => hidden.Contains(x.Id));
        NothingToDo = auto == 0 && review == 0;
        var watch = r.Findings.Count(f => f.Severity > Severity.Info);
        Summary = r.NothingToDo
            ? "Aucune optimisation supplémentaire pertinente détectée."
            : $"{watch} point(s) à surveiller · {auto} correction(s) sûre(s) prête(s) · {review} suggestion(s) à examiner"
                + (ignored > 0 ? $" · {ignored} ignorée(s)" : string.Empty);

        var inv = r.Snapshot.Inventory;
        string? V(ComponentCategory c, string key) => inv.Components.FirstOrDefault(x => x.Category == c && x.Value(key) is not null)?.Value(key);
        var gpu = inv.Components.FirstOrDefault(x => x.Category == ComponentCategory.Gpu && x.Value("type") == "Dédié")?.Name
            ?? inv.Components.FirstOrDefault(x => x.Category == ComponentCategory.Gpu)?.Name;
        Machine = string.Join("  ·  ", new[]
        {
            V(ComponentCategory.Cpu, "name"), gpu, V(ComponentCategory.Memory, "total") is { } t ? $"{t} {V(ComponentCategory.Memory, "type")}" : null,
            V(ComponentCategory.OperatingSystem, "edition"),
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        OverallLabel += $" · analyse du {r.Snapshot.At.ToString("g", Fr)}";
    }

    private void OnLive(MonitorSnapshot s)
    {
        double? N(string id) => s.Find(id)?.Value;
        Cpu.Value = N("cpu.load") is { } c ? $"{c:0} %" : "—";
        Cpu.Detail = string.Join(" · ", new[]
        {
            N("cpu.clock.effective") is { } f ? $"Fréquence effective {f / 1000:0.00} GHz" : null, N("cpu.temp") is { } ct ? $"{ct:0} °C" : null, N("cpu.perfLimit") is { } pl && pl < 95 ? $"bridé à {pl:0} %" : null,
            N("cpu.power") is { } cp ? $"{cp:0} W" : null,
        }.Where(x => x is not null));
        Cpu.Show(_app.Monitor.History("cpu.load"), "%");

        Gpu.Available = N("gpu0.load") is not null;
        Gpu.Value = N("gpu0.load") is { } g ? $"{g:0} %" : "—";
        Gpu.Detail = string.Join(" · ", new[]
        {
            N("gpu0.temp") is { } t ? $"{t:0} °C" : null, N("gpu0.power") is { } p ? $"{p:0} W" : null, N("gpu0.clock.core") is { } k ? $"{k:0} MHz" : null,
        }.Where(x => x is not null));
        Gpu.Show(_app.Monitor.History("gpu0.load"), "%");

        Memory.Value = N("mem.load") is { } m ? $"{m:0} %" : "—";
        Memory.Detail = N("mem.used") is { } u && N("mem.total") is { } tot ? $"{u:0.0} Go utilisés sur {tot:0.0} Go" : string.Empty;
        Memory.Show(_app.Monitor.History("mem.load"), "%");

        var disk = s.Readings.FirstOrDefault(r => r.Id.StartsWith("disk", StringComparison.Ordinal) && r.Id.EndsWith(".active", StringComparison.Ordinal));
        if (disk is not null)
        {
            var key = disk.Id[..^".active".Length];
            Disk.Value = $"{disk.Value:0} %";
            Disk.Detail = $"{disk.ComponentName} · L {N(key + ".read"):0.0} Mo/s · É {N(key + ".write"):0.0} Mo/s";
            Disk.Show(_app.Monitor.History(disk.Id), "%");
        }

        var rx = s.Readings.Where(r => r.Id.EndsWith(".rx", StringComparison.Ordinal) && r.Id.StartsWith("net.", StringComparison.Ordinal)).Sum(r => r.Value ?? 0);
        var tx = s.Readings.Where(r => r.Id.EndsWith(".tx", StringComparison.Ordinal) && r.Id.StartsWith("net.", StringComparison.Ordinal)).Sum(r => r.Value ?? 0);
        Network.Value = $"↓ {rx:0.0}  ↑ {tx:0.0}";
        Network.Detail = "Mbit/s, cartes physiques";
        var rxId = s.Readings.FirstOrDefault(r => r.Id.StartsWith("net.", StringComparison.Ordinal) && r.Id.EndsWith(".rx", StringComparison.Ordinal))?.Id;
        Network.Show(rxId is null ? [] : _app.Monitor.History(rxId), "Mbit/s reçus");

        // Processor temperature comes from the Vigie service (LibreHardwareMonitor), the graphics card's from its driver.
        var cpuTemp = N("cpu.temp");
        var gpuTemp = N("gpu0.temp");
        Temperature.Available = cpuTemp is not null || gpuTemp is not null;
        Temperature.Value = (cpuTemp ?? gpuTemp) is { } hot ? $"{hot:0} °C" : "—";
        Temperature.Detail = Temperature.Available
            ? string.Join(" · ", new[] { cpuTemp is { } a ? $"Processeur {a:0} °C" : null, gpuTemp is { } b ? $"Carte graphique {b:0} °C" : null }.Where(x => x is not null))
            : "Non disponible : service Vigie arrêté";
        Temperature.Show(_app.Monitor.History(cpuTemp is not null ? "cpu.temp" : "gpu0.temp"), "°C");

        if (!Unavailable.SequenceEqual(s.UnavailableSources))
        {
            Unavailable.Clear();
            foreach (var u2 in s.UnavailableSources)
            {
                Unavailable.Add(u2);
            }

            UnavailableText = string.Join(Environment.NewLine, s.UnavailableSources);
        }
    }

    [RelayCommand]
    private void Optimize()
    {
        MainWindow.Instance?.NavigateTo(typeof(OptimizePage));
        OptimizePage.Instance?.ViewModel.StartFromDashboard();
    }

    [RelayCommand]
    private async Task Reanalyze()
    {
        try
        {
            await _app.Analysis.AnalyzeAsync();
        }
        catch (Exception ex)
        {
            await Dialogs.InfoAsync("Analyse", "L'analyse a échoué : " + ex.Message);
        }
    }

    [RelayCommand]
    private static void OpenDiagnostics() => MainWindow.Instance?.NavigateTo(typeof(DiagnosticsPage));
}
