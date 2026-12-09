using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.RegularExpressions;
using Vigie.Core.Model;

namespace Vigie.Collectors.Machine;

public sealed record EventRecordInfo(string Log, string Provider, int Id, DateTimeOffset At, string Message, IReadOnlyDictionary<string, string> Data);

public sealed record EventScan(IReadOnlyList<Finding> Findings, IReadOnlyList<EventRecordInfo> Crashes, IReadOnlyList<string> Errors, int DaysScanned)
{
    public IReadOnlyList<BootTime> BootTimes { get; init; } = [];
}

public sealed record BootTime(DateTimeOffset At, double Seconds);

/// <summary>Reads the System and Application logs (readable without admin) and turns recurring errors into findings with evidence.</summary>
public sealed partial class EventDiagnostics
{
    public static readonly IReadOnlyDictionary<uint, (string Name, string Meaning, string[] Causes)> BugChecks = new Dictionary<uint, (string, string, string[])>
    {
        [0x0A] = ("IRQL_NOT_LESS_OR_EQUAL", "Un pilote a accédé à une mémoire invalide à un niveau d'interruption élevé.", ["Pilote défectueux", "Mémoire instable (profil EXPO/OC)"]),
        [0x1A] = ("MEMORY_MANAGEMENT", "Corruption détectée par le gestionnaire de mémoire.", ["Mémoire instable ou défectueuse", "Pilote défectueux"]),
        [0x1E] = ("KMODE_EXCEPTION_NOT_HANDLED", "Exception non gérée dans le noyau.", ["Pilote défectueux", "Instabilité matérielle"]),
        [0x3B] = ("SYSTEM_SERVICE_EXCEPTION", "Exception pendant un appel système.", ["Pilote défectueux (souvent graphique ou antivirus)"]),
        [0x50] = ("PAGE_FAULT_IN_NONPAGED_AREA", "Accès à une page mémoire inexistante.", ["Mémoire instable", "Pilote défectueux", "Disque/pagefile"]),
        [0x7A] = ("KERNEL_DATA_INPAGE_ERROR", "Lecture d'une page du noyau depuis le disque impossible.", ["Disque ou câble défaillant", "Contrôleur de stockage"]),
        [0x7E] = ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "Un thread système a levé une exception non gérée.", ["Pilote défectueux"]),
        [0x7F] = ("UNEXPECTED_KERNEL_MODE_TRAP", "Interruption matérielle inattendue.", ["Instabilité matérielle (OC, tension)", "Pilote"]),
        [0x9F] = ("DRIVER_POWER_STATE_FAILURE", "Un pilote n'a pas géré un changement d'état d'alimentation.", ["Pilote (veille / reprise)"]),
        [0xBE] = ("ATTEMPTED_WRITE_TO_READONLY_MEMORY", "Écriture dans une mémoire en lecture seule.", ["Pilote défectueux"]),
        [0xC2] = ("BAD_POOL_CALLER", "Requête mémoire noyau invalide.", ["Pilote défectueux"]),
        [0xD1] = ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "Un pilote a accédé à une adresse invalide.", ["Pilote défectueux (réseau, audio, USB fréquents)"]),
        [0xEF] = ("CRITICAL_PROCESS_DIED", "Un processus système critique s'est arrêté.", ["Fichiers système corrompus", "Disque", "Logiciel de sécurité"]),
        [0xF4] = ("CRITICAL_OBJECT_TERMINATION", "Un processus critique s'est arrêté.", ["Disque ou contrôleur de stockage"]),
        [0x101] = ("CLOCK_WATCHDOG_TIMEOUT", "Un cœur du processeur ne répond plus.", ["Instabilité CPU (PBO, Curve Optimizer, tension)", "BIOS"]),
        [0x116] = ("VIDEO_TDR_FAILURE", "Le pilote graphique n'a pas récupéré après un blocage.", ["Pilote graphique", "Instabilité GPU (OC, température, alimentation)"]),
        [0x124] = ("WHEA_UNCORRECTABLE_ERROR", "Erreur matérielle non corrigible signalée par le processeur.", ["Instabilité CPU/RAM (OC, EXPO, Curve Optimizer)", "Température", "Alimentation"]),
        [0x133] = ("DPC_WATCHDOG_VIOLATION", "Un traitement différé a dépassé son délai.", ["Pilote (stockage, réseau)", "Firmware SSD"]),
        [0x139] = ("KERNEL_SECURITY_CHECK_FAILURE", "Corruption d'une structure du noyau.", ["Pilote défectueux", "Mémoire instable"]),
        [0x141] = ("VIDEO_ENGINE_TIMEOUT_DETECTED", "Moteur vidéo bloqué.", ["Pilote graphique", "GPU"]),
        [0x154] = ("UNEXPECTED_STORE_EXCEPTION", "Erreur du magasin de pages compressées.", ["Disque", "Mémoire", "Pilote de stockage"]),
    };

    public EventScan Scan(int days = 30, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var findings = new List<Finding>();
        var crashes = new List<EventRecordInfo>();
        var ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        string Since() => $"TimeCreated[timediff(@SystemTime) <= {ms}]";

        // Blue screens
        var bugchecks = Read("System", $"*[System[Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting' or @Name='BugCheck'] and (EventID=1001) and {Since()}]]", errors, ct);
        crashes.AddRange(bugchecks);
        foreach (var group in bugchecks.GroupBy(e => ParseBugCheck(e.Message)))
        {
            var code = group.Key;
            var known = code is { } c && BugChecks.TryGetValue(c, out var k) ? k : default;
            var title = code is null ? "Écran bleu (code illisible)" : $"Écran bleu 0x{code:X8}{(known.Name is null ? string.Empty : " " + known.Name)}";
            findings.Add(new Finding($"bsod.{code:X}", HealthDomain.System, title,
                known.Meaning ?? "Windows s'est arrêté sur une erreur critique.",
                group.Count() >= 3 ? Severity.Critical : Severity.High, Certainty.Confirmed, "Journal Système (BugCheck 1001)",
                [.. group.Take(5).Select(e => $"{e.At:g} — {Short(e.Message)}")],
                known.Causes ?? ["Inconnue : analyser le fichier minidump"],
                0.95,
                ["Analyser le minidump (C:\\Windows\\Minidump) pour identifier le module en cause",
                 "Revenir aux réglages BIOS par défaut si un overclocking ou un profil mémoire a été modifié récemment",
                 "Mettre à jour le pilote incriminé depuis la source officielle"],
                "Les réglages BIOS par défaut peuvent réduire légèrement les performances.",
                LastSeen: group.Max(e => e.At), Occurrences: group.Count()));
        }

        // Unexpected shutdowns without a recorded blue screen
        var kp41 = Read("System", $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41) and {Since()}]]", errors, ct);
        var silent = kp41.Where(e => !e.Data.TryGetValue("BugcheckCode", out var b) || b == "0").ToList();
        if (silent.Count > 0)
        {
            findings.Add(new Finding("power.unexpected", HealthDomain.System, "Arrêts brutaux sans écran bleu",
                "Windows a redémarré sans arrêt propre ni code d'erreur : coupure de courant, bouton maintenu, gel complet ou alimentation instable.",
                silent.Count >= 3 ? Severity.High : Severity.Medium, Certainty.Warning, "Journal Système (Kernel-Power 41)",
                [.. silent.Take(5).Select(e => $"{e.At:g}")],
                ["Arrêt forcé par l'utilisateur", "Coupure secteur", "Alimentation (PSU) défaillante ou sous-dimensionnée", "Gel matériel (OC, températures)"],
                0.6,
                ["Vérifier si ces arrêts correspondent à des arrêts forcés volontaires",
                 "Surveiller températures et consommation sous charge (module Refroidissement)",
                 "Tester avec les réglages BIOS par défaut"],
                LastSeen: silent.Max(e => e.At), Occurrences: silent.Count));
        }

        // Hardware errors (WHEA)
        var whea = Read("System", $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and {Since()}]]", errors, ct);
        foreach (var g in whea.GroupBy(e => e.Id))
        {
            var (label, sev, causes) = g.Key switch
            {
                18 or 1 => ("Erreur matérielle fatale du processeur (machine check)", Severity.Critical, new[] { "Instabilité CPU (PBO, Curve Optimizer, tension)", "Température", "Mémoire" }),
                19 => ("Erreurs matérielles corrigées du processeur", Severity.Medium, new[] { "Réglages CPU/mémoire en limite de stabilité" }),
                17 or 20 => ("Erreurs PCI Express corrigées", Severity.Medium, new[] { "Lien PCIe instable (carte, riser, slot)", "Gestion d'énergie ASPM", "BIOS" }),
                47 => ("Erreurs mémoire corrigées", Severity.Medium, new[] { "Profil mémoire (EXPO) en limite", "Barrette défaillante" }),
                46 => ("Erreur matérielle non corrigée", Severity.High, new[] { "Défaillance matérielle" }),
                _ => ($"Événement matériel WHEA {g.Key}", Severity.Low, new[] { "Voir le détail de l'événement" }),
            };
            findings.Add(new Finding($"whea.{g.Key}", HealthDomain.Cpu, label, "Le matériel a signalé une erreur via WHEA (Windows Hardware Error Architecture).",
                sev, Certainty.Confirmed, $"Journal Système (WHEA-Logger {g.Key})",
                [.. g.Take(5).Select(e => $"{e.At:g} — {Short(e.Message)}")], causes, 0.9,
                ["Identifier le composant cité dans l'événement", "Revenir aux réglages BIOS par défaut pour tester", "Mettre à jour le BIOS"],
                LastSeen: g.Max(e => e.At), Occurrences: g.Count()));
        }

        // Storage errors
        var disk = Read("System", $"*[System[Provider[@Name='disk' or @Name='Ntfs' or @Name='stornvme' or @Name='storahci' or @Name='volmgr'] and (EventID=7 or EventID=11 or EventID=51 or EventID=55 or EventID=98 or EventID=129 or EventID=153 or EventID=157 or EventID=161) and (Level=1 or Level=2 or Level=3) and {Since()}]]", errors, ct);
        foreach (var g in disk.GroupBy(e => (e.Provider, e.Id)))
        {
            var (label, causes) = (g.Key.Provider, g.Key.Id) switch
            {
                ("disk", 7) => ("Secteurs défectueux signalés", new[] { "Usure ou défaillance du disque" }),
                ("disk", 11) or ("stornvme", 11) => ("Erreurs de contrôleur de disque", new[] { "Câble, port ou contrôleur", "Firmware du SSD" }),
                ("disk", 51) => ("Erreur de pagination sur disque", new[] { "Disque", "Câble / boîtier USB" }),
                ("disk", 153) or ("stornvme", 129) or ("storahci", 129) => ("Opérations disque réessayées / réinitialisations", new[] { "Disque ou contrôleur qui ne répond pas à temps", "Gestion d'énergie", "Boîtier USB" }),
                ("disk", 157) => ("Disque retiré à chaud", new[] { "Débranchement d'un support externe", "Connexion USB instable" }),
                ("Ntfs", 55) or ("Ntfs", 98) => ("Corruption du système de fichiers", new[] { "Arrêt brutal", "Disque défaillant" }),
                ("volmgr", 161) => ("Fichier de vidage (dump) non créé", new[] { "Fichier d'échange absent ou trop petit" }),
                _ => ($"{g.Key.Provider} {g.Key.Id}", new[] { "Voir l'événement" }),
            };
            var serious = g.Key.Id is 7 or 51 or 55 or 98;
            findings.Add(new Finding($"storage.{g.Key.Provider}.{g.Key.Id}", HealthDomain.Storage, label,
                "Windows a journalisé des erreurs d'accès au stockage.", serious ? Severity.High : Severity.Low,
                serious ? Certainty.Confirmed : Certainty.Warning, $"Journal Système ({g.Key.Provider} {g.Key.Id})",
                [.. g.Take(5).Select(e => $"{e.At:g} — {Short(e.Message)}")], causes, serious ? 0.85 : 0.5,
                ["Consulter l'état SMART du disque concerné (module Stockage)", "Sauvegarder les données importantes", "Vérifier le volume (CHKDSK en lecture seule)"],
                LastSeen: g.Max(e => e.At), Occurrences: g.Count()));
        }

        // Graphics driver resets
        var tdr = Read("System", $"*[System[Provider[@Name='Display' or @Name='nvlddmkm' or @Name='amdkmdag'] and (Level=1 or Level=2 or Level=3) and {Since()}]]", errors, ct);
        if (tdr.Count > 0)
        {
            findings.Add(new Finding("gpu.driver.reset", HealthDomain.Gpu, "Réinitialisations / erreurs du pilote graphique",
                "Le pilote graphique a cessé de répondre ou signalé une erreur (TDR).", tdr.Count >= 5 ? Severity.High : Severity.Medium, Certainty.Confirmed,
                "Journal Système (Display / nvlddmkm)", [.. tdr.Take(5).Select(e => $"{e.At:g} — {e.Provider} {e.Id}")],
                ["Pilote graphique", "Overclocking GPU", "Température ou alimentation du GPU", "Application précise"], 0.75,
                ["Réinstaller le pilote depuis le site officiel du fabricant", "Retirer tout overclocking GPU", "Surveiller la température GPU en jeu"],
                LastSeen: tdr.Max(e => e.At), Occurrences: tdr.Count));
        }

        // Services that fail
        var scm = Read("System", $"*[System[Provider[@Name='Service Control Manager'] and (EventID=7000 or EventID=7009 or EventID=7011 or EventID=7023 or EventID=7024 or EventID=7031 or EventID=7034) and {Since()}]]", errors, ct);
        foreach (var g in scm.GroupBy(e => e.Data.GetValueOrDefault("param1") ?? "?").Where(g => g.Count() >= 3).OrderByDescending(g => g.Count()).Take(8))
        {
            findings.Add(new Finding($"service.fail.{g.Key}", HealthDomain.System, $"Le service « {g.Key} » échoue régulièrement",
                "Un service Windows ou tiers s'arrête ou ne démarre pas.", Severity.Low, Certainty.Confirmed, "Journal Système (Service Control Manager)",
                [$"{g.Count()} échecs en {days} jours, dernier le {g.Max(e => e.At):g}", Short(g.First().Message)],
                ["Logiciel désinstallé incomplètement", "Dépendance manquante", "Service tiers défectueux"], 0.7,
                ["Vérifier à quel logiciel appartient ce service", "Réparer ou réinstaller ce logiciel"],
                LastSeen: g.Max(e => e.At), Occurrences: g.Count()));
        }

        // Application crashes
        var apps = Read("Application", $"*[System[Provider[@Name='Application Error' or @Name='Application Hang'] and (EventID=1000 or EventID=1002) and {Since()}]]", errors, ct);
        // Vigie's own programs are left out: their errors are in Vigie's log, they say nothing about the PC.
        foreach (var g in apps.GroupBy(e => e.Data.GetValueOrDefault("param1") ?? e.Data.GetValueOrDefault("AppName") ?? "?")
            .Where(g => g.Count() >= 3 && !g.Key.StartsWith("Vigie", StringComparison.OrdinalIgnoreCase)).OrderByDescending(g => g.Count()).Take(8))
        {
            var module = g.Select(e => e.Data.GetValueOrDefault("param4")).Where(m => m is not null).GroupBy(m => m).OrderByDescending(x => x.Count()).FirstOrDefault()?.Key;
            findings.Add(new Finding($"app.crash.{g.Key}", HealthDomain.System, $"« {g.Key} » plante ou se fige régulièrement",
                "Une application s'est arrêtée de façon inattendue plusieurs fois.", Severity.Low, Certainty.Confirmed, "Journal Application (1000/1002)",
                [$"{g.Count()} incidents en {days} jours", module is null ? "Module fautif non indiqué" : $"Module fautif le plus fréquent : {module}"],
                ["Bug de l'application", "Module tiers injecté (overlay, antivirus)", "Instabilité système si plusieurs applications sont touchées"], 0.6,
                ["Mettre à jour l'application", "Désactiver les overlays tiers pour tester"],
                LastSeen: g.Max(e => e.At), Occurrences: g.Count()));
        }

        return new EventScan(findings, crashes, errors, days) { BootTimes = BootTimes(days, errors, ct) };
    }

    /// <summary>Boot durations (event 100). The Diagnostics-Performance log is readable only with administrator or system rights.</summary>
    public static List<BootTime> BootTimes(int days, List<string> errors, CancellationToken ct = default)
    {
        var ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        var boots = new List<BootTime>();
        var errorsBefore = errors.Count;
        foreach (var e in Read("Microsoft-Windows-Diagnostics-Performance/Operational", $"*[System[(EventID=100) and TimeCreated[timediff(@SystemTime) <= {ms}]]]", errors, ct))
        {
            if (e.Data.TryGetValue("BootTime", out var b) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var msBoot))
            {
                boots.Add(new BootTime(e.At, msBoot / 1000.0));
            }
        }

        // Log read but empty: say why instead of showing nothing (Windows writes event 100 through its diagnostic service).
        if (boots.Count == 0 && errors.Count == errorsBefore)
        {
            errors.Add(EmptyBootLogMessage(days, DiagnosticServiceStart()));
        }

        return boots;
    }

    internal static string EmptyBootLogMessage(int days, int? dpsStart) =>
        $"aucun démarrage mesuré sur {days} jours dans le journal Diagnostics-Performance"
        + (dpsStart == 4
            ? " : le Service de stratégie de diagnostic (DPS), qui écrit ces mesures, est désactivé sur ce PC."
            : ".");

    /// <summary>Start type of the Diagnostic Policy Service (4 = disabled), or null when unreadable.</summary>
    private static int? DiagnosticServiceStart()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\DPS");
            return key?.GetValue("Start") is int start ? start : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal static uint? ParseBugCheck(string message)
    {
        var m = HexCode().Match(message);
        return m.Success && uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static string Short(string s)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length > 220 ? s[..220] + "…" : s;
    }

    private static List<EventRecordInfo> Read(string log, string xpath, List<string> errors, CancellationToken ct, int max = 500)
    {
        var list = new List<EventRecordInfo>();
        try
        {
            var query = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (var i = 0; i < max && !ct.IsCancellationRequested; i++)
            {
                using var e = reader.ReadEvent();
                if (e is null)
                {
                    break;
                }

                string message;
                try
                {
                    message = e.FormatDescription() ?? string.Empty;
                }
                catch (EventLogException)
                {
                    message = string.Empty;
                }

                list.Add(new EventRecordInfo(log, e.ProviderName ?? "?", e.Id, e.TimeCreated is { } t ? new DateTimeOffset(t) : DateTimeOffset.MinValue, message, DataOf(e)));
            }
        }
        catch (EventLogNotFoundException)
        {
            // Log absent on this edition: nothing to report.
        }
        catch (UnauthorizedAccessException)
        {
            errors.Add($"Journal « {log} » : accès refusé (droits administrateur requis).");
        }
        catch (EventLogException ex)
        {
            errors.Add($"Journal « {log} » : {ex.Message}");
        }

        return list;
    }

    private static Dictionary<string, string> DataOf(EventRecord e)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var xml = System.Xml.Linq.XDocument.Parse(e.ToXml());
            var ns = xml.Root!.Name.Namespace;
            var i = 1;
            foreach (var x in xml.Descendants(ns + "Data"))
            {
                var name = x.Attribute("Name")?.Value ?? $"param{i}";
                d[name] = x.Value;
                i++;
            }
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or EventLogException)
        {
            // Data unreadable: keep the message only.
        }

        return d;
    }

    [GeneratedRegex(@"0x([0-9a-fA-F]{8})")]
    private static partial Regex HexCode();
}
