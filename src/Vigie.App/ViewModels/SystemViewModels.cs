using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vigie.App.Services;
using Vigie.Collectors;
using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;

namespace Vigie.App.ViewModels;

// ------------------------------------------------------------------------------------------------ Diagnostics

public sealed record CrashView(string When, string What, string Detail);

public partial class DiagnosticsViewModel : ObservableObject
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly AppServices _app = AppServices.Current;

    public DiagnosticsViewModel()
    {
        _app.Analysis.Changed += () => Application.Current.Dispatcher.BeginInvoke(Load);
        Load();
    }

    public ObservableCollection<Finding> Findings { get; } = [];

    public ObservableCollection<CrashView> Crashes { get; } = [];

    public ObservableCollection<string> Boots { get; } = [];

    [ObservableProperty]
    private string _scope = "Analyse en cours…";

    private void Load()
    {
        if (_app.Analysis.Latest is not { } r)
        {
            return;
        }

        Findings.Clear();
        foreach (var f in r.Findings.OrderByDescending(f => f.Severity).ThenBy(f => f.Certainty))
        {
            Findings.Add(f);
        }

        Crashes.Clear();
        foreach (var c in r.Snapshot.Events.Crashes.OrderByDescending(c => c.At))
        {
            var code = c.Data.TryGetValue("BugcheckCode", out var b) ? b : null;
            var detail = code is not null && uint.TryParse(code, out var n) && EventDiagnostics.BugChecks.TryGetValue(n, out var bc)
                ? $"{bc.Name} (0x{n:X}) — {bc.Meaning}"
                : ReportExporter.Mask(c.Message.Split('\n')[0], _app.Settings.ShowSensitive);
            Crashes.Add(new CrashView(c.At.ToString("g", Fr), $"{c.Provider} ({c.Id})", detail));
        }

        Boots.Clear();
        foreach (var bt in r.Snapshot.Events.BootTimes.OrderByDescending(x => x.At).Take(10))
        {
            Boots.Add($"{bt.At.ToString("g", Fr)} : démarrage en {bt.Seconds:0.0} s");
        }

        if (Boots.Count == 0)
        {
            Boots.Add("Durées de démarrage non disponibles : le journal Diagnostics-Performance n'est lisible qu'avec le service Vigie ou en administrateur.");
            _ = BootsFromServiceAsync();
        }

        Scope = $"{r.Findings.Count} constat(s) sur les {r.Snapshot.Events.DaysScanned} derniers jours de journaux, plus l'état actuel du PC."
            + (r.Snapshot.Events.Errors.Count > 0 ? " Lectures incomplètes : " + string.Join(" ; ", r.Snapshot.Events.Errors) : string.Empty);
    }

    /// <summary>The service reads the boot log with system rights; the app itself cannot.</summary>
    private async Task BootsFromServiceAsync()
    {
        try
        {
            if (!_app.ServiceClient.Connected || await _app.ServiceClient.AskAsync<ServiceBoots>(ServiceProtocol.Boots) is not { } b)
            {
                return;
            }

            if (b.Boots.Count > 0)
            {
                Boots.Clear();
                foreach (var bt in b.Boots.OrderByDescending(x => x.At).Take(10))
                {
                    Boots.Add($"{bt.At.ToString("g", Fr)} : démarrage en {bt.Seconds:0.0} s (source : service Vigie)");
                }
            }
            else if (b.Error is { } e)
            {
                Boots.Clear();
                Boots.Add("Durées de démarrage non disponibles : " + e);
            }
        }
        catch (Exception ex)
        {
            App.Log("Durées de démarrage via le service", ex);
        }
    }

    [RelayCommand]
    private async Task Refresh()
    {
        try
        {
            await _app.Analysis.AnalyzeAsync();
        }
        catch (Exception ex)
        {
            await Dialogs.InfoAsync("Diagnostic", ex.Message);
        }
    }
}

// ------------------------------------------------------------------------------------------------ Startup and apps

public partial class StartupItem(StartupEntry entry) : ObservableObject
{
    public StartupEntry Entry { get; } = entry;

    public string Name => Entry.Name;

    public string Publisher => Entry.Publisher ?? "Éditeur inconnu";

    public string Command => ReportExporter.Mask(Entry.Command, AppServices.Current.Settings.ShowSensitive);

    public string Where => Entry.Location switch
    {
        StartupLocation.RunCurrentUser => "Registre (utilisateur)",
        StartupLocation.RunLocalMachine or StartupLocation.RunLocalMachine32 => "Registre (tous les utilisateurs, administrateur)",
        StartupLocation.StartupFolderUser => "Dossier Démarrage (utilisateur)",
        _ => "Dossier Démarrage (tous les utilisateurs)",
    };

    [ObservableProperty]
    private bool _enabled = entry.Enabled;
}

public partial class StartupViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private readonly ProcessMonitor _processes = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private List<InstalledApp> _apps = [];
    private bool _reverting;

    public StartupViewModel()
    {
        _timer.Tick += (_, _) => SampleProcesses();
        LoadAsync();
    }

    public ObservableCollection<StartupItem> Startup { get; } = [];

    public ObservableCollection<ProcessInfo> Processes { get; } = [];

    public ObservableCollection<InstalledApp> Apps { get; } = [];

    public ObservableCollection<InstalledApp> Suites { get; } = [];

    public ObservableCollection<ServiceInfo> Services { get; } = [];

    public IReadOnlyList<ProcessPriority> Priorities { get; } = [ProcessPriority.Idle, ProcessPriority.BelowNormal, ProcessPriority.Normal, ProcessPriority.AboveNormal, ProcessPriority.High];

    [ObservableProperty]
    private ProcessInfo? _selectedProcess;

    [ObservableProperty]
    private ProcessPriority _priority = ProcessPriority.Normal;

    [ObservableProperty]
    private string _appFilter = string.Empty;

    [ObservableProperty]
    private bool _monitorProcesses;

    [ObservableProperty]
    private string _appsSummary = string.Empty;

    partial void OnAppFilterChanged(string value) => FilterApps();

    partial void OnMonitorProcessesChanged(bool value)
    {
        if (value)
        {
            SampleProcesses();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private async void LoadAsync()
    {
        var (startup, apps, services) = await Task.Run(() => (SoftwareInventory.Startup(), SoftwareInventory.Applications(), SoftwareInventory.Services()));
        Startup.Clear();
        foreach (var s in startup.OrderByDescending(s => s.Enabled).ThenBy(s => s.Name))
        {
            var item = new StartupItem(s);
            item.PropertyChanged += async (_, e) =>
            {
                if (e.PropertyName == nameof(StartupItem.Enabled) && !_reverting)
                {
                    await ToggleAsync(item);
                }
            };
            Startup.Add(item);
        }

        _apps = [.. apps.OrderBy(a => a.Name)];
        Suites.Clear();
        foreach (var s in SoftwareInventory.OptimizerSuites(apps))
        {
            Suites.Add(s);
        }

        Services.Clear();
        foreach (var s in services.Where(s => !s.Microsoft && s.IsRunning).OrderBy(s => s.DisplayName))
        {
            Services.Add(s);
        }

        AppsSummary = $"{_apps.Count} applications installées · {Services.Count} services tiers en cours d'exécution";
        FilterApps();
        SampleProcesses();
    }

    private async Task ToggleAsync(StartupItem item)
    {
        var outcome = await Dialogs.RunWithConfirmationAsync(item.Enabled ? $"Lancer « {item.Name} » au démarrage" : $"Ne plus lancer « {item.Name} » au démarrage",
            [StartupToggleOperation.Request(item.Entry, item.Enabled)], _app.Settings.SimulationByDefault);
        if (outcome is null || !outcome.Success || outcome.Transactions.Any(t => t.Simulated))
        {
            _reverting = true;
            item.Enabled = !item.Enabled;
            _reverting = false;
        }
    }

    private void SampleProcesses()
    {
        var keep = SelectedProcess?.Pid;
        var list = _processes.Sample().OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.PrivateBytes).Take(25).ToList();
        Processes.Clear();
        foreach (var p in list)
        {
            Processes.Add(p);
        }

        SelectedProcess = Processes.FirstOrDefault(p => p.Pid == keep);
    }

    private void FilterApps()
    {
        Apps.Clear();
        foreach (var a in _apps.Where(a => AppFilter.Length == 0 || a.Name.Contains(AppFilter, StringComparison.OrdinalIgnoreCase) ||
            (a.Publisher?.Contains(AppFilter, StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            Apps.Add(a);
        }
    }

    [RelayCommand]
    private async Task ApplyPriority()
    {
        if (SelectedProcess is not { } p)
        {
            return;
        }

        await Dialogs.RunWithConfirmationAsync($"Priorité de {p.Name}", [OperationRequest.Of(ProcessTuningOperation.OpId, ("pid", p.Pid.ToString(CultureInfo.InvariantCulture)), ("priority", Priority.ToString()))],
            _app.Settings.SimulationByDefault);
        SampleProcesses();
    }

    [RelayCommand]
    private void Reload() => LoadAsync();

    public static string Size(long bytes) => Units.Bytes(bytes);
}

// ------------------------------------------------------------------------------------------------ Gaming

public partial class GameItem(GameInfo game, GpuPreference? current) : ObservableObject
{
    public GameInfo Game { get; } = game;

    public string Name => Game.Name;

    public string Launcher => Game.Launcher;

    public bool HasExecutable => Game.Executable is not null && File.Exists(Game.Executable);

    public string Executable => Game.Executable is null ? "Exécutable non identifié"
        : Path.GetFileName(Game.Executable) + (Game.ExecutableGuessed ? " (probable)" : string.Empty);

    [ObservableProperty]
    private int _preference = current?.Preference ?? 0;
}

public partial class GamingViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;

    public GamingViewModel() => Load();

    public ObservableCollection<GameItem> Games { get; } = [];

    public IReadOnlyList<string> PreferenceLabels { get; } = ["Laisser Windows décider", "Économie d'énergie (GPU intégré)", "Hautes performances (GPU dédié)"];

    [ObservableProperty]
    private bool? _gameMode;

    [ObservableProperty]
    private bool? _hags;

    [ObservableProperty]
    private bool? _backgroundRecording;

    [ObservableProperty]
    private bool _hagsSupported;

    [ObservableProperty]
    private GameItem? _selectedGame;

    private async void Load()
    {
        var (settings, games) = await Task.Run(() => (GamingState.Settings(), GamingState.InstalledGames()));
        GameMode = settings.GameModeEnabled;
        Hags = settings.HagsEnabled;
        BackgroundRecording = settings.BackgroundRecording;
        HagsSupported = _app.System.Registry.Get(RegistryRoot.LocalMachine, GamingState.GraphicsDriversKey, "HwSchMode") is not null;
        Games.Clear();
        foreach (var g in games.OrderBy(g => g.Name))
        {
            Games.Add(new GameItem(g, settings.GpuPreferences.FirstOrDefault(p => string.Equals(p.Executable, g.Executable, StringComparison.OrdinalIgnoreCase))));
        }
    }

    private async Task RunAsync(string title, OperationRequest request)
    {
        await Dialogs.RunWithConfirmationAsync(title, [request], _app.Settings.SimulationByDefault);
        Load();
    }

    [RelayCommand]
    private Task ToggleGameMode() => RunAsync("Mode Jeu", OperationRequest.Of(GameModeOperation.OpId, ("enabled", GameMode == true ? "false" : "true")));

    [RelayCommand]
    private Task ToggleHags() => RunAsync("Planification GPU matérielle", OperationRequest.Of(HagsOperation.OpId, ("enabled", Hags == true ? "false" : "true")));

    [RelayCommand]
    private Task ToggleRecording() =>
        RunAsync("Enregistrement en arrière-plan", OperationRequest.Of(BackgroundRecordingOperation.OpId, ("enabled", BackgroundRecording == true ? "false" : "true")));

    [RelayCommand]
    private Task ApplyGpuPreference()
    {
        if (SelectedGame is not { HasExecutable: true } g)
        {
            return Dialogs.InfoAsync("Préférence GPU", "Choisissez un jeu dont l'exécutable a été identifié.");
        }

        return RunAsync($"Préférence GPU de {g.Name}",
            OperationRequest.Of(GpuPreferenceOperation.OpId, ("exe", g.Game.Executable!), ("preference", g.Preference.ToString(CultureInfo.InvariantCulture))));
    }
}
