using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;

namespace Vigie.Operations.Engine;

/// <summary>The nine steps of "Optimiser mon PC au maximum", in order.</summary>
public enum OptimizeStep
{
    Diagnose,
    Detect,
    Evaluate,
    Plan,
    Present,
    Prepare,
    Execute,
    Verify,
    Report,
}

public sealed record OptimizeProgress(OptimizeStep Step, string Message, double? Fraction = null);

/// <summary>Runs a transaction with administrator rights (the Vigie.Elevated helper, one UAC prompt per transaction).</summary>
public interface IElevatedRunner
{
    Task<TransactionResult> RunAsync(TransactionPlan plan, IProgress<TransactionProgress>? progress, CancellationToken ct);
}

public sealed record OptimizePlan(
    Guid Id,
    IReadOnlyList<Recommendation> Selected,
    TransactionPlan UserPlan,
    TransactionPlan ElevatedPlan,
    bool RestorePointFirst,
    bool RequiresReboot)
{
    public bool IsEmpty => UserPlan.Items.Count == 0 && ElevatedPlan.Items.Count == 0;
}

public sealed record OptimizeReport(
    bool Simulated,
    EngineResult Before,
    EngineResult? After,
    OptimizePlan Plan,
    IReadOnlyList<TransactionResult> Transactions,
    IReadOnlyList<string> Resolved,
    IReadOnlyList<string> StillPresent,
    IReadOnlyList<string> Skipped,
    bool RebootRequired,
    string Conclusion);

/// <summary>
/// Orchestrates analysis, planning, execution and verification. Never applies anything the plan does not list, never
/// asks for rights it does not need, and reports honestly when there is nothing worth doing.
/// </summary>
public sealed class Optimizer(ISystemContext real, IOperationCatalog catalog, IJournal journal, IElevatedRunner? elevated)
{
    public const string NothingLeft = "Aucune optimisation supplémentaire pertinente détectée.";

    /// <summary>Steps 1 to 3: read the machine, find problems, evaluate changes.</summary>
    public async Task<EngineResult> AnalyzeAsync(IProgress<OptimizeProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new OptimizeProgress(OptimizeStep.Diagnose, "Lecture du matériel, de Windows et des journaux"));
        var snapshot = await SnapshotBuilder.CollectAsync(real, new Progress<string>(m => progress?.Report(new OptimizeProgress(OptimizeStep.Diagnose, m))), ct).ConfigureAwait(false);
        progress?.Report(new OptimizeProgress(OptimizeStep.Detect, "Recherche des problèmes"));
        var result = RecommendationEngine.Evaluate(snapshot);
        progress?.Report(new OptimizeProgress(OptimizeStep.Evaluate, $"{result.Findings.Count} constat(s), {result.Recommendations.Count(r => r.Actionable)} changement(s) possibles"));
        return result;
    }

    /// <summary>
    /// Step 4. Without a selection: the automatic changes (safe, reversible, no reboot). With a selection: exactly what the user
    /// ticked, automatic ones included only if still ticked. Unknown or non-actionable ids are ignored.
    /// </summary>
    public OptimizePlan BuildPlan(EngineResult analysis, IEnumerable<string>? userSelected = null)
    {
        var ticked = userSelected is null ? null : new HashSet<string>(userSelected, StringComparer.Ordinal);
        var selected = analysis.Recommendations
            .Where(r => r.Operation is not null && r.Actionable && (ticked is null ? r.EligibleForAutomaticPlan : ticked.Contains(r.Id)))
            .ToList();

        var user = new List<OperationRequest>();
        var admin = new List<OperationRequest>();
        var reboot = false;
        var systemChange = false;
        foreach (var r in selected)
        {
            var op = catalog.Create(r.Operation!.OperationId, real);
            if (op is null)
            {
                continue;
            }

            reboot |= op.RequiresReboot(r.Operation);
            if (op.RequiresElevation(r.Operation))
            {
                admin.Add(r.Operation);
                systemChange |= op.Reversibility != Reversibility.NoStateChange;
            }
            else
            {
                user.Add(r.Operation);
            }
        }

        // A restore point before machine-wide changes, as a safety net beyond Vigie's own journal.
        if (systemChange)
        {
            admin.Insert(0, OperationRequest.Of(RestorePointOperation.OpId, ("description", "Vigie — avant optimisation")));
        }

        var id = Guid.NewGuid();
        return new OptimizePlan(id, selected, new TransactionPlan(id, "Optimisation (utilisateur)", user), new TransactionPlan(Guid.NewGuid(), "Optimisation (administrateur)", admin),
            systemChange, reboot);
    }

    /// <summary>Steps 6 to 9. Step 5 (presentation and consent) belongs to the interface.</summary>
    public async Task<OptimizeReport> ExecuteAsync(EngineResult before, OptimizePlan plan, bool simulate, IProgress<OptimizeProgress>? progress, CancellationToken ct)
    {
        if (plan.IsEmpty)
        {
            progress?.Report(new OptimizeProgress(OptimizeStep.Report, NothingLeft));
            return new OptimizeReport(simulate, before, before, plan, [], [], [], [], false, NothingLeft);
        }

        var runner = new TransactionRunner(catalog, journal);
        var transactions = new List<TransactionResult>();
        var skipped = new List<string>();
        var sim = simulate ? new SimulatedSystemContext(real) : null;
        ISystemContext context = sim ?? real;

        progress?.Report(new OptimizeProgress(OptimizeStep.Prepare, plan.RestorePointFirst ? "Point de restauration et sauvegarde des valeurs actuelles" : "Sauvegarde des valeurs actuelles"));

        IProgress<TransactionProgress> Relay(int part, int parts) => new Progress<TransactionProgress>(p =>
            progress?.Report(new OptimizeProgress(OptimizeStep.Execute, $"{p.OperationTitle} : {p.Message}", (part + (double)p.Index / Math.Max(1, p.Count)) / parts)));

        var parts = (plan.UserPlan.Items.Count > 0 ? 1 : 0) + (plan.ElevatedPlan.Items.Count > 0 ? 1 : 0);
        var part = 0;
        if (plan.UserPlan.Items.Count > 0)
        {
            transactions.Add(await runner.RunAsync(plan.UserPlan, context, Relay(part++, parts), ct).ConfigureAwait(false));
        }

        if (plan.ElevatedPlan.Items.Count > 0)
        {
            if (simulate)
            {
                // Simulation runs everything in memory, administrator part included: nothing reaches Windows.
                transactions.Add(await runner.RunAsync(plan.ElevatedPlan, context, Relay(part++, parts), ct).ConfigureAwait(false));
            }
            else if (real.IsElevated)
            {
                transactions.Add(await runner.RunAsync(plan.ElevatedPlan, real, Relay(part++, parts), ct).ConfigureAwait(false));
            }
            else if (elevated is not null)
            {
                try
                {
                    transactions.Add(await elevated.RunAsync(plan.ElevatedPlan, Relay(part++, parts), ct).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    skipped.AddRange(plan.ElevatedPlan.Items.Select(i => $"{i.OperationId} : autorisation administrateur refusée"));
                }
            }
            else
            {
                skipped.AddRange(plan.ElevatedPlan.Items.Select(i => $"{i.OperationId} : droits administrateur indisponibles"));
            }
        }

        progress?.Report(new OptimizeProgress(OptimizeStep.Verify, simulate ? "Vérification en mémoire" : "Nouvelle analyse pour vérifier l'effet réel"));
        var applied = transactions.Where(t => t.Status == TransactionStatus.Committed)
            .SelectMany(t => t.Items).Where(i => i.Status is ItemStatus.Applied or ItemStatus.Skipped).Select(i => i.Request).ToList();
        EngineResult? after = null;
        var resolved = new List<string>();
        var still = new List<string>();
        foreach (var r in plan.Selected)
        {
            if (!applied.Any(a => a.OperationId == r.Operation!.OperationId && a.Parameters.SequenceEqual(r.Operation.Parameters)))
            {
                continue;
            }

            resolved.Add(r.Title);
        }

        if (!simulate)
        {
            after = await AnalyzeAsync(null, ct).ConfigureAwait(false);
            var remaining = after.Recommendations.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            // A change is only "resolved" when the new analysis no longer asks for it (reboot-bound changes excepted).
            foreach (var r in plan.Selected.Where(r => remaining.Contains(r.Id) && !r.RequiresReboot && r.Reversibility != Reversibility.Irreversible))
            {
                resolved.Remove(r.Title);
                still.Add(r.Title);
            }
        }

        var reboot = transactions.Any(t => t.RebootRequired);
        progress?.Report(new OptimizeProgress(OptimizeStep.Report, "Bilan"));
        return new OptimizeReport(simulate, before, after, plan, transactions, resolved, still, skipped, reboot, Conclude(simulate, transactions, resolved, still, skipped, reboot, after));
    }

    private static string Conclude(bool simulate, IReadOnlyList<TransactionResult> tx, IReadOnlyList<string> resolved, IReadOnlyList<string> still, IReadOnlyList<string> skipped,
        bool reboot, EngineResult? after)
    {
        var parts = new List<string>();
        var prefix = simulate ? "Simulation : " : string.Empty;
        if (tx.Any(t => t.Status is TransactionStatus.RolledBack or TransactionStatus.Cancelled))
        {
            parts.Add($"{prefix}une étape a échoué ou a été annulée ; les changements de cette transaction ont été défaits.");
        }

        if (tx.Any(t => t.Status == TransactionStatus.RollbackFailed))
        {
            parts.Add("ATTENTION : un retour arrière a échoué. Consultez l'historique pour le détail et restaurez manuellement la valeur indiquée.");
        }

        if (resolved.Count > 0)
        {
            parts.Add($"{prefix}{resolved.Count} changement(s) {(simulate ? "seraient appliqués" : "appliqué(s) et vérifié(s)")}.");
        }

        if (still.Count > 0)
        {
            parts.Add($"{still.Count} changement(s) n'ont pas l'effet attendu : {string.Join(", ", still)}.");
        }

        if (skipped.Count > 0)
        {
            parts.Add($"{skipped.Count} changement(s) non effectué(s) faute de droits administrateur.");
        }

        if (reboot)
        {
            parts.Add("Un redémarrage est nécessaire pour terminer.");
        }

        if (after is not null && after.Automatic.Count == 0)
        {
            parts.Add(NothingLeft);
        }

        return parts.Count == 0 ? NothingLeft : string.Join(" ", parts);
    }
}
