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

    public ObservableCollection<PassedCheck> Passed { get; } = [];

    public ObservableCollection<string> ReportLines { get; } = [];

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
        NothingToDo = r.NothingToDo;
        Automatic.Clear();
        Review.Clear();
        Advice.Clear();
        Passed.Clear();
        foreach (var x in r.Automatic)
        {
            Add(Automatic, new RecommendationItem(x, true));
        }

        foreach (var x in r.ToReview.OrderBy(x => x.Class).ThenBy(x => x.Category))
        {
            Add(Review, new RecommendationItem(x, false));
        }

        foreach (var x in r.Advice)
        {
            Advice.Add(x);
        }

        foreach (var p in r.Passed)
        {
            Passed.Add(p);
        }

        SetStep(OptimizeStep.Present);
        Status = r.NothingToDo
            ? Optimizer.NothingLeft
            : $"{Automatic.Count} correction(s) sûre(s) et réversible(s) présélectionnée(s), {Review.Count} suggestion(s) à examiner. Rien n'est appliqué sans votre confirmation.";
        UpdateCount();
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

            Status = report.Simulated ? "Simulation terminée : aucun réglage de Windows n'a changé." : "Terminé. Chaque changement peut être défait depuis l'Historique.";
            if (report.After is { } after)
            {
                _app.Analysis.Publish(after);
                Show(after);
                SetStep(OptimizeStep.Report);
            }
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
