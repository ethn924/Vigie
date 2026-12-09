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

/// <summary>One preinstalled extra found on this account, with the reason Vigie gives for removing it.</summary>
public partial class PreinstalledRow(PreinstalledApp app, AppxPackage package) : ObservableObject
{
    public PreinstalledApp App { get; } = app;

    public AppxPackage Package { get; } = package;

    public string Label => App.Label;

    public string Why => App.Why;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private string? _result;

    public bool HasResult => Result is not null;
}

public partial class StartupViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private List<AppRow> _apps = [];
    private bool _reverting;

    public StartupViewModel()
    {
        LoadAsync();
    }

    public ObservableCollection<StartupItem> Startup { get; } = [];

    public ObservableCollection<AppRow> Apps { get; } = [];

    public ObservableCollection<InstalledApp> Suites { get; } = [];

    public ObservableCollection<ServiceInfo> Services { get; } = [];

    public ObservableCollection<PreinstalledRow> Preinstalled { get; } = [];

    [ObservableProperty]
    private string _preinstalledState = "Recherche des applications préinstallées…";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemovePreinstalledCommand))]
    private bool _removing;

    [ObservableProperty]
    private string _appFilter = string.Empty;

    [ObservableProperty]
    private string _appsSummary = string.Empty;

    [ObservableProperty]
    private string _uninstallState = "Recherche des applications que winget sait désinstaller…";

    partial void OnAppFilterChanged(string value) => FilterApps();

    private async void LoadAsync()
    {
        var (startup, apps, services) = await Task.Run(() => (SoftwareInventory.Startup(), SoftwareInventory.Applications(), SoftwareInventory.Services()));
        Startup.Clear();
        // Leftover values such as "1" launch nothing: listing them as programs would only confuse.
        foreach (var s in startup.Where(s => LaunchesSomething(s.Command)).OrderByDescending(s => s.Enabled).ThenBy(s => s.Name))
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

        _apps = [.. apps.OrderBy(a => a.Name).Select(a => new AppRow(a))];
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
        await LoadPreinstalledAsync();
        await MatchWingetAsync();
    }

    /// <summary>Store applications of this user that are on Vigie's list of removable extras.</summary>
    private async Task LoadPreinstalledAsync()
    {
        Preinstalled.Clear();
        if (!_app.System.Appx.IsAvailable)
        {
            PreinstalledState = "Windows PowerShell est absent : applications du Store illisibles.";
            return;
        }

        try
        {
            var packages = await Task.Run(() => _app.System.Appx.ListAsync(CancellationToken.None));
            foreach (var p in packages.Where(p => PreinstalledApps.Find(p.Name) is not null).OrderBy(p => PreinstalledApps.Find(p.Name)!.Label))
            {
                Preinstalled.Add(new PreinstalledRow(PreinstalledApps.Find(p.Name)!, p));
            }

            PreinstalledState = Preinstalled.Count == 0
                ? "Aucune application superflue de la liste de Vigie sur ce compte : rien à retirer."
                : $"{Preinstalled.Count} application(s) ajoutée(s) par Windows. Cochez celles dont vous ne vous servez pas. Source : liste des applications du Store de votre compte.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException)
        {
            PreinstalledState = "Applications du Store illisibles : " + ex.Message;
        }
    }

    private bool CanRemove => !Removing;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemovePreinstalledAsync()
    {
        var chosen = Preinstalled.Where(r => r.IsSelected && r.Result is null).ToList();
        if (chosen.Count == 0)
        {
            PreinstalledState = "Aucune application cochée.";
            return;
        }

        var simulate = _app.Settings.SimulationByDefault;
        var text = (simulate ? "Simulation : rien ne sera retiré.\n\n" : string.Empty) +
            $"{chosen.Count} application(s) vont être retirées pour votre compte : " + string.Join(", ", chosen.Select(c => c.Label)) + ".\n\n" +
            "• Les autres comptes du PC les gardent.\n" +
            "• Chacune peut être défaite depuis l'Historique (réinstallation depuis ses fichiers, ou le Microsoft Store).";
        if (!await Dialogs.ConfirmAsync("Retirer les applications préinstallées", new System.Windows.Controls.TextBlock { Text = text, TextWrapping = System.Windows.TextWrapping.Wrap, MaxWidth = 520 }, simulate ? "Simuler" : "Retirer"))
        {
            return;
        }

        Removing = true;
        int done = 0, failed = 0;
        try
        {
            foreach (var row in chosen)
            {
                row.Result = "En cours…";
                var outcome = await _app.Actions.RunAsync($"Retrait : {row.Label}", [PreinstalledRemoveOperation.Request(row.Package.Name)], simulate, null, CancellationToken.None);
                row.Result = outcome.Success ? (simulate ? "Simulée" : "Retirée") : outcome.Summary;
                _ = outcome.Success ? done++ : failed++;
            }

            PreinstalledState = $"{done} application(s) {(simulate ? "simulée(s)" : "retirée(s)")}, {failed} en échec.";
        }
        finally
        {
            Removing = false;
        }
    }

    /// <summary>Which listed applications winget knows (same name), so they can be uninstalled from here.</summary>
    private async Task MatchWingetAsync()
    {
        if (!_app.System.Packages.IsAvailable)
        {
            UninstallState = "winget est absent : désinstallez depuis Paramètres de Windows › Applications.";
            return;
        }

        try
        {
            var inventory = await Task.Run(() => _app.System.Packages.InventoryAsync(CancellationToken.None));
            var byName = inventory.Packages.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
            foreach (var row in _apps)
            {
                row.WingetId = byName.TryGetValue(row.Name, out var id) && !AppUninstallOperation.IsProtected(id, row.Name) ? id : null;
            }

            var count = _apps.Count(a => a.WingetId is not null);
            UninstallState = $"{count} application(s) se désinstallent d'ici (reconnues par winget). Les autres : Paramètres de Windows › Applications.";
        }
        catch (InvalidOperationException ex)
        {
            UninstallState = "Désinstallation depuis Vigie indisponible : " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task UninstallAsync(AppRow? row)
    {
        if (row?.WingetId is not { } id)
        {
            return;
        }

        var outcome = await Dialogs.RunWithConfirmationAsync($"Désinstaller « {row.Name} »", [AppUninstallOperation.Request(id, row.Name)], _app.Settings.SimulationByDefault);
        if (outcome is { Success: true } && !outcome.Transactions.Any(t => t.Simulated))
        {
            LoadAsync();
        }
    }

    [RelayCommand]
    private static void OpenAppsSettings() => Dialogs.Open("ms-settings:appsfeatures");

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
    private void Reload() => LoadAsync();

    internal static bool LaunchesSomething(string command) =>
        command.Contains('\\') || command.Contains('/') || command.Contains(".exe", StringComparison.OrdinalIgnoreCase)
        || command.Contains(".lnk", StringComparison.OrdinalIgnoreCase);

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

/// <summary>An installed application, and its winget identifier when winget can uninstall it.</summary>
public partial class AppRow(InstalledApp app) : ObservableObject
{
    public InstalledApp App { get; } = app;

    public string Name => App.Name;

    public string? Version => App.Version;

    public string? Publisher => App.Publisher;

    public DateTimeOffset? InstalledOn => App.InstalledOn;

    public long? SizeBytes => App.SizeBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUninstall))]
    private string? _wingetId;

    public bool CanUninstall => WingetId is not null;
}
