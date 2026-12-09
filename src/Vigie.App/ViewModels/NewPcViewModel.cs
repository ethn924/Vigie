using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Vigie.App.Services;
using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;

namespace Vigie.App.ViewModels;

/// <summary>One line of the comparison, with the user's choice and, for an application, how its installation went.</summary>
public partial class ProfileRow(ProfileItem item) : ObservableObject
{
    public ProfileItem Item { get; } = item;

    public bool CanSelect => Item.Status == ProfileItemStatus.ToApply && Item.Request is not null;

    [ObservableProperty]
    private bool _isSelected = item.Status == ProfileItemStatus.ToApply && item.Request is not null;

    [ObservableProperty]
    private string? _result;

    public string Change => Item.Status == ProfileItemStatus.Same ? Item.Here : $"Ici : {Item.Here}   →   Profil : {Item.Wanted}";

    public string StatusText => Item.Status switch
    {
        ProfileItemStatus.ToApply => Item.IsApp ? "À installer" : "À appliquer",
        ProfileItemStatus.Same => Item.IsApp ? "Déjà installée" : "Identique",
        _ => "Non applicable",
    };
}

public sealed record ProfileGroup(string Name, IReadOnlyList<ProfileRow> Rows);

/// <summary>
/// « New PC »: writes this PC's settings to a profile file, and on another PC compares a profile with it and applies
/// what the user ticks, through whitelisted operations (undoable from History).
/// </summary>
public partial class NewPcViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private List<ProfileRow> _settingRows = [];
    private CancellationTokenSource? _install;

    public NewPcViewModel() => Simulate = _app.Settings.SimulationByDefault;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateProfileCommand), nameof(OpenProfileCommand), nameof(ApplySettingsCommand), nameof(InstallAppsCommand))]
    private bool _busy;

    [ObservableProperty]
    private string? _status;

    [ObservableProperty]
    private string? _savedPath;

    [ObservableProperty]
    private string? _savedSummary;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplySettingsCommand), nameof(InstallAppsCommand))]
    private MachineProfile? _profile;

    [ObservableProperty]
    private string? _profileSummary;

    [ObservableProperty]
    private string? _counts;

    [ObservableProperty]
    private bool _hideSame = true;

    [ObservableProperty]
    private bool _simulate;

    [ObservableProperty]
    private bool _includeVigieSettings = true;

    [ObservableProperty]
    private bool _installing;

    public ObservableCollection<ProfileGroup> Groups { get; } = [];

    public ObservableCollection<ProfileRow> Apps { get; } = [];

    public ObservableCollection<string> ManualApps { get; } = [];

    public bool HasVigieSettings => Profile?.VigieSettings is not null;

    public string AppsHeader => Apps.Count == 0 ? "Aucune application dans ce profil." :
        $"{Apps.Count(a => a.Item.Status == ProfileItemStatus.ToApply)} à installer, {Apps.Count(a => a.Item.Status == ProfileItemStatus.Same)} déjà installée(s), {Apps.Count(a => a.Item.Status == ProfileItemStatus.NotApplicable)} exclue(s).";

    partial void OnHideSameChanged(bool value) => BuildGroups();

    partial void OnProfileChanged(MachineProfile? value) => OnPropertyChanged(nameof(HasVigieSettings));

    private bool CanStart() => !Busy;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task CreateProfileAsync()
    {
        Busy = true;
        SavedPath = null;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            var profile = await Task.Run(() => ProfileService.CaptureAsync(_app.System, SoftwareInventory.Startup(), SoftwareInventory.Applications(), $"Vigie {UpdateService.Current}", progress, CancellationToken.None));
            profile.VigieSettings = JsonSerializer.SerializeToNode(_app.Settings) as JsonObject;

            var dialog = new SaveFileDialog
            {
                Title = "Enregistrer le profil",
                FileName = $"Profil Vigie {DateTime.Now:yyyy-MM-dd}.vigie.json",
                Filter = "Profil Vigie (*.vigie.json)|*.vigie.json|Fichier JSON (*.json)|*.json",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (dialog.ShowDialog() != true)
            {
                Status = "Profil non enregistré.";
                return;
            }

            await File.WriteAllTextAsync(dialog.FileName, profile.ToJson());
            SavedPath = dialog.FileName;
            var drivers = profile.Apps.Count(a => Vigie.Operations.Ops.AppInstallOperation.IsDriverPackage(a.Id, a.Name));
            SavedSummary = string.Join(" · ", new[]
            {
                $"{profile.Preferences.Count} réglages de Windows",
                _app.System.Packages.IsAvailable ? $"{profile.Apps.Count - drivers} applications à réinstaller avec winget" + (drivers > 0 ? $" ({drivers} pilote(s) écarté(s))" : string.Empty) : "applications non relevées : winget absent",
                profile.PowerPlan is { } p ? $"plan « {p.Name} »" : null,
                profile.StartupDisabled.Count > 0 ? $"{profile.StartupDisabled.Count} programme(s) coupé(s) au démarrage" : null,
                profile.AppsNotInCatalog.Count > 0 ? $"{profile.AppsNotInCatalog.Count} programme(s) à réinstaller vous-même" : null,
            }.Where(x => x is not null));
            Status = "Copiez ce fichier sur le nouveau PC (clé USB, OneDrive, e-mail), puis ouvrez-le avec Vigie.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "Profil non créé : " + ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task OpenProfileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Ouvrir un profil Vigie",
            Filter = "Profil Vigie (*.vigie.json;*.json)|*.vigie.json;*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > 5_000_000)
            {
                throw new InvalidDataException("Fichier trop gros pour un profil Vigie.");
            }

            await LoadAsync(MachineProfile.FromJson(await File.ReadAllTextAsync(dialog.FileName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Status = ex.Message;
        }
    }

    /// <summary>Compares a profile with this PC. Also used after applying, so the page always shows what is left.</summary>
    internal async Task LoadAsync(MachineProfile profile)
    {
        Busy = true;
        try
        {
            Status = "Comparaison avec ce PC…";
            var (items, inventoryError) = await Task.Run(async () =>
            {
                PackageInventory? inventory = null;
                string? error = null;
                if (_app.System.Packages.IsAvailable && profile.Apps.Count > 0)
                {
                    try
                    {
                        inventory = await _app.System.Packages.InventoryAsync(CancellationToken.None);
                    }
                    catch (InvalidOperationException e)
                    {
                        error = e.Message;
                    }
                }

                IReadOnlyList<AppxPackage>? store = null;
                if (profile.PreinstalledKept is not null && _app.System.Appx.IsAvailable)
                {
                    try
                    {
                        store = await _app.System.Appx.ListAsync(CancellationToken.None);
                    }
                    catch (Exception e) when (e is InvalidOperationException or JsonException)
                    {
                        error = (error is null ? string.Empty : error + " ") + "Applications du Store illisibles : " + e.Message;
                    }
                }

                return (ProfileService.Compare(profile, _app.System, SoftwareInventory.Startup(), inventory, store), error);
            });

            Profile = profile;
            ProfileSummary = $"Profil du {profile.CreatedAt.LocalDateTime:d MMMM yyyy à HH:mm}" +
                (profile.CreatedWith is { } w ? $", créé avec {w}" : string.Empty) + (profile.Windows is { } os ? $" sur {os}" : string.Empty) + ".";
            _settingRows = [.. items.Where(i => !i.IsApp).Select(i => new ProfileRow(i))];
            Apps.Clear();
            foreach (var row in items.Where(i => i.IsApp).OrderBy(i => i.Status).ThenBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase).Select(i => new ProfileRow(i)))
            {
                Apps.Add(row);
            }

            ManualApps.Clear();
            foreach (var name in profile.AppsNotInCatalog)
            {
                ManualApps.Add(name);
            }

            BuildGroups();
            var toApply = items.Count(i => i.Status == ProfileItemStatus.ToApply && !i.IsApp);
            var same = items.Count(i => i.Status == ProfileItemStatus.Same && !i.IsApp);
            var na = items.Count(i => i.Status == ProfileItemStatus.NotApplicable && !i.IsApp);
            Counts = $"Réglages : {toApply} à appliquer, {same} identique(s), {na} non applicable(s).";
            OnPropertyChanged(nameof(AppsHeader));
            Status = inventoryError is null ? null : "Applications non comparées : " + inventoryError;
        }
        finally
        {
            Busy = false;
        }
    }

    private void BuildGroups()
    {
        Groups.Clear();
        foreach (var g in _settingRows.Where(r => !HideSame || r.Item.Status != ProfileItemStatus.Same).GroupBy(r => r.Item.Group))
        {
            Groups.Add(new ProfileGroup(g.Key, [.. g]));
        }
    }

    private bool CanApply() => !Busy && Profile is not null;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplySettingsAsync()
    {
        var requests = _settingRows.Where(r => r.IsSelected && r.CanSelect).Select(r => r.Item.Request!).ToList();
        var vigie = IncludeVigieSettings && Profile?.VigieSettings is not null;
        if (requests.Count == 0 && !vigie)
        {
            Status = "Aucun réglage coché.";
            return;
        }

        if (requests.Count > 0)
        {
            var outcome = await Dialogs.RunWithConfirmationAsync("Nouveau PC : réglages", requests, Simulate);
            if (outcome is null)
            {
                return;
            }
        }

        if (vigie && !Simulate)
        {
            ApplyVigieSettings(Profile!.VigieSettings!);
        }

        await LoadAsync(Profile!);
    }

    private void ApplyVigieSettings(JsonObject saved)
    {
        try
        {
            if (saved.Deserialize<AppSettings>() is not { } s)
            {
                return;
            }

            var mine = _app.Settings;
            var languageChanged = mine.Language != s.Language;
            mine.Language = s.Language is "fr-FR" or "en-US" ? s.Language : mine.Language;
            mine.SimulationByDefault = s.SimulationByDefault;
            mine.AnalyzeOnStart = s.AnalyzeOnStart;
            mine.CheckForUpdates = s.CheckForUpdates;
            mine.RefreshMs = Math.Clamp(s.RefreshMs, 500, 10_000);
            mine.DismissedRecommendations = [.. mine.DismissedRecommendations.Union(s.DismissedRecommendations)];
            _app.SaveSettings();
            _app.Analysis.NotifyViewChanged();
            Status = "Réglages de Vigie repris." + (languageChanged ? " La langue change au prochain lancement de Vigie." : string.Empty);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Status = "Réglages de Vigie non repris : " + ex.Message;
        }
    }

    [RelayCommand]
    private void SelectAllApps()
    {
        foreach (var a in Apps.Where(a => a.CanSelect))
        {
            a.IsSelected = true;
        }
    }

    [RelayCommand]
    private void SelectNoApps()
    {
        foreach (var a in Apps)
        {
            a.IsSelected = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task InstallAppsAsync()
    {
        var chosen = Apps.Where(a => a.IsSelected && a.CanSelect).ToList();
        if (chosen.Count == 0)
        {
            Status = "Aucune application cochée.";
            return;
        }

        var text = (Simulate ? "Simulation : rien ne sera installé.\n\n" : string.Empty) +
            $"{chosen.Count} application(s) vont être installées une par une depuis le catalogue winget, dans leur dernière version.\n\n" +
            "• En continuant, vous acceptez la licence de chaque application.\n" +
            "• Certaines demandent une autorisation administrateur (fenêtre Windows) pendant leur installation.\n" +
            "• Comptez quelques minutes par grosse application. Vous pouvez arrêter entre deux installations.\n" +
            "• Chaque installation peut être défaite depuis l'Historique (désinstallation).";
        if (!await Dialogs.ConfirmAsync("Installer les applications", new System.Windows.Controls.TextBlock { Text = text, TextWrapping = System.Windows.TextWrapping.Wrap, MaxWidth = 520 }, Simulate ? "Simuler" : "Installer"))
        {
            return;
        }

        Busy = true;
        Installing = true;
        _install = new CancellationTokenSource();
        var done = 0;
        var failed = 0;
        try
        {
            foreach (var row in chosen)
            {
                if (_install.IsCancellationRequested)
                {
                    break;
                }

                Status = $"Installation {done + failed + 1} sur {chosen.Count} : {row.Item.Label}";
                row.Result = "Installation en cours…";
                try
                {
                    // Never cancelled mid-way: stopping an installer half-way can leave a broken program. « Arrêter » waits for it.
                    var outcome = await _app.Actions.RunAsync($"Nouveau PC : {row.Item.Label}", [row.Item.Request!], Simulate, null, CancellationToken.None);
                    row.Result = outcome.Success ? (Simulate ? "Simulée" : "Installée") : outcome.Summary;
                    if (outcome.Success)
                    {
                        done++;
                    }
                    else
                    {
                        failed++;
                    }
                }
                catch (OperationCanceledException)
                {
                    row.Result = "Arrêtée";
                    break;
                }
            }

            Status = $"{done} application(s) {(Simulate ? "simulée(s)" : "installée(s)")}, {failed} en échec" + (_install.IsCancellationRequested ? ", installation arrêtée à votre demande." : ".");
        }
        finally
        {
            Installing = false;
            Busy = false;
            _install.Dispose();
            _install = null;
        }

        var summary = Status;
        await LoadAsync(Profile!);
        Status = summary;
    }

    [RelayCommand]
    private void StopInstall()
    {
        _install?.Cancel();
        Status = "Arrêt après l'installation en cours…";
    }

    [RelayCommand]
    private void ShowFile()
    {
        if (SavedPath is not null && File.Exists(SavedPath))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{SavedPath}\"") { UseShellExecute = true });
        }
    }

    [RelayCommand]
    private static void OpenLink(string? target) => Dialogs.Open(target);
}
