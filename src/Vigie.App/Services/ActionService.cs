using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Vigie.Operations.Platform;

namespace Vigie.App.Services;

public sealed record ActionPreview(OperationRequest Request, string Title, ValidationResult Validation, Inspection? Inspection, bool NeedsAdmin, bool NeedsReboot, Reversibility Reversibility);

public sealed record ActionOutcome(IReadOnlyList<TransactionResult> Transactions, IReadOnlyList<string> Skipped, string Summary, bool Success);

/// <summary>Runs user-chosen operations: user-level ones in this process, administrator ones through Vigie.Elevated.</summary>
public sealed class ActionService(RealSystemContext real, IOperationCatalog catalog, IJournal userJournal, ElevatedRunner elevated)
{
    public event Action? Changed;

    /// <summary>Raised after a real (not simulated) change or undo: the analysis is then out of date.</summary>
    public event Action? SystemChanged;

    public async Task<IReadOnlyList<ActionPreview>> PreviewAsync(IReadOnlyList<OperationRequest> items, CancellationToken ct)
    {
        var list = new List<ActionPreview>();
        foreach (var item in items)
        {
            var op = catalog.Create(item.OperationId, real);
            if (op is null)
            {
                list.Add(new ActionPreview(item, item.OperationId, ValidationResult.Fail("Opération inconnue."), null, false, false, Reversibility.Irreversible));
                continue;
            }

            var v = op.Validate(item);
            Inspection? inspection = null;
            if (v.IsValid)
            {
                try
                {
                    inspection = await op.InspectAsync(item, ct).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    v = ValidationResult.Fail(ex.Message);
                }
            }

            list.Add(new ActionPreview(item, op.Title, v, inspection, op.RequiresElevation(item), op.RequiresReboot(item), op.Reversibility));
        }

        return list;
    }

    public async Task<ActionOutcome> RunAsync(string title, IReadOnlyList<OperationRequest> items, bool simulate, IProgress<TransactionProgress>? progress, CancellationToken ct)
    {
        var user = new List<OperationRequest>();
        var admin = new List<OperationRequest>();
        foreach (var item in items)
        {
            var op = catalog.Create(item.OperationId, real);
            if (op is not null && op.RequiresElevation(item) && !real.IsElevated)
            {
                admin.Add(item);
            }
            else
            {
                user.Add(item);
            }
        }

        var runner = new TransactionRunner(catalog, userJournal);
        var results = new List<TransactionResult>();
        var skipped = new List<string>();
        ISystemContext context = simulate ? new SimulatedSystemContext(real) : real;
        if (user.Count > 0)
        {
            results.Add(await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), title, user), context, progress, ct).ConfigureAwait(true));
        }

        if (admin.Count > 0)
        {
            if (simulate)
            {
                results.Add(await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), title + " (administrateur)", admin), context, progress, ct).ConfigureAwait(true));
            }
            else
            {
                try
                {
                    results.Add(await elevated.RunAsync(new TransactionPlan(Guid.NewGuid(), title + " (administrateur)", admin), progress, ct).ConfigureAwait(true));
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    skipped.AddRange(admin.Select(a => a.OperationId));
                }
            }
        }

        Changed?.Invoke();
        if (!simulate && results.Count > 0)
        {
            SystemChanged?.Invoke();
        }

        var ok = results.All(r => r.Status is TransactionStatus.Committed or TransactionStatus.NothingToDo) && skipped.Count == 0;
        var parts = results.Select(r => (simulate ? "[Simulation] " : string.Empty) + r.Summary).ToList();
        if (skipped.Count > 0)
        {
            parts.Add($"{skipped.Count} changement(s) non effectué(s) : autorisation administrateur refusée.");
        }

        if (results.Any(r => r.RebootRequired))
        {
            parts.Add("Redémarrage nécessaire pour terminer.");
        }

        return new ActionOutcome(results, skipped, string.Join(" ", parts), ok);
    }

    /// <summary>History entries from both journals, newest first.</summary>
    public IReadOnlyList<(JournalEntry Entry, bool Machine)> Journal(string machineJournalPath)
    {
        var user = userJournal.ReadAll().Select(e => (e, false));
        IEnumerable<(JournalEntry, bool)> machine = [];
        try
        {
            if (System.IO.File.Exists(machineJournalPath))
            {
                machine = new JsonlJournal(machineJournalPath).ReadAll().Select(e => (e, true));
            }
        }
        catch (Exception)
        {
            // Unreadable machine journal: user history still shows.
        }

        return [.. user.Concat(machine).OrderByDescending(x => x.Item1.At)];
    }

    public async Task<StepResult> UndoAsync(JournalEntry committed, bool machine, CancellationToken ct)
    {
        var result = machine
            ? await elevated.UndoAsync(committed.TransactionId, committed.OperationId, ct).ConfigureAwait(true)
            : await new TransactionRunner(catalog, userJournal).UndoAsync(committed, real, ct).ConfigureAwait(true);
        Changed?.Invoke();
        SystemChanged?.Invoke();
        return result;
    }
}

/// <summary>Holds the latest analysis so every page shows the same picture.</summary>
public sealed class AnalysisService(RealSystemContext real, IOperationCatalog catalog, IJournal journal, ElevatedRunner elevated, HistoryStore history)
{
    private Task<EngineResult>? _running;

    public event Action? Changed;

    public EngineResult? Latest { get; private set; }

    public bool IsRunning => _running is { IsCompleted: false };

    public string? LastError { get; private set; }

    public Optimizer CreateOptimizer() => new(real, catalog, journal, elevated);

    private CancellationTokenSource? _soon;
    private bool _again;

    /// <summary>
    /// Re-analyzes shortly after a change made anywhere in the app, so every page drops what was just done.
    /// Several changes in a row give one analysis; a change during an analysis gives one more after it.
    /// </summary>
    public void RefreshSoon()
    {
        _soon?.Cancel();
        var cts = _soon = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromSeconds(1.5), cts.Token).ContinueWith(
            t =>
            {
                if (!t.IsCanceled)
                {
                    System.Windows.Application.Current?.Dispatcher.InvokeAsync(RunQueuedAsync);
                }
            },
            TaskScheduler.Default);
    }

    private async Task RunQueuedAsync()
    {
        if (IsRunning)
        {
            _again = true;
            return;
        }

        try
        {
            await AnalyzeAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            // LastError already holds the reason; pages show it.
        }
    }

    /// <summary>The same analysis is shown differently (suggestions hidden or shown again): pages refresh.</summary>
    public void NotifyViewChanged() => Changed?.Invoke();

    /// <summary>A fresh analysis made elsewhere (verification step of an optimization) becomes the current one.</summary>
    public void Publish(EngineResult result)
    {
        Latest = result;
        try
        {
            history.AddAnalysis(result);
        }
        catch (Exception)
        {
        }

        Changed?.Invoke();
    }

    public Task<EngineResult> AnalyzeAsync(IProgress<OptimizeProgress>? progress = null, CancellationToken ct = default)
    {
        if (_running is { IsCompleted: false })
        {
            return _running;
        }

        _running = RunAsync(progress, ct);
        Changed?.Invoke();
        return _running;
    }

    private async Task<EngineResult> RunAsync(IProgress<OptimizeProgress>? progress, CancellationToken ct)
    {
        try
        {
            var r = await Task.Run(() => CreateOptimizer().AnalyzeAsync(progress, ct), ct).ConfigureAwait(true);
            Latest = r;
            LastError = null;
            try
            {
                history.AddAnalysis(r);
            }
            catch (Exception)
            {
                // History is a convenience; a locked database must not break the analysis.
            }

            return r;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex.Message;
            throw;
        }
        finally
        {
            Changed?.Invoke();
            if (_again)
            {
                _again = false;
                RefreshSoon();
            }
        }
    }
}
