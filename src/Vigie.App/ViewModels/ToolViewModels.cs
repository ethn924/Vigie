using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Vigie.App.Localization;
using Vigie.App.Services;
using Vigie.Collectors;
using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Vigie.Operations.Ops;

namespace Vigie.App.ViewModels;

/// <summary>Collects operation progress lines for a page log, on the UI thread.</summary>
internal sealed class LogProgress(ObservableCollection<string> sink) : IProgress<TransactionProgress>
{
    public void Report(TransactionProgress value) =>
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            sink.Insert(0, $"{DateTime.Now:HH:mm:ss}  {value.OperationTitle} : {value.Message}");
            while (sink.Count > 300)
            {
                sink.RemoveAt(sink.Count - 1);
            }
        });
}

// ------------------------------------------------------------------------------------------------ Network

public sealed record PingView(string Label, string Target, string Average, string Jitter, string Loss, Brush Brush);

public sealed record DnsView(string Label, string Server, string Median, string Failures, bool Configured);

public partial class NetworkViewModel : ObservableObject
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly AppServices _app = AppServices.Current;

    public NetworkViewModel()
    {
        _app.Analysis.Changed += () => Application.Current.Dispatcher.BeginInvoke(LoadAdapters);
        LoadAdapters();
    }

    public ObservableCollection<string> Adapters { get; } = [];

    public ObservableCollection<PingView> Pings { get; } = [];

    public ObservableCollection<DnsView> Dns { get; } = [];

    [ObservableProperty]
    private bool _isMeasuring;

    [ObservableProperty]
    private string _status = "Aucune mesure lancée. La mesure envoie des pings (ICMP) et quelques requêtes DNS publiques, rien d'autre.";

    private void LoadAdapters()
    {
        Adapters.Clear();
        if (_app.Analysis.Latest is not { } r)
        {
            Adapters.Add("Analyse en cours…");
            return;
        }

        foreach (var n in r.Snapshot.Nics.OrderByDescending(n => n.Connected))
        {
            var link = n.LinkMbps is { } l ? Speed(l) : "vitesse inconnue";
            var max = n.MaxMbps is { } m && n.LinkMbps is { } l2 && m > l2 * 1.2 ? $" (la carte accepte {Speed(m)})" : string.Empty;
            Adapters.Add($"{n.Name} — {(n.Connected ? "connecté" : "déconnecté")} · {n.Medium ?? "type inconnu"} · {link}{max}");
        }

        if (Adapters.Count == 0)
        {
            Adapters.Add("Aucune carte réseau physique détectée.");
        }
    }

    private static string Speed(double mbps) => mbps >= 1000 ? $"{mbps / 1000:0.#} Gbit/s" : $"{mbps:0} Mbit/s";

    [RelayCommand]
    private async Task Measure()
    {
        if (IsMeasuring)
        {
            return;
        }

        IsMeasuring = true;
        Pings.Clear();
        Dns.Clear();
        try
        {
            Status = "Mesure de la latence (20 pings par cible)…";
            var targets = new List<(string Target, string Label)>();
            if (NetworkDiagnostics.Gateway() is { } gw)
            {
                targets.Add((gw.ToString(), "Box / routeur (passerelle)"));
            }

            targets.Add(("1.1.1.1", "Internet (Cloudflare)"));
            targets.Add(("8.8.8.8", "Internet (Google)"));
            var results = await Task.WhenAll(targets.Select(t => NetworkDiagnostics.PingAsync(t.Target, t.Label)));
            foreach (var p in results)
            {
                var brush = p.Received == 0 || p.LossPercent >= 5 ? "BadBrush" : p.LossPercent > 0 || (p.JitterMs ?? 0) > 10 ? "WarnBrush" : "GoodBrush";
                Pings.Add(new PingView(p.Label, Mask(p.Target), p.AvgMs is { } a ? $"{a:0} ms" : "—", p.JitterMs is { } j ? $"{j:0.0} ms" : "—",
                    $"{p.LossPercent.ToString("0", Fr)} %", (Brush)Application.Current.Resources[brush]));
            }

            Status = "Mesure du temps de réponse DNS…";
            var servers = NetworkDiagnostics.ConfiguredDns().Select(a => (a, "DNS configuré", true)).ToList();
            foreach (var (ip, label) in new[] { ("1.1.1.1", "Cloudflare"), ("8.8.8.8", "Google"), ("9.9.9.9", "Quad9") })
            {
                if (servers.All(s => s.a.ToString() != ip))
                {
                    servers.Add((IPAddress.Parse(ip), label, false));
                }
            }

            foreach (var (ip, label, configured) in servers)
            {
                var d = await NetworkDiagnostics.TimeDnsAsync(ip, label, configured);
                Dns.Add(new DnsView(label, Mask(d.Server), d.MedianMs is { } m ? $"{m:0} ms" : "pas de réponse", $"{d.Failures}/{d.Attempts}", configured));
            }

            var best = Dns.Where(d => d.Median.EndsWith(" ms", StringComparison.Ordinal)).OrderBy(d => double.Parse(d.Median[..^3], Fr)).FirstOrDefault();
            var current = Dns.FirstOrDefault(d => d.Configured);
            Status = $"Mesure terminée à {DateTime.Now:HH:mm}." + (best is not null && current is not null && best != current &&
                double.TryParse(current.Median.Replace(" ms", string.Empty, StringComparison.Ordinal), NumberStyles.Float, Fr, out var cm) &&
                double.Parse(best.Median[..^3], Fr) + 15 < cm
                    ? $" {best.Label} répond nettement plus vite que votre DNS actuel ; changer de DNS ne modifie que le temps d'ouverture d'un nouveau site, pas le débit ni la latence en jeu. Réglage manuel : Paramètres > Réseau > Propriétés de la connexion."
                    : " Votre DNS actuel répond correctement : aucun changement utile.");
        }
        catch (Exception ex)
        {
            Status = "Mesure interrompue : " + ex.Message;
        }
        finally
        {
            IsMeasuring = false;
        }
    }

    private string Mask(string address) =>
        _app.Settings.ShowSensitive || address is "1.1.1.1" or "8.8.8.8" or "9.9.9.9" ? address : "adresse locale masquée";

    [RelayCommand]
    private Task FlushDns() =>
        Dialogs.RunWithConfirmationAsync("Vider le cache DNS", [OperationRequest.Of(FlushDnsOperation.OpId)], _app.Settings.SimulationByDefault);

    [RelayCommand]
    private static void OpenNetworkSettings() => Dialogs.Open("ms-settings:network-status");
}

// ------------------------------------------------------------------------------------------------ Maintenance

public sealed partial class VolumeItem(VolumeFact v) : ObservableObject
{
    public VolumeFact Fact { get; } = v;

    public string Name => $"{Fact.Letter}:  {Fact.Label}".TrimEnd();

    public string Media => Fact.Media switch
    {
        DriveMedia.Ssd => "SSD",
        DriveMedia.Hdd => "Disque dur",
        _ => "Type inconnu",
    };

    public string Space => $"{Units.Bytes(Fact.FreeBytes)} libres sur {Units.Bytes(Fact.SizeBytes)} ({Fact.FreePercent:0} %)";

    public double UsedPercent => 100 - Fact.FreePercent;

    public string Action => Fact.Media switch
    {
        DriveMedia.Ssd => "TRIM",
        DriveMedia.Hdd => "Défragmenter",
        _ => "Non proposé",
    };

    public bool CanOptimize => Fact.Media != DriveMedia.Unknown && !Fact.Removable;
}

public sealed partial class CleanupItem(CleanupEstimate e) : ObservableObject
{
    public CleanupEstimate Estimate { get; } = e;

    public string Label => Estimate.Target switch
    {
        CleanupTarget.UserTemp => "Fichiers temporaires de l'utilisateur",
        CleanupTarget.WindowsTemp => "Fichiers temporaires de Windows",
        CleanupTarget.WindowsUpdateDownloads => "Téléchargements de Windows Update déjà installés",
        CleanupTarget.CrashDumps => "Rapports de plantage (minidumps)",
        CleanupTarget.ThumbnailCache => "Cache des miniatures",
        _ => Estimate.Target.ToString(),
    };

    public string Size => $"{Units.Bytes(Estimate.Bytes)} · {Estimate.Files} fichier(s) de plus de 7 jours";

    public string Detail => Estimate.Largest.Count == 0
        ? string.Empty
        : "Plus gros dossiers : " + string.Join(" ; ", Estimate.Largest.Take(4).Select(l => $"{ReportExporter.Mask(l.Folder, AppServices.Current.Settings.ShowSensitive)} ({Units.Bytes(l.Bytes)})"));

    [ObservableProperty]
    private bool _isSelected = e.Bytes >= 200L * 1024 * 1024;
}

public sealed record RepairItem(RepairTool Tool, string Label, string Description, string Duration);

public partial class MaintenanceViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;

    public MaintenanceViewModel()
    {
        _app.Analysis.Changed += () => Application.Current.Dispatcher.BeginInvoke(Load);
        Load();
    }

    public ObservableCollection<VolumeItem> Volumes { get; } = [];

    public ObservableCollection<CleanupItem> Cleanup { get; } = [];

    public ObservableCollection<string> Log { get; } = [];

    public ObservableCollection<string> DiskHealth { get; } = [];

    public IReadOnlyList<RepairItem> RepairTools { get; } =
    [
        new(RepairTool.SfcVerifyOnly, "Vérifier les fichiers système (SFC, lecture seule)", "Compare les fichiers protégés de Windows à leur version d'origine, sans rien réparer.", "5 à 15 min"),
        new(RepairTool.SfcScanNow, "Réparer les fichiers système (SFC /scannow)", "Remplace les fichiers protégés corrompus par la copie saine du magasin de composants.", "5 à 20 min"),
        new(RepairTool.DismCheckHealth, "État de l'image Windows (DISM, rapide)", "Lit l'indicateur de corruption déjà enregistré. Ne modifie rien.", "moins d'1 min"),
        new(RepairTool.DismScanHealth, "Analyser l'image Windows (DISM /ScanHealth)", "Analyse complète du magasin de composants. Ne modifie rien.", "5 à 15 min"),
        new(RepairTool.DismRestoreHealth, "Réparer l'image Windows (DISM /RestoreHealth)", "Répare le magasin de composants, en téléchargeant au besoin depuis Windows Update.", "10 à 40 min"),
        new(RepairTool.ChkdskScan, "Vérifier le système de fichiers de C: (CHKDSK /scan)", "Analyse en ligne, sans redémarrage ni verrouillage du disque.", "2 à 15 min"),
    ];

    [ObservableProperty]
    private RepairItem? _selectedRepair;

    [ObservableProperty]
    private string _restoreDescription = "Vigie — point de restauration manuel";

    [ObservableProperty]
    private string _trimTask = "État inconnu";

    [ObservableProperty]
    private bool? _trimTaskEnabled;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _cleanupTotal = string.Empty;

    private void Load()
    {
        if (_app.Analysis.Latest is not { } r)
        {
            return;
        }

        Volumes.Clear();
        foreach (var v in r.Snapshot.Volumes.OrderBy(v => v.Letter))
        {
            Volumes.Add(new VolumeItem(v));
        }

        Cleanup.Clear();
        foreach (var c in r.Snapshot.Cleanup.Where(c => c.Bytes > 0).OrderByDescending(c => c.Bytes))
        {
            Cleanup.Add(new CleanupItem(c));
        }

        CleanupTotal = Cleanup.Count == 0
            ? "Rien à nettoyer : aucun fichier de plus de 7 jours dans les emplacements sûrs."
            : $"{Units.Bytes(Cleanup.Sum(c => c.Estimate.Bytes))} récupérables au total. Seuls les fichiers de plus de 7 jours, non verrouillés, sont supprimés. Suppression définitive (pas de corbeille).";

        _ = RefreshDiskHealth();
        var t = r.Snapshot.Trim;
        TrimTaskEnabled = t.Found ? t.Enabled : null;
        TrimTask = !t.Found
            ? "Tâche introuvable sur ce PC."
            : (t.Enabled == true ? "Activée" : "Désactivée") + (t.LastRun is { } lr && lr.Year > 2000 ? $" · dernière exécution le {lr:d}" : " · jamais exécutée");
    }

    private async Task RunAsync(string title, IReadOnlyList<OperationRequest> items)
    {
        IsBusy = true;
        try
        {
            var outcome = await Dialogs.RunWithConfirmationAsync(title, items, _app.Settings.SimulationByDefault, new LogProgress(Log));
            if (outcome is not null)
            {
                Log.Insert(0, $"{DateTime.Now:HH:mm:ss}  {outcome.Summary}");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task Optimize(VolumeItem? v) =>
        v is not { CanOptimize: true }
            ? Dialogs.InfoAsync("Optimisation", "Type de disque inconnu ou amovible : Vigie ne lance rien à l'aveugle.")
            : RunAsync($"{v.Action} de {v.Fact.Letter}:", [OperationRequest.Of(OptimizeVolumeOperation.OpId, ("drive", v.Fact.Letter.ToString()))]);

    [RelayCommand]
    private Task CreateRestorePoint() =>
        RunAsync("Point de restauration", [OperationRequest.Of(RestorePointOperation.OpId, ("description", RestoreDescription.Trim()))]);

    [RelayCommand]
    private void SelectRepair(RepairItem? item) => SelectedRepair = item;

    /// <summary>SMART and Windows reliability counters, read by the service (system rights needed).</summary>
    [RelayCommand]
    private async Task RefreshDiskHealth()
    {
        DiskHealth.Clear();
        if (!_app.ServiceClient.Connected)
        {
            DiskHealth.Add("Non disponible : la santé des disques (SMART) est lue par le service Vigie, qui n'est pas connecté.");
            return;
        }

        try
        {
            var r = await _app.ServiceClient.AskAsync<ServiceDisks>(ServiceProtocol.Disks);
            if (r is null || r.Error is not null)
            {
                DiskHealth.Add("Lecture impossible : " + (r?.Error ?? "pas de réponse du service."));
                return;
            }

            foreach (var d in r.Disks)
            {
                var parts = new List<string>();
                if (d.TemperatureC is { } t) parts.Add($"{t:0} °C" + (d.TemperatureMaxC is { } tm ? $" (max. {tm:0} °C)" : string.Empty));
                if (d.WearPercent is { } w) parts.Add($"usure {w:0} %");
                if (d.AvailableSparePercent is { } sp) parts.Add($"réserve {sp:0} %");
                if (d.PowerOnHours is { } h) parts.Add($"{h:N0} h de fonctionnement");
                if (d.DataWrittenGb is { } dw) parts.Add($"{dw:N0} Go écrits");
                if (d.ReadErrorsUncorrected is > 0) parts.Add($"{d.ReadErrorsUncorrected} erreur(s) de lecture non corrigée(s)");
                else if (d.ReadErrorsTotal is not null) parts.Add("aucune erreur non corrigée");
                DiskHealth.Add($"{d.Model} : " + (parts.Count == 0 ? d.Note ?? "aucune donnée" : string.Join(" · ", parts)) + $"  [{d.Source}]");
            }
        }
        catch (Exception ex)
        {
            DiskHealth.Add("Lecture impossible : " + ex.Message);
        }
    }

    [RelayCommand]
    private Task Repair()
    {
        if (SelectedRepair is not { } t)
        {
            return Dialogs.InfoAsync("Réparation", "Choisissez d'abord un outil.");
        }

        var req = t.Tool == RepairTool.ChkdskScan
            ? OperationRequest.Of(RepairOperation.OpId, ("tool", t.Tool.ToString()), ("drive", "C"))
            : OperationRequest.Of(RepairOperation.OpId, ("tool", t.Tool.ToString()));
        return RunAsync(t.Label, [req]);
    }

    [RelayCommand]
    private Task Clean()
    {
        var chosen = Cleanup.Where(c => c.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            return Dialogs.InfoAsync("Nettoyage", "Cochez au moins un emplacement.");
        }

        return RunAsync("Nettoyage des fichiers inutiles",
            [.. chosen.Select(c => OperationRequest.Of(TempCleanupOperation.OpId, ("target", c.Estimate.Target.ToString()), ("minAgeHours", "168")))]);
    }

    [RelayCommand]
    private Task ToggleTrimTask() =>
        RunAsync(TrimTaskEnabled == true ? "Désactiver l'optimisation planifiée" : "Activer l'optimisation planifiée",
            [OperationRequest.Of(ScheduledTaskOperation.OpId, ("task", ScheduledTaskOperation.DriveOptimization), ("enabled", TrimTaskEnabled == true ? "false" : "true"))]);

    [RelayCommand]
    private async Task Rescan()
    {
        try
        {
            await _app.Analysis.AnalyzeAsync();
        }
        catch (Exception ex)
        {
            await Dialogs.InfoAsync("Maintenance", ex.Message);
        }
    }
}

// ------------------------------------------------------------------------------------------------ Security

public sealed record CheckView(string Label, string Value, string State, Brush Brush, string Source, string? Note);

public partial class SecurityViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;

    public SecurityViewModel()
    {
        _app.Analysis.Changed += () => Application.Current.Dispatcher.BeginInvoke(LoadMyths);
        LoadMyths();
        _ = Reload();
    }

    public ObservableCollection<CheckView> Checks { get; } = [];

    public ObservableCollection<Recommendation> Myths { get; } = [];

    [ObservableProperty]
    private string _summary = "Lecture de l'état de sécurité…";

    private void LoadMyths()
    {
        Myths.Clear();
        foreach (var m in _app.Analysis.Latest?.Recommendations.Where(r => r.Class == RecommendationClass.NotRecommended) ?? [])
        {
            Myths.Add(m);
        }
    }

    [RelayCommand]
    private async Task Reload()
    {
        var list = await Task.Run(SecurityStatus.Read);
        Checks.Clear();
        foreach (var c in list)
        {
            var (state, brush) = c.State switch
            {
                CheckState.Ok => ("Conforme", "GoodBrush"),
                CheckState.Warning => ("À vérifier", "WarnBrush"),
                CheckState.Bad => ("Problème", "BadBrush"),
                CheckState.Info => ("Information", "InfoBrush"),
                _ => ("Non disponible", "MutedBrush"),
            };
            Checks.Add(new CheckView(c.Label, c.Value, state, (Brush)Application.Current.Resources[brush], c.Source, c.Note));
        }

        var bad = list.Count(c => c.State == CheckState.Bad);
        var warn = list.Count(c => c.State == CheckState.Warning);
        Summary = bad + warn == 0
            ? $"{list.Count} contrôles : aucune protection désactivée. Vigie ne modifie jamais une protection ; il signale seulement."
            : $"{bad} problème(s) et {warn} point(s) à vérifier sur {list.Count} contrôles. Vigie ne modifie jamais une protection : les boutons ouvrent le réglage Windows correspondant.";
    }

    [RelayCommand]
    private static void OpenSecurity() => Dialogs.Open("ms-settings:windowsdefender");

    [RelayCommand]
    private static void OpenUpdate() => Dialogs.Open("ms-settings:windowsupdate");
}

// ------------------------------------------------------------------------------------------------ History

public sealed partial class TransactionView : ObservableObject
{
    public required Guid Id { get; init; }

    public required string Title { get; init; }

    public required DateTimeOffset At { get; init; }

    public required bool Machine { get; init; }

    public required bool Simulated { get; init; }

    public required string Status { get; init; }

    public required Brush Brush { get; init; }

    public required IReadOnlyList<string> Lines { get; init; }

    public required IReadOnlyList<(JournalEntry Entry, bool Machine)> Undoable { get; init; }

    public string When => At.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("fr-FR"));

    public string Scope => (Machine ? "Administrateur" : "Utilisateur") + (Simulated ? " · simulation" : string.Empty);

    public bool CanUndo => Undoable.Count > 0;
}

public sealed record AnalysisView(string When, string Overall, string Detail, Brush Brush);

public partial class HistoryViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;

    public ObservableCollection<TransactionView> Transactions { get; } = [];

    public ObservableCollection<AnalysisView> Analyses { get; } = [];

    [ObservableProperty]
    private string _summary = string.Empty;

    public void Reload()
    {
        Transactions.Clear();
        var all = _app.Actions.Journal(_app.Paths.MachineJournal);
        foreach (var g in all.GroupBy(x => (x.Entry.TransactionId, x.Machine)).OrderByDescending(g => g.Max(x => x.Entry.At)).Take(200))
        {
            var entries = g.OrderBy(x => x.Entry.At).ToList();
            var first = entries[0].Entry;
            var committed = entries.Where(x => x.Entry.Phase == JournalPhase.Committed && !x.Entry.Simulated).ToList();
            var undoable = committed
                .Where(c => !entries.Any(x => x.Entry.Phase == JournalPhase.Undone && x.Entry.SameItem(c.Entry)))
                .Where(c => _app.Catalog.Create(c.Entry.OperationId, _app.System) is { Reversibility: Reversibility.Reversible or Reversibility.PartiallyReversible })
                .ToList();
            var phases = entries.Select(x => x.Entry.Phase).ToHashSet();
            var (status, brush) = phases.Contains(JournalPhase.Undone) ? ("Défait", "MutedBrush")
                : phases.Contains(JournalPhase.RollbackFailed) || phases.Contains(JournalPhase.UndoFailed) ? ("Retour arrière incomplet", "BadBrush")
                : phases.Contains(JournalPhase.RolledBack) ? ("Annulé et remis en état", "WarnBrush")
                : phases.Contains(JournalPhase.Failed) || phases.Contains(JournalPhase.PreconditionFailed) ? ("Échec", "BadBrush")
                : phases.Contains(JournalPhase.Cancelled) ? ("Interrompu", "WarnBrush")
                : phases.Contains(JournalPhase.Committed) ? ("Appliqué", "GoodBrush")
                : ("Sans changement", "MutedBrush");
            Transactions.Add(new TransactionView
            {
                Id = g.Key.TransactionId,
                Title = entries.Select(x => x.Entry.Title).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? first.OperationId,
                At = first.At,
                Machine = g.Key.Machine,
                Simulated = entries.All(x => x.Entry.Simulated),
                Status = status,
                Brush = (Brush)Application.Current.Resources[brush],
                Lines = [.. entries.Where(x => x.Entry.Phase is JournalPhase.Committed or JournalPhase.Failed or JournalPhase.RolledBack or JournalPhase.Undone
                        or JournalPhase.Skipped or JournalPhase.PreconditionFailed or JournalPhase.UndoFailed or JournalPhase.RollbackFailed)
                    .Select(x => $"{x.Entry.At.ToLocalTime():HH:mm:ss}  {x.Entry.OperationId} · {PhaseLabel(x.Entry.Phase)} · {ReportExporter.Mask(x.Entry.Message, _app.Settings.ShowSensitive)}")],
                Undoable = undoable,
            });
        }

        Analyses.Clear();
        foreach (var a in _app.History.Analyses(100))
        {
            Analyses.Add(new AnalysisView(a.At.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("fr-FR")), a.Overall?.ToString(CultureInfo.InvariantCulture) ?? "—",
                $"{a.Findings} constat(s), {a.Recommendations} recommandation(s) · " + string.Join(" · ", a.Scores.Select(s => $"{s.Key} {(s.Value is { } v ? v.ToString(CultureInfo.InvariantCulture) : "n. é.")}")),
                (Brush)new Converters.ScoreToBrushConverter().Convert(a.Overall, typeof(Brush), null, CultureInfo.InvariantCulture)));
        }

        Summary = $"{Transactions.Count} transaction(s) enregistrée(s) · {Analyses.Count} analyse(s). Journal utilisateur : {ReportExporter.Mask(_app.Paths.UserJournal, _app.Settings.ShowSensitive)}";
    }

    private static string PhaseLabel(JournalPhase p) => p switch
    {
        JournalPhase.Committed => "appliqué et vérifié",
        JournalPhase.Failed => "échec",
        JournalPhase.RolledBack => "remis en état",
        JournalPhase.RollbackFailed => "remise en état incomplète",
        JournalPhase.Undone => "défait",
        JournalPhase.UndoFailed => "échec du retour arrière",
        JournalPhase.Skipped => "déjà conforme",
        JournalPhase.PreconditionFailed => "condition non remplie",
        _ => p.ToString(),
    };

    [RelayCommand]
    private async Task Undo(TransactionView? t)
    {
        if (t is not { CanUndo: true })
        {
            return;
        }

        var text = new System.Windows.Controls.TextBlock
        {
            Text = $"Vigie remet en place l'état sauvegardé avant « {t.Title} » ({t.Undoable.Count} élément(s)), puis relit l'état pour le vérifier."
                + (t.Machine ? "\n\nWindows demandera l'autorisation administrateur." : string.Empty),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
        };
        if (!await Dialogs.ConfirmAsync("Défaire", text, Loc.T("Common_Undo")))
        {
            return;
        }

        var messages = new List<string>();
        foreach (var (entry, machine) in t.Undoable)
        {
            try
            {
                var r = await _app.Actions.UndoAsync(entry, machine, CancellationToken.None);
                messages.Add((r.Success ? "OK : " : "Échec : ") + r.Message);
            }
            catch (OperationCanceledException)
            {
                messages.Add("Autorisation administrateur refusée : rien n'a été changé.");
                break;
            }
            catch (Exception ex)
            {
                messages.Add("Erreur : " + ex.Message);
            }
        }

        await Dialogs.InfoAsync("Défaire", string.Join("\n", messages));
        Reload();
    }

    [RelayCommand]
    private void OpenFolder() => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_app.Paths.Data}\"") { UseShellExecute = true });
}

// ------------------------------------------------------------------------------------------------ Settings

internal static class ServiceInfoReader
{
    /// <summary>The service's registry key is readable by every user; no handle to the service manager needed.</summary>
    public static bool IsInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceProtocol.ServiceName}");
            return key is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

public sealed record LicenseView(string Name, string License, string Use);

public partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private readonly AppSettings _s = AppServices.Current.Settings;

    public SettingsViewModel()
    {
        _language = _s.Language;
        _simulationByDefault = _s.SimulationByDefault;
        _showSensitive = _s.ShowSensitive;
        _analyzeOnStart = _s.AnalyzeOnStart;
        _checkForUpdates = _s.CheckForUpdates;
        _refreshMs = _s.RefreshMs;
        _keepInTray = _s.KeepInTray;
        _alertsEnabled = _s.AlertsEnabled;
        _alertCpuTempC = _s.AlertCpuTempC;
        _alertGpuTempC = _s.AlertGpuTempC;
        _alertMemoryPercent = _s.AlertMemoryPercent;
        _alertDiskFreePercent = _s.AlertDiskFreePercent;
        _weeklyAnalysis = _s.WeeklyAnalysis;
        _startWithWindows = _app.System.Registry.Get(RegistryRoot.CurrentUser, VigieAutostartOperation.RunKey, VigieAutostartOperation.ValueName) is not null;
        RefreshService();
    }

    public IReadOnlyList<KeyValuePair<int, string>> CpuTempLimits { get; } = [new(80, "80 °C"), new(85, "85 °C"), new(90, "90 °C (recommandé)"), new(95, "95 °C")];

    public IReadOnlyList<KeyValuePair<int, string>> GpuTempLimits { get; } = [new(75, "75 °C"), new(80, "80 °C"), new(85, "85 °C (recommandé)"), new(90, "90 °C")];

    public IReadOnlyList<KeyValuePair<int, string>> MemoryLimits { get; } = [new(85, "85 %"), new(90, "90 %"), new(95, "95 % (recommandé)")];

    public IReadOnlyList<KeyValuePair<int, string>> DiskFreeLimits { get; } = [new(5, "5 %"), new(10, "10 % (recommandé)"), new(15, "15 %"), new(20, "20 %")];

    /// <summary>Alerts shown since Vigie started, latest first.</summary>
    public System.Collections.ObjectModel.ObservableCollection<Vigie.Operations.Engine.Alert> RecentAlerts { get; } = App.Alerts?.Recent ?? [];

    public bool TrayAvailable => App.Tray is not null;

    [ObservableProperty]
    private bool _keepInTray;

    [ObservableProperty]
    private bool _alertsEnabled;

    [ObservableProperty]
    private int _alertCpuTempC;

    [ObservableProperty]
    private int _alertGpuTempC;

    [ObservableProperty]
    private int _alertMemoryPercent;

    [ObservableProperty]
    private int _alertDiskFreePercent;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _weeklyAnalysis;

    partial void OnWeeklyAnalysisChanged(bool value)
    {
        _s.WeeklyAnalysis = value;
        Save();
    }

    private bool _changingStartup;

    partial void OnKeepInTrayChanged(bool value)
    {
        _s.KeepInTray = value;
        Save();
    }

    partial void OnAlertsEnabledChanged(bool value)
    {
        _s.AlertsEnabled = value;
        Save();
    }

    partial void OnAlertCpuTempCChanged(int value)
    {
        _s.AlertCpuTempC = value;
        Save();
    }

    partial void OnAlertGpuTempCChanged(int value)
    {
        _s.AlertGpuTempC = value;
        Save();
    }

    partial void OnAlertMemoryPercentChanged(int value)
    {
        _s.AlertMemoryPercent = value;
        Save();
    }

    partial void OnAlertDiskFreePercentChanged(int value)
    {
        _s.AlertDiskFreePercent = value;
        Save();
    }

    /// <summary>A whitelisted, journaled change (undoable from History), like any other change Vigie makes to Windows.</summary>
    async partial void OnStartWithWindowsChanged(bool value)
    {
        if (_changingStartup || Environment.ProcessPath is not { } exe)
        {
            return;
        }

        var outcome = await _app.Actions.RunAsync("Lancement de Vigie avec Windows", [VigieAutostartOperation.Request(value, exe)], false, null, CancellationToken.None);
        if (!outcome.Success)
        {
            _changingStartup = true;
            StartWithWindows = !value;
            _changingStartup = false;
            await Dialogs.InfoAsync("Lancement avec Windows", outcome.Summary);
        }
    }

    [RelayCommand]
    private void TestAlert() =>
        App.Tray?.Notify("Test de Vigie", "Les alertes de Vigie s'affichent ainsi. Si rien n'apparaît, vérifiez les notifications de Windows (mode Ne pas déranger).", null, warning: false);

    public IReadOnlyList<KeyValuePair<string, string>> Languages { get; } =
        [new("fr-FR", "Français"), new("en-US", "English (menus and common terms; pages remain in French)")];

    public IReadOnlyList<KeyValuePair<int, string>> RefreshRates { get; } =
        [new(500, "0,5 s"), new(1000, "1 s (recommandé)"), new(2000, "2 s"), new(5000, "5 s")];

    public string Version { get; } = typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    public string DataFolder => ReportExporter.Mask(_app.Paths.Data, _app.Settings.ShowSensitive);

    public IReadOnlyList<LicenseView> Licenses { get; } =
    [
        new("LibreHardwareMonitor", "MPL-2.0", "Capteurs (températures, ventilateurs, tensions) dans le service Vigie"),
        new("PawnIO", "LGPL-2.1 / GPL-2.0", "Pilote signé d'accès aux capteurs, installé seulement si vous cochez la case"),
        new("WPF-UI", "MIT", "Interface Fluent"),
        new("CommunityToolkit.Mvvm", "MIT", "Liaison des vues"),
        new("Microsoft.Data.Sqlite / SQLite", "MIT / domaine public", "Historique local"),
        new("DiskSpd (Microsoft)", "Licence Microsoft (binaire)", "Benchmark de stockage ; téléchargé depuis Microsoft à la première utilisation, jamais inclus"),
        new("PresentMon (Intel)", "MIT", "Mesure des images par seconde"),
    ];

    [ObservableProperty]
    private string _language;

    [ObservableProperty]
    private bool _simulationByDefault;

    [ObservableProperty]
    private bool _showSensitive;

    [ObservableProperty]
    private bool _analyzeOnStart;

    [ObservableProperty]
    private bool _checkForUpdates;

    [ObservableProperty]
    private int _refreshMs;

    [ObservableProperty]
    private string _serviceState = string.Empty;

    [ObservableProperty]
    private string _sensorState = string.Empty;

    [ObservableProperty]
    private string _updateState = "Pas encore vérifié.";

    [ObservableProperty]
    private bool _updateAvailable;

    [ObservableProperty]
    private bool _isCheckingUpdate;

    private UpdateInfo? _update;

    partial void OnLanguageChanged(string value)
    {
        if (_s.Language != value)
        {
            _s.Language = value;
            Save();
            _ = Dialogs.InfoAsync("Langue", "La langue sera appliquée au prochain démarrage de Vigie.");
        }
    }

    partial void OnSimulationByDefaultChanged(bool value)
    {
        _s.SimulationByDefault = value;
        Save();
    }

    partial void OnShowSensitiveChanged(bool value)
    {
        _s.ShowSensitive = value;
        Save();
        OnPropertyChanged(nameof(DataFolder));
    }

    partial void OnAnalyzeOnStartChanged(bool value)
    {
        _s.AnalyzeOnStart = value;
        Save();
    }

    partial void OnCheckForUpdatesChanged(bool value)
    {
        _s.CheckForUpdates = value;
        Save();
    }

    partial void OnRefreshMsChanged(int value)
    {
        _s.RefreshMs = value;
        Save();
    }

    private void Save()
    {
        try
        {
            _app.SaveSettings();
        }
        catch (Exception ex)
        {
            App.Log("Enregistrement des paramètres", ex);
        }
    }

    [RelayCommand]
    private void RefreshService()
    {
        var installed = ServiceInfoReader.IsInstalled();
        ServiceState = _app.ServiceClient.Connected
            ? $"Service Vigie connecté (version {_app.ServiceClient.Status?.Version ?? "?"}, démarré le {_app.ServiceClient.Status?.StartedAt.ToLocalTime():g})."
            : installed ? "Service Vigie installé mais pas encore joignable. Il démarre avec Windows ; réessayez dans quelques secondes."
            : "Service Vigie absent : températures, ventilateurs, SMART détaillé et durées de démarrage restent indisponibles. Réinstallez Vigie pour l'ajouter.";
        SensorState = _app.ServiceClient.Status is not { } st
            ? "Capteurs matériels : non disponibles sans le service."
            : (st.HardwareMonitorActive ? "Capteurs matériels actifs." : "Capteurs matériels inactifs.")
              + (st.PawnIoPresent ? " PawnIO présent : températures carte mère et processeur lisibles." : " PawnIO absent : une partie des capteurs (carte mère, tensions) reste illisible.")
              + (st.HardwareMonitorNote is { Length: > 0 } n ? " " + n : string.Empty);
    }

    [RelayCommand]
    private async Task CheckUpdate()
    {
        IsCheckingUpdate = true;
        try
        {
            _update = await UpdateService.CheckAsync(CancellationToken.None);
            UpdateAvailable = _update is { IsNewer: true };
            UpdateState = _update is null
                ? "Aucune version publiée trouvée."
                : _update.IsNewer ? $"Version {_update.Version} disponible (vous avez {Version})." : $"Vigie est à jour ({Version}).";
        }
        catch (Exception ex)
        {
            UpdateState = "Vérification impossible : " + ex.Message;
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private async Task InstallUpdate()
    {
        if (_update is not { IsNewer: true } u)
        {
            return;
        }

        var text = new System.Windows.Controls.TextBlock
        {
            Text = $"Vigie télécharge l'installateur {u.Version} depuis GitHub, vérifie son empreinte SHA-256 publiée avec la version, puis le lance. "
                + "Vigie se ferme pendant la mise à jour ; vos réglages et votre historique sont conservés.",
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 460,
        };
        if (!await Dialogs.ConfirmAsync("Mettre à jour", text, "Télécharger et installer"))
        {
            return;
        }

        IsCheckingUpdate = true;
        try
        {
            UpdateState = "Téléchargement…";
            var path = await UpdateService.DownloadVerifiedAsync(u, Path.Combine(_app.Paths.Data, "updates"), CancellationToken.None);
            UpdateState = "Empreinte SHA-256 conforme. Lancement de l'installateur…";
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            App.ExitApp();
        }
        catch (Exception ex)
        {
            UpdateState = "Mise à jour annulée : " + ex.Message;
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenDataFolder() => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_app.Paths.Data}\"") { UseShellExecute = true });

    [RelayCommand]
    private static void OpenProject() => Dialogs.Open(UpdateService.ProjectUrl);
}
