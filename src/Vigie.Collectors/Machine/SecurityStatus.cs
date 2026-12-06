using System.Runtime.InteropServices;
using Microsoft.Win32;
using Vigie.Core.Model;

namespace Vigie.Collectors.Machine;

public enum CheckState
{
    Ok,
    Warning,
    Bad,
    Info,
    Unknown,
}

public sealed record SecurityCheck(string Id, string Label, CheckState State, string Value, string Source, string? Note = null);

/// <summary>Security posture readable as a standard user. It reports, it never changes a protection.</summary>
public static partial class SecurityStatus
{
    public static IReadOnlyList<SecurityCheck> Read()
    {
        var list = new List<SecurityCheck>();
        Try(list, "antivirus", "Antivirus", Antivirus);
        Try(list, "defender", "Microsoft Defender", Defender);
        Try(list, "firewall", "Pare-feu Windows", Firewall);
        Try(list, "secureboot", "Démarrage sécurisé (Secure Boot)", SecureBoot);
        Try(list, "tpm", "Puce TPM", Tpm);
        Try(list, "vbs", "Sécurité basée sur la virtualisation", Vbs);
        Try(list, "uac", "Contrôle de compte d'utilisateur (UAC)", Uac);
        Try(list, "bitlocker", "Chiffrement BitLocker (C:)", BitLocker);
        Try(list, "update", "Windows Update", WindowsUpdate);
        Try(list, "restore", "Protection du système", SystemRestore);
        return list;
    }

    private static void Try(List<SecurityCheck> sink, string id, string label, Func<IEnumerable<SecurityCheck>> read)
    {
        try
        {
            sink.AddRange(read());
        }
        catch (Exception ex)
        {
            sink.Add(new SecurityCheck(id, label, CheckState.Unknown, "Lecture impossible", "—", ex.Message));
        }
    }

    private static IEnumerable<SecurityCheck> Antivirus()
    {
        var rows = Wmi.Rows(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct");
        if (rows.Count == 0)
        {
            yield return new SecurityCheck("antivirus", "Antivirus", CheckState.Unknown, "Centre de sécurité muet", "SecurityCenter2");
            yield break;
        }

        foreach (var r in rows)
        {
            // productState bits 12-13: 0x1000 = enabled; bits 4-7: 0x10 = signatures out of date.
            var state = r.Long("productState") ?? 0;
            var on = (state & 0x1000) != 0;
            var stale = (state & 0x10) != 0;
            yield return new SecurityCheck("antivirus." + r.Str("displayName"), "Antivirus : " + r.Str("displayName"),
                !on ? CheckState.Bad : stale ? CheckState.Warning : CheckState.Ok,
                !on ? "Désactivé" : stale ? "Actif, signatures périmées" : "Actif, à jour", "Centre de sécurité Windows (SecurityCenter2)");
        }
    }

    private static IEnumerable<SecurityCheck> Defender()
    {
        var r = Wmi.Query(@"root\Microsoft\Windows\Defender", "SELECT AMServiceEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge, IsTamperProtected, QuickScanAge, AMRunningMode FROM MSFT_MpComputerStatus");
        var o = r.Rows.FirstOrDefault();
        if (o is null)
        {
            yield return new SecurityCheck("defender", "Microsoft Defender", CheckState.Unknown, r.Error ?? "Non disponible", "MSFT_MpComputerStatus");
            yield break;
        }

        var mode = o.Str("AMRunningMode");
        var rtp = o.Bool("RealTimeProtectionEnabled") == true;
        var age = o.Long("AntivirusSignatureAge") ?? -1;
        yield return new SecurityCheck("defender.rtp", "Defender : protection en temps réel",
            rtp ? CheckState.Ok : mode is "Passive Mode" or "Passive" ? CheckState.Info : CheckState.Bad,
            rtp ? "Active" : mode is "Passive Mode" or "Passive" ? "Mode passif (autre antivirus actif)" : "Désactivée", "MSFT_MpComputerStatus");
        if (age >= 0)
        {
            yield return new SecurityCheck("defender.signatures", "Defender : définitions", age <= 3 ? CheckState.Ok : age <= 7 ? CheckState.Warning : CheckState.Bad,
                age == 0 ? "À jour (aujourd'hui)" : $"Âge : {age} jour(s)", "MSFT_MpComputerStatus");
        }

        if (o.Bool("IsTamperProtected") is { } tp)
        {
            yield return new SecurityCheck("defender.tamper", "Defender : protection contre les falsifications", tp ? CheckState.Ok : CheckState.Warning, tp ? "Active" : "Inactive", "MSFT_MpComputerStatus");
        }
    }

    private static IEnumerable<SecurityCheck> Firewall()
    {
        const string root = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
        foreach (var (key, label) in new[] { ("DomainProfile", "domaine"), ("StandardProfile", "privé"), ("PublicProfile", "public") })
        {
            using var k = Registry.LocalMachine.OpenSubKey(root + key);
            var v = k?.GetValue("EnableFirewall");
            yield return new SecurityCheck("firewall." + key, $"Pare-feu, profil {label}",
                v is int i ? i == 1 ? CheckState.Ok : CheckState.Bad : CheckState.Unknown,
                v is int j ? j == 1 ? "Actif" : "Désactivé" : "Inconnu", "Registre FirewallPolicy",
                v is null ? "Valeur absente : un pare-feu tiers peut gérer ce profil." : null);
        }
    }

    private static IEnumerable<SecurityCheck> SecureBoot()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
        var v = k?.GetValue("UEFISecureBootEnabled");
        yield return new SecurityCheck("secureboot", "Démarrage sécurisé (Secure Boot)",
            v is int i ? i == 1 ? CheckState.Ok : CheckState.Warning : CheckState.Unknown,
            v is int j ? j == 1 ? "Actif" : "Inactif" : "Non pris en charge ou BIOS hérité", "Registre SecureBoot\\State",
            "Certains anti-cheat (Valorant, Battlefield 6...) exigent Secure Boot actif.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TpmDeviceInfo
    {
        public uint StructVersion;
        public uint TpmVersion;
        public uint TpmInterfaceType;
        public uint TpmImpRevision;
    }

    [LibraryImport("tbs.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint Tbsi_GetDeviceInfo(uint size, ref TpmDeviceInfo info);

    private static IEnumerable<SecurityCheck> Tpm()
    {
        var info = new TpmDeviceInfo { StructVersion = 1 };
        var r = Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<TpmDeviceInfo>(), ref info);
        yield return r == 0
            ? new SecurityCheck("tpm", "Puce TPM", info.TpmVersion == 2 ? CheckState.Ok : CheckState.Warning, info.TpmVersion == 2 ? "TPM 2.0 présent" : "TPM 1.2 présent", "API TBS (tbs.dll)",
                "Sur Ryzen, le TPM est généralement le fTPM intégré au processeur (réglage BIOS).")
            : new SecurityCheck("tpm", "Puce TPM", CheckState.Bad, "Aucun TPM détecté", "API TBS (tbs.dll)", $"Code 0x{r:X}");
    }

    private static IEnumerable<SecurityCheck> Vbs()
    {
        var o = Wmi.Rows(@"root\Microsoft\Windows\DeviceGuard", "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard").FirstOrDefault();
        if (o is null)
        {
            yield return new SecurityCheck("vbs", "Sécurité basée sur la virtualisation", CheckState.Unknown, "Non lisible", "Win32_DeviceGuard");
            yield break;
        }

        var status = o.Long("VirtualizationBasedSecurityStatus");
        var running = o.Raw("SecurityServicesRunning") is uint[] a ? a : [];
        yield return new SecurityCheck("vbs", "Sécurité basée sur la virtualisation (VBS)", status == 2 ? CheckState.Ok : CheckState.Info,
            status switch { 2 => "En cours d'exécution", 1 => "Activée, non démarrée", _ => "Désactivée" }, "Win32_DeviceGuard");
        yield return new SecurityCheck("hvci", "Intégrité de la mémoire (HVCI)", running.Contains(2u) ? CheckState.Ok : CheckState.Info,
            running.Contains(2u) ? "Active" : "Inactive", "Win32_DeviceGuard",
            "Protection noyau. Son coût en jeu est faible sur les CPU récents ; Vigie ne recommande jamais de la désactiver.");
    }

    private static IEnumerable<SecurityCheck> Uac()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
        var lua = k?.GetValue("EnableLUA") as int?;
        var prompt = k?.GetValue("ConsentPromptBehaviorAdmin") as int?;
        var state = lua == 0 ? CheckState.Bad : prompt == 0 ? CheckState.Warning : CheckState.Ok;
        yield return new SecurityCheck("uac", "Contrôle de compte d'utilisateur (UAC)", state,
            lua == 0 ? "Désactivé" : prompt == 0 ? "Élévation sans confirmation" : "Actif", "Registre Policies\\System");
    }

    private static IEnumerable<SecurityCheck> BitLocker()
    {
        // System.Volume.BitLockerProtection: 1 = on, 2 = off, 3 = encrypting, 4 = decrypting, 5 = suspended, 6 = on (locked), 0/absent = not encryptable.
        int? v = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is not null)
            {
                dynamic shell = Activator.CreateInstance(shellType)!;
                var item = shell.NameSpace("C:\\")?.Self;
                if (item is not null)
                {
                    var p = item.ExtendedProperty("System.Volume.BitLockerProtection");
                    v = p is null ? null : Convert.ToInt32(p);
                }

                Marshal.FinalReleaseComObject(shell);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            v = null;
        }

        var (state, text) = v switch
        {
            1 or 6 => (CheckState.Ok, "Actif"),
            3 => (CheckState.Info, "Chiffrement en cours"),
            4 => (CheckState.Info, "Déchiffrement en cours"),
            5 => (CheckState.Warning, "Suspendu"),
            2 => (CheckState.Info, "Désactivé"),
            _ => (CheckState.Unknown, "Non disponible"),
        };
        yield return new SecurityCheck("bitlocker", "Chiffrement BitLocker (C:)", state, text, "Propriété Shell System.Volume.BitLockerProtection",
            "Désactivé n'est pas une faille sur un PC fixe à domicile ; c'est un choix. Sauvegardez la clé de récupération si vous l'activez.");
    }

    private static IEnumerable<SecurityCheck> WindowsUpdate()
    {
        DateTimeOffset? last = null;
        int pendingReboot;
        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
        {
            pendingReboot = k is null ? 0 : 1;
        }

        try
        {
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (t is not null)
            {
                dynamic session = Activator.CreateInstance(t)!;
                dynamic searcher = session.CreateUpdateSearcher();
                int count = searcher.GetTotalHistoryCount();
                if (count > 0)
                {
                    dynamic history = searcher.QueryHistory(0, Math.Min(count, 50));
                    foreach (var h in history)
                    {
                        // ResultCode 2 = succeeded, Operation 1 = installation.
                        if ((int)h.ResultCode == 2 && (int)h.Operation == 1)
                        {
                            DateTime d = h.Date;
                            var at = new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc));
                            if (last is null || at > last)
                            {
                                last = at;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            last = null;
        }

        var days = last is null ? (double?)null : (DateTimeOffset.UtcNow - last.Value).TotalDays;
        yield return new SecurityCheck("update.last", "Dernière mise à jour installée",
            days is null ? CheckState.Unknown : days <= 35 ? CheckState.Ok : days <= 60 ? CheckState.Warning : CheckState.Bad,
            last is null ? "Historique illisible" : $"{last.Value.ToLocalTime():d} (il y a {(int)days!} j)", "Agent Windows Update (historique)");
        yield return new SecurityCheck("update.reboot", "Redémarrage en attente pour une mise à jour",
            pendingReboot == 1 ? CheckState.Warning : CheckState.Ok, pendingReboot == 1 ? "Oui" : "Non", "Registre WindowsUpdate\\RebootRequired");
    }

    private static IEnumerable<SecurityCheck> SystemRestore()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore");
        var disabled = k?.GetValue("DisableSR") as int? == 1;
        bool? hasConfig;
        try
        {
            using var spp = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SPP\Clients");
            hasConfig = spp?.GetValueNames().Length > 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            hasConfig = null;
        }

        if (hasConfig is null && !disabled)
        {
            yield return new SecurityCheck("restore", "Protection du système (points de restauration)", CheckState.Unknown, "Non lisible sans droits administrateur",
                "Registre SPP", "Le service Vigie lit cet état.");
            yield break;
        }

        yield return new SecurityCheck("restore", "Protection du système (points de restauration)",
            disabled ? CheckState.Warning : hasConfig == true ? CheckState.Ok : CheckState.Warning,
            disabled ? "Désactivée par stratégie" : hasConfig == true ? "Active sur au moins un lecteur" : "Probablement inactive", "Registre SystemRestore / SPP",
            "Un point de restauration protège les réglages système, pas vos fichiers personnels.");
    }
}
