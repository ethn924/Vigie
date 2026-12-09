using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;

namespace Vigie.Operations.Engine;

public sealed record ProfilePreference(string Id, List<string> Values);

public sealed record ProfileApp(string Id, string Name);

public sealed record ProfilePowerPlan(Guid Id, string Name);

/// <param name="Executable">Path with the user's folders written as %LOCALAPPDATA%, %USERPROFILE%… so it fits another account.</param>
public sealed record ProfileGpuPreference(string Executable, int Preference);

/// <summary>
/// The settings of one PC, to find them again on another. Holds no serial number, MAC address, PC or account name:
/// only setting values, application identifiers and paths written relative to the user's folders.
/// </summary>
public sealed class MachineProfile
{
    public const string FormatName = "vigie-profile";
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Format { get; set; } = FormatName;

    public int Version { get; set; } = CurrentVersion;

    public DateTimeOffset CreatedAt { get; set; }

    public string? CreatedWith { get; set; }

    public string? Windows { get; set; }

    public List<ProfilePreference> Preferences { get; set; } = [];

    public ProfilePowerPlan? PowerPlan { get; set; }

    public bool? GameMode { get; set; }

    public bool? BackgroundRecording { get; set; }

    public bool? Hags { get; set; }

    public List<ProfileGpuPreference> GpuPreferences { get; set; } = [];

    /// <summary>Startup entries turned off (their value name), to turn off again where the same program exists.</summary>
    public List<string> StartupDisabled { get; set; } = [];

    public List<ProfileApp> Apps { get; set; } = [];

    /// <summary>Installed programs winget cannot install: to reinstall by hand.</summary>
    public List<string> AppsNotInCatalog { get; set; } = [];

    /// <summary>
    /// Preinstalled extras from Vigie's list still on this PC (null when they could not be read). On the new PC, the
    /// extras missing from this list are offered for removal.
    /// </summary>
    public List<string>? PreinstalledKept { get; set; }

    /// <summary>Vigie's own settings, applied by the app itself.</summary>
    public JsonObject? VigieSettings { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <exception cref="InvalidDataException">Not a Vigie profile, or from a newer version.</exception>
    public static MachineProfile FromJson(string text)
    {
        MachineProfile? p;
        try
        {
            p = JsonSerializer.Deserialize<MachineProfile>(text);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("Ce fichier n'est pas un profil Vigie lisible : " + e.Message);
        }

        if (p is null || p.Format != FormatName)
        {
            throw new InvalidDataException("Ce fichier n'est pas un profil Vigie.");
        }

        if (p.Version > CurrentVersion)
        {
            throw new InvalidDataException("Ce profil vient d'une version plus récente de Vigie : mettez Vigie à jour.");
        }

        return p;
    }
}

public enum ProfileItemStatus
{
    ToApply,
    Same,
    NotApplicable,
}

/// <summary>One line of the comparison between a profile and this PC.</summary>
public sealed record ProfileItem(string Group, string Label, string Here, string Wanted, ProfileItemStatus Status, string? Reason, OperationRequest? Request, bool IsApp = false);

/// <summary>Reads a profile from this PC, and compares a profile with this PC (no change: changes go through operations).</summary>
public static partial class ProfileService
{
    private const string GameDvrKey = @"System\GameConfigStore";

    public static async Task<MachineProfile> CaptureAsync(ISystemContext ctx, IReadOnlyList<StartupEntry> startup, IReadOnlyList<InstalledApp> desktopApps, string createdWith, IProgress<string>? progress, CancellationToken ct)
    {
        var p = new MachineProfile
        {
            CreatedAt = DateTimeOffset.Now,
            CreatedWith = createdWith,
            Windows = $"Windows {Environment.OSVersion.Version}",
        };

        progress?.Report("Lecture des réglages de Windows…");
        foreach (var pref in WindowsPreferences.All)
        {
            var state = pref.Read(ctx.Registry);
            if (pref.Accepts(state))
            {
                p.Preferences.Add(new ProfilePreference(pref.Id, [.. WindowsPreferences.Serialize(state)]));
            }
        }

        if (ctx.Power.List().FirstOrDefault(x => x.IsActive) is { } plan)
        {
            p.PowerPlan = new ProfilePowerPlan(plan.Id, plan.Name);
        }

        p.GameMode = Flag(ctx.Registry.Get(RegistryRoot.CurrentUser, GamingState.GameBarKey, "AutoGameModeEnabled"), 1, 0);
        p.BackgroundRecording = Flag(ctx.Registry.Get(RegistryRoot.CurrentUser, GameDvrKey, "GameDVR_Enabled"), 1, 0);
        p.Hags = Flag(ctx.Registry.Get(RegistryRoot.LocalMachine, GamingState.GraphicsDriversKey, "HwSchMode"), 2, 1);
        p.GpuPreferences = [.. GpuPreferences(ctx).Select(g => new ProfileGpuPreference(Tokenize(g.Executable), g.Preference))];
        p.StartupDisabled = [.. startup.Where(e => !e.Enabled).Select(e => e.ApprovalName).Distinct(StringComparer.OrdinalIgnoreCase)];

        if (ctx.Appx.IsAvailable)
        {
            progress?.Report("Lecture des applications préinstallées…");
            try
            {
                var store = await ctx.Appx.ListAsync(ct).ConfigureAwait(false);
                p.PreinstalledKept = [.. store.Where(x => PreinstalledApps.Find(x.Name) is not null).Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                p.PreinstalledKept = null;
            }
        }

        if (ctx.Packages.IsAvailable)
        {
            progress?.Report("Liste des applications avec winget (environ 30 secondes)…");
            var inventory = await ctx.Packages.InventoryAsync(ct).ConfigureAwait(false);
            p.Apps = [.. inventory.Packages.Select(a => new ProfileApp(a.Id, a.Name))];
            p.AppsNotInCatalog = [.. ManualReinstall(inventory.NotInCatalog, desktopApps)];
        }

        return p;
    }

    /// <summary>
    /// Programs winget cannot install that the user installed: classic programs (Windows' list of installed programs),
    /// not Microsoft components, not drivers, never a name that carries the account name.
    /// </summary>
    public static IEnumerable<string> ManualReinstall(IReadOnlyList<string> notInCatalog, IReadOnlyList<InstalledApp> desktopApps)
    {
        var user = Environment.UserName;
        foreach (var name in notInCatalog.Order(StringComparer.CurrentCultureIgnoreCase))
        {
            var app = desktopApps.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            if (app is null || (app.Publisher?.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) ?? false) || name.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Vigie", StringComparison.OrdinalIgnoreCase) || AppInstallOperation.IsDriverPackage(string.Empty, name) ||
                (user.Length > 0 && name.Contains(user, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            yield return name;
        }
    }

    /// <param name="installedHere">What winget sees on this PC; null when winget is missing.</param>
    /// <param name="storeAppsHere">Store applications of this PC, to offer removing the extras the old PC no longer had.</param>
    public static IReadOnlyList<ProfileItem> Compare(MachineProfile p, ISystemContext ctx, IReadOnlyList<StartupEntry> startup, PackageInventory? installedHere, IReadOnlyList<AppxPackage>? storeAppsHere = null)
    {
        var items = new List<ProfileItem>();
        foreach (var saved in p.Preferences)
        {
            items.Add(Preference(saved, ctx));
        }

        if (p.PowerPlan is { } plan)
        {
            items.Add(PowerPlan(plan, ctx));
        }

        items.AddRange(Gaming(p, ctx));
        foreach (var g in p.GpuPreferences)
        {
            items.Add(Gpu(g, ctx));
        }

        foreach (var name in p.StartupDisabled)
        {
            var entry = startup.FirstOrDefault(e => string.Equals(e.ApprovalName, name, StringComparison.OrdinalIgnoreCase));
            items.Add(entry switch
            {
                null => new ProfileItem("Démarrage", name, "Absent", "Ne se lance pas", ProfileItemStatus.NotApplicable, "Programme absent de ce PC : installez-le, puis rouvrez le profil.", null),
                { Enabled: false } => new ProfileItem("Démarrage", entry.Name, "Ne se lance pas", "Ne se lance pas", ProfileItemStatus.Same, null, null),
                _ => new ProfileItem("Démarrage", entry.Name, "Se lance avec Windows", "Ne se lance pas", ProfileItemStatus.ToApply, null, StartupToggleOperation.Request(entry, false)),
            });
        }

        var here = installedHere?.Packages.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var app in p.Apps)
        {
            var label = app.Name == app.Id ? app.Id : $"{app.Name} ({app.Id})";
            if (!AppInstallOperation.IsValidId(app.Id) || AppInstallOperation.IsDriverPackage(app.Id, app.Name))
            {
                items.Add(new ProfileItem("Applications", label, "—", "Installée", ProfileItemStatus.NotApplicable, "Pilote ou identifiant refusé : Vigie n'installe pas de pilote.", null, true));
            }
            else if (here is null)
            {
                items.Add(new ProfileItem("Applications", label, "inconnu", "Installée", ProfileItemStatus.NotApplicable, "winget est absent de ce PC.", null, true));
            }
            else if (here.Contains(app.Id))
            {
                items.Add(new ProfileItem("Applications", label, "Installée", "Installée", ProfileItemStatus.Same, null, null, true));
            }
            else
            {
                items.Add(new ProfileItem("Applications", label, "Absente", "Installée", ProfileItemStatus.ToApply, null, AppInstallOperation.Request(app.Id, app.Name), true));
            }
        }

        if (p.PreinstalledKept is { } kept && storeAppsHere is not null)
        {
            foreach (var app in storeAppsHere.Where(x => PreinstalledApps.Find(x.Name) is not null).DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var def = PreinstalledApps.Find(app.Name)!;
                items.Add(kept.Contains(app.Name, StringComparer.OrdinalIgnoreCase)
                    ? new ProfileItem("Applications préinstallées", def.Label, "Installée", "Installée", ProfileItemStatus.Same, "Gardée sur l'ancien PC.", null)
                    : new ProfileItem("Applications préinstallées", def.Label, "Installée", "Retirée", ProfileItemStatus.ToApply, "Absente de votre ancien PC. " + def.Why, PreinstalledRemoveOperation.Request(app.Name)));
            }
        }

        return items;
    }

    private static ProfileItem Preference(ProfilePreference saved, ISystemContext ctx)
    {
        var def = WindowsPreferences.Find(saved.Id);
        if (def is null)
        {
            return new ProfileItem("Windows", saved.Id, "—", "—", ProfileItemStatus.NotApplicable, "Réglage inconnu de cette version de Vigie.", null);
        }

        var wanted = WindowsPreferences.Parse(def, saved.Values);
        var current = def.Read(ctx.Registry);
        if (wanted is null)
        {
            return new ProfileItem(def.Group, def.Label, def.Describe(current), "—", ProfileItemStatus.NotApplicable, "Valeur du profil refusée par la liste autorisée.", null);
        }

        return WindowsPreference.Same(current, wanted)
            ? new ProfileItem(def.Group, def.Label, def.Describe(current), def.Describe(wanted), ProfileItemStatus.Same, null, null)
            : new ProfileItem(def.Group, def.Label, def.Describe(current), def.Describe(wanted), ProfileItemStatus.ToApply, null, WindowsPreferenceOperation.Request(def, wanted));
    }

    private static ProfileItem PowerPlan(ProfilePowerPlan plan, ISystemContext ctx)
    {
        var plans = ctx.Power.List();
        var active = plans.FirstOrDefault(x => x.IsActive);
        // Windows' own plans keep their identifier from one PC to another; a plan made by hand is found by its name.
        var target = plans.FirstOrDefault(x => x.Id == plan.Id) ?? plans.FirstOrDefault(x => string.Equals(x.Name, plan.Name, StringComparison.CurrentCultureIgnoreCase));
        const string label = "Plan d'alimentation";
        if (target is null)
        {
            return new ProfileItem("Énergie", label, active?.Name ?? "inconnu", plan.Name, ProfileItemStatus.NotApplicable, "Ce plan n'existe pas sur ce PC.", null);
        }

        return target.IsActive
            ? new ProfileItem("Énergie", label, target.Name, plan.Name, ProfileItemStatus.Same, null, null)
            : new ProfileItem("Énergie", label, active?.Name ?? "inconnu", target.Name, ProfileItemStatus.ToApply, null, OperationRequest.Of(PowerPlanOperation.OpId, ("plan", target.Id.ToString())));
    }

    private static IEnumerable<ProfileItem> Gaming(MachineProfile p, ISystemContext ctx)
    {
        static string OnOff(bool? v) => v switch { true => "Activé", false => "Désactivé", null => WindowsPreference.DefaultLabel };

        if (p.GameMode is { } gm)
        {
            var now = Flag(ctx.Registry.Get(RegistryRoot.CurrentUser, GamingState.GameBarKey, "AutoGameModeEnabled"), 1, 0);
            yield return Toggle("Mode Jeu de Windows", OnOff(now), OnOff(gm), now == gm, OperationRequest.Of(GameModeOperation.OpId, ("enabled", gm ? "true" : "false")));
        }

        if (p.BackgroundRecording is { } br)
        {
            var now = Flag(ctx.Registry.Get(RegistryRoot.CurrentUser, GameDvrKey, "GameDVR_Enabled"), 1, 0);
            yield return Toggle("Enregistrement en arrière-plan de la Game Bar", OnOff(now), OnOff(br), now == br, OperationRequest.Of(BackgroundRecordingOperation.OpId, ("enabled", br ? "true" : "false")));
        }

        if (p.Hags is { } hags)
        {
            var now = Flag(ctx.Registry.Get(RegistryRoot.LocalMachine, GamingState.GraphicsDriversKey, "HwSchMode"), 2, 1);
            yield return now is null
                ? new ProfileItem("Jeu", "Planification GPU à accélération matérielle (HAGS)", "Non prise en charge", OnOff(hags), ProfileItemStatus.NotApplicable, "Le pilote graphique de ce PC ne déclare pas HAGS.", null)
                : Toggle("Planification GPU à accélération matérielle (HAGS)", OnOff(now), OnOff(hags), now == hags, OperationRequest.Of(HagsOperation.OpId, ("enabled", hags ? "true" : "false")));
        }
    }

    private static ProfileItem Toggle(string label, string here, string wanted, bool same, OperationRequest request) =>
        same ? new ProfileItem("Jeu", label, here, wanted, ProfileItemStatus.Same, null, null) : new ProfileItem("Jeu", label, here, wanted, ProfileItemStatus.ToApply, null, request);

    private static ProfileItem Gpu(ProfileGpuPreference g, ISystemContext ctx)
    {
        var exe = Expand(g.Executable);
        var label = "Processeur graphique de " + Path.GetFileName(exe);
        var wanted = new GpuPreference(exe, g.Preference).Label;
        if (g.Preference is < 0 or > 2 || !Path.IsPathFullyQualified(exe) || !File.Exists(exe))
        {
            return new ProfileItem("Jeu", label, "Programme absent", wanted, ProfileItemStatus.NotApplicable, "Programme absent de ce PC : installez-le, puis rouvrez le profil.", null);
        }

        var now = GpuPreferences(ctx).FirstOrDefault(x => string.Equals(x.Executable, exe, StringComparison.OrdinalIgnoreCase));
        var here = now?.Label ?? new GpuPreference(exe, 0).Label;
        return now?.Preference == g.Preference
            ? new ProfileItem("Jeu", label, here, wanted, ProfileItemStatus.Same, null, null)
            : new ProfileItem("Jeu", label, here, wanted, ProfileItemStatus.ToApply, null, OperationRequest.Of(GpuPreferenceOperation.OpId, ("exe", exe), ("preference", g.Preference.ToString(CultureInfo.InvariantCulture))));
    }

    private static IEnumerable<GpuPreference> GpuPreferences(ISystemContext ctx)
    {
        foreach (var name in ctx.Registry.ValueNames(RegistryRoot.CurrentUser, GamingState.GpuPreferencesKey))
        {
            if (name == "DirectXUserGlobalSettings" || !Path.IsPathFullyQualified(name))
            {
                continue;
            }

            var m = GpuPrefRegex().Match(ctx.Registry.Get(RegistryRoot.CurrentUser, GamingState.GpuPreferencesKey, name)?.Text ?? string.Empty);
            if (m.Success)
            {
                yield return new GpuPreference(name, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }
        }
    }

    [GeneratedRegex(@"GpuPreference=([0-2]);")]
    private static partial Regex GpuPrefRegex();

    /// <summary>True for <paramref name="on"/>, false for <paramref name="off"/>, null when absent or anything else.</summary>
    private static bool? Flag(RegValue? v, long on, long off) => v?.Number == on ? true : v?.Number == off ? false : null;

    private static readonly (string Token, Environment.SpecialFolder Folder)[] Roots =
    [
        ("%LOCALAPPDATA%", Environment.SpecialFolder.LocalApplicationData),
        ("%APPDATA%", Environment.SpecialFolder.ApplicationData),
        ("%USERPROFILE%", Environment.SpecialFolder.UserProfile),
        ("%ProgramFiles(x86)%", Environment.SpecialFolder.ProgramFilesX86),
        ("%ProgramFiles%", Environment.SpecialFolder.ProgramFiles),
        ("%ProgramData%", Environment.SpecialFolder.CommonApplicationData),
    ];

    /// <summary>Writes the user's and Windows' folders as variables, longest folder first.</summary>
    public static string Tokenize(string path)
    {
        foreach (var (token, folder) in Roots.Select(r => (r.Token, Path: Environment.GetFolderPath(r.Folder))).Where(r => r.Path.Length > 0).OrderByDescending(r => r.Path.Length))
        {
            if (path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return token + path[folder.Length..];
            }
        }

        return path;
    }

    public static string Expand(string path) => Environment.ExpandEnvironmentVariables(path);
}
