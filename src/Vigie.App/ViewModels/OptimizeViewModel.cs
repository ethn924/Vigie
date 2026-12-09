using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Vigie.App.Localization;
using Vigie.App.Services;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;

namespace Vigie.App.ViewModels;

public enum StepState
{
    Pending,
    Active,
    Done,
}

public partial class StepView(OptimizeStep step) : ObservableObject
{
    public OptimizeStep Step { get; } = step;

    public int Number => (int)Step + 1;

    public string Label => Loc.Enum(Step);

    [ObservableProperty]
    private StepState _state;
}

public partial class OptimizeViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private EngineResult? _analysis;

    public OptimizeViewModel()
    {
        Simulate = _app.Settings.SimulationByDefault;
        foreach (var s in Enum.GetValues<OptimizeStep>())
        {
            Steps.Add(new StepView(s));
        }

        _app.Analysis.Changed += () => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (!IsBusy && _app.Analysis.Latest is { } r && r != _analysis)
            {
                Show(r);
            }
        });
        if (_app.Analysis.Latest is { } latest)
        {
            Show(latest);
        }
    }

    public ObservableCollection<StepView> Steps { get; } = [];

    public ObservableCollection<RecommendationItem> Automatic { get; } = [];

    public ObservableCollection<RecommendationItem> Review { get; } = [];

    public ObservableCollection<Recommendation> Advice { get; } = [];

    /// <summary>Programs that start with Windows, shown as one card: they are chosen one by one on the Startup page.</summary>
    public ObservableCollection<string> StartupPrograms { get; } = [];

    public ObservableCollection<PassedCheck> Passed { get; } = [];

    public ObservableCollection<string> ReportLines { get; } = [];

    /// <summary>What the last optimization actually fixed (confirmed by the new analysis).</summary>
    public ObservableCollection<string> Done { get; } = [];

    /// <summary>What was applied but that the new analysis still detects.</summary>
    public ObservableCollection<string> Remaining { get; } = [];

    [ObservableProperty]
    private bool _hasResult;

    [ObservableProperty]
    private int _hiddenCount;

    [ObservableProperty]
    private string _nothingTitle = Optimizer.NothingLeft;

    [ObservableProperty]
    private bool _simulate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(ApplyCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _status = "Lancez l'analyse : Vigie lit le matériel, Windows et les journaux, puis propose uniquement ce qui est justifié.";

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _hasAnalysis;

    [ObservableProperty]
    private bool _nothingToDo;

    [ObservableProperty]
    private string? _conclusion;

    [ObservableProperty]
    private int _selectedCount;

    public void StartFromDashboard()
    {
        if (IsBusy)
        {
            return;
        }

        if (_analysis is null || DateTimeOffset.Now - _analysis.Snapshot.At > TimeSpan.FromMinutes(10))
        {
            AnalyzeCommand.Execute(null);
        }
    }

    private void SetStep(OptimizeStep step)
    {
        foreach (var s in Steps)
        {
            s.State = s.Step < step ? StepState.Done : s.Step == step ? StepState.Active : StepState.Pending;
        }
    }

    private bool CanRun() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task Analyze()
    {
        IsBusy = true;
        Conclusion = null;
        ReportLines.Clear();
        Done.Clear();
        Remaining.Clear();
        HasResult = false;
        try
        {
            var progress = new Progress<OptimizeProgress>(p =>
            {
                SetStep(p.Step);
                Status = p.Message;
            });
            var r = await _app.Analysis.AnalyzeAsync(progress);
            Show(r);
        }
        catch (Exception ex)
        {
            Status = "L'analyse a échoué : " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Show(EngineResult r)
    {
        _analysis = r;
        HasAnalysis = true;
        Automatic.Clear();
        Review.Clear();
        Advice.Clear();
        Passed.Clear();
        StartupPrograms.Clear();
        var hidden = _app.Settings.DismissedRecommendations.ToHashSet(StringComparer.Ordinal);
        foreach (var x in r.Automatic.Where(x => !hidden.Contains(x.Id)))
        {
            Add(Automatic, new RecommendationItem(x, true, Dismiss));
        }

        foreach (var x in r.ToReview.Where(x => !hidden.Contains(x.Id)).OrderBy(x => x.Class).ThenBy(x => x.Category))
        {
            if (x.Id.StartsWith("startup.", StringComparison.Ordinal))
            {
                // Titles read "Ne plus lancer « name » au démarrage": the card lists the names.
                var parts = x.Title.Split('«', '»');
                StartupPrograms.Add(parts.Length >= 3 ? parts[1].Trim() : x.Title);
                continue;
            }

            Add(Review, new RecommendationItem(x, false, Dismiss));
        }

        HiddenCount = r.Automatic.Concat(r.ToReview).Count(x => hidden.Contains(x.Id));

        foreach (var x in r.Advice)
        {
            Advice.Add(x);
        }

        foreach (var p in r.Passed)
        {
            Passed.Add(p);
        }

        SetStep(OptimizeStep.Present);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        NothingToDo = Automatic.Count == 0 && Review.Count == 0 && StartupPrograms.Count == 0;
        // "Nothing relevant left" is only said when Vigie itself finds nothing; hidden suggestions are named.
        NothingTitle = HiddenCount == 0
            ? Optimizer.NothingLeft
            : $"Plus rien à appliquer : {HiddenCount} suggestion(s) ignorée(s) par vous, réaffichables en bas de page.";
        var optional = Review.Count + (StartupPrograms.Count > 0 ? 1 : 0);
        Status = NothingToDo
            ? NothingTitle
            : Automatic.Count == 0
                ? $"Rien à corriger automatiquement : votre PC est en bon état. {optional} suggestion(s) facultative(s) ci-dessous, à suivre seulement si elles vous parlent."
                : $"{Automatic.Count} correction(s) sûre(s) et réversible(s) présélectionnée(s), {optional} suggestion(s) facultative(s). Rien n'est appliqué sans votre confirmation.";
        UpdateCount();
    }

    private void Dismiss(RecommendationItem item)
    {
        if (!_app.Settings.DismissedRecommendations.Contains(item.Recommendation.Id))
        {
            _app.Settings.DismissedRecommendations.Add(item.Recommendation.Id);
            SaveSettings();
        }

        Automatic.Remove(item);
        Review.Remove(item);
        HiddenCount++;
        UpdateSummary();
        _app.Analysis.NotifyViewChanged();
    }

    [RelayCommand]
    private static void OpenStartup() => MainWindow.Instance?.NavigateTo(typeof(Pages.StartupPage));

    [RelayCommand]
    private void ShowHidden()
    {
        _app.Settings.DismissedRecommendations.Clear();
        SaveSettings();
        if (_analysis is not null)
        {
            Show(_analysis);
        }

        _app.Analysis.NotifyViewChanged();
    }

    private void SaveSettings()
    {
        try
        {
            _app.Settings.Save(_app.Paths.Settings);
        }
        catch (Exception ex)
        {
            App.Log("Enregistrement des conseils ignorés", ex);
        }
    }

    private void Add(ObservableCollection<RecommendationItem> list, RecommendationItem item)
    {
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RecommendationItem.IsSelected))
            {
                UpdateCount();
            }
        };
        list.Add(item);
    }

    private void UpdateCount()
    {
        SelectedCount = Automatic.Concat(Review).Count(i => i.IsSelected);
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private bool CanApply() => !IsBusy && _analysis is not null && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task Apply()
    {
        if (_analysis is null)
        {
            return;
        }

        var optimizer = _app.Analysis.CreateOptimizer();
        var selected = Automatic.Concat(Review).Where(i => i.IsSelected).Select(i => i.Recommendation.Id).ToList();
        var plan = optimizer.BuildPlan(_analysis, selected);
        SetStep(OptimizeStep.Plan);
        if (plan.IsEmpty)
        {
            Status = Optimizer.NothingLeft;
            return;
        }

        SetStep(OptimizeStep.Present);
        if (!await Dialogs.ConfirmAsync(Simulate ? "Simuler l'optimisation" : "Appliquer l'optimisation", DescribePlan(plan), Simulate ? "Simuler" : "Appliquer"))
        {
            Status = "Annulé : rien n'a été modifié.";
            return;
        }

        IsBusy = true;
        ReportLines.Clear();
        try
        {
            var progress = new Progress<OptimizeProgress>(p =>
            {
                SetStep(p.Step);
                Status = p.Message;
                if (p.Fraction is { } f)
                {
                    Progress = f * 100;
                }
            });
            var report = await Task.Run(() => optimizer.ExecuteAsync(_analysis, plan, Simulate, progress, CancellationToken.None));
            SetStep(OptimizeStep.Report);
            foreach (var s in Steps)
            {
                s.State = StepState.Done;
            }

            Conclusion = report.Conclusion;
            Done.Clear();
            Remaining.Clear();
            foreach (var d in report.Resolved)
            {
                Done.Add(d);
            }

            foreach (var d in report.StillPresent)
            {
                Remaining.Add(d);
            }

            HasResult = !report.Simulated && (Done.Count > 0 || Remaining.Count > 0);
            foreach (var t in report.Transactions)
            {
                ReportLines.Add($"{Loc.Enum(t.Status)} — {t.Summary}");
                foreach (var i in t.Items)
                {
                    ReportLines.Add($"    {i.Title} : {i.Message}");
                }
            }

            foreach (var s in report.Skipped)
            {
                ReportLines.Add("Non effectué — " + s);
            }

            if (report.After is { } after)
            {
                _app.Analysis.Publish(after);
                Show(after);
                SetStep(OptimizeStep.Report);
            }

            Status = report.Simulated
                ? "Simulation terminée : aucun réglage de Windows n'a changé."
                : $"Terminé : {Done.Count} changement(s) appliqué(s) et vérifié(s). La liste ci-dessous est déjà à jour ; tout reste annulable depuis l'Historique.";
        }
        catch (Exception ex)
        {
            Status = "Erreur pendant l'optimisation : " + ex.Message;
        }
        finally
        {
            Progress = 0;
            IsBusy = false;
        }
    }

    private UIElement DescribePlan(OptimizePlan plan)
    {
        var panel = new StackPanel { MaxWidth = 680 };
        void Line(string text, bool bold = false) =>
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal });

        if (Simulate)
        {
            Line("Mode simulation : rien ne sera modifié sur ce PC.", true);
        }

        Line($"{plan.Selected.Count} changement(s) :", true);
        foreach (var r in plan.Selected)
        {
            Line($"•  {r.Title} ({Loc.Enum(r.Reversibility).ToLowerInvariant()})");
        }

        if (plan.ElevatedPlan.Items.Count > 0 && !Simulate)
        {
            Line($"{plan.ElevatedPlan.Items.Count} étape(s) demandent les droits administrateur : Windows affichera une seule fenêtre de confirmation.", true);
        }

        if (plan.RestorePointFirst)
        {
            Line("Un point de restauration Windows sera créé avant les changements système.");
        }

        if (plan.RequiresReboot)
        {
            Line("Un redémarrage sera nécessaire pour terminer.");
        }

        Line("Chaque valeur est sauvegardée, appliquée puis relue. Au moindre échec, la transaction entière est défaite. Tout reste annulable depuis l'Historique.");
        return panel;
    }
}
