using System.Globalization;
using Vigie.Collectors;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Platform;

namespace Vigie.Operations.Ops;

/// <summary>Switch the active power plan to another existing plan; the previous one is restored on undo.</summary>
public sealed class PowerPlanOperation(ISystemContext context) : IOperation
{
    public const string OpId = "power.setActivePlan";

    public string Id => OpId;

    public string Title => "Plan d'alimentation actif";

    public Reversibility Reversibility => Reversibility.Reversible;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => false;

    public ValidationResult Validate(OperationRequest r) => Guid.TryParse(r.Get("plan"), out _) ? ValidationResult.Ok : ValidationResult.Fail("Identifiant de plan invalide.");

    private PowerPlan? Find(Guid id) => context.Power.List().FirstOrDefault(p => p.Id == id);

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var target = Guid.Parse(r.Get("plan")!);
        var plans = context.Power.List();
        var active = plans.FirstOrDefault(p => p.IsActive);
        var t = plans.FirstOrDefault(p => p.Id == target);
        return Task.FromResult(new Inspection(t is not null, t is null ? ["Ce plan n'existe pas sur ce PC."] : ["Plan cible présent"],
            active?.Name ?? "inconnu", t?.Name ?? target.ToString(), [], active?.Id == target));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?> { ["plan"] = context.Power.GetActive().ToString() }));

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var id = Guid.Parse(r.Get("plan")!);
        context.Power.SetActive(id);
        return Task.FromResult(StepResult.Ok($"Plan « {Find(id)?.Name} » activé."));
    }

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(context.Power.GetActive() == Guid.Parse(r.Get("plan")!) ? StepResult.Ok("Plan actif relu conforme.") : StepResult.Fail("Le plan actif n'a pas changé."));

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        var id = Guid.Parse(backup.Get("plan")!);
        if (Find(id) is null)
        {
            return Task.FromResult(StepResult.Fail("Le plan précédent n'existe plus."));
        }

        context.Power.SetActive(id);
        return Task.FromResult(context.Power.GetActive() == id ? StepResult.Ok("Plan précédent restauré.") : StepResult.Fail("Restauration du plan refusée."));
    }
}

/// <summary>TRIM for SSDs, defragmentation for hard disks, as Windows' own "Optimize drives" does. Never defragments an SSD.</summary>
public sealed class OptimizeVolumeOperation(ISystemContext context) : IOperation
{
    public const string OpId = "storage.optimize";

    public string Id => OpId;

    public string Title => "Optimisation du volume";

    public Reversibility Reversibility => Reversibility.NoStateChange;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => true;

    public ValidationResult Validate(OperationRequest r) =>
        r.Get("drive") is { Length: 1 } d && char.IsAsciiLetter(d[0]) ? ValidationResult.Ok : ValidationResult.Fail("Lettre de lecteur invalide.");

    private VolumeOptimization ModeFor(char drive) => context.Volumes.MediaOf(drive) switch
    {
        DriveMedia.Ssd => VolumeOptimization.ReTrim,
        DriveMedia.Hdd => VolumeOptimization.Defrag,
        _ => VolumeOptimization.Analyze,
    };

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var drive = r.Get("drive")![0];
        var media = context.Volumes.MediaOf(drive);
        var mode = ModeFor(drive);
        var exists = DriveInfo.GetDrives().Any(d => char.ToUpperInvariant(d.Name[0]) == char.ToUpperInvariant(drive) && d.IsReady);
        var pre = new List<string>();
        if (!exists)
        {
            pre.Add("Le volume n'est pas prêt.");
        }

        if (media == DriveMedia.Unknown)
        {
            pre.Add("Type de support inconnu : Vigie n'optimise pas un volume dont il ignore s'il est SSD ou HDD.");
        }

        return Task.FromResult(new Inspection(pre.Count == 0, pre.Count == 0 ? [$"Support : {media}"] : pre, $"{drive}: ({media})",
            mode == VolumeOptimization.ReTrim ? "TRIM (ReTrim)" : "Défragmentation", mode == VolumeOptimization.Defrag ? ["Disque dur sollicité pendant plusieurs minutes."] : []));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?>()));

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var drive = r.Get("drive")![0];
        return context.Volumes.OptimizeAsync(drive, ModeFor(drive), progress, ct);
    }

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) => Task.FromResult(StepResult.Ok("Outil Windows terminé sans erreur."));

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct) => Task.FromResult(StepResult.Ok("Aucun réglage modifié."));
}

public sealed class RestorePointOperation(ISystemContext context) : IOperation
{
    public const string OpId = "system.restorePoint";
    private DateTimeOffset _before;
    private int _countBefore;

    public string Id => OpId;

    public string Title => "Point de restauration";

    public Reversibility Reversibility => Reversibility.NoStateChange;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => true;

    public ValidationResult Validate(OperationRequest r) =>
        r.Get("description") is { Length: > 0 and <= 120 } ? ValidationResult.Ok : ValidationResult.Fail("Description invalide.");

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var enabled = context.RestorePoints.IsProtectionEnabled();
        return Task.FromResult(new Inspection(enabled, enabled ? ["Protection du système active"] : ["La protection du système est désactivée sur ce PC."],
            $"{context.RestorePoints.List().Count} point(s) existant(s)", "1 point de plus",
            ["Windows n'accepte qu'un point par 24 h par défaut : un point récent peut être réutilisé.", "Ne sauvegarde pas vos fichiers personnels."]));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct)
    {
        var list = context.RestorePoints.List();
        _countBefore = list.Count;
        _before = DateTimeOffset.Now;
        return Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?>()));
    }

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct) =>
        context.RestorePoints.CreateAsync(r.Get("description")!, ct);

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct)
    {
        var list = context.RestorePoints.List();
        if (list.Count > _countBefore)
        {
            return Task.FromResult(StepResult.Ok("Point de restauration créé."));
        }

        var recent = list.LastOrDefault(p => p.CreatedAt > _before.AddHours(-24));
        return Task.FromResult(recent is not null
            ? StepResult.Ok($"Windows a refusé un nouveau point (limite de 24 h) ; le point du {recent.CreatedAt.LocalDateTime:g} « {recent.Description} » reste disponible.")
            : StepResult.Fail("Aucun point de restauration n'a été créé."));
    }

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct) => Task.FromResult(StepResult.Ok("Aucun réglage modifié."));
}

public sealed class RepairOperation(ISystemContext context) : IOperation
{
    public const string OpId = "system.repair";

    public string Id => OpId;

    public string Title => "Vérification / réparation de Windows";

    public Reversibility Reversibility => Reversibility.Irreversible;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => true;

    public ValidationResult Validate(OperationRequest r)
    {
        if (!Enum.TryParse<RepairTool>(r.Get("tool"), out var tool) || !Enum.IsDefined(tool))
        {
            return ValidationResult.Fail("Outil inconnu.");
        }

        return tool == RepairTool.ChkdskScan && r.Get("drive") is not { Length: 1 } ? ValidationResult.Fail("Lecteur requis pour CHKDSK.") : ValidationResult.Ok;
    }

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var tool = Enum.Parse<RepairTool>(r.Get("tool")!);
        var (what, risk) = tool switch
        {
            RepairTool.SfcScanNow => ("SFC remplace les fichiers système corrompus par la copie officielle.", "Durée 5 à 15 min."),
            RepairTool.DismRestoreHealth => ("DISM répare le magasin de composants depuis Windows Update.", "Durée 5 à 30 min, nécessite Internet."),
            RepairTool.DismScanHealth => ("DISM vérifie le magasin de composants (lecture seule).", "Durée 5 à 15 min."),
            RepairTool.DismCheckHealth => ("DISM lit l'état déjà connu (instantané).", "Aucun."),
            RepairTool.SfcVerifyOnly => ("SFC vérifie sans rien réparer.", "Durée 5 à 15 min."),
            RepairTool.ChkdskScan => ("CHKDSK /scan analyse le volume en ligne, sans démonter ni réparer.", "Lecture intensive du disque."),
            _ => (tool.ToString(), string.Empty),
        };
        return Task.FromResult(new Inspection(true, ["Outil Windows intégré"], "—", what, [risk]));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) => Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?>()));

    public async Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var tool = Enum.Parse<RepairTool>(r.Get("tool")!);
        var res = await context.Repair.RunAsync(tool, r.Get("drive")?[0], progress, ct).ConfigureAwait(false);
        // SFC: 0 = OK or repaired; DISM: 0 = OK; CHKDSK /scan: 0 = no errors, 1 = errors fixed, 2/3 = errors found.
        var ok = res.ExitCode == 0 || (tool == RepairTool.ChkdskScan && res.ExitCode == 1);
        return ok ? StepResult.Ok(res.Summary) : StepResult.Fail($"Code {res.ExitCode} : {res.Summary}");
    }

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) => Task.FromResult(StepResult.Ok("Résultat de l'outil Windows enregistré."));

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct) => Task.FromResult(StepResult.Ok("Rien à annuler."));
}

/// <summary>Deletes old temporary files inside one fixed folder. Irreversible, always previewed, never personal folders.</summary>
public sealed class TempCleanupOperation(ISystemContext context) : IOperation
{
    public const string OpId = "cleanup.files";

    public string Id => OpId;

    public string Title => "Nettoyage des fichiers temporaires";

    public Reversibility Reversibility => Reversibility.Irreversible;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) =>
        Enum.TryParse<CleanupTarget>(request.Get("target"), out var t) && t is CleanupTarget.WindowsTemp or CleanupTarget.WindowsUpdateDownloads;

    public ValidationResult Validate(OperationRequest r)
    {
        if (!Enum.TryParse<CleanupTarget>(r.Get("target"), out var t) || !Enum.IsDefined(t))
        {
            return ValidationResult.Fail("Cible inconnue.");
        }

        return int.TryParse(r.Get("minAgeHours"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) && h >= 24
            ? ValidationResult.Ok
            : ValidationResult.Fail("Âge minimal : 24 h au moins.");
    }

    private (CleanupTarget Target, TimeSpan Age) Parse(OperationRequest r) =>
        (Enum.Parse<CleanupTarget>(r.Get("target")!), TimeSpan.FromHours(int.Parse(r.Get("minAgeHours")!, CultureInfo.InvariantCulture)));

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var (t, age) = Parse(r);
        var c = context.Files.Scan(t, age);
        return Task.FromResult(new Inspection(true, [$"Dossier : {context.Files.RootOf(t)}"], $"{c.Count} fichier(s), {Units.Bytes(c.Sum(x => x.Bytes))}",
            "Fichiers de plus de " + age.TotalHours + " h supprimés", ["Suppression définitive (pas de corbeille).", "Les fichiers en cours d'utilisation sont ignorés."], c.Count == 0));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) => Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?>()));

    private IReadOnlyList<CleanupCandidate> _targeted = [];
    private CleanupReport? _report;

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var (t, age) = Parse(r);
        _targeted = context.Files.Scan(t, age);
        var report = _report = context.Files.Delete(t, _targeted);
        return Task.FromResult(StepResult.Ok($"{report.Deleted} fichier(s) supprimé(s), {Units.Bytes(report.BytesFreed)} libérés, {report.Skipped} ignoré(s) (en cours d'utilisation)."));
    }

    /// <summary>Re-reads the folder: every targeted file is gone, except the ones reported as in use.</summary>
    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct)
    {
        var (t, age) = Parse(r);
        var targeted = _targeted.Select(c => c.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = context.Files.Scan(t, age).Count(c => targeted.Contains(c.Path));
        var allowed = (_report?.Skipped ?? 0) + (_report?.Errors.Count ?? 0);
        return Task.FromResult(left <= allowed
            ? StepResult.Ok(left == 0 ? "Dossier relu : les fichiers visés sont supprimés." : $"Dossier relu : {left} fichier(s) en cours d'utilisation restent, comme annoncé.")
            : StepResult.Fail($"Dossier relu : {left} fichier(s) annoncés supprimés sont encore là."));
    }

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct) => Task.FromResult(StepResult.Fail("Suppression irréversible."));
}

public sealed class FlushDnsOperation(ISystemContext context) : IOperation
{
    public const string OpId = "network.flushDns";

    public string Id => OpId;

    public string Title => "Vider le cache DNS";

    public Reversibility Reversibility => Reversibility.NoStateChange;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => false;

    public ValidationResult Validate(OperationRequest r) => ValidationResult.Ok;

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(new Inspection(true, ["Toujours possible"], "Cache DNS", "Cache vidé", ["Premières résolutions de noms un peu plus lentes."]));

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) => Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?>()));

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct) => context.Network.FlushDnsAsync(ct);

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) => Task.FromResult(StepResult.Ok("Commande terminée."));

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct) => Task.FromResult(StepResult.Ok("Rien à annuler."));
}

/// <summary>
/// Stops a process the user picked, after a confirmation. Never on Vigie's own initiative, never a critical system
/// process, never Vigie itself. The name travels with the process number so a reused number cannot stop another program.
/// </summary>
public sealed class ProcessStopOperation(ISystemContext context) : IOperation
{
    public const string OpId = "process.stop";

    public string Id => OpId;

    public string Title => "Arrêter un processus";

    public Reversibility Reversibility => Reversibility.Irreversible;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => false;

    public static OperationRequest Request(int pid, string name) =>
        OperationRequest.Of(OpId, ("pid", pid.ToString(CultureInfo.InvariantCulture)), ("name", name));

    public ValidationResult Validate(OperationRequest r)
    {
        if (!int.TryParse(r.Get("pid"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 4)
        {
            return ValidationResult.Fail("Processus invalide.");
        }

        if (pid == Environment.ProcessId)
        {
            return ValidationResult.Fail("Vigie ne s'arrête pas lui-même ainsi.");
        }

        var name = r.Get("name");
        if (string.IsNullOrWhiteSpace(name))
        {
            return ValidationResult.Fail("Nom du processus absent.");
        }

        return Vigie.Collectors.Machine.ProcessMonitor.CriticalNames.Contains(name)
            ? ValidationResult.Fail("Processus système critique : arrêt refusé.")
            : ValidationResult.Ok;
    }

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var pid = int.Parse(r.Get("pid")!, CultureInfo.InvariantCulture);
        var expected = r.Get("name")!;
        var name = context.Processes.NameOf(pid);
        var pre = new List<string>();
        if (name is null)
        {
            pre.Add("Le processus n'existe plus.");
        }
        else if (!string.Equals(name, expected, StringComparison.OrdinalIgnoreCase))
        {
            pre.Add($"Le numéro {pid} correspond maintenant à « {name} » : arrêt refusé.");
        }

        return Task.FromResult(new Inspection(pre.Count == 0, pre.Count == 0 ? [$"Processus {name} ({pid})"] : pre, "En cours d'exécution", "Arrêté",
            ["Un travail non enregistré dans ce programme peut être perdu.", "Ne se défait pas : relancez le programme si besoin."], name is null));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?> { ["pid"] = r.Get("pid"), ["name"] = r.Get("name") }));

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var pid = int.Parse(r.Get("pid")!, CultureInfo.InvariantCulture);
        try
        {
            return Task.FromResult(StepResult.Ok(context.Processes.Stop(pid, TimeSpan.FromSeconds(5))));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Task.FromResult(StepResult.Fail("Arrêt impossible : " + ex.Message));
        }
    }

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct)
    {
        var pid = int.Parse(r.Get("pid")!, CultureInfo.InvariantCulture);
        var now = context.Processes.NameOf(pid);
        return Task.FromResult(now is null || !string.Equals(now, r.Get("name"), StringComparison.OrdinalIgnoreCase)
            ? StepResult.Ok("Processus terminé.")
            : StepResult.Fail("Le processus tourne toujours."));
    }

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct) =>
        Task.FromResult(StepResult.Ok("Un processus arrêté ne se relance pas automatiquement : relancez le programme si besoin."));
}

/// <summary>Priority or affinity of a running process: takes effect immediately, disappears when the process ends.</summary>
public sealed class ProcessTuningOperation(ISystemContext context) : IOperation
{
    public const string OpId = "process.tune";

    public string Id => OpId;

    public string Title => "Priorité / affinité d'un processus";

    public Reversibility Reversibility => Reversibility.Reversible;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => false;

    public ValidationResult Validate(OperationRequest r)
    {
        if (!int.TryParse(r.Get("pid"), out var pid) || pid <= 4)
        {
            return ValidationResult.Fail("Processus invalide.");
        }

        if (r.Get("priority") is { } p && (!Enum.TryParse<ProcessPriority>(p, out var pr) || !Enum.IsDefined(pr)))
        {
            return ValidationResult.Fail("Priorité invalide.");
        }

        // "High" is the highest priority offered; never "real time", which can starve the system.
        var allCores = Environment.ProcessorCount >= 63 ? long.MaxValue : (1L << Environment.ProcessorCount) - 1;
        if (r.Get("affinity") is { } a && (!long.TryParse(a, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) || mask <= 0 || mask > allCores))
        {
            return ValidationResult.Fail("Masque d'affinité invalide.");
        }

        return r.Get("priority") is null && r.Get("affinity") is null ? ValidationResult.Fail("Rien à changer.") : ValidationResult.Ok;
    }

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var pid = int.Parse(r.Get("pid")!);
        var name = context.Processes.NameOf(pid);
        var pre = new List<string>();
        if (name is null)
        {
            pre.Add("Le processus n'existe plus.");
        }
        else if (r.Get("name") is { } expected && !string.Equals(expected, name, StringComparison.OrdinalIgnoreCase))
        {
            pre.Add($"Ce numéro est maintenant celui de « {name} », pas de « {expected} » : rien n'est changé.");
        }
        else if (Vigie.Collectors.Machine.ProcessMonitor.CriticalNames.Contains(name))
        {
            pre.Add("Processus système critique : modification refusée.");
        }

        var prio = context.Processes.GetPriority(pid);
        var aff = context.Processes.GetAffinity(pid);
        var already = (r.Get("priority") is null || r.Get("priority") == prio?.ToString()) && (r.Get("affinity") is null || r.Get("affinity") == aff?.ToString(CultureInfo.InvariantCulture));
        return Task.FromResult(new Inspection(pre.Count == 0, pre.Count == 0 ? [$"Processus {name} ({pid})"] : pre, $"Priorité {prio}, affinité 0x{aff:X}",
            $"Priorité {r.Get("priority") ?? "inchangée"}, affinité {(r.Get("affinity") is { } a ? "0x" + long.Parse(a, CultureInfo.InvariantCulture).ToString("X", CultureInfo.InvariantCulture) : "inchangée")}",
            ["Effet temporaire : perdu à la fermeture du processus."], already));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct)
    {
        var pid = int.Parse(r.Get("pid")!);
        return Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?>
        {
            ["pid"] = r.Get("pid"),
            ["name"] = context.Processes.NameOf(pid),
            ["priority"] = context.Processes.GetPriority(pid)?.ToString(),
            ["affinity"] = context.Processes.GetAffinity(pid)?.ToString(CultureInfo.InvariantCulture),
        }));
    }

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var pid = int.Parse(r.Get("pid")!);
        if (r.Get("name") is { } expected && !string.Equals(context.Processes.NameOf(pid), expected, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(StepResult.Fail($"« {expected} » s'est fermé entre-temps : rien n'est changé."));
        }

        if (r.Get("priority") is { } p)
        {
            context.Processes.SetPriority(pid, Enum.Parse<ProcessPriority>(p));
        }

        if (r.Get("affinity") is { } a)
        {
            context.Processes.SetAffinity(pid, long.Parse(a, CultureInfo.InvariantCulture));
        }

        return Task.FromResult(StepResult.Ok("Appliqué."));
    }

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct)
    {
        var pid = int.Parse(r.Get("pid")!);
        if (r.Get("priority") is { } p && context.Processes.GetPriority(pid)?.ToString() != p)
        {
            return Task.FromResult(StepResult.Fail("Priorité non appliquée."));
        }

        if (r.Get("affinity") is { } a && context.Processes.GetAffinity(pid)?.ToString(CultureInfo.InvariantCulture) != a)
        {
            return Task.FromResult(StepResult.Fail("Affinité non appliquée."));
        }

        return Task.FromResult(StepResult.Ok("Relu conforme."));
    }

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        var pid = int.Parse(backup.Get("pid")!);
        var now = context.Processes.NameOf(pid);
        if (now is null || (backup.Get("name") is { } was && !string.Equals(now, was, StringComparison.OrdinalIgnoreCase)))
        {
            return Task.FromResult(StepResult.Ok("Le processus est terminé : rien à restaurer."));
        }

        if (backup.Get("priority") is { } p)
        {
            context.Processes.SetPriority(pid, Enum.Parse<ProcessPriority>(p));
        }

        if (backup.Get("affinity") is { } a)
        {
            context.Processes.SetAffinity(pid, long.Parse(a, CultureInfo.InvariantCulture));
        }

        return Task.FromResult(StepResult.Ok("Valeurs initiales restaurées."));
    }
}

/// <summary>Re-enables (or disables) one of Windows' own maintenance tasks. Only tasks on the list below can be touched.</summary>
public sealed class ScheduledTaskOperation(ISystemContext context) : IOperation
{
    public const string OpId = "maintenance.setScheduledTask";

    public const string DriveOptimization = @"\Microsoft\Windows\Defrag\ScheduledDefrag";

    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [DriveOptimization] = "Optimisation planifiée des lecteurs (TRIM / défragmentation HDD)",
    };

    public string Id => OpId;

    public string Title => "Tâche de maintenance Windows";

    public Reversibility Reversibility => Reversibility.Reversible;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => true;

    public ValidationResult Validate(OperationRequest r)
    {
        if (r.Get("task") is not { } t || !Allowed.ContainsKey(t))
        {
            return ValidationResult.Fail("Tâche hors liste autorisée.");
        }

        return r.Get("enabled") is "true" or "false" ? ValidationResult.Ok : ValidationResult.Fail("Paramètre enabled invalide.");
    }

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var task = r.Get("task")!;
        var now = context.Tasks.IsEnabled(task);
        var want = r.Get("enabled") == "true";
        return Task.FromResult(new Inspection(now is not null, now is null ? ["La tâche est introuvable ou illisible."] : [Allowed[task]],
            now is null ? "inconnu" : now.Value ? "Activée" : "Désactivée", want ? "Activée" : "Désactivée", [], now == want));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?>
        {
            ["task"] = r.Get("task"),
            ["enabled"] = context.Tasks.IsEnabled(r.Get("task")!) is { } e ? (e ? "true" : "false") : null,
        }));

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        context.Tasks.SetEnabled(r.Get("task")!, r.Get("enabled") == "true");
        return Task.FromResult(StepResult.Ok(r.Get("enabled") == "true" ? "Tâche activée." : "Tâche désactivée."));
    }

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(context.Tasks.IsEnabled(r.Get("task")!) == (r.Get("enabled") == "true") ? StepResult.Ok("État relu conforme.") : StepResult.Fail("L'état de la tâche n'a pas changé."));

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        if (backup.Get("enabled") is not { } e || backup.Get("task") is not { } t || !Allowed.ContainsKey(t))
        {
            return Task.FromResult(StepResult.Fail("Sauvegarde incomplète."));
        }

        context.Tasks.SetEnabled(t, e == "true");
        return Task.FromResult(context.Tasks.IsEnabled(t) == (e == "true") ? StepResult.Ok("État initial restauré.") : StepResult.Fail("Restauration refusée."));
    }
}

/// <summary>
/// Installs one application from the winget community catalog, by its exact identifier, as the user would with
/// « winget install ». Undo uninstalls it if it was not there before. Packages that are drivers are refused.
/// </summary>
public sealed partial class AppInstallOperation(ISystemContext context) : IOperation
{
    public const string OpId = "apps.install";

    public string Id => OpId;

    public string Title => "Installation d'une application";

    /// <summary>Uninstalling gives the program back, not the settings or files it created in the meantime.</summary>
    public Reversibility Reversibility => Reversibility.PartiallyReversible;

    public bool RequiresReboot(OperationRequest request) => false;

    /// <summary>winget runs as the user; an installer that needs administrator rights asks Windows itself.</summary>
    public bool RequiresElevation(OperationRequest request) => false;

    public static OperationRequest Request(string id, string name) => OperationRequest.Of(OpId, ("id", id), ("name", name));

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9\-_+]*(\.[A-Za-z0-9\-_+]+)+$")]
    private static partial System.Text.RegularExpressions.Regex IdPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?i)driver|pilote|chipset|firmware|bios|pawnio|(vdd|vud)$")]
    private static partial System.Text.RegularExpressions.Regex DriverPattern();

    public static bool IsValidId(string? id) => id is { Length: > 2 and <= 128 } && IdPattern().IsMatch(id);

    /// <summary>Packages that are, or update, hardware drivers: Vigie never installs them.</summary>
    public static bool IsDriverPackage(string id, string? name) => DriverPattern().IsMatch(id) || (name is not null && DriverPattern().IsMatch(name));

    public ValidationResult Validate(OperationRequest r)
    {
        var id = r.Get("id");
        if (!IsValidId(id))
        {
            return ValidationResult.Fail("Identifiant d'application invalide.");
        }

        return IsDriverPackage(id!, r.Get("name")) ? ValidationResult.Fail("Vigie n'installe pas de pilote.") : ValidationResult.Ok;
    }

    private string Label(OperationRequest r) => r.Get("name") is { Length: > 0 } n ? $"{n} ({r.Get("id")})" : r.Get("id")!;

    public async Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        if (!context.Packages.IsAvailable)
        {
            return new Inspection(false, ["winget (Programme d'installation d'application) est absent : mettez-le à jour depuis le Microsoft Store."], "inconnu", Label(r), []);
        }

        var installed = await context.Packages.IsInstalledAsync(r.Get("id")!, ct).ConfigureAwait(false);
        return new Inspection(true, ["winget présent"], installed ? "Installée" : "Absente", "Installée : " + Label(r),
            ["Source : catalogue communautaire winget. En installant, vous acceptez la licence de l'application.", "Certains programmes demandent une autorisation administrateur pendant leur installation."], installed);
    }

    public async Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        new(Id, new Dictionary<string, string?>
        {
            ["id"] = r.Get("id"),
            ["wasInstalled"] = (await context.Packages.IsInstalledAsync(r.Get("id")!, ct).ConfigureAwait(false)) ? "true" : "false",
        });

    public async Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var result = await context.Packages.InstallAsync(r.Get("id")!, progress, ct).ConfigureAwait(false);
        return result.ExitCode == 0 ? StepResult.Ok($"{Label(r)} installée.") : StepResult.Fail($"Installation de {Label(r)} refusée : {result.Summary}");
    }

    public async Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) =>
        await context.Packages.IsInstalledAsync(r.Get("id")!, ct).ConfigureAwait(false)
            ? StepResult.Ok("Application trouvée par winget après installation.")
            : StepResult.Fail("winget ne trouve pas l'application après installation.");

    public async Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        var id = backup.Get("id");
        if (!IsValidId(id))
        {
            return StepResult.Fail("Sauvegarde illisible.");
        }

        if (backup.Get("wasInstalled") == "true")
        {
            return StepResult.Ok("L'application était déjà là avant : rien à retirer.");
        }

        var result = await context.Packages.UninstallAsync(id!, null, ct).ConfigureAwait(false);
        var still = await context.Packages.IsInstalledAsync(id!, ct).ConfigureAwait(false);
        return still ? StepResult.Fail($"Désinstallation de {id} refusée : {result.Summary}") : StepResult.Ok($"{id} désinstallée.");
    }
}

/// <summary>
/// Uninstalls one application known to winget, by its exact identifier, through its own uninstaller. Undo reinstalls
/// it from winget (latest version). Drivers and components other programs depend on are refused.
/// </summary>
public sealed partial class AppUninstallOperation(ISystemContext context) : IOperation
{
    public const string OpId = "apps.uninstall";

    public string Id => OpId;

    public string Title => "Désinstallation d'une application";

    /// <summary>Reinstalling gives the program back, not necessarily its settings.</summary>
    public Reversibility Reversibility => Reversibility.PartiallyReversible;

    public bool RequiresReboot(OperationRequest request) => false;

    /// <summary>winget runs as the user; an uninstaller that needs administrator rights asks Windows itself.</summary>
    public bool RequiresElevation(OperationRequest request) => false;

    public static OperationRequest Request(string id, string name) => OperationRequest.Of(OpId, ("id", id), ("name", name));

    [System.Text.RegularExpressions.GeneratedRegex(@"^Microsoft\.(VCRedist|DotNet|WindowsAppRuntime|VCLibs|UI\.Xaml|EdgeWebView2Runtime|Edge|AppInstaller|WindowsTerminal)(\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex SharedComponent();

    /// <summary>Runtimes and system parts other programs rely on: removing them breaks games and applications.</summary>
    public static bool IsProtected(string id, string? name) => SharedComponent().IsMatch(id) || AppInstallOperation.IsDriverPackage(id, name);

    public ValidationResult Validate(OperationRequest r)
    {
        var id = r.Get("id");
        if (!AppInstallOperation.IsValidId(id))
        {
            return ValidationResult.Fail("Identifiant d'application invalide.");
        }

        return IsProtected(id!, r.Get("name")) ? ValidationResult.Fail("Composant partagé ou pilote : Vigie ne le désinstalle pas.") : ValidationResult.Ok;
    }

    private static string Label(OperationRequest r) => r.Get("name") is { Length: > 0 } n ? n : r.Get("id")!;

    public async Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        if (!context.Packages.IsAvailable)
        {
            return new Inspection(false, ["winget (Programme d'installation d'application) est absent."], "inconnu", "Désinstallée", []);
        }

        var installed = await context.Packages.IsInstalledAsync(r.Get("id")!, ct).ConfigureAwait(false);
        return new Inspection(true, ["winget présent"], installed ? $"{Label(r)} installée" : $"{Label(r)} absente", $"{Label(r)} désinstallée",
            ["Le programme de désinstallation de l'application s'exécute ; il peut demander une confirmation ou une autorisation administrateur.",
             "Défaire la réinstalle depuis winget (dernière version) ; ses réglages ne sont pas garantis."], !installed);
    }

    public async Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        new(Id, new Dictionary<string, string?>
        {
            ["id"] = r.Get("id"),
            ["wasInstalled"] = (await context.Packages.IsInstalledAsync(r.Get("id")!, ct).ConfigureAwait(false)) ? "true" : "false",
        });

    public async Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var result = await context.Packages.UninstallAsync(r.Get("id")!, progress, ct).ConfigureAwait(false);
        return result.ExitCode == 0 ? StepResult.Ok($"{Label(r)} désinstallée.") : StepResult.Fail($"Désinstallation de {Label(r)} refusée : {result.Summary}");
    }

    public async Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) =>
        await context.Packages.IsInstalledAsync(r.Get("id")!, ct).ConfigureAwait(false)
            ? StepResult.Fail("winget trouve encore l'application après désinstallation.")
            : StepResult.Ok("Application absente pour winget après désinstallation.");

    public async Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        var id = backup.Get("id");
        if (!AppInstallOperation.IsValidId(id))
        {
            return StepResult.Fail("Sauvegarde illisible.");
        }

        if (backup.Get("wasInstalled") != "true")
        {
            return StepResult.Ok("L'application n'était pas installée : rien à remettre.");
        }

        var result = await context.Packages.InstallAsync(id!, null, ct).ConfigureAwait(false);
        var back = await context.Packages.IsInstalledAsync(id!, ct).ConfigureAwait(false);
        return back ? StepResult.Ok($"{id} réinstallée.") : StepResult.Fail($"Réinstallation de {id} refusée : {result.Summary}");
    }
}

/// <summary>
/// Updates one application known to winget to the catalog's latest version, through its own installer. Undo installs
/// back the exact version that was there before, when winget knows it and the catalog still offers it.
/// </summary>
public sealed class AppUpgradeOperation(ISystemContext context) : IOperation
{
    public const string OpId = "apps.upgrade";

    public string Id => OpId;

    public string Title => "Mise à jour d'une application";

    /// <summary>The previous version can be put back, not the settings a newer version may have converted.</summary>
    public Reversibility Reversibility => Reversibility.PartiallyReversible;

    public bool RequiresReboot(OperationRequest request) => false;

    /// <summary>winget runs as the user; an installer that needs administrator rights asks Windows itself.</summary>
    public bool RequiresElevation(OperationRequest request) => false;

    /// <param name="from">Installed version as « winget upgrade » listed it, checked again before and after.</param>
    public static OperationRequest Request(string id, string name, string from, string to) =>
        OperationRequest.Of(OpId, ("id", id), ("name", name), ("from", from), ("to", to));

    public ValidationResult Validate(OperationRequest r)
    {
        var id = r.Get("id");
        if (!AppInstallOperation.IsValidId(id))
        {
            return ValidationResult.Fail("Identifiant d'application invalide.");
        }

        return AppInstallOperation.IsDriverPackage(id!, r.Get("name"))
            ? ValidationResult.Fail("Pilote ou outil de pilotes : Vigie ne le met pas à jour, passez par le site du fabricant.")
            : ValidationResult.Ok;
    }

    private static string Label(OperationRequest r) => r.Get("name") is { Length: > 0 } n ? n : r.Get("id")!;

    public async Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        if (!context.Packages.IsAvailable)
        {
            return new Inspection(false, ["winget (Programme d'installation d'application) est absent."], "inconnu", $"{Label(r)} à jour", []);
        }

        var current = await context.Packages.InstalledVersionAsync(r.Get("id")!, ct).ConfigureAwait(false);
        var exact = WingetText.IsExactVersion(current);
        return new Inspection(current is not null, current is null ? ["winget ne trouve pas l'application."] : ["winget présent"],
            current is null ? "absente" : $"{Label(r)} {current}", $"{Label(r)} {r.Get("to") ?? "dernière version"}",
            ["Fermez l'application avant : son programme d'installation peut refuser de la remplacer pendant qu'elle tourne.",
             exact ? $"Défaire réinstalle la version {current} si le catalogue winget la propose encore." : "Version actuelle inconnue de winget : pas de retour automatique possible."],
            false);
    }

    public async Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        new(Id, new Dictionary<string, string?>
        {
            ["id"] = r.Get("id"),
            ["version"] = await context.Packages.InstalledVersionAsync(r.Get("id")!, ct).ConfigureAwait(false),
        });

    public async Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var result = await context.Packages.UpgradeAsync(r.Get("id")!, progress, ct).ConfigureAwait(false);
        return result.ExitCode == 0 ? StepResult.Ok($"{Label(r)} mise à jour.") : StepResult.Fail($"Mise à jour de {Label(r)} refusée : {result.Summary}");
    }

    public async Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct)
    {
        var now = await context.Packages.InstalledVersionAsync(r.Get("id")!, ct).ConfigureAwait(false);
        return now is null ? StepResult.Fail("winget ne trouve plus l'application après la mise à jour.")
            : string.Equals(now, r.Get("from"), StringComparison.OrdinalIgnoreCase) ? StepResult.Fail($"La version n'a pas changé ({now}).")
            : StepResult.Ok($"Version installée : {now}.");
    }

    public async Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        var id = backup.Get("id");
        var version = backup.Get("version");
        if (!AppInstallOperation.IsValidId(id))
        {
            return StepResult.Fail("Sauvegarde illisible.");
        }

        if (!WingetText.IsExactVersion(version))
        {
            return StepResult.Fail($"Version précédente de {id} inconnue : retour impossible, réinstallez-la depuis le site de l'éditeur si besoin.");
        }

        var result = await context.Packages.InstallVersionAsync(id!, version!, null, ct).ConfigureAwait(false);
        var now = await context.Packages.InstalledVersionAsync(id!, ct).ConfigureAwait(false);
        return string.Equals(now, version, StringComparison.OrdinalIgnoreCase)
            ? StepResult.Ok($"{id} revenue en version {version}.")
            : StepResult.Fail($"Retour de {id} en version {version} refusé : {result.Summary}");
    }
}

/// <summary>
/// Turns hibernation off (or back on) as « powercfg /hibernate » does. Off deletes hiberfil.sys, which Windows sizes at
/// about 40 % of the memory; it also turns off fast startup and hybrid sleep, which the inspection says plainly.
/// </summary>
public sealed class HibernationOperation(ISystemContext context) : IOperation
{
    public const string OpId = "power.setHibernation";

    public string Id => OpId;

    public string Title => "Hibernation et fichier hiberfil.sys";

    public Reversibility Reversibility => Reversibility.Reversible;

    public bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => true;

    public static OperationRequest Request(bool enabled) => OperationRequest.Of(OpId, ("enabled", enabled ? "true" : "false"));

    private static bool? Target(OperationRequest r) => r.Get("enabled") switch { "true" => true, "false" => false, _ => null };

    public ValidationResult Validate(OperationRequest r) => Target(r) is null ? ValidationResult.Fail("Paramètre enabled invalide.") : ValidationResult.Ok;

    public static string Gigabytes(long bytes) => (bytes / 1e9).ToString("0.0", CultureInfo.GetCultureInfo("fr-FR")) + " Go";

    public Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var on = context.Power.HibernationEnabled;
        var target = Target(r)!.Value;
        if (on is null)
        {
            return Task.FromResult(new Inspection(false, ["Windows n'indique pas l'état de l'hibernation."], "inconnu", target ? "Hibernation activée" : "Hibernation désactivée", []));
        }

        var size = context.Power.HibernationFileBytes;
        var current = on.Value ? "Hibernation activée" + (size is { } b ? $" (hiberfil.sys : {Gigabytes(b)})" : string.Empty) : "Hibernation désactivée";
        IReadOnlyList<string> notes = target
            ? ["Windows recrée hiberfil.sys (environ 40 % de la mémoire) et rétablit le démarrage rapide et la veille hybride."]
            : [(size is { } s ? $"Libère {Gigabytes(s)} sur le disque système." : "Supprime hiberfil.sys du disque système."),
               "Coupe aussi le démarrage rapide : un arrêt devient un vrai arrêt, le démarrage à froid prend quelques secondes de plus.",
               "Coupe la veille hybride : une coupure de courant pendant la veille fait perdre le travail non enregistré.",
               "Déconseillé sur un portable : l'hibernation le protège quand la batterie est presque vide."];
        return Task.FromResult(new Inspection(true, ["Droits administrateur (demandés à l'application)"], current, target ? "Hibernation activée" : "Hibernation désactivée", notes, on.Value == target));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(new OperationBackup(Id, new Dictionary<string, string?> { ["enabled"] = context.Power.HibernationEnabled is { } on ? (on ? "true" : "false") : null }));

    public Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct) => context.Power.SetHibernationAsync(Target(r)!.Value, ct);

    public Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) =>
        Task.FromResult(context.Power.HibernationEnabled == Target(r)
            ? StepResult.Ok(Target(r)!.Value ? "Hibernation activée (registre)." : "Hibernation désactivée (registre).")
            : StepResult.Fail("L'état de l'hibernation n'a pas changé."));

    public async Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        if (backup.Get("enabled") is not ("true" or "false") || backup.Get("enabled") is not { } previous)
        {
            return StepResult.Fail("État précédent inconnu : rien à remettre.");
        }

        var want = previous == "true";
        var result = await context.Power.SetHibernationAsync(want, ct).ConfigureAwait(false);
        return result.Success && context.Power.HibernationEnabled == want ? StepResult.Ok(want ? "Hibernation réactivée." : "Hibernation désactivée de nouveau.") : result;
    }
}

/// <summary>
/// Removes, for the current user, one preinstalled Store application from <see cref="PreinstalledApps"/>. Undo
/// registers it back from the files Windows keeps for applications it ships; when they are gone, the Store is the way.
/// </summary>
public sealed class PreinstalledRemoveOperation(ISystemContext context) : IOperation
{
    public const string OpId = "apps.removePreinstalled";

    public string Id => OpId;

    public string Title => "Retrait d'une application préinstallée";

    public Reversibility Reversibility => Reversibility.PartiallyReversible;

    public bool RequiresReboot(OperationRequest request) => false;

    /// <summary>Removal for the current user only: no administrator rights, other accounts keep the application.</summary>
    public bool RequiresElevation(OperationRequest request) => false;

    /// <param name="name">Package name as Windows lists it (Get-AppxPackage Name).</param>
    public static OperationRequest Request(string name) => OperationRequest.Of(OpId, ("name", name));

    public ValidationResult Validate(OperationRequest r) =>
        PreinstalledApps.Find(r.Get("name")) is null ? ValidationResult.Fail("Application hors de la liste des applications préinstallées retirables.") : ValidationResult.Ok;

    private async Task<AppxPackage?> FindAsync(string name, CancellationToken ct) =>
        (await context.Appx.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public async Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var app = PreinstalledApps.Find(r.Get("name"))!;
        if (!context.Appx.IsAvailable)
        {
            return new Inspection(false, ["Windows PowerShell est absent : liste des applications du Store illisible."], "inconnu", $"{app.Label} retirée", []);
        }

        var found = await FindAsync(r.Get("name")!, ct).ConfigureAwait(false);
        return new Inspection(true, ["Liste des applications du Store lue"], found is null ? $"{app.Label} absente" : $"{app.Label} installée", $"{app.Label} retirée",
            [app.Why, "Retirée pour votre compte seulement ; les autres comptes du PC la gardent.",
             "Défaire la réinstalle depuis ses fichiers si Windows les a gardés (applications livrées avec Windows) ; sinon, depuis le Microsoft Store."],
            found is null);
    }

    public async Task<OperationBackup> BackupAsync(OperationRequest r, CancellationToken ct)
    {
        var found = await FindAsync(r.Get("name")!, ct).ConfigureAwait(false);
        return new OperationBackup(Id, new Dictionary<string, string?>
        {
            ["name"] = r.Get("name"),
            ["fullName"] = found?.FullName,
            ["familyName"] = found?.FamilyName,
            ["manifest"] = found?.InstallLocation is { Length: > 0 } l ? System.IO.Path.Combine(l, "AppxManifest.xml") : null,
        });
    }

    public async Task<StepResult> ApplyAsync(OperationRequest r, IProgress<string>? progress, CancellationToken ct)
    {
        var found = await FindAsync(r.Get("name")!, ct).ConfigureAwait(false);
        if (found is null)
        {
            return StepResult.Ok("Déjà absente.");
        }

        var result = await context.Appx.RemoveAsync(found.FullName, ct).ConfigureAwait(false);
        return result.ExitCode == 0 ? StepResult.Ok($"{PreinstalledApps.Find(found.Name)!.Label} retirée.") : StepResult.Fail("Retrait refusé : " + result.Summary);
    }

    public async Task<StepResult> VerifyAsync(OperationRequest r, CancellationToken ct) =>
        await FindAsync(r.Get("name")!, ct).ConfigureAwait(false) is null
            ? StepResult.Ok("Application absente de la liste du Store après retrait.")
            : StepResult.Fail("L'application est toujours installée.");

    public async Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        var name = backup.Get("name");
        if (PreinstalledApps.Find(name) is null)
        {
            return StepResult.Fail("Sauvegarde illisible.");
        }

        if (backup.Get("fullName") is null)
        {
            return StepResult.Ok("L'application n'était pas installée : rien à remettre.");
        }

        var store = backup.Get("familyName") is { Length: > 0 } pfn ? $" Microsoft Store : ms-windows-store://pdp/?PFN={pfn}" : string.Empty;
        if (backup.Get("manifest") is not { } manifest)
        {
            return StepResult.Fail("Emplacement de l'application inconnu : réinstallez-la depuis le Microsoft Store." + store);
        }

        var result = await context.Appx.RegisterAsync(manifest, ct).ConfigureAwait(false);
        return result.ExitCode == 0 && await FindAsync(name!, ct).ConfigureAwait(false) is not null
            ? StepResult.Ok("Application réinstallée depuis ses fichiers.")
            : StepResult.Fail(result.Summary + store);
    }
}

public static class Catalog
{
    /// <summary>The complete whitelist. Nothing else can run, in the app or in the elevated helper.</summary>
    public static OperationCatalog Create() => new OperationCatalog()
        .Register(PowerPlanOperation.OpId, c => new PowerPlanOperation(c))
        .Register(StartupToggleOperation.OpId, c => new StartupToggleOperation(c))
        .Register(GpuPreferenceOperation.OpId, c => new GpuPreferenceOperation(c))
        .Register(GameModeOperation.OpId, c => new GameModeOperation(c))
        .Register(HagsOperation.OpId, c => new HagsOperation(c))
        .Register(BackgroundRecordingOperation.OpId, c => new BackgroundRecordingOperation(c))
        .Register(OptimizeVolumeOperation.OpId, c => new OptimizeVolumeOperation(c))
        .Register(RestorePointOperation.OpId, c => new RestorePointOperation(c))
        .Register(RepairOperation.OpId, c => new RepairOperation(c))
        .Register(TempCleanupOperation.OpId, c => new TempCleanupOperation(c))
        .Register(FlushDnsOperation.OpId, c => new FlushDnsOperation(c))
        .Register(ProcessTuningOperation.OpId, c => new ProcessTuningOperation(c))
        .Register(ProcessStopOperation.OpId, c => new ProcessStopOperation(c))
        .Register(ScheduledTaskOperation.OpId, c => new ScheduledTaskOperation(c))
        .Register(WindowsPreferenceOperation.OpId, c => new WindowsPreferenceOperation(c))
        .Register(AppInstallOperation.OpId, c => new AppInstallOperation(c))
        .Register(VigieAutostartOperation.OpId, c => new VigieAutostartOperation(c))
        .Register(AppUninstallOperation.OpId, c => new AppUninstallOperation(c))
        .Register(AppUpgradeOperation.OpId, c => new AppUpgradeOperation(c))
        .Register(HibernationOperation.OpId, c => new HibernationOperation(c))
        .Register(PreinstalledRemoveOperation.OpId, c => new PreinstalledRemoveOperation(c));
}
