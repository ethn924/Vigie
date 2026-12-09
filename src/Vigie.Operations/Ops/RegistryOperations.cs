using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;

namespace Vigie.Operations.Ops;

/// <summary>Base for changes that are one or more registry values: exact backup, exact restore, verification by re-reading.</summary>
public abstract class RegistryValuesOperation(ISystemContext context) : IOperation
{
    protected ISystemContext Context { get; } = context;

    public abstract string Id { get; }

    public abstract string Title { get; }

    public Reversibility Reversibility => Reversibility.Reversible;

    public virtual bool RequiresReboot(OperationRequest request) => false;

    public bool RequiresElevation(OperationRequest request) => Targets(request).Any(t => t.Root == RegistryRoot.LocalMachine);

    public abstract ValidationResult Validate(OperationRequest request);

    /// <summary>The values to write. A null value means "delete".</summary>
    protected abstract IReadOnlyList<(RegistryRoot Root, string Key, string Name, RegValue? Value)> Targets(OperationRequest request);

    protected abstract string Describe(RegValue? value);

    /// <summary>Whether what Windows now holds is the state that was asked for. Exact by default.</summary>
    protected virtual bool Matches(RegValue expected, RegValue? actual) => expected.SameAs(actual);

    protected virtual IReadOnlyList<string> ExtraPreconditions(OperationRequest request) => [];

    protected virtual IReadOnlyList<string> Risks(OperationRequest request) => [];

    public virtual Task<Inspection> InspectAsync(OperationRequest request, CancellationToken ct)
    {
        var targets = Targets(request);
        var current = targets.Select(t => Context.Registry.Get(t.Root, t.Key, t.Name)).ToList();
        var already = targets.Zip(current).All(x => x.First.Value is null ? x.Second is null : x.First.Value.SameAs(x.Second));
        var extra = ExtraPreconditions(request);
        return Task.FromResult(new Inspection(extra.Count == 0, extra.Count == 0 ? ["Valeurs lisibles"] : extra,
            Describe(current.FirstOrDefault()), Describe(targets.First().Value), Risks(request), already));
    }

    public Task<OperationBackup> BackupAsync(OperationRequest request, CancellationToken ct)
    {
        var state = new Dictionary<string, string?>();
        foreach (var (root, key, name, _) in Targets(request))
        {
            state[$"{root}|{key}|{name}"] = RegValue.Serialize(Context.Registry.Get(root, key, name));
        }

        return Task.FromResult(new OperationBackup(Id, state));
    }

    public Task<StepResult> ApplyAsync(OperationRequest request, IProgress<string>? progress, CancellationToken ct)
    {
        foreach (var (root, key, name, value) in Targets(request))
        {
            if (value is null)
            {
                Context.Registry.Delete(root, key, name);
            }
            else
            {
                Context.Registry.Set(root, key, name, value);
            }
        }

        AfterWrite([.. Targets(request).Select(t => (t.Root, t.Key, t.Name))]);
        return Task.FromResult(StepResult.Ok(Describe(Targets(request).First().Value)));
    }

    public Task<StepResult> VerifyAsync(OperationRequest request, CancellationToken ct)
    {
        foreach (var (root, key, name, value) in Targets(request))
        {
            var now = Context.Registry.Get(root, key, name);
            var ok = value is null ? now is null : Matches(value, now);
            if (!ok)
            {
                return Task.FromResult(StepResult.Fail($"{name} relu : {RegValue.Serialize(now)}, attendu : {RegValue.Serialize(value)}"));
            }
        }

        return Task.FromResult(StepResult.Ok("Valeur relue conforme."));
    }

    /// <summary>Called after values were written (change or undo), to make Windows show them.</summary>
    protected virtual void AfterWrite(IReadOnlyList<(RegistryRoot Root, string Key, string Name)> written)
    {
    }

    public Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct)
    {
        var written = new List<(RegistryRoot, string, string)>();
        foreach (var (k, serialized) in backup.State)
        {
            var parts = k.Split('|', 3);
            var root = Enum.Parse<RegistryRoot>(parts[0]);
            var value = RegValue.Parse(serialized);
            if (value is null)
            {
                Context.Registry.Delete(root, parts[1], parts[2]);
            }
            else
            {
                Context.Registry.Set(root, parts[1], parts[2], value);
            }

            written.Add((root, parts[1], parts[2]));
            var reread = Context.Registry.Get(root, parts[1], parts[2]);
            if (value is null ? reread is not null : !value.SameAs(reread))
            {
                AfterWrite(written);
                return Task.FromResult(StepResult.Fail($"{parts[2]} n'a pas retrouvé sa valeur initiale."));
            }
        }

        AfterWrite(written);
        return Task.FromResult(StepResult.Ok("Valeurs initiales restaurées."));
    }

    protected static bool? ParseBool(OperationRequest r, string key) =>
        r.Get(key) switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => null,
        };
}

/// <summary>Enable or disable a startup entry exactly like Task Manager (StartupApproved), without deleting the entry.</summary>
public sealed class StartupToggleOperation(ISystemContext context) : RegistryValuesOperation(context)
{
    public const string OpId = "startup.setEnabled";

    private static readonly string[] AllowedKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
    ];

    public override string Id => OpId;

    public override string Title => "Programme au démarrage";

    public static OperationRequest Request(StartupEntry e, bool enabled) =>
        OperationRequest.Of(OpId, ("root", e.ApprovalRoot), ("key", e.ApprovalKey), ("name", e.ApprovalName), ("enabled", enabled ? "true" : "false"), ("label", e.Name));

    public override ValidationResult Validate(OperationRequest r)
    {
        if (r.Get("root") is not ("HKCU" or "HKLM"))
        {
            return ValidationResult.Fail("Ruche invalide.");
        }

        if (!AllowedKeys.Contains(r.Get("key"), StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Fail("Clé hors liste autorisée.");
        }

        if (string.IsNullOrWhiteSpace(r.Get("name")) || r.Get("name")!.Length > 260)
        {
            return ValidationResult.Fail("Nom d'entrée invalide.");
        }

        return ParseBool(r, "enabled") is null ? ValidationResult.Fail("Paramètre enabled invalide.") : ValidationResult.Ok;
    }

    protected override IReadOnlyList<(RegistryRoot, string, string, RegValue?)> Targets(OperationRequest r)
    {
        var enabled = ParseBool(r, "enabled") == true;
        var bytes = new byte[12];
        bytes[0] = (byte)(enabled ? 0x02 : 0x03);
        if (!enabled)
        {
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(bytes, 4);
        }

        var root = r.Get("root") == "HKLM" ? RegistryRoot.LocalMachine : RegistryRoot.CurrentUser;
        return [(root, r.Get("key")!, r.Get("name")!, RegValue.Bin(bytes))];
    }

    public override Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var (root, key, name, _) = Targets(r)[0];
        var cur = Context.Registry.Get(root, key, name);
        var wasEnabled = SoftwareInventory.IsApproved(cur?.Bytes);
        var wantEnabled = ParseBool(r, "enabled") == true;
        return Task.FromResult(new Inspection(true, ["Entrée de démarrage existante"], wasEnabled ? "Activé" : "Désactivé", wantEnabled ? "Activé" : "Désactivé",
            wantEnabled ? [] : ["Le programme ne se lancera plus à l'ouverture de session ; il reste installé et utilisable."], wasEnabled == wantEnabled));
    }

    protected override string Describe(RegValue? value) => SoftwareInventory.IsApproved(value?.Bytes) ? "Activé" : "Désactivé";

    // The disabled form carries the time of the change, so compare the state, not the bytes.
    protected override bool Matches(RegValue expected, RegValue? actual) =>
        actual?.Bytes is { Length: >= 4 } && SoftwareInventory.IsApproved(expected.Bytes) == SoftwareInventory.IsApproved(actual.Bytes);
}

/// <summary>Which GPU Windows gives an application (DirectX user preference), per executable.</summary>
public sealed class GpuPreferenceOperation(ISystemContext context) : RegistryValuesOperation(context)
{
    public const string OpId = "gpu.setPreference";

    public override string Id => OpId;

    public override string Title => "Préférence GPU d'une application";

    public override ValidationResult Validate(OperationRequest r)
    {
        var exe = r.Get("exe");
        if (exe is null || !Path.IsPathFullyQualified(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || exe.Contains('"') || exe.Length > 400)
        {
            return ValidationResult.Fail("Chemin d'exécutable invalide.");
        }

        return r.Get("preference") is "0" or "1" or "2" ? ValidationResult.Ok : ValidationResult.Fail("Préférence invalide (0, 1 ou 2).");
    }

    protected override IReadOnlyList<string> ExtraPreconditions(OperationRequest r) =>
        File.Exists(r.Get("exe")) ? [] : ["L'exécutable n'existe pas."];

    protected override IReadOnlyList<(RegistryRoot, string, string, RegValue?)> Targets(OperationRequest r) =>
        [(RegistryRoot.CurrentUser, GamingState.GpuPreferencesKey, r.Get("exe")!, RegValue.Str($"GpuPreference={r.Get("preference")};"))];

    protected override string Describe(RegValue? value) =>
        value?.Text is { } t && t.Contains("GpuPreference=") ? new GpuPreference(string.Empty, t.Contains("=2") ? 2 : t.Contains("=1") ? 1 : 0).Label : "Laisser Windows décider";
}

public sealed class GameModeOperation(ISystemContext context) : RegistryValuesOperation(context)
{
    public const string OpId = "gaming.setGameMode";

    public override string Id => OpId;

    public override string Title => "Mode Jeu de Windows";

    public override ValidationResult Validate(OperationRequest r) => ParseBool(r, "enabled") is null ? ValidationResult.Fail("Paramètre enabled invalide.") : ValidationResult.Ok;

    protected override IReadOnlyList<(RegistryRoot, string, string, RegValue?)> Targets(OperationRequest r) =>
        [(RegistryRoot.CurrentUser, GamingState.GameBarKey, "AutoGameModeEnabled", RegValue.DWord(ParseBool(r, "enabled") == true ? 1 : 0))];

    protected override string Describe(RegValue? value) => value?.Number == 0 ? "Désactivé" : "Activé";
}

/// <summary>Hardware-accelerated GPU scheduling. Only offered where the driver already declares support (HwSchMode present).</summary>
public sealed class HagsOperation(ISystemContext context) : RegistryValuesOperation(context)
{
    public const string OpId = "gaming.setHags";

    public override string Id => OpId;

    public override string Title => "Planification GPU à accélération matérielle (HAGS)";

    public override bool RequiresReboot(OperationRequest request) => true;

    public override ValidationResult Validate(OperationRequest r) => ParseBool(r, "enabled") is null ? ValidationResult.Fail("Paramètre enabled invalide.") : ValidationResult.Ok;

    protected override IReadOnlyList<string> ExtraPreconditions(OperationRequest r) =>
        Context.Registry.Get(RegistryRoot.LocalMachine, GamingState.GraphicsDriversKey, "HwSchMode") is null
            ? ["Le pilote graphique ne déclare pas la prise en charge de HAGS."]
            : [];

    protected override IReadOnlyList<string> Risks(OperationRequest r) => ["Effet seulement après redémarrage.", "Gain variable selon le jeu ; requis pour la génération d'images DLSS 3/4."];

    protected override IReadOnlyList<(RegistryRoot, string, string, RegValue?)> Targets(OperationRequest r) =>
        [(RegistryRoot.LocalMachine, GamingState.GraphicsDriversKey, "HwSchMode", RegValue.DWord(ParseBool(r, "enabled") == true ? 2 : 1))];

    protected override string Describe(RegValue? value) => value?.Number == 2 ? "Activée" : "Désactivée";
}

/// <summary>Xbox Game Bar background recording, which keeps an encoder busy while playing.</summary>
public sealed class BackgroundRecordingOperation(ISystemContext context) : RegistryValuesOperation(context)
{
    public const string OpId = "gaming.setBackgroundRecording";

    public override string Id => OpId;

    public override string Title => "Enregistrement en arrière-plan de la Game Bar";

    public override ValidationResult Validate(OperationRequest r) => ParseBool(r, "enabled") is null ? ValidationResult.Fail("Paramètre enabled invalide.") : ValidationResult.Ok;

    protected override IReadOnlyList<(RegistryRoot, string, string, RegValue?)> Targets(OperationRequest r)
    {
        var v = ParseBool(r, "enabled") == true ? 1 : 0;
        return
        [
            (RegistryRoot.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", RegValue.DWord(v)),
            (RegistryRoot.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", RegValue.DWord(v)),
        ];
    }

    protected override string Describe(RegValue? value) => value?.Number == 1 ? "Activé" : "Désactivé";
}

/// <summary>
/// One Windows setting from the fixed whitelist of <see cref="WindowsPreferences"/>, set to a state read on another PC
/// (or the Windows default, by removing the value). Per-user values only.
/// </summary>
public sealed class WindowsPreferenceOperation(ISystemContext context) : RegistryValuesOperation(context)
{
    public const string OpId = "windows.setPreference";

    public override string Id => OpId;

    public override string Title => "Réglage de Windows";

    public static OperationRequest Request(WindowsPreference preference, IReadOnlyList<RegValue?> state)
    {
        var parameters = new List<(string, string)> { ("pref", preference.Id) };
        var values = WindowsPreferences.Serialize(state);
        for (var i = 0; i < values.Count; i++)
        {
            parameters.Add(($"v{i}", values[i]));
        }

        return OperationRequest.Of(OpId, [.. parameters]);
    }

    private static WindowsPreference? Preference(OperationRequest r) => WindowsPreferences.Find(r.Get("pref"));

    private static IReadOnlyList<RegValue?>? State(OperationRequest r) =>
        Preference(r) is { } p ? WindowsPreferences.Parse(p, [.. Enumerable.Range(0, p.Targets.Count).Select(i => r.Get($"v{i}") ?? string.Empty)]) : null;

    public override ValidationResult Validate(OperationRequest r)
    {
        if (Preference(r) is null)
        {
            return ValidationResult.Fail("Réglage hors liste autorisée.");
        }

        return State(r) is null ? ValidationResult.Fail("Valeur refusée pour ce réglage.") : ValidationResult.Ok;
    }

    protected override IReadOnlyList<(RegistryRoot, string, string, RegValue?)> Targets(OperationRequest r)
    {
        var p = Preference(r)!;
        var state = State(r)!;
        return [.. p.Targets.Zip(state).Select(x => (x.First.Root, x.First.Key, x.First.Name, x.Second))];
    }

    public override Task<Inspection> InspectAsync(OperationRequest r, CancellationToken ct)
    {
        var p = Preference(r)!;
        var target = State(r)!;
        var current = p.Read(Context.Registry);
        return Task.FromResult(new Inspection(true, ["Réglage par utilisateur, sans droits administrateur"], $"{p.Label} : {p.Describe(current)}", $"{p.Label} : {p.Describe(target)}",
            p.Area == DesktopArea.Explorer ? ["Certains réglages de la barre des tâches et de l'Explorateur n'apparaissent qu'à la prochaine ouverture de session."] : [],
            WindowsPreference.Same(current, target)));
    }

    protected override string Describe(RegValue? value) => value is null ? WindowsPreference.DefaultLabel : RegValue.Serialize(value);

    protected override void AfterWrite(IReadOnlyList<(RegistryRoot Root, string Key, string Name)> written)
    {
        var areas = WindowsPreferences.All
            .Where(p => p.Targets.Any(t => written.Any(w => w.Root == t.Root && string.Equals(w.Key, t.Key, StringComparison.OrdinalIgnoreCase) && w.Name == t.Name)))
            .Select(p => p.Area)
            .Distinct();
        foreach (var area in areas)
        {
            Context.Desktop.Refresh(area);
        }
    }
}

/// <summary>
/// Vigie itself starting with Windows, reduced to the notification area (per-user Run entry). The only command it
/// writes is the path of Vigie.exe followed by « --tray ».
/// </summary>
public sealed class VigieAutostartOperation(ISystemContext context) : RegistryValuesOperation(context)
{
    public const string OpId = "vigie.setAutostart";
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Vigie";
    public const string TrayArgument = "--tray";

    public override string Id => OpId;

    public override string Title => "Lancement de Vigie avec Windows";

    public static OperationRequest Request(bool enabled, string exe) => OperationRequest.Of(OpId, ("enabled", enabled ? "true" : "false"), ("exe", exe));

    public static string Command(string exe) => $"\"{exe}\" {TrayArgument}";

    public override ValidationResult Validate(OperationRequest r)
    {
        var exe = r.Get("exe");
        if (exe is null || exe.Length > 400 || exe.Contains('"') || !Path.IsPathFullyQualified(exe) || !string.Equals(Path.GetFileName(exe), "Vigie.exe", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Fail("Chemin de Vigie invalide.");
        }

        return ParseBool(r, "enabled") is null ? ValidationResult.Fail("Paramètre enabled invalide.") : ValidationResult.Ok;
    }

    protected override IReadOnlyList<string> ExtraPreconditions(OperationRequest r) =>
        ParseBool(r, "enabled") == true && !File.Exists(r.Get("exe")) ? ["Vigie.exe est introuvable à cet emplacement."] : [];

    protected override IReadOnlyList<(RegistryRoot, string, string, RegValue?)> Targets(OperationRequest r) =>
        [(RegistryRoot.CurrentUser, RunKey, ValueName, ParseBool(r, "enabled") == true ? RegValue.Str(Command(r.Get("exe")!)) : null)];

    protected override string Describe(RegValue? value) => value is null ? "Ne démarre pas avec Windows" : "Démarre avec Windows, réduit dans la zone de notification";
}
