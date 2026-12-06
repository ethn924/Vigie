using Vigie.Core.Model;

namespace Vigie.Core.Operations;

public sealed record TransactionPlan(Guid Id, string Title, IReadOnlyList<OperationRequest> Items)
{
    public static TransactionPlan Of(string title, params OperationRequest[] items) => new(Guid.NewGuid(), title, items);
}

public enum ItemStatus
{
    Pending,
    Skipped,
    Applied,
    RolledBack,
    Failed,
    RollbackFailed,
    NotRun,
}

public sealed record ItemResult(OperationRequest Request, string Title, ItemStatus Status, string Message, Inspection? Inspection, bool RequiresReboot);

public enum TransactionStatus
{
    Committed,
    NothingToDo,
    RejectedBeforeChanges,
    RolledBack,
    RollbackFailed,
    Cancelled,
}

public sealed record TransactionResult(Guid Id, TransactionStatus Status, bool Simulated, IReadOnlyList<ItemResult> Items, string Summary)
{
    public bool RebootRequired => Items.Any(i => i.Status == ItemStatus.Applied && i.RequiresReboot);
}

public sealed record TransactionProgress(int Index, int Count, string OperationTitle, string Message);

/// <summary>
/// Runs a plan as one unit: every precondition is checked before any change, every change is verified,
/// and any failure or cancellation puts back everything already changed, in reverse order.
/// </summary>
public sealed class TransactionRunner(IOperationCatalog catalog, IJournal journal, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<(OperationRequest Request, IOperation? Op, ValidationResult Validation, Inspection? Inspection)>> PreviewAsync(
        TransactionPlan plan, ISystemContext context, CancellationToken ct)
    {
        var list = new List<(OperationRequest, IOperation?, ValidationResult, Inspection?)>();
        foreach (var req in plan.Items)
        {
            var op = catalog.Create(req.OperationId, context);
            if (op is null)
            {
                list.Add((req, null, ValidationResult.Fail($"Opération inconnue : {req.OperationId}"), null));
                continue;
            }

            var v = op.Validate(req);
            list.Add((req, op, v, v.IsValid ? await SafeInspect(op, req, ct).ConfigureAwait(false) : null));
        }

        return list;
    }

    public async Task<TransactionResult> RunAsync(TransactionPlan plan, ISystemContext context, IProgress<TransactionProgress>? progress, CancellationToken ct)
    {
        var simulated = context.Mode == ExecutionMode.Simulation;
        var results = new ItemResult[plan.Items.Count];
        var ops = new IOperation[plan.Items.Count];
        var inspections = new Inspection[plan.Items.Count];

        // 1. Resolve, validate and inspect everything first. A single refusal stops the plan before any change.
        var preview = await PreviewAsync(plan, context, ct).ConfigureAwait(false);
        var rejected = false;
        for (var i = 0; i < preview.Count; i++)
        {
            var (req, op, validation, inspection) = preview[i];
            var title = op?.Title ?? req.OperationId;
            if (op is null || !validation.IsValid)
            {
                results[i] = new ItemResult(req, title, ItemStatus.Failed, string.Join(" ; ", validation.Errors), null, false);
                Log(plan, req, JournalPhase.PreconditionFailed, simulated, results[i].Message, title: title);
                rejected = true;
                continue;
            }

            if (op.RequiresElevation(req) && !context.IsElevated)
            {
                results[i] = new ItemResult(req, title, ItemStatus.Failed, "Droits administrateur requis.", inspection, false);
                Log(plan, req, JournalPhase.PreconditionFailed, simulated, results[i].Message, title: title);
                rejected = true;
                continue;
            }

            if (inspection is null || !inspection.PreconditionsMet)
            {
                var why = inspection is null ? "Inspection impossible." : string.Join(" ; ", inspection.Preconditions);
                results[i] = new ItemResult(req, title, ItemStatus.Failed, why, inspection, false);
                Log(plan, req, JournalPhase.PreconditionFailed, simulated, why, title: title);
                rejected = true;
                continue;
            }

            ops[i] = op;
            inspections[i] = inspection;
            results[i] = new ItemResult(req, title, ItemStatus.Pending, string.Empty, inspection, op.RequiresReboot(req));
            Log(plan, req, JournalPhase.Planned, simulated, $"{inspection.CurrentState} → {inspection.PlannedState}", title: title);
        }

        if (rejected)
        {
            for (var i = 0; i < results.Length; i++)
            {
                if (results[i].Status == ItemStatus.Pending)
                {
                    results[i] = results[i] with { Status = ItemStatus.NotRun, Message = "Non exécuté : une autre étape a été refusée." };
                }
            }

            return new TransactionResult(plan.Id, TransactionStatus.RejectedBeforeChanges, simulated, results,
                "Aucune modification : au moins une condition préalable n'est pas remplie.");
        }

        // 2. Apply in order; verify each; undo everything on the first failure or on cancellation.
        var applied = new Stack<(int Index, OperationBackup Backup)>();
        for (var i = 0; i < plan.Items.Count; i++)
        {
            var req = plan.Items[i];
            var op = ops[i];
            progress?.Report(new TransactionProgress(i, plan.Items.Count, op.Title, "Préparation"));

            if (inspections[i].AlreadyInTargetState)
            {
                results[i] = results[i] with { Status = ItemStatus.Skipped, Message = "Déjà dans l'état visé, rien à changer." };
                Log(plan, req, JournalPhase.Skipped, simulated, results[i].Message, title: op.Title);
                continue;
            }

            if (ct.IsCancellationRequested)
            {
                return await Abort(plan, context, results, ops, applied, simulated, TransactionStatus.Cancelled, "Annulé par l'utilisateur.").ConfigureAwait(false);
            }

            OperationBackup backup;
            try
            {
                backup = await op.BackupAsync(req, ct).ConfigureAwait(false);
                Log(plan, req, JournalPhase.BackedUp, simulated, "État initial sauvegardé.", backup, op.Title);
            }
            catch (Exception ex)
            {
                results[i] = results[i] with { Status = ItemStatus.Failed, Message = "Sauvegarde impossible : " + ex.Message };
                Log(plan, req, JournalPhase.Failed, simulated, results[i].Message, title: op.Title);
                return await Abort(plan, context, results, ops, applied, simulated, TransactionStatus.RolledBack, results[i].Message).ConfigureAwait(false);
            }

            StepResult apply;
            try
            {
                var p = new Progress<string>(m => progress?.Report(new TransactionProgress(i, plan.Items.Count, op.Title, m)));
                apply = await op.ApplyAsync(req, p, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                applied.Push((i, backup));
                return await Abort(plan, context, results, ops, applied, simulated, TransactionStatus.Cancelled, "Annulé pendant l'exécution.").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                apply = StepResult.Fail(ex.Message);
            }

            // Even a failed apply may have changed part of the state: it is always rolled back from its backup.
            applied.Push((i, backup));
            if (!apply.Success)
            {
                results[i] = results[i] with { Status = ItemStatus.Failed, Message = apply.Message };
                Log(plan, req, JournalPhase.Failed, simulated, apply.Message, title: op.Title);
                return await Abort(plan, context, results, ops, applied, simulated, TransactionStatus.RolledBack, $"Échec de « {op.Title} » : {apply.Message}").ConfigureAwait(false);
            }

            Log(plan, req, JournalPhase.Applied, simulated, apply.Message, title: op.Title);
            StepResult verify;
            try
            {
                verify = await op.VerifyAsync(req, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                verify = StepResult.Fail("Vérification impossible : " + ex.Message);
            }

            if (!verify.Success)
            {
                results[i] = results[i] with { Status = ItemStatus.Failed, Message = verify.Message };
                Log(plan, req, JournalPhase.Failed, simulated, verify.Message, title: op.Title);
                return await Abort(plan, context, results, ops, applied, simulated, TransactionStatus.RolledBack, $"Vérification de « {op.Title} » échouée : {verify.Message}").ConfigureAwait(false);
            }

            results[i] = results[i] with { Status = ItemStatus.Applied, Message = apply.Message };
            Log(plan, req, JournalPhase.Verified, simulated, verify.Message, backup, op.Title);
        }

        foreach (var (index, backup) in applied)
        {
            Log(plan, plan.Items[index], JournalPhase.Committed, simulated, "Validé.", backup, ops[index].Title);
        }

        var any = results.Any(r => r.Status == ItemStatus.Applied);
        return new TransactionResult(plan.Id, any ? TransactionStatus.Committed : TransactionStatus.NothingToDo, simulated, results,
            any ? $"{results.Count(r => r.Status == ItemStatus.Applied)} modification(s) appliquée(s) et vérifiée(s)." : "Rien à changer : tout était déjà dans l'état visé.");
    }

    /// <summary>Undo one committed change later, from the backup kept in the journal.</summary>
    public async Task<StepResult> UndoAsync(JournalEntry committed, ISystemContext context, CancellationToken ct)
    {
        if (committed.Phase != JournalPhase.Committed || committed.Backup is null)
        {
            return StepResult.Fail("Cette entrée du journal ne peut pas être annulée.");
        }

        var op = catalog.Create(committed.OperationId, context);
        if (op is null)
        {
            return StepResult.Fail("Opération inconnue.");
        }

        if (op.Reversibility == Reversibility.Irreversible)
        {
            return StepResult.Fail("Modification irréversible.");
        }

        var undone = journal.ReadAll().Any(e => e.TransactionId == committed.TransactionId && e.OperationId == committed.OperationId && e.Phase == JournalPhase.Undone);
        if (undone)
        {
            return StepResult.Fail("Déjà annulée.");
        }

        StepResult r;
        try
        {
            r = await op.RollbackAsync(committed.Backup, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            r = StepResult.Fail(ex.Message);
        }

        journal.Append(new JournalEntry(committed.TransactionId, committed.OperationId, r.Success ? JournalPhase.Undone : JournalPhase.UndoFailed,
            _time.GetUtcNow(), context.Mode == ExecutionMode.Simulation, r.Message, committed.Parameters, committed.Backup, op.Title));
        return r;
    }

    private async Task<TransactionResult> Abort(TransactionPlan plan, ISystemContext context, ItemResult[] results, IOperation[] ops,
        Stack<(int Index, OperationBackup Backup)> applied, bool simulated, TransactionStatus status, string reason)
    {
        var rollbackFailed = false;
        while (applied.Count > 0)
        {
            var (index, backup) = applied.Pop();
            var op = ops[index];
            StepResult r;
            try
            {
                r = await op.RollbackAsync(backup, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                r = StepResult.Fail(ex.Message);
            }

            var failedHere = results[index].Status == ItemStatus.Failed;
            if (r.Success)
            {
                results[index] = results[index] with
                {
                    Status = failedHere ? ItemStatus.Failed : ItemStatus.RolledBack,
                    Message = failedHere ? results[index].Message + " (état initial restauré)" : "Restauré : " + reason,
                };
                Log(plan, plan.Items[index], JournalPhase.RolledBack, simulated, r.Message, backup, op.Title);
            }
            else
            {
                rollbackFailed = true;
                results[index] = results[index] with { Status = ItemStatus.RollbackFailed, Message = "Restauration impossible : " + r.Message };
                Log(plan, plan.Items[index], JournalPhase.RollbackFailed, simulated, r.Message, backup, op.Title);
            }
        }

        for (var i = 0; i < results.Length; i++)
        {
            if (results[i].Status == ItemStatus.Pending)
            {
                results[i] = results[i] with { Status = ItemStatus.NotRun, Message = "Non exécuté." };
                if (status == TransactionStatus.Cancelled)
                {
                    Log(plan, plan.Items[i], JournalPhase.Cancelled, simulated, "Non exécuté (annulation).", title: results[i].Title);
                }
            }
        }

        _ = context;
        return new TransactionResult(plan.Id, rollbackFailed ? TransactionStatus.RollbackFailed : status, simulated, results,
            rollbackFailed ? reason + " — ATTENTION : au moins une restauration a échoué, voir le journal." : reason + " — état initial restauré.");
    }

    private static async Task<Inspection?> SafeInspect(IOperation op, OperationRequest req, CancellationToken ct)
    {
        try
        {
            return await op.InspectAsync(req, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new Inspection(false, ["Lecture de l'état impossible : " + ex.Message], "inconnu", "inconnu", []);
        }
    }

    private void Log(TransactionPlan plan, OperationRequest req, JournalPhase phase, bool simulated, string message, OperationBackup? backup = null, string? title = null) =>
        journal.Append(new JournalEntry(plan.Id, req.OperationId, phase, _time.GetUtcNow(), simulated, message, req.Parameters, backup, title));
}
