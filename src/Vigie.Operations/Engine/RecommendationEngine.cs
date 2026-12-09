using System.Globalization;
using Vigie.Collectors;
using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;

namespace Vigie.Operations.Engine;

/// <summary>A check that found nothing to fix: shown so the user sees what was verified, not only what is wrong.</summary>
public sealed record PassedCheck(string Id, HealthDomain Domain, string Label, string Detail);

public sealed record HealthScore(HealthDomain Domain, int? Score, IReadOnlyList<string> Penalties)
{
    public string Label => Score switch
    {
        null => "Non évalué",
        >= 90 => "Très bon",
        >= 75 => "Bon",
        >= 50 => "À surveiller",
        _ => "Problèmes importants",
    };

    /// <summary>Why the score is what it is: each point taken off and the finding behind it.</summary>
    public string Explanation => Score is null
        ? "Non évalué : les données nécessaires ne sont pas lisibles."
        : Penalties.Count == 0 ? "Aucun problème relevé dans ce domaine." : string.Join(Environment.NewLine, Penalties);
}

public sealed record EngineResult(
    MachineSnapshot Snapshot,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<Recommendation> Recommendations,
    IReadOnlyList<PassedCheck> Passed,
    IReadOnlyList<HealthScore> Scores)
{
    /// <summary>Changes the one-click plan may include without a separate confirmation.</summary>
    public IReadOnlyList<Recommendation> Automatic => Recommendations.Where(r => r.EligibleForAutomaticPlan).ToList();

    /// <summary>Changes worth making that need the user to read and tick them.</summary>
    public IReadOnlyList<Recommendation> ToReview => Recommendations.Where(r => !r.EligibleForAutomaticPlan && (r.Actionable || r.ManualAction is not null) &&
        r.Class is RecommendationClass.Safe or RecommendationClass.Moderate or RecommendationClass.Advanced).ToList();

    public IReadOnlyList<Recommendation> Advice => Recommendations.Where(r => r.Class is RecommendationClass.NotRecommended or RecommendationClass.NoImprovementExpected).ToList();

    public bool NothingToDo => Automatic.Count == 0 && ToReview.Count == 0;
}

/// <summary>
/// Turns a snapshot into findings and recommendations. Every rule states its evidence; a rule that lacks data stays silent
/// rather than guessing. Pure function of the snapshot: same input, same output.
/// </summary>
public static class RecommendationEngine
{
    private const string MsSettingsDisplay = "ms-settings:display-advanced";

    public static EngineResult Evaluate(MachineSnapshot s)
    {
        var findings = new List<Finding>(s.Events.Findings);
        var recs = new List<Recommendation>();
        var passed = new List<PassedCheck>();

        Power(s, findings, recs, passed);
        Suites(s, findings, recs);
        Startup(s, recs);
        Gaming(s, recs, passed);
        Displays(s, findings, recs, passed);
        Gpu(s, findings, recs, passed);
        Memory(s, findings, recs, passed);
        Storage(s, findings, recs, passed);
        Network(s, findings, recs, passed);
        Security(s, findings, recs, passed);
        Devices(s, findings);
        Firmware(s, recs);
        Uptime(s, recs);
        Myths(s, recs);

        var scores = Scores(s, findings);
        return new EngineResult(s, findings, recs, passed, scores);
    }

    private static Recommendation Rec(string id, string title, RecommendationCategory cat, RecommendationClass cls, string problem, IReadOnlyList<string> evidence,
        string change, string how, string gain, GainLikelihood likelihood, string tradeoffs, RiskLevel risk, Reversibility rev, bool reboot, bool admin,
        OperationRequest? op = null, string? manual = null, string? link = null, IReadOnlyList<string>? preconditions = null) =>
        new(id, title, cat, cls, problem, evidence, change, how, gain, likelihood, tradeoffs, risk, rev, preconditions ?? [], reboot, admin, op, manual, link);

    private static Finding Find(string id, HealthDomain d, string title, string desc, Severity sev, Certainty cert, string source, IReadOnlyList<string> evidence,
        IReadOnlyList<string> causes, double confidence, IReadOnlyList<string> solutions, string? recId = null) =>
        new(id, d, title, desc, sev, cert, source, evidence, causes, confidence, solutions, RecommendationId: recId);

    // ---------------------------------------------------------------- Power

    private static void Power(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs, List<PassedCheck> passed)
    {
        if (s.ActivePlan == Guid.Empty)
        {
            return;
        }

        var name = s.PlanName(s.ActivePlan) ?? "inconnu";
        var role = PowerProfiles.RoleOf(s.ActivePlan);
        var min = s.ActiveSetting("État minimal du processeur");
        var max = s.ActiveSetting("État maximal du processeur");
        var balanced = s.Plans.FirstOrDefault(p => p.Id == PowerProfiles.Balanced);
        var evidence = new List<string> { $"Plan actif : « {name} »" };
        if (min is { } mn)
        {
            evidence.Add($"État minimal du processeur (secteur) : {mn} %");
        }

        if (max is { } mx)
        {
            evidence.Add($"État maximal du processeur (secteur) : {mx} %");
        }

        if (max is < 100)
        {
            findings.Add(Find("power.maxState", HealthDomain.Cpu, "Processeur bridé par le plan d'alimentation",
                $"L'état maximal du processeur est réglé à {max} % : le boost est limité.", Severity.Medium, Certainty.Confirmed, "powrprof (PowerReadACValueIndex)",
                evidence, ["Plan d'économie d'énergie", "Réglage modifié par un logiciel tiers"], 0.95, ["Revenir au plan Équilibré de Windows"], "power.balanced"));
        }

        var thirdParty = role is null;
        var saver = s.ActivePlan == PowerProfiles.PowerSaver && !s.HasBattery;
        var pinned = min is 100;
        if (balanced is not null && (thirdParty || saver || max is < 100 || pinned))
        {
            var problem = thirdParty
                ? $"Le plan actif « {name} » n'est pas un plan de Windows : il a été créé par un logiciel tiers."
                : saver ? "Le plan Économie d'énergie est actif sur un PC fixe : il bride le processeur." : $"Le plan « {name} » est actif.";
            if (pinned)
            {
                problem += " Il maintient le processeur à 100 % de son état minimal : il ne baisse jamais sa fréquence au repos.";
            }

            recs.Add(Rec("power.balanced", "Revenir au plan d'alimentation Équilibré de Windows", RecommendationCategory.Power,
                saver || max is < 100 ? RecommendationClass.Safe : RecommendationClass.Moderate, problem, evidence,
                $"Activer le plan « {balanced.Name} » (le plan actuel reste disponible).",
                "Le plan Équilibré laisse Windows et le processeur (CPPC) monter instantanément en fréquence sous charge et redescendre au repos.",
                saver || max is < 100 ? "Retour du boost complet du processeur." : "Consommation et chaleur au repos plus faibles ; performances en jeu équivalentes sur un processeur récent.",
                saver || max is < 100 ? GainLikelihood.Likely : GainLikelihood.Possible,
                "Sur certains PC, un plan « performances » peut réduire de quelques microsecondes la latence de réveil du processeur ; effet rarement mesurable.",
                RiskLevel.None, Reversibility.Reversible, false, false,
                OperationRequest.Of(PowerPlanOperation.OpId, ("plan", balanced.Id.ToString()))));
        }
        else if (!thirdParty)
        {
            passed.Add(new PassedCheck("power.plan", HealthDomain.Cpu, "Plan d'alimentation", $"« {name} » ({role})"));
        }
    }

    private static void Suites(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs)
    {
        foreach (var app in s.OptimizerSuites)
        {
            var id = "suite." + new string(app.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            recs.Add(Rec(id, $"Envisager de désinstaller {app.Name}", RecommendationCategory.Maintenance, RecommendationClass.Moderate,
                $"{app.Name} modifie lui-même des réglages de Windows (plans d'alimentation, services, pilotes) : ses changements se superposent à ceux des autres outils et sont difficiles à suivre.",
                [$"Installé : {app.Name} {app.Version}", $"Éditeur : {app.Publisher ?? "inconnu"}"],
                "Désinstaller depuis Paramètres > Applications > Applications installées.",
                "Un seul outil qui change les réglages, c'est un seul endroit pour comprendre et annuler.",
                "Moins de changements invisibles ; aucun gain de performance direct à attendre.", GainLikelihood.Unlikely,
                "Vous perdez ses fonctions propres (mise à jour de pilotes, mode jeu de l'éditeur).", RiskLevel.Low, Reversibility.PartiallyReversible, false, true,
                manual: "Paramètres > Applications > Applications installées > " + app.Name + " > Désinstaller. Vigie ne désinstalle jamais de logiciel lui-même.",
                link: "ms-settings:appsfeatures"));
        }
    }

    // ---------------------------------------------------------------- Startup

    private static readonly string[] KeepAtStartup =
    [
        "SecurityHealth", "Windows Security", "Realtek", "RtkAudUService", "Nahimic", "WavesSvc", "OneDrive", "Ctfmon", "Bitdefender", "Kaspersky", "ESET", "Norton", "Avast",
        "AVG", "Malwarebytes", "McAfee", "Sophos", "Trend Micro", "Synaptics", "ELAN", "Logitech Options", "Vigie",
    ];

    private static void Startup(MachineSnapshot s, List<Recommendation> recs)
    {
        foreach (var e in s.Startup.Where(e => e.Enabled))
        {
            if (KeepAtStartup.Any(k => e.Name.Contains(k, StringComparison.OrdinalIgnoreCase) || (e.Publisher?.Contains(k, StringComparison.OrdinalIgnoreCase) ?? false)) ||
                (e.Publisher?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ?? false))
            {
                continue;
            }

            recs.Add(Rec("startup." + e.ApprovalName, $"Ne plus lancer « {e.Name} » au démarrage", RecommendationCategory.Performance, RecommendationClass.Moderate,
                $"« {e.Name} » se lance à chaque ouverture de session.",
                [$"Commande : {e.Command}", $"Emplacement : {e.Location}", $"Éditeur : {e.Publisher ?? "inconnu"}"],
                "Désactiver le lancement automatique, comme le fait le Gestionnaire des tâches. Le programme reste installé.",
                "Windows lit l'approbation de démarrage (StartupApproved) : l'entrée est conservée mais ignorée.",
                "Ouverture de session un peu plus rapide, moins de mémoire et de processeur occupés en arrière-plan.", GainLikelihood.Possible,
                "Ses fonctions en arrière-plan (synchronisation, profils de périphériques, éclairage, notifications) restent inactives tant que vous ne l'ouvrez pas.",
                RiskLevel.Low, Reversibility.Reversible, false, e.NeedsAdmin, StartupToggleOperation.Request(e, false)));
        }
    }

    // ---------------------------------------------------------------- Gaming

    private static void Gaming(MachineSnapshot s, List<Recommendation> recs, List<PassedCheck> passed)
    {
        var g = s.Gaming;
        if (g.GameModeEnabled == false)
        {
            recs.Add(Rec("gaming.gameMode", "Activer le Mode Jeu de Windows", RecommendationCategory.Performance, RecommendationClass.Safe,
                "Le Mode Jeu est désactivé.", ["HKCU\\Software\\Microsoft\\GameBar\\AutoGameModeEnabled = 0"],
                "Activer le Mode Jeu.", "Windows donne la priorité au jeu au premier plan et suspend les installations de mises à jour pendant la partie.",
                "Moins d'interruptions en jeu ; gain moyen de FPS faible.", GainLikelihood.Possible, "Aucun connu.", RiskLevel.None, Reversibility.Reversible, false, false,
                OperationRequest.Of(GameModeOperation.OpId, ("enabled", "true"))));
        }
        else if (g.GameModeEnabled == true)
        {
            passed.Add(new PassedCheck("gaming.gameMode", HealthDomain.System, "Mode Jeu", "Activé"));
        }

        if (g.BackgroundRecording == true)
        {
            recs.Add(Rec("gaming.backgroundRecording", "Désactiver l'enregistrement en arrière-plan de la Game Bar", RecommendationCategory.Performance, RecommendationClass.Safe,
                "La Game Bar enregistre en continu les dernières minutes de jeu.", ["HKCU\\System\\GameConfigStore\\GameDVR_Enabled = 1"],
                "Désactiver l'enregistrement en arrière-plan.", "L'encodeur vidéo et le disque ne travaillent plus en permanence pendant les parties.",
                "Quelques FPS et moins d'écritures disque sur les PC modestes ; effet faible sur une carte graphique récente.", GainLikelihood.Possible,
                "La fonction « Enregistrer ce qui s'est passé » ne sera plus disponible.", RiskLevel.None, Reversibility.Reversible, false, false,
                OperationRequest.Of(BackgroundRecordingOperation.OpId, ("enabled", "false"))));
        }
        else if (g.BackgroundRecording == false)
        {
            passed.Add(new PassedCheck("gaming.backgroundRecording", HealthDomain.System, "Enregistrement en arrière-plan", "Désactivé"));
        }

        if (s.HagsSupported && g.HagsEnabled == false)
        {
            recs.Add(Rec("gaming.hags", "Activer la planification GPU à accélération matérielle", RecommendationCategory.Performance, RecommendationClass.Moderate,
                "La planification GPU à accélération matérielle (HAGS) est désactivée alors que le pilote la prend en charge.",
                ["HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\\HwSchMode = 1"],
                "Activer HAGS (redémarrage requis).", "La carte graphique gère elle-même sa file de travail au lieu du processeur.",
                "Latence parfois réduite ; indispensable à la génération d'images DLSS 3/4 sur les cartes NVIDIA récentes.", GainLikelihood.Possible,
                "Rares incompatibilités avec d'anciens logiciels de capture ou de virtualisation.", RiskLevel.Low, Reversibility.Reversible, true, true,
                OperationRequest.Of(HagsOperation.OpId, ("enabled", "true"))));
        }
        else if (g.HagsEnabled == true)
        {
            passed.Add(new PassedCheck("gaming.hags", HealthDomain.Gpu, "Planification GPU matérielle (HAGS)", "Activée"));
        }
    }

    // ---------------------------------------------------------------- Displays

    private static void Displays(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs, List<PassedCheck> passed)
    {
        foreach (var d in s.Displays)
        {
            if (d.MaxRefreshHz > d.RefreshHz + 1)
            {
                var id = "display.refresh." + d.DeviceName.Trim('\\', '.');
                findings.Add(Find(id, HealthDomain.Gpu, $"Écran à {d.RefreshHz} Hz alors qu'il accepte {d.MaxRefreshHz} Hz",
                    $"L'écran branché sur {d.Adapter} fonctionne en {d.Width} × {d.Height} à {d.RefreshHz} Hz ; le pilote propose jusqu'à {d.MaxRefreshHz} Hz dans cette définition.",
                    Severity.Medium, Certainty.Confirmed, "EnumDisplaySettings", [$"Fréquence active : {d.RefreshHz} Hz", $"Fréquence maximale proposée : {d.MaxRefreshHz} Hz"],
                    ["Réglage par défaut de Windows après installation", "Câble ou port limité"], 0.9, ["Choisir la fréquence maximale dans Paramètres > Affichage > Affichage avancé"], id));
                recs.Add(Rec(id, $"Passer l'écran à {d.MaxRefreshHz} Hz", RecommendationCategory.Performance, RecommendationClass.Safe,
                    $"L'écran tourne à {d.RefreshHz} Hz au lieu de {d.MaxRefreshHz} Hz.", [$"{d.Width} × {d.Height} à {d.RefreshHz} Hz, maximum {d.MaxRefreshHz} Hz"],
                    "Régler la fréquence d'actualisation au maximum.", "L'écran affiche plus d'images par seconde quand le jeu en produit assez.",
                    "Fluidité et réactivité nettement meilleures en jeu et sur le bureau.", GainLikelihood.Certain,
                    "Légère hausse de consommation de la carte graphique au repos.", RiskLevel.None, Reversibility.Reversible, false, false,
                    manual: "Paramètres > Système > Écran > Affichage avancé > Choisir une fréquence d'actualisation.", link: MsSettingsDisplay));
            }
            else
            {
                passed.Add(new PassedCheck("display.refresh." + d.DeviceName.Trim('\\', '.'), HealthDomain.Gpu, "Fréquence d'écran", $"{d.RefreshHz} Hz (maximum proposé)"));
            }

            var onIntegrated = d.Adapter.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) || d.Adapter.Contains("Intel", StringComparison.OrdinalIgnoreCase) && d.Adapter.Contains("Graphics", StringComparison.OrdinalIgnoreCase)
                && !d.Adapter.Contains("Arc", StringComparison.OrdinalIgnoreCase);
            if (onIntegrated && s.HasDiscreteGpu && !s.HasBattery)
            {
                findings.Add(Find("display.onIgpu." + d.DeviceName.Trim('\\', '.'), HealthDomain.Gpu, "Écran branché sur la carte mère",
                    $"L'écran est relié à {d.Adapter} (graphique intégré) alors qu'une carte graphique dédiée est installée. Les jeux passent alors par le processeur graphique intégré ou par une copie d'image.",
                    Severity.High, Certainty.Confirmed, "EnumDisplayDevices", [$"Adaptateur de l'écran : {d.Adapter}"], ["Câble branché sur la sortie vidéo de la carte mère"], 0.85,
                    ["Brancher le câble de l'écran sur une sortie de la carte graphique dédiée"]));
            }
        }
    }

    // ---------------------------------------------------------------- GPU

    private static void Gpu(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs, List<PassedCheck> passed)
    {
        if (findings.FirstOrDefault(f => f.Id == "gpu.driver.reset") is { } reset)
        {
            var nvidia = s.NvidiaGpus.FirstOrDefault();
            recs.Add(Rec("gpu.driver", "Réinstaller le pilote graphique officiel", RecommendationCategory.Stability, RecommendationClass.Moderate,
                "Le pilote graphique a planté ou signalé des erreurs ces 30 derniers jours.",
                [.. reset.Evidence, nvidia?.Driver is { } v ? $"Pilote installé : {v}" : "Version du pilote : voir l'onglet Matériel"],
                "Télécharger le dernier pilote sur le site du fabricant de la puce graphique et l'installer (installation propre).",
                "Un pilote corrompu ou ancien est la cause la plus fréquente de ces erreurs ; s'ils persistent après, l'origine est ailleurs (surcadençage, température, alimentation).",
                "Fin des écrans noirs et plantages si le pilote était en cause.", GainLikelihood.Possible,
                "Les réglages du panneau du pilote peuvent revenir aux valeurs par défaut.", RiskLevel.Low, Reversibility.PartiallyReversible, true, true,
                manual: "Vigie n'installe jamais de pilote lui-même. Téléchargez-le uniquement sur le site du fabricant (NVIDIA, AMD, Intel).",
                link: nvidia is not null ? "https://www.nvidia.com/fr-fr/drivers/" : null));
        }

        foreach (var g in s.NvidiaGpus)
        {
            if (g.PcieWidth is { } w && g.PcieMaxWidth is { } mw && w < mw)
            {
                findings.Add(Find("gpu.pcieWidth", HealthDomain.Gpu, $"Carte graphique reliée en PCIe x{w} au lieu de x{mw}",
                    "La liaison PCIe fonctionne avec moins de lignes que possible. Le débit vers la carte graphique est réduit.", Severity.Medium, Certainty.Warning, "NVML",
                    [$"Largeur actuelle : x{w}", $"Largeur maximale : x{mw}"],
                    ["Carte dans un emplacement secondaire", "Lignes partagées avec un SSD M.2 (selon la carte mère)", "Câble riser", "Contacts encrassés"], 0.7,
                    ["Vérifier l'emplacement utilisé dans le manuel de la carte mère", "Réinsérer la carte"]));
            }
            else if (g.PcieWidth is { } w2)
            {
                passed.Add(new PassedCheck("gpu.pcieWidth", HealthDomain.Gpu, "Liaison PCIe de la carte graphique", $"x{w2}, génération {g.PcieGeneration} (max {g.PcieMaxGeneration})"));
            }

            if (g.IdlePStates.Count >= 3 && g.IdlePStates.All(p => p == 0) && g.IdleLoadPercent is < 5)
            {
                findings.Add(Find("gpu.idleP0", HealthDomain.Gpu, "Carte graphique en pleine fréquence sans charge",
                    "Pendant l'analyse, la carte graphique est restée dans son état de performance maximal (P0) alors qu'elle n'était presque pas utilisée.",
                    Severity.Low, Certainty.Hypothesis, "NVML (3 relevés sur 1,5 s)", [$"États relevés : {string.Join(", ", g.IdlePStates.Select(p => "P" + p))}", $"Charge moyenne : {g.IdleLoadPercent:0} %"],
                    ["Écran à haute fréquence ou plusieurs écrans de définitions différentes", "Mode de gestion de l'alimentation NVIDIA « Privilégier les performances maximales »",
                     "Logiciel d'éclairage ou de surveillance qui sollicite la carte", "Navigateur ou vidéo avec accélération matérielle"], 0.5,
                    ["Panneau de configuration NVIDIA > Gérer les paramètres 3D > Mode de gestion de l'alimentation : Normal", "Fermer un à un les logiciels en arrière-plan et observer l'état dans le tableau de bord"]));
            }
        }
    }

    // ---------------------------------------------------------------- Memory

    private static void Memory(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs, List<PassedCheck> passed)
    {
        var m = s.Memory;
        if (m.Channels == 1 && m.Modules >= 1 && !s.HasBattery)
        {
            findings.Add(Find("memory.singleChannel", HealthDomain.Memory, "Mémoire en simple canal",
                "Les barrettes semblent toutes sur le même canal : la bande passante mémoire est divisée par deux.", Severity.Medium, Certainty.Warning, "SMBIOS (étiquettes de banque)",
                [$"Barrettes : {m.Modules}", "Canaux occupés : 1"], ["Une seule barrette", "Deux barrettes dans des emplacements du même canal"], 0.7,
                ["Installer deux barrettes identiques dans les emplacements recommandés par le manuel (souvent A2 et B2)"]));
        }
        else if (m.Channels >= 2)
        {
            passed.Add(new PassedCheck("memory.channels", HealthDomain.Memory, "Canaux mémoire", $"{m.Channels} canaux occupés"));
        }

        if (m.Expo is not null && m.Expo.StartsWith("Inactif", StringComparison.Ordinal) && m.KitNote is not null && m.KitNote.Contains("MT/s", StringComparison.Ordinal))
        {
            recs.Add(Rec("memory.expo", "Activer le profil EXPO / XMP dans le BIOS", RecommendationCategory.Performance, RecommendationClass.Advanced,
                "La mémoire tourne à sa vitesse de base JEDEC, plus lente que celle annoncée par le fabricant du kit.", [m.Expo, m.KitNote],
                "Activer le profil EXPO (AMD) ou XMP (Intel) dans le BIOS.", "Le BIOS applique la vitesse et les timings validés par le fabricant de la mémoire.",
                "Meilleures performances processeur et jeu (souvent 5 à 15 % dans les jeux limités par le processeur).", GainLikelihood.Likely,
                "Hors spécification du processeur : instabilité possible ; tester ensuite (MemTest86, OCCT).", RiskLevel.Medium, Reversibility.Reversible, true, true,
                manual: "Redémarrer dans le BIOS, activer EXPO/XMP (profil 1), enregistrer. En cas d'instabilité, remettre « Auto ». Vigie ne modifie jamais le BIOS."));
        }
        else if (m.Expo is not null && m.Expo.StartsWith("Actif", StringComparison.Ordinal))
        {
            passed.Add(new PassedCheck("memory.expo", HealthDomain.Memory, "Profil EXPO / XMP", m.Expo));
        }

        if (m.CommitPercent > 90)
        {
            findings.Add(Find("memory.commit", HealthDomain.Memory, "Mémoire engagée presque saturée",
                $"{m.CommitPercent:0} % de la limite d'engagement est utilisée : Windows peut refuser de la mémoire aux applications.", Severity.High, Certainty.Confirmed, "GlobalMemoryStatusEx",
                [$"Engagement : {m.CommitPercent:0} %"], ["Application qui consomme trop de mémoire", "Fichier d'échange trop petit ou désactivé"], 0.9,
                ["Fermer les applications gourmandes", "Laisser Windows gérer la taille du fichier d'échange"]));
        }

        if (m.PagefileBytes == 0 && m.TotalBytes > 0)
        {
            findings.Add(Find("memory.noPagefile", HealthDomain.Memory, "Fichier d'échange désactivé",
                "Sans fichier d'échange, Windows ne peut ni étendre la mémoire engagée ni écrire de vidage mémoire lors d'un plantage.", Severity.Medium, Certainty.Confirmed, "GlobalMemoryStatusEx",
                ["Taille du fichier d'échange : 0"], ["Réglage manuel ou « optimiseur » tiers"], 0.8,
                ["Panneau de configuration > Système > Paramètres avancés > Performances > Mémoire virtuelle : « Gestion automatique »"]));
        }
    }

    // ---------------------------------------------------------------- Storage

    private static void Storage(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs, List<PassedCheck> passed)
    {
        foreach (var v in s.Volumes.Where(v => !v.Removable))
        {
            var sev = v.FreePercent switch
            {
                < 5 => Severity.High,
                < 10 => Severity.Medium,
                < 15 => Severity.Low,
                _ => (Severity?)null,
            };
            if (sev is { } sv)
            {
                findings.Add(Find($"storage.free.{v.Letter}", HealthDomain.Storage, $"Peu d'espace libre sur {v.Letter}:",
                    $"{v.Letter}: n'a plus que {v.FreePercent:0} % d'espace libre ({Units.Bytes(v.FreeBytes)}).", sv, Certainty.Confirmed, "DriveInfo",
                    [$"Libre : {Units.Bytes(v.FreeBytes)} sur {Units.Bytes(v.SizeBytes)}"], ["Jeux et fichiers volumineux", "Fichiers temporaires", "Points de restauration"], 0.95,
                    ["Supprimer ou déplacer des fichiers volumineux", "Désinstaller des jeux inutilisés", "Nettoyer les fichiers temporaires"]));
            }
            else
            {
                passed.Add(new PassedCheck($"storage.free.{v.Letter}", HealthDomain.Storage, $"Espace libre {v.Letter}:", $"{v.FreePercent:0} %"));
            }
        }

        foreach (var c in s.Cleanup.Where(c => c.Bytes >= 200L * 1024 * 1024))
        {
            var admin = c.Target is CleanupTarget.WindowsTemp or CleanupTarget.WindowsUpdateDownloads;
            recs.Add(Rec("cleanup." + c.Target, $"Supprimer {Units.Bytes(c.Bytes)} de fichiers temporaires ({Label(c.Target)})", RecommendationCategory.Maintenance, RecommendationClass.Safe,
                $"{c.Files} fichier(s) de plus de 7 jours occupent {Units.Bytes(c.Bytes)} dans {c.Root}.",
                [$"Dossier : {c.Root}", $"{c.Files} fichier(s), {Units.Bytes(c.Bytes)}", .. c.Largest.Select(l => $"dont {l.Folder} : {Units.Bytes(l.Bytes)}")],
                "Supprimer les fichiers de plus de 7 jours de ce dossier uniquement. Les fichiers en cours d'utilisation sont ignorés.",
                "Ces fichiers sont recréés au besoin par les applications et Windows.", "Espace disque libéré.", GainLikelihood.Certain,
                "Suppression définitive.", RiskLevel.Low, Reversibility.Irreversible, false, admin,
                OperationRequest.Of(TempCleanupOperation.OpId, ("target", c.Target.ToString()), ("minAgeHours", "168"))));
        }

        var system = s.Volumes.FirstOrDefault(v => v.IsSystem);
        if (s.Trim.Found && s.Trim.Enabled == false)
        {
            findings.Add(Find("storage.optimizeDisabled", HealthDomain.Storage, "Optimisation automatique des lecteurs désactivée",
                "La tâche planifiée de Windows qui envoie le TRIM aux SSD et défragmente les disques durs est désactivée.", Severity.Medium, Certainty.Confirmed, "Planificateur de tâches",
                [@"\Microsoft\Windows\Defrag\ScheduledDefrag : désactivée"], ["Logiciel d'optimisation tiers", "Réglage manuel"], 0.9,
                ["Réactiver la tâche (Vigie peut le faire)", "Ou : « Défragmenter et optimiser les lecteurs » > Modifier les paramètres > Exécution planifiée"], "maintenance.optimizeTask"));
            recs.Add(Rec("maintenance.optimizeTask", "Réactiver l'optimisation automatique des lecteurs", RecommendationCategory.Maintenance, RecommendationClass.Safe,
                "La maintenance hebdomadaire de Windows pour les disques est désactivée : les SSD ne reçoivent plus le TRIM périodique.",
                [@"\Microsoft\Windows\Defrag\ScheduledDefrag : désactivée", s.Trim.LastRun is null ? "Jamais exécutée" : $"Dernière exécution : {s.Trim.LastRun.Value.LocalDateTime:d}"],
                "Réactiver la tâche planifiée de Windows (réglage par défaut).",
                "Windows choisit seul : TRIM pour les SSD, défragmentation pour les disques durs, jamais l'inverse.",
                "Performances d'écriture des SSD maintenues dans la durée.", GainLikelihood.Possible, "Aucun : c'est le comportement par défaut de Windows.",
                RiskLevel.None, Reversibility.Reversible, false, true,
                OperationRequest.Of(ScheduledTaskOperation.OpId, ("task", ScheduledTaskOperation.DriveOptimization), ("enabled", "true"))));
        }

        var stale = s.Trim.Found && (s.Trim.LastRun is null || s.At - s.Trim.LastRun > TimeSpan.FromDays(30));
        if (system is { Media: DriveMedia.Ssd } && stale)
        {
            recs.Add(Rec("storage.trim", $"Envoyer le TRIM au SSD système ({system.Letter}:)", RecommendationCategory.Maintenance, RecommendationClass.Safe,
                "Windows n'a pas optimisé les lecteurs depuis plus de 30 jours.", [s.Trim.LastRun is { } lr ? $"Dernière optimisation : {lr.LocalDateTime:d}" : "Jamais exécutée"],
                "Lancer « Optimiser » de Windows sur le SSD : TRIM (ReTrim) uniquement, jamais de défragmentation.", "Le SSD apprend quels blocs sont libres et peut les préparer à l'avance.",
                "Écritures plus régulières sur un SSD très rempli ; souvent imperceptible.", GainLikelihood.Possible, "Aucun.", RiskLevel.None, Reversibility.NoStateChange, false, true,
                OperationRequest.Of(OptimizeVolumeOperation.OpId, ("drive", system.Letter.ToString()))));
        }
        else if (s.Trim.LastRun is { } last)
        {
            passed.Add(new PassedCheck("storage.trim", HealthDomain.Storage, "Optimisation des lecteurs", $"Dernière exécution le {last.LocalDateTime:d}"));
        }

        foreach (var disk in s.Inventory.Components.Where(c => c.Category == ComponentCategory.Storage))
        {
            var health = disk.Value("health");
            if (health is "Avertissement" or "Défaillant")
            {
                findings.Add(Find("storage.health." + disk.Value("number"), HealthDomain.Storage, $"{disk.Name} : état « {health} »",
                    "Windows signale un problème de santé sur ce disque.", health == "Défaillant" ? Severity.Critical : Severity.High, Certainty.Confirmed, "MSFT_PhysicalDisk.HealthStatus",
                    [$"État : {health}"], ["Usure", "Secteurs défectueux", "Erreurs du contrôleur"], 0.9,
                    ["Sauvegarder immédiatement les données importantes", "Consulter les attributs SMART dans l'onglet Stockage (service Vigie)"]));
            }
            else if (health == "Sain")
            {
                passed.Add(new PassedCheck("storage.health." + disk.Value("number"), HealthDomain.Storage, disk.Name, "État Windows : sain"));
            }
        }
    }

    private static string Label(CleanupTarget t) => t switch
    {
        CleanupTarget.UserTemp => "temporaires de l'utilisateur",
        CleanupTarget.WindowsTemp => "temporaires de Windows",
        CleanupTarget.WindowsUpdateDownloads => "téléchargements de Windows Update",
        CleanupTarget.CrashDumps => "rapports de plantage",
        CleanupTarget.ThumbnailCache => "cache des miniatures",
        _ => t.ToString(),
    };

    // ---------------------------------------------------------------- Network

    private static void Network(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs, List<PassedCheck> passed)
    {
        foreach (var n in s.Nics.Where(n => n.Connected && n.Medium == "Ethernet"))
        {
            if (n.LinkMbps is { } link && n.MaxMbps is { } max && link < max)
            {
                var id = "network.link." + new string(n.Name.Where(char.IsLetterOrDigit).ToArray());
                findings.Add(Find(id, HealthDomain.Network, $"Liaison Ethernet à {Speed(link)} pour une carte {Speed(max)}",
                    "La carte réseau s'est connectée en dessous de sa vitesse maximale.", Severity.Info, Certainty.Confirmed, "MSFT_NetAdapter + nom du contrôleur",
                    [$"Débit du lien : {Speed(link)}", $"Maximum du contrôleur : {Speed(max)}"],
                    ["Box ou commutateur limité à cette vitesse", "Câble de catégorie 5 ou abîmé", "Négociation forcée dans le pilote"], 0.6,
                    ["Vérifier la vitesse du port de la box", "Essayer un câble Cat 6"]));
                recs.Add(Rec(id, "Vérifier le câble et le port réseau", RecommendationCategory.Performance, RecommendationClass.NoImprovementExpected,
                    $"Lien à {Speed(link)} au lieu de {Speed(max)}.", [$"Débit du lien : {Speed(link)}"],
                    "Aucun changement logiciel.", "La vitesse du lien est négociée avec l'équipement d'en face.",
                    "Gain seulement si votre accès Internet dépasse le débit du lien ou pour les transferts en réseau local. Aucun effet sur le ping en jeu.", GainLikelihood.Unlikely,
                    "Aucun.", RiskLevel.None, Reversibility.NoStateChange, false, false, manual: "Brancher sur un port multigigabit de la box, avec un câble Cat 6."));
            }
            else if (n.LinkMbps is { } l2)
            {
                passed.Add(new PassedCheck("network.link", HealthDomain.Network, n.Name, $"Lien à {Speed(l2)}"));
            }
        }
    }

    private static string Speed(double mbps) => mbps >= 1000 ? $"{(mbps / 1000).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR"))} Gbit/s" : $"{mbps:0} Mbit/s";

    // ---------------------------------------------------------------- Security

    private static void Security(MachineSnapshot s, List<Finding> findings, List<Recommendation> recs, List<PassedCheck> passed)
    {
        foreach (var c in s.Security)
        {
            switch (c.State)
            {
                case CheckState.Ok:
                    passed.Add(new PassedCheck("security." + c.Id, HealthDomain.Security, c.Label, c.Value));
                    break;
                case CheckState.Bad:
                case CheckState.Warning:
                    var sev = c.State == CheckState.Bad
                        ? c.Id is "defender" or "defender.rtp" or "antivirus" or "uac" || c.Id.StartsWith("firewall.", StringComparison.Ordinal) ? Severity.High : Severity.Medium
                        : Severity.Low;
                    findings.Add(Find("security." + c.Id, HealthDomain.Security, $"{c.Label} : {c.Value}", c.Note ?? c.Label, sev, Certainty.Confirmed, c.Source,
                        [$"{c.Label} : {c.Value}"], [], 0.9, [SecurityFix(c.Id)]));
                    break;
            }
        }

        if (s.Security.FirstOrDefault(c => c.Id == "update.reboot") is { State: CheckState.Warning or CheckState.Bad })
        {
            recs.Add(Rec("security.reboot", "Redémarrer pour terminer les mises à jour", RecommendationCategory.Security, RecommendationClass.Safe,
                "Windows attend un redémarrage pour finir d'installer des mises à jour.", ["Redémarrage en attente signalé par Windows Update"],
                "Redémarrer le PC quand cela vous convient.", "Les fichiers remplacés ne peuvent l'être qu'au démarrage.",
                "Correctifs de sécurité et de stabilité réellement actifs.", GainLikelihood.Certain, "Fermer vos applications avant.", RiskLevel.None,
                Reversibility.NoStateChange, true, false, manual: "Menu Démarrer > Marche/Arrêt > Mettre à jour et redémarrer."));
        }

        if (s.Security.FirstOrDefault(c => c.Id == "restore") is { State: CheckState.Bad or CheckState.Warning })
        {
            recs.Add(Rec("security.systemProtection", "Activer la protection du système", RecommendationCategory.Security, RecommendationClass.Safe,
                "La protection du système est désactivée : aucun point de restauration ne peut être créé.", ["Protection du système : désactivée"],
                "Activer la protection sur le lecteur système (2 à 5 % de son espace).", "Windows garde des instantanés des fichiers système avant les changements importants.",
                "Possibilité de revenir en arrière après un pilote ou une mise à jour problématique.", GainLikelihood.Certain,
                "Occupe un peu d'espace disque.", RiskLevel.None, Reversibility.Reversible, false, true,
                manual: "Rechercher « Créer un point de restauration » > Configurer > Activer la protection du système.", link: "ms-settings:about"));
        }
    }

    private static string SecurityFix(string id) => id switch
    {
        "defender" or "defender.rtp" or "defender.signatures" or "defender.tamper" or "antivirus" => "Ouvrir Sécurité Windows > Protection contre les virus et menaces",
        _ when id.StartsWith("firewall.", StringComparison.Ordinal) => "Ouvrir Sécurité Windows > Pare-feu et protection du réseau",
        "secureboot" => "Activer le démarrage sécurisé dans le BIOS (mode UEFI requis)",
        "tpm" => "Activer le TPM (fTPM AMD / PTT Intel) dans le BIOS",
        "uac" => "Panneau de configuration > Comptes d'utilisateurs > Modifier les paramètres de contrôle du compte",
        "update.last" or "update.reboot" => "Paramètres > Windows Update",
        "restore" => "Créer un point de restauration > Configurer",
        "bitlocker" => "Facultatif : chiffrement de l'appareil ou BitLocker dans Paramètres",
        _ => "Voir Sécurité Windows",
    };

    // ---------------------------------------------------------------- Devices, firmware, uptime

    private static void Devices(MachineSnapshot s, List<Finding> findings)
    {
        foreach (var d in s.ProblemDevices)
        {
            // Code 51 ("waiting for another device") on PCIe ports is routine and resolves itself.
            var benign = d.ErrorCode == 51;
            findings.Add(Find("device." + d.ErrorCode + "." + (d.DeviceId ?? d.Name).GetHashCode(StringComparison.Ordinal).ToString("X8", CultureInfo.InvariantCulture), HealthDomain.Drivers,
                $"{d.Name} : code {d.ErrorCode}", d.Meaning, benign ? Severity.Info : Severity.Medium, Certainty.Confirmed, "Gestionnaire de périphériques (Win32_PnPEntity)",
                [$"Code d'erreur {d.ErrorCode} : {d.Meaning}"], benign ? ["Attente normale d'un autre périphérique"] : ["Pilote manquant ou endommagé", "Périphérique désactivé ou débranché"],
                0.9, benign ? ["Aucune action nécessaire si tout fonctionne"] : ["Gestionnaire de périphériques > propriétés du périphérique", "Installer le pilote depuis le site du fabricant"]));
        }
    }

    private static void Firmware(MachineSnapshot s, List<Recommendation> recs)
    {
        if (s.BiosDate is not { } date || s.At - date < TimeSpan.FromDays(365))
        {
            return;
        }

        var board = s.Inventory.Components.FirstOrDefault(c => c.Category == ComponentCategory.Motherboard);
        recs.Add(Rec("firmware.bios", "Vérifier s'il existe un BIOS plus récent", RecommendationCategory.Stability, RecommendationClass.Advanced,
            $"Le BIOS date du {date.LocalDateTime:d}, il y a plus d'un an.", [$"Carte mère : {board?.Value("manufacturer")} {board?.Value("model")}", $"Version : {board?.Value("biosVersion")}"],
            "Consulter la page support du fabricant de la carte mère et lire les notes de version.",
            "Les mises à jour corrigent la stabilité, la compatibilité mémoire et des failles de sécurité du processeur.",
            "Dépend des notes de version ; parfois aucun.", GainLikelihood.Possible,
            "Une coupure pendant la mise à jour peut rendre la carte inutilisable ; les réglages du BIOS (EXPO, ventilation) sont souvent réinitialisés.",
            RiskLevel.High, Reversibility.PartiallyReversible, true, true,
            manual: "Télécharger le BIOS sur le site officiel du fabricant uniquement et suivre sa procédure. Vigie ne flashe jamais le BIOS."));
    }

    private static void Uptime(MachineSnapshot s, List<Recommendation> recs)
    {
        if (s.Uptime < TimeSpan.FromDays(14))
        {
            return;
        }

        recs.Add(Rec("system.uptime", "Redémarrer le PC", RecommendationCategory.Stability, RecommendationClass.Safe,
            $"Le PC fonctionne sans redémarrage depuis {(int)s.Uptime.TotalDays} jours.", [$"Temps depuis le démarrage : {(int)s.Uptime.TotalDays} j"],
            "Redémarrer (et non arrêter : avec le démarrage rapide, l'arrêt ne remet pas Windows à zéro).",
            "Libère la mémoire retenue par des pilotes ou applications, applique les mises à jour en attente.",
            "Système plus réactif si des fuites mémoire se sont accumulées.", GainLikelihood.Possible, "Fermer vos applications avant.", RiskLevel.None,
            Reversibility.NoStateChange, true, false, manual: "Menu Démarrer > Marche/Arrêt > Redémarrer."));
    }

    // ---------------------------------------------------------------- What not to do

    private static void Myths(MachineSnapshot s, List<Recommendation> recs)
    {
        Recommendation Myth(string id, string title, RecommendationClass cls, string why, string link = "") =>
            Rec("myth." + id, title, RecommendationCategory.Performance, cls, why, [], "Ne rien changer.", why, "Aucun", GainLikelihood.Unlikely, "—", RiskLevel.None,
                Reversibility.NoStateChange, false, false, link: link.Length > 0 ? link : null);

        recs.Add(Myth("ramCleaner", "« Libérer la RAM » avec un nettoyeur", RecommendationClass.NoImprovementExpected,
            "Windows utilise la mémoire libre comme cache. La vider force à relire depuis le disque : c'est plus lent, pas plus rapide."));
        if (s.Volumes.Any(v => v.Media == DriveMedia.Ssd))
        {
            recs.Add(Myth("ssdDefrag", "Défragmenter un SSD", RecommendationClass.NotRecommended,
                "Un SSD n'a pas de tête de lecture : la défragmentation n'accélère rien et use les cellules. Windows envoie le TRIM à la place."));
        }

        recs.Add(Myth("registryCleaner", "Nettoyer le registre", RecommendationClass.NotRecommended,
            "Microsoft ne prend pas en charge les nettoyeurs de registre : aucun gain mesurable, et une suppression erronée peut casser Windows ou une application.",
            "https://support.microsoft.com/help/2563254"));
        if (s.Security.FirstOrDefault(c => c.Id == "hvci") is { State: CheckState.Ok })
        {
            recs.Add(Myth("hvciOff", "Désactiver l'intégrité de la mémoire pour gagner des FPS", RecommendationClass.NotRecommended,
                "Le gain se limite à quelques pour cent dans certains jeux, au prix d'une protection importante contre les pilotes malveillants. Vigie ne la désactive pas."));
        }

        recs.Add(Myth("securityOff", "Désactiver l'antivirus, le pare-feu ou Windows Update pour la performance", RecommendationClass.NotRecommended,
            "Gain négligeable sur un PC récent, risque élevé. Vigie ne touche jamais à ces protections."));
        recs.Add(Myth("tcpTweaks", "Réglages TCP « gaming » (Nagle, autotuning)", RecommendationClass.NoImprovementExpected,
            "Les jeux en ligne utilisent UDP ou désactivent déjà Nagle ; l'autotuning de Windows est adapté aux connexions modernes. Pas d'effet mesurable sur le ping."));
    }

    // ---------------------------------------------------------------- Scores

    /// <summary>Each domain starts at 100 and loses points per finding; see docs/SCORES.md. A domain without data is "not evaluated", never 100.</summary>
    public static IReadOnlyList<HealthScore> Scores(MachineSnapshot s, IReadOnlyList<Finding> findings)
    {
        var evaluated = new HashSet<HealthDomain> { HealthDomain.System, HealthDomain.Drivers };
        if (s.Inventory.Components.Any(c => c.Category == ComponentCategory.Cpu))
        {
            evaluated.Add(HealthDomain.Cpu);
        }

        if (s.Inventory.Components.Any(c => c.Category == ComponentCategory.Gpu))
        {
            evaluated.Add(HealthDomain.Gpu);
        }

        if (s.Memory.TotalBytes > 0)
        {
            evaluated.Add(HealthDomain.Memory);
        }

        if (s.Volumes.Count > 0)
        {
            evaluated.Add(HealthDomain.Storage);
        }

        if (s.Nics.Count > 0)
        {
            evaluated.Add(HealthDomain.Network);
        }

        if (s.Security.Count > 0)
        {
            evaluated.Add(HealthDomain.Security);
        }

        // Thermal needs the service's sensors; GPU temperatures alone are not enough to score it.
        return Enum.GetValues<HealthDomain>().Select(d =>
        {
            if (!evaluated.Contains(d))
            {
                return new HealthScore(d, null, []);
            }

            var penalties = new List<string>();
            var total = 0.0;
            foreach (var f in findings.Where(f => f.Domain == d))
            {
                var p = Penalty(f);
                if (p > 0)
                {
                    total += p;
                    penalties.Add($"−{p:0} : {f.Title}");
                }
            }

            return new HealthScore(d, Math.Max(0, (int)Math.Round(100 - total)), penalties);
        }).ToList();
    }

    public static double Penalty(Finding f)
    {
        var basePoints = f.Severity switch
        {
            Severity.Critical => 40,
            Severity.High => 20,
            Severity.Medium => 10,
            Severity.Low => 4,
            _ => 0,
        };
        // An unproven hypothesis weighs half; repeated events weigh a little more, capped.
        var certainty = f.Certainty == Certainty.Hypothesis ? 0.5 : 1.0;
        var repeat = Math.Min(2.0, 1.0 + (Math.Max(1, f.Occurrences) - 1) * 0.1);
        return basePoints * certainty * repeat;
    }

    /// <summary>Overall score: mean of evaluated domains, pulled down by the worst one so a single serious problem is never hidden.</summary>
    public static int? Overall(IReadOnlyList<HealthScore> scores)
    {
        var values = scores.Where(s => s.Score is not null).Select(s => s.Score!.Value).ToList();
        if (values.Count == 0)
        {
            return null;
        }

        return (int)Math.Round(0.7 * values.Average() + 0.3 * values.Min());
    }
}
