using Vigie.Core.Model;
using Vigie.Core.Operations;

namespace Vigie.Core.Tests;

public sealed class TransactionRunnerTests
{
    private sealed class State
    {
        public Dictionary<string, string> Values { get; } = new() { ["a"] = "1", ["b"] = "1", ["c"] = "1" };
    }

    private sealed class SetOp(State state, string key, string? failOn = null) : IOperation
    {
        public string Id => "test." + key;

        public string Title => "Mettre " + key;

        public Reversibility Reversibility => Reversibility.Reversible;

        public bool RequiresReboot(OperationRequest r) => false;

        public bool RequiresElevation(OperationRequest r) => failOn == "elevation";

        public ValidationResult Validate(OperationRequest r) =>
            r.Get("value") is { Length: > 0 } ? ValidationResult.Ok : ValidationResult.Fail("valeur manquante");

        public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct) =>
            Task.FromResult(new Inspection(failOn != "precondition", ["ok"], state.Values[key], r.Get("value")!, [], state.Values[key] == r.Get("value")));

        public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
            Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?> { ["v"] = state.Values[key] }));

        public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? p, CancellationToken ct)
        {
            state.Values[key] = r.Get("value")!;
            return Task.FromResult(failOn == "apply" ? StepResult.Fail("boom") : StepResult.Ok("fait"));
        }

        public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) =>
            Task.FromResult(failOn == "verify" ? StepResult.Fail("pas pris") : StepResult.Ok("vu"));

        public Task<StepResult> RollbackAsync(OperationBackup b, CancellationToken ct)
        {
            if (failOn == "rollback")
            {
                return Task.FromResult(StepResult.Fail("coincé"));
            }

            state.Values[key] = b.Get("v")!;
            return Task.FromResult(StepResult.Ok("remis"));
        }
    }

    private sealed class NullContext : ISystemContext
    {
        public NullContext(bool elevated = true) => IsElevated = elevated;

        public ExecutionMode Mode => ExecutionMode.Real;

        public bool IsElevated { get; }

        public IRegistryStore Registry => throw new NotSupportedException();

        public IPowerPlans Power => throw new NotSupportedException();

        public IVolumeMaintenance Volumes => throw new NotSupportedException();

        public ISystemRepair Repair => throw new NotSupportedException();

        public IRestorePoints RestorePoints => throw new NotSupportedException();

        public IFileCleaner Files => throw new NotSupportedException();

        public IProcessTuning Processes => throw new NotSupportedException();

        public INetworkMaintenance Network => throw new NotSupportedException();

        public IScheduledTasks Tasks => throw new NotSupportedException();
    }

    private static (TransactionRunner Runner, State State, InMemoryJournal Journal) Build(Dictionary<string, string?>? failures = null)
    {
        var state = new State();
        var catalog = new OperationCatalog();
        foreach (var k in new[] { "a", "b", "c" })
        {
            string? f = null;
            failures?.TryGetValue(k, out f);
            catalog.Register("test." + k, _ => new SetOp(state, k, f));
        }

        var journal = new InMemoryJournal();
        return (new TransactionRunner(catalog, journal), state, journal);
    }

    private static TransactionPlan Plan(params string[] keys) =>
        TransactionPlan.Of("t", [.. keys.Select(k => OperationRequest.Of("test." + k, ("value", "2")))]);

    [Fact]
    public async Task Commits_all_changes_when_everything_succeeds()
    {
        var (runner, state, journal) = Build();
        var r = await runner.RunAsync(Plan("a", "b"), new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.Committed, r.Status);
        Assert.Equal("2", state.Values["a"]);
        Assert.Equal("2", state.Values["b"]);
        Assert.Equal(2, journal.ReadAll().Count(e => e.Phase == JournalPhase.Committed));
    }

    [Fact]
    public async Task Verify_failure_restores_every_previous_change_in_reverse_order()
    {
        var (runner, state, journal) = Build(new() { ["c"] = "verify" });
        var r = await runner.RunAsync(Plan("a", "b", "c"), new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.RolledBack, r.Status);
        Assert.All(state.Values.Values, v => Assert.Equal("1", v));
        var rolled = journal.ReadAll().Where(e => e.Phase == JournalPhase.RolledBack).Select(e => e.OperationId).ToList();
        Assert.Equal(["test.c", "test.b", "test.a"], rolled);
        Assert.Equal(ItemStatus.Failed, r.Items[2].Status);
        Assert.Equal(ItemStatus.RolledBack, r.Items[0].Status);
    }

    [Fact]
    public async Task Apply_failure_rolls_back_the_partially_applied_step_too()
    {
        var (runner, state, _) = Build(new() { ["b"] = "apply" });
        var r = await runner.RunAsync(Plan("a", "b", "c"), new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.RolledBack, r.Status);
        Assert.All(state.Values.Values, v => Assert.Equal("1", v));
        Assert.Equal(ItemStatus.NotRun, r.Items[2].Status);
    }

    [Fact]
    public async Task Failed_precondition_rejects_plan_before_any_change()
    {
        var (runner, state, journal) = Build(new() { ["c"] = "precondition" });
        var r = await runner.RunAsync(Plan("a", "b", "c"), new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.RejectedBeforeChanges, r.Status);
        Assert.All(state.Values.Values, v => Assert.Equal("1", v));
        Assert.DoesNotContain(journal.ReadAll(), e => e.Phase == JournalPhase.Applied);
    }

    [Fact]
    public async Task Unknown_operation_is_refused()
    {
        var (runner, state, _) = Build();
        var plan = TransactionPlan.Of("t", OperationRequest.Of("test.a", ("value", "2")), OperationRequest.Of("rm -rf", ("value", "x")));
        var r = await runner.RunAsync(plan, new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.RejectedBeforeChanges, r.Status);
        Assert.Equal("1", state.Values["a"]);
    }

    [Fact]
    public async Task Invalid_parameters_are_refused()
    {
        var (runner, _, _) = Build();
        var plan = TransactionPlan.Of("t", OperationRequest.Of("test.a"));
        var r = await runner.RunAsync(plan, new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.RejectedBeforeChanges, r.Status);
        Assert.Contains("valeur manquante", r.Items[0].Message);
    }

    [Fact]
    public async Task Elevation_required_without_rights_is_refused()
    {
        var (runner, state, _) = Build(new() { ["a"] = "elevation" });
        var r = await runner.RunAsync(Plan("a"), new NullContext(elevated: false), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.RejectedBeforeChanges, r.Status);
        Assert.Equal("1", state.Values["a"]);
    }

    [Fact]
    public async Task Already_in_target_state_is_skipped_and_reports_nothing_to_do()
    {
        var (runner, state, _) = Build();
        state.Values["a"] = "2";
        var r = await runner.RunAsync(Plan("a"), new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.NothingToDo, r.Status);
        Assert.Equal(ItemStatus.Skipped, r.Items[0].Status);
    }

    [Fact]
    public async Task Rollback_failure_is_reported_never_hidden()
    {
        var (runner, _, _) = Build(new() { ["a"] = "rollback", ["b"] = "verify" });
        var r = await runner.RunAsync(Plan("a", "b"), new NullContext(), null, CancellationToken.None);

        Assert.Equal(TransactionStatus.RollbackFailed, r.Status);
        Assert.Equal(ItemStatus.RollbackFailed, r.Items[0].Status);
        Assert.Contains("ATTENTION", r.Summary);
    }

    [Fact]
    public async Task Cancellation_before_start_changes_nothing()
    {
        var (runner, state, _) = Build();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = await runner.RunAsync(Plan("a", "b"), new NullContext(), null, cts.Token);

        Assert.Equal(TransactionStatus.Cancelled, r.Status);
        Assert.All(state.Values.Values, v => Assert.Equal("1", v));
    }

    [Fact]
    public void Journal_items_are_told_apart_by_parameters()
    {
        var tx = Guid.NewGuid();
        JournalEntry E(string name) => new(tx, "startup.setEnabled", JournalPhase.Committed, DateTimeOffset.UtcNow, false, "ok", new Dictionary<string, string> { ["name"] = name });
        Assert.True(E("a").SameItem(E("a")));
        Assert.False(E("a").SameItem(E("b")));
        Assert.False(E("a").SameItem(E("a") with { TransactionId = Guid.NewGuid() }));
        Assert.False(E("a").SameItem(E("a") with { Parameters = null }));
    }

    [Fact]
    public async Task Undo_restores_a_committed_change_once()
    {
        var (runner, state, journal) = Build();
        await runner.RunAsync(Plan("a"), new NullContext(), null, CancellationToken.None);
        var committed = journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed);

        var first = await runner.UndoAsync(committed, new NullContext(), CancellationToken.None);
        var second = await runner.UndoAsync(committed, new NullContext(), CancellationToken.None);

        Assert.True(first.Success);
        Assert.Equal("1", state.Values["a"]);
        Assert.False(second.Success);
    }

    [Fact]
    public void Jsonl_journal_survives_a_torn_last_line()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vigie-journal-{Guid.NewGuid():N}.jsonl");
        try
        {
            var j = new JsonlJournal(path);
            var backup = new OperationBackup("x", new Dictionary<string, string?> { ["k"] = "v", ["n"] = null });
            j.Append(new JournalEntry(Guid.NewGuid(), "x", JournalPhase.Committed, DateTimeOffset.UtcNow, false, "ok", Backup: backup));
            File.AppendAllText(path, "{\"TransactionId\":\"trunc");

            var all = j.ReadAll();
            Assert.Single(all);
            Assert.Equal("v", all[0].Backup!.Get("k"));
            Assert.Null(all[0].Backup!.Get("n"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
