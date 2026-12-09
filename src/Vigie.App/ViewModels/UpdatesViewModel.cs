using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vigie.App.Services;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;

namespace Vigie.App.ViewModels;

/// <summary>One application with a newer version in the winget catalog.</summary>
public partial class UpdateRow(PackageUpdate update) : ObservableObject
{
    public PackageUpdate Update { get; } = update;

    public string Name => Update.Name;

    public string Id => Update.Id;

    public string Installed => Update.Installed;

    public string Available => Update.Available;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    private string? _result;

    public bool HasResult => Result is not null;
}

/// <summary>
/// Keeps every application current from one place: what winget can update, one by one or all at once. Drivers are
/// listed apart and never updated here. Each update is its own transaction: one failure does not undo the others.
/// </summary>
public partial class UpdatesViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private CancellationTokenSource? _run;

    public UpdatesViewModel() => _ = LoadAsync();

    public ObservableCollection<UpdateRow> Updates { get; } = [];

    public ObservableCollection<PackageUpdate> Drivers { get; } = [];

    [ObservableProperty]
    private string _status = "Recherche des mises à jour auprès de winget…";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateAllCommand), nameof(RefreshCommand), nameof(UpdateCommand))]
    private bool _busy = true;

    [ObservableProperty]
    private bool _running;

    [ObservableProperty]
    private string _headline = "…";

    [ObservableProperty]
    private bool _simulate = AppServices.Current.Settings.SimulationByDefault;

    private bool Idle => !Busy;

    private async Task LoadAsync()
    {
        Busy = true;
        Updates.Clear();
        Drivers.Clear();
        if (!_app.System.Packages.IsAvailable)
        {
            Headline = "—";
            Status = "winget (Programme d'installation d'application) est absent : installez-le depuis le Microsoft Store pour mettre vos applications à jour d'ici.";
            Busy = false;
            return;
        }

        Status = "Recherche des mises à jour auprès de winget (quelques secondes)…";
        try
        {
            var found = await Task.Run(() => _app.System.Packages.UpdatesAsync(CancellationToken.None));
            foreach (var u in found.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (AppInstallOperation.IsDriverPackage(u.Id, u.Name))
                {
                    Drivers.Add(u);
                }
                else
                {
                    Updates.Add(new UpdateRow(u));
                }
            }

            Headline = Updates.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            Status = Updates.Count == 0
                ? "Toutes les applications que winget connaît sont à jour."
                : $"{Updates.Count} application(s) ont une version plus récente. Source : catalogue winget, au {DateTime.Now:d MMMM HH:mm}.";
        }
        catch (InvalidOperationException ex)
        {
            Headline = "—";
            Status = "Recherche impossible : " + ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private Task Refresh() => LoadAsync();

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task UpdateAsync(UpdateRow? row)
    {
        if (row is null)
        {
            return;
        }

        var outcome = await Dialogs.RunWithConfirmationAsync($"Mettre à jour « {row.Name} »",
            [AppUpgradeOperation.Request(row.Id, row.Name, row.Installed, row.Available)], Simulate);
        if (outcome is not null)
        {
            row.Result = outcome.Success ? (outcome.Transactions.Any(t => t.Simulated) ? "Simulée" : $"À jour ({row.Available})") : outcome.Summary;
        }
    }

    [RelayCommand(CanExecute = nameof(Idle))]
    private async Task UpdateAllAsync()
    {
        var chosen = Updates.Where(r => r.Result is null || !r.Result.StartsWith("À jour", StringComparison.Ordinal)).ToList();
        if (chosen.Count == 0)
        {
            return;
        }

        var text = (Simulate ? "Simulation : rien ne sera modifié.\n\n" : string.Empty) +
            $"{chosen.Count} application(s) vont être mises à jour une par une, chacune par son propre programme d'installation.\n\n" +
            "• Fermez les applications concernées avant : un programme ouvert peut refuser d'être remplacé.\n" +
            "• Certaines demandent une autorisation administrateur (fenêtre Windows).\n" +
            "• Chaque mise à jour est indépendante : un échec n'annule pas les autres. Vous pouvez arrêter entre deux.\n" +
            "• Chacune peut être défaite depuis l'Historique (retour à la version d'avant, si winget la propose encore).";
        if (!await Dialogs.ConfirmAsync("Tout mettre à jour", new System.Windows.Controls.TextBlock { Text = text, TextWrapping = System.Windows.TextWrapping.Wrap, MaxWidth = 520 }, Simulate ? "Simuler" : "Mettre à jour"))
        {
            return;
        }

        Busy = true;
        Running = true;
        _run = new CancellationTokenSource();
        int done = 0, failed = 0;
        try
        {
            foreach (var row in chosen)
            {
                if (_run.IsCancellationRequested)
                {
                    break;
                }

                Status = $"Mise à jour {done + failed + 1} sur {chosen.Count} : {row.Name}";
                row.Result = "En cours…";

                // Never cancelled mid-way: an installer stopped half-way can leave a broken program. « Arrêter » waits for it.
                var outcome = await _app.Actions.RunAsync($"Mise à jour : {row.Name}", [AppUpgradeOperation.Request(row.Id, row.Name, row.Installed, row.Available)], Simulate, null, CancellationToken.None);
                row.Result = outcome.Success ? (Simulate ? "Simulée" : $"À jour ({row.Available})") : outcome.Summary;
                if (outcome.Success)
                {
                    done++;
                }
                else
                {
                    failed++;
                }
            }

            Status = $"{done} mise(s) à jour {(Simulate ? "simulée(s)" : "faite(s)")}, {failed} en échec" + (_run.IsCancellationRequested ? ", arrêt à votre demande." : ".");
        }
        finally
        {
            Running = false;
            Busy = false;
            _run.Dispose();
            _run = null;
        }
    }

    [RelayCommand]
    private void Stop()
    {
        _run?.Cancel();
        Status = "Arrêt après la mise à jour en cours…";
    }
}
