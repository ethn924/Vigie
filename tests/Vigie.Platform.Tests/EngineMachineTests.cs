using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;
using Xunit.Abstractions;

namespace Vigie.Platform.Tests;

[Trait("Category", "Machine")]
public sealed class EngineMachineTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Real_analysis_is_consistent_and_simulated_run_changes_nothing()
    {
        var real = new RealSystemContext();
        var optimizer = new Optimizer(real, Catalog.Create(), new InMemoryJournal(), elevated: null);
        var analysis = await optimizer.AnalyzeAsync(null, CancellationToken.None);
        var s = analysis.Snapshot;

        output.WriteLine($"Erreurs de collecte : {string.Join(" | ", s.Errors)}");
        output.WriteLine($"Plan : {s.PlanName(s.ActivePlan)} ; écrans : {string.Join(", ", s.Displays.Select(d => $"{d.RefreshHz}/{d.MaxRefreshHz} Hz sur {d.Adapter}"))}");
        output.WriteLine($"Mémoire : {s.Memory}");
        output.WriteLine($"TRIM : {s.Trim} ; GPU : {string.Join(", ", s.NvidiaGpus.Select(g => $"{g.Name} x{g.PcieWidth}/{g.PcieMaxWidth} P[{string.Join(",", g.IdlePStates)}] {g.IdleLoadPercent:0}%"))}");
        foreach (var c in s.Cleanup)
        {
            output.WriteLine($"Nettoyable : {c.Target} {c.Files} fichiers {c.Bytes / 1048576} Mo");
        }

        foreach (var f in analysis.Findings)
        {
            output.WriteLine($"[CONSTAT {f.Severity}/{f.Certainty}] {f.Domain} {f.Title}");
        }

        foreach (var r in analysis.Recommendations)
        {
            output.WriteLine($"[RECO {r.Class}{(r.EligibleForAutomaticPlan ? " AUTO" : string.Empty)}] {r.Id} — {r.Title}");
        }

        foreach (var p in analysis.Passed)
        {
            output.WriteLine($"[OK] {p.Label} : {p.Detail}");
        }

        foreach (var sc in analysis.Scores)
        {
            output.WriteLine($"[SCORE] {sc.Domain} {sc.Score?.ToString() ?? "—"} {sc.Label} {string.Join(" ; ", sc.Penalties)}");
        }

        output.WriteLine($"Global : {RecommendationEngine.Overall(analysis.Scores)}");

        Assert.NotEmpty(s.Inventory.Components);
        Assert.All(analysis.Findings, f => Assert.NotEmpty(f.Evidence));
        Assert.Equal(analysis.Recommendations.Count, analysis.Recommendations.Select(r => r.Id).Distinct().Count());
        Assert.All(analysis.Recommendations.Where(r => r.Operation is not null), r => Assert.Contains(r.Operation!.OperationId, Catalog.Create().Ids));
        Assert.All(analysis.Automatic, r => Assert.Equal(RecommendationClass.Safe, r.Class));

        // Simulate everything that is actionable: Windows must be left exactly as it was.
        var powerBefore = real.Power.GetActive();
        var plan = optimizer.BuildPlan(analysis, analysis.Recommendations.Where(r => r.Actionable).Select(r => r.Id));
        var report = await optimizer.ExecuteAsync(analysis, plan, simulate: true, null, CancellationToken.None);
        output.WriteLine($"Simulation : {report.Conclusion}");
        foreach (var t in report.Transactions)
        {
            output.WriteLine($"  {t.Status} : {t.Summary}");
        }

        Assert.True(report.Simulated);
        Assert.Equal(powerBefore, real.Power.GetActive());
        Assert.DoesNotContain(report.Transactions, t => t.Status == TransactionStatus.RollbackFailed);
    }
}
