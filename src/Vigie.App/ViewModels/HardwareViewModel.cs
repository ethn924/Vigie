using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Vigie.App.Localization;
using Vigie.App.Services;
using Vigie.Core.Model;
using Vigie.Operations.Engine;

namespace Vigie.App.ViewModels;

public sealed record CategoryView(ComponentCategory Category, int Count)
{
    public string Label => Loc.Enum(Category);
}

public partial class HardwareViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;

    public HardwareViewModel()
    {
        ShowSensitive = _app.Settings.ShowSensitive;
        _app.Analysis.Changed += () => Application.Current.Dispatcher.BeginInvoke(Load);
        Load();
    }

    public ObservableCollection<CategoryView> Categories { get; } = [];

    public ObservableCollection<ComponentView> Components { get; } = [];

    [ObservableProperty]
    private CategoryView? _selected;

    [ObservableProperty]
    private bool _showSensitive;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _coverageSummary = string.Empty;

    partial void OnSelectedChanged(CategoryView? value) => Fill();

    partial void OnShowSensitiveChanged(bool value) => Fill();

    private void Load()
    {
        var r = _app.Analysis.Latest;
        IsLoading = r is null;
        if (r is null)
        {
            return;
        }

        var keep = Selected?.Category;
        Categories.Clear();
        foreach (var g in r.Snapshot.Inventory.Components.GroupBy(c => c.Category).OrderBy(g => g.Key))
        {
            Categories.Add(new CategoryView(g.Key, g.Count()));
        }

        var counts = r.Snapshot.Inventory.CoverageCounts();
        CoverageSummary = string.Join("  ·  ", counts.Where(c => c.Value > 0).Select(c => $"{c.Value} {Loc.Enum(c.Key).ToLowerInvariant()}"));
        Selected = Categories.FirstOrDefault(c => c.Category == keep) ?? Categories.FirstOrDefault();
        Fill();
    }

    private void Fill()
    {
        Components.Clear();
        if (_app.Analysis.Latest is not { } r || Selected is null)
        {
            return;
        }

        foreach (var c in r.Snapshot.Inventory.Components.Where(c => c.Category == Selected.Category))
        {
            Components.Add(new ComponentView(c, ShowSensitive));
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
            await Dialogs.InfoAsync("Inventaire", ex.Message);
        }
    }

    [RelayCommand]
    private Task Export(string format) => ExportHelper.ExportAsync(format, ShowSensitive);
}

public static class ExportHelper
{
    public static async Task ExportAsync(string format, bool sensitiveShown)
    {
        if (AppServices.Current.Analysis.Latest is not { } r)
        {
            await Dialogs.InfoAsync("Export", "Aucune analyse à exporter pour l'instant.");
            return;
        }

        var include = false;
        if (sensitiveShown)
        {
            include = await Dialogs.ConfirmAsync("Données d'identification",
                new System.Windows.Controls.TextBlock
                {
                    Text = "Inclure les numéros de série, adresses MAC/IP, nom d'utilisateur et nom du PC dans le fichier ? À éviter si vous comptez le partager.",
                    TextWrapping = TextWrapping.Wrap,
                }, "Inclure", "Masquer");
        }

        var dialog = new SaveFileDialog
        {
            FileName = $"Vigie-rapport-{DateTime.Now:yyyy-MM-dd-HHmm}",
            DefaultExt = format,
            Filter = format switch
            {
                "html" => "Page web (*.html)|*.html",
                "json" => "JSON (*.json)|*.json",
                _ => "CSV (*.csv)|*.csv",
            },
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var content = format switch
        {
            "html" => ReportExporter.Html(r, include),
            "json" => ReportExporter.Json(r, include),
            _ => ReportExporter.Csv(r, include),
        };
        ReportExporter.Write(dialog.FileName, content);
        if (format == "html")
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        else
        {
            await Dialogs.InfoAsync("Export", $"Rapport enregistré : {Path.GetFileName(dialog.FileName)}");
        }
    }
}

public sealed record CoverageRow(string Category, string Component, string Label, string Value, Coverage Coverage, string Source, string Reliability, string? Note);

public sealed record CoverageCount(Coverage Coverage, int Count)
{
    public string Label => Loc.Enum(Coverage);
}

public partial class CoverageViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private List<CoverageRow> _all = [];

    public CoverageViewModel()
    {
        _app.Analysis.Changed += () => Application.Current.Dispatcher.BeginInvoke(Load);
        Load();
    }

    public ObservableCollection<CoverageCount> Counts { get; } = [];

    public ObservableCollection<CoverageRow> Rows { get; } = [];

    public ObservableCollection<string> Filters { get; } = ["Toutes", .. Enum.GetValues<Coverage>().Select(c => Loc.Enum(c))];

    public ObservableCollection<string> LiveUnavailable { get; } = [];

    [ObservableProperty]
    private string _filter = "Toutes";

    [ObservableProperty]
    private string _collectionErrors = string.Empty;

    partial void OnFilterChanged(string value) => Apply();

    private void Load()
    {
        if (_app.Analysis.Latest is not { } r)
        {
            return;
        }

        _all = [.. r.Snapshot.Inventory.Components.SelectMany(c => c.Fields.Select(f => new CoverageRow(Loc.Enum(c.Category), c.Name, f.Label,
            ReportExporter.Value(f, _app.Settings.ShowSensitive), f.Coverage, f.Source, Loc.Enum(f.Reliability), f.Note)))];
        Counts.Clear();
        foreach (var c in Enum.GetValues<Coverage>())
        {
            Counts.Add(new CoverageCount(c, _all.Count(x => x.Coverage == c)));
        }

        CollectionErrors = r.Snapshot.Errors.Count == 0 ? "Aucune erreur de collecte." : string.Join(Environment.NewLine, r.Snapshot.Errors);
        LiveUnavailable.Clear();
        foreach (var u in _app.Monitor.Latest?.UnavailableSources ?? [])
        {
            LiveUnavailable.Add(u);
        }

        Apply();
    }

    private void Apply()
    {
        Rows.Clear();
        foreach (var row in _all.Where(r => Filter == "Toutes" || Loc.Enum(r.Coverage) == Filter))
        {
            Rows.Add(row);
        }
    }
}
