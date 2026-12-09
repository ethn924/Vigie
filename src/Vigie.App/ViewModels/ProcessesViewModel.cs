using System.Collections.ObjectModel;
using System.Globalization;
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

/// <summary>What runs now, heaviest first, refreshed every two seconds while the page is open.</summary>
public partial class ProcessesViewModel : ObservableObject
{
    private readonly AppServices _app = AppServices.Current;
    private readonly ProcessMonitor _processes = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    public ProcessesViewModel()
    {
        _timer.Tick += (_, _) => Sample();
    }

    public ObservableCollection<ProcessInfo> Processes { get; } = [];

    public IReadOnlyList<string> SortOptions { get; } = ["Processeur", "Mémoire"];

    public IReadOnlyList<ProcessPriority> Priorities { get; } = [ProcessPriority.Idle, ProcessPriority.BelowNormal, ProcessPriority.Normal, ProcessPriority.AboveNormal, ProcessPriority.High];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopProcessCommand), nameof(ApplyPriorityCommand))]
    private ProcessInfo? _selectedProcess;

    [ObservableProperty]
    private ProcessPriority _priority = ProcessPriority.Normal;

    [ObservableProperty]
    private string _sortBy = "Processeur";

    [ObservableProperty]
    private bool _paused;

    [ObservableProperty]
    private string _search = string.Empty;

    partial void OnSearchChanged(string value) => Sample();

    [ObservableProperty]
    private string _summary = "Lecture des processus…";

    partial void OnSortByChanged(string value) => Sample();

    /// <summary>Called when the page appears: the list is only sampled while someone looks at it.</summary>
    public void OnShown()
    {
        Sample();
        if (!Paused)
        {
            _timer.Start();
        }
    }

    public void OnHidden() => _timer.Stop();

    partial void OnPausedChanged(bool value)
    {
        if (value)
        {
            _timer.Stop();
        }
        else
        {
            OnShown();
        }
    }

    private void Sample()
    {
        var all = _processes.Sample();
        var keep = SelectedProcess?.Pid;
        var term = Search.Trim();
        var shown = term.Length == 0 ? all : [.. all.Where(p => Matches(p, term))];
        var ordered = SortBy == "Mémoire"
            ? shown.OrderByDescending(p => p.PrivateBytes)
            : shown.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.PrivateBytes);
        Processes.Clear();
        foreach (var p in ordered.Take(term.Length == 0 ? 40 : 200))
        {
            Processes.Add(p);
        }

        SelectedProcess = Processes.FirstOrDefault(p => p.Pid == keep);
        Summary = (term.Length == 0 ? string.Empty : $"{shown.Count} sur ") + $"{all.Count} processus · processeur {all.Sum(p => p.CpuPercent):0} % · mémoire privée {Units.Bytes(all.Sum(p => p.PrivateBytes))} · source : Windows (compteurs de processus)";
    }

    private static bool Matches(ProcessInfo p, string term) =>
        p.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
        (p.Description?.Contains(term, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
        (p.Company?.Contains(term, StringComparison.CurrentCultureIgnoreCase) ?? false) ||
        p.Pid.ToString(CultureInfo.InvariantCulture) == term;

    private bool CanAct() => SelectedProcess is { Critical: false };

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task StopProcess()
    {
        if (SelectedProcess is not { } p)
        {
            return;
        }

        await Dialogs.RunWithConfirmationAsync($"Arrêter « {p.Name} »", [ProcessStopOperation.Request(p.Pid, p.Name)], _app.Settings.SimulationByDefault);
        Sample();
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ApplyPriority()
    {
        if (SelectedProcess is not { } p)
        {
            return;
        }

        await Dialogs.RunWithConfirmationAsync($"Priorité de {p.Name}",
            [OperationRequest.Of(ProcessTuningOperation.OpId, ("pid", p.Pid.ToString(CultureInfo.InvariantCulture)), ("name", p.Name), ("priority", Priority.ToString()))],
            _app.Settings.SimulationByDefault);
        Sample();
    }
}
