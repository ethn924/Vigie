using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vigie.App.Services;
using Vigie.Collectors;
using Vigie.Collectors.Machine;
using Vigie.Operations.Ops;

namespace Vigie.App.ViewModels;

public sealed record DriveView(string Root, string Title, double UsedPercent, string Text);

public sealed record UsageView(UsageEntry Entry, double Percent)
{
    public string Name => Entry.Name;

    public string Size => Units.Bytes(Entry.Bytes);

    public string Detail => Entry.IsFolder ? $"{Entry.Files:N0} fichier(s)" : Entry.Files > 1 ? $"{Entry.Files:N0} fichier(s)" : Path.GetDirectoryName(Entry.Path) ?? string.Empty;

    public bool IsFolder => Entry.IsFolder;
}

/// <summary>Where the disk space goes. Read-only: Vigie shows and opens folders, the user decides what to delete.</summary>
public partial class StorageViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private string? _top;

    public StorageViewModel()
    {
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            var used = d.TotalSize - d.TotalFreeSpace;
            Drives.Add(new DriveView(d.RootDirectory.FullName, $"{d.Name.TrimEnd('\\')} {d.VolumeLabel}".Trim(), d.TotalSize > 0 ? 100.0 * used / d.TotalSize : 0,
                $"{Units.Bytes(d.TotalFreeSpace)} libres sur {Units.Bytes(d.TotalSize)}"));
        }

        LoadHibernation();
    }

    // ---------------------------------------------------------------- hibernation file

    [ObservableProperty]
    private bool _hibernationKnown;

    [ObservableProperty]
    private string _hibernationTitle = string.Empty;

    [ObservableProperty]
    private string _hibernationText = string.Empty;

    [ObservableProperty]
    private string _hibernationAction = string.Empty;

    private bool _hibernationOn;

    /// <summary>State from the registry (Power\HibernateEnabled) and the size of hiberfil.sys; nothing shown when Windows does not say.</summary>
    private void LoadHibernation()
    {
        var power = AppServices.Current.System.Power;
        if (power.HibernationEnabled is not { } on)
        {
            HibernationKnown = false;
            return;
        }

        _hibernationOn = on;
        HibernationKnown = true;
        var laptop = !System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery);
        if (on)
        {
            var size = power.HibernationFileBytes;
            HibernationTitle = size is { } b ? $"Fichier d'hibernation : {Units.Bytes(b)}" : "Hibernation activée";
            HibernationText = (laptop
                ? "Portable détecté : gardez l'hibernation, elle protège votre travail quand la batterie est presque vide. "
                : "Sur un PC fixe, ce fichier ne sert qu'au démarrage rapide et à la veille hybride. ") +
                "Désactiver supprime hiberfil.sys ; réactivable d'un clic. Source : registre Power\\HibernateEnabled et taille de hiberfil.sys.";
            HibernationAction = size is { } s ? $"Récupérer {Units.Bytes(s)}" : "Désactiver l'hibernation";
        }
        else
        {
            HibernationTitle = "Hibernation désactivée";
            HibernationText = "Aucun fichier hiberfil.sys : le démarrage rapide et la veille hybride sont coupés. Source : registre Power\\HibernateEnabled.";
            HibernationAction = "Réactiver l'hibernation";
        }
    }

    [RelayCommand]
    private async Task ToggleHibernationAsync()
    {
        var request = HibernationOperation.Request(!_hibernationOn);
        var outcome = await Dialogs.RunWithConfirmationAsync(_hibernationOn ? "Désactiver l'hibernation" : "Réactiver l'hibernation", [request], AppServices.Current.Settings.SimulationByDefault);
        if (outcome is { Success: true } && !outcome.Transactions.Any(t => t.Simulated))
        {
            LoadHibernation();
        }
    }

    public ObservableCollection<DriveView> Drives { get; } = [];

    public ObservableCollection<UsageView> Entries { get; } = [];

    public ObservableCollection<UsageView> LargestFiles { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpCommand))]
    private string? _current;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private string _status = "Choisissez un disque ou votre dossier personnel : Vigie mesure chaque dossier et montre où part la place.";

    [RelayCommand]
    private Task ScanDrive(DriveView drive)
    {
        _top = drive.Root;
        return ScanAsync(drive.Root);
    }

    [RelayCommand]
    private Task ScanProfile()
    {
        _top = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return ScanAsync(_top);
    }

    [RelayCommand]
    private Task Open(UsageView item) => item.IsFolder ? ScanAsync(item.Entry.Path) : Task.CompletedTask;

    private bool CanUp() => Current is not null && !IsScanning && Directory.GetParent(Current) is not null;

    [RelayCommand(CanExecute = nameof(CanUp))]
    private Task Up() => Directory.GetParent(Current!) is { } parent ? ScanAsync(parent.FullName) : Task.CompletedTask;

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private static void ShowInExplorer(UsageView item)
    {
        var args = item.IsFolder || item.Entry.Files > 1 ? $"\"{item.Entry.Path}\"" : $"/select,\"{item.Entry.Path}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
    }

    internal async Task ScanAsync(string folder)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsScanning = true;
        UpCommand.NotifyCanExecuteChanged();
        Current = folder;
        Entries.Clear();
        LargestFiles.Clear();
        Status = $"Analyse de {folder}…";
        var progress = new Progress<(int Files, long Bytes)>(p => Status = $"Analyse de {folder} : {p.Files:N0} fichiers, {Units.Bytes(p.Bytes)}…");
        try
        {
            var scan = await Task.Run(() => DiskUsage.Scan(folder, 25, progress, cts.Token));
            if (cts != _cts)
            {
                return;
            }

            var max = Math.Max(1, scan.Children.Count > 0 ? scan.Children[0].Bytes : 1);
            foreach (var c in scan.Children)
            {
                Entries.Add(new UsageView(c, 100.0 * c.Bytes / max));
            }

            var maxFile = Math.Max(1, scan.LargestFiles.Count > 0 ? scan.LargestFiles[0].Bytes : 1);
            foreach (var f in scan.LargestFiles)
            {
                LargestFiles.Add(new UsageView(f, 100.0 * f.Bytes / maxFile));
            }

            Status = (scan.Cancelled ? "Analyse arrêtée (résultats partiels) : " : string.Empty)
                + $"{Units.Bytes(scan.Bytes)} dans {scan.Files:N0} fichiers, mesurés en {scan.Took.TotalSeconds:0} s"
                + (scan.UnreadableFolders > 0 ? $" · {scan.UnreadableFolders:N0} dossier(s) non lisible(s) sans droits administrateur, non comptés" : string.Empty)
                + $" · source : {DiskUsage.Source}";
        }
        finally
        {
            if (cts == _cts)
            {
                IsScanning = false;
                UpCommand.NotifyCanExecuteChanged();
            }
        }
    }
}
