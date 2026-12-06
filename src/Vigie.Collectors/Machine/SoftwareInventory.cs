using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;

namespace Vigie.Collectors.Machine;

public sealed record DriverInfo(string Device, string? Class, string? Version, DateTimeOffset? Date, string? Provider, string? Manufacturer, string? HardwareId, bool? Signed, string? Inf);

public sealed record ProblemDevice(string Name, string? Class, int ErrorCode, string Meaning, string? DeviceId);

public enum StartupLocation
{
    RunCurrentUser,
    RunLocalMachine,
    RunLocalMachine32,
    StartupFolderUser,
    StartupFolderCommon,
}

/// <summary>An entry that starts with the session. <see cref="ApprovalKey"/>/<see cref="ApprovalName"/> locate the Task Manager toggle.</summary>
public sealed record StartupEntry(string Name, string Command, StartupLocation Location, bool Enabled, string? Publisher, string ApprovalRoot, string ApprovalKey, string ApprovalName)
{
    public bool NeedsAdmin => Location is StartupLocation.RunLocalMachine or StartupLocation.RunLocalMachine32 or StartupLocation.StartupFolderCommon;
}

public sealed record ServiceInfo(string Name, string DisplayName, string State, string StartMode, bool DelayedStart, string? Path, string? Account, string? Description, bool Critical, bool Microsoft)
{
    public bool IsRunning => State == "En cours";
}

public sealed record InstalledApp(string Name, string? Version, string? Publisher, DateTimeOffset? InstalledOn, long? SizeBytes, string Scope, string? UninstallCommand, string? InstallLocation);

public static class SoftwareInventory
{
    public static readonly IReadOnlySet<string> CriticalServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "BFE", "mpssvc", "WinDefend", "wscsvc", "EventLog", "Winmgmt", "PlugPlay",
        "Power", "ProfSvc", "Schedule", "CryptSvc", "Dhcp", "Dnscache", "nsi", "AudioSrv", "AudioEndpointBuilder", "wuauserv", "UsoSvc",
        "TrustedInstaller", "BrokerInfrastructure", "SystemEventsBroker", "CoreMessagingRegistrar", "StateRepository", "gpsvc", "Themes",
        "UserManager", "mpsdrv", "SecurityHealthService", "Sense", "WdNisSvc", "VaultSvc", "KeyIso", "EFS", "BITS", "Wcmsvc", "netprofm",
    };

    public static IReadOnlyList<DriverInfo> Drivers()
    {
        var rows = Wmi.Rows(Wmi.Cimv2, "SELECT DeviceName, DeviceClass, DriverVersion, DriverDate, DriverProviderName, Manufacturer, HardWareID, IsSigned, InfName FROM Win32_PnPSignedDriver");
        return [.. rows.Where(r => r.Str("DeviceName") is not null)
            .Select(r => new DriverInfo(r.Str("DeviceName")!, r.Str("DeviceClass"), r.Str("DriverVersion"), r.Date("DriverDate"),
                r.Str("DriverProviderName"), r.Str("Manufacturer"), r.Str("HardWareID"), r.Bool("IsSigned"), r.Str("InfName")))
            .OrderBy(d => d.Class).ThenBy(d => d.Device)];
    }

    public static IReadOnlyList<ProblemDevice> ProblemDevices()
    {
        var rows = Wmi.Rows(Wmi.Cimv2, "SELECT Name, PNPClass, ConfigManagerErrorCode, DeviceID, Present FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
        return [.. rows
            .Select(r => (Row: r, Code: (int)(r.Long("ConfigManagerErrorCode") ?? 0)))
            .Where(x => x.Code != 45 && x.Code != 22) // 45: not connected right now; 22: disabled on purpose.
            .Select(x => new ProblemDevice(x.Row.Str("Name") ?? "Périphérique inconnu", x.Row.Str("PNPClass"), x.Code, ErrorMeaning(x.Code), x.Row.Str("DeviceID")))];
    }

    public static string ErrorMeaning(int code) => code switch
    {
        1 => "Périphérique mal configuré",
        3 => "Pilote corrompu ou mémoire insuffisante",
        10 => "Le périphérique ne peut pas démarrer",
        12 => "Ressources insuffisantes",
        14 => "Redémarrage nécessaire",
        18 => "Pilotes à réinstaller",
        19 => "Configuration du registre incomplète ou endommagée",
        21 => "Windows supprime ce périphérique",
        22 => "Périphérique désactivé",
        24 => "Périphérique absent ou mal installé",
        28 => "Pilote non installé (périphérique inconnu)",
        29 => "Désactivé par le firmware",
        31 => "Ne fonctionne pas correctement (pilote non chargé)",
        32 => "Service du pilote désactivé",
        37 => "Échec d'initialisation du pilote",
        39 => "Pilote manquant ou endommagé",
        43 => "Arrêté après avoir signalé un problème",
        45 => "Non connecté actuellement",
        51 => "En attente d'un autre périphérique (souvent sans conséquence pour un port PCIe)",
        52 => "Signature du pilote non vérifiée",
        _ => $"Code d'erreur {code}",
    };

    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedBase = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static IReadOnlyList<StartupEntry> Startup()
    {
        var list = new List<StartupEntry>();
        ReadRun(list, Registry.CurrentUser, RunKey, StartupLocation.RunCurrentUser, "HKCU", "Run");
        ReadRun(list, Registry.LocalMachine, RunKey, StartupLocation.RunLocalMachine, "HKLM", "Run");
        ReadRun(list, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", StartupLocation.RunLocalMachine32, "HKLM", "Run32");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupLocation.StartupFolderUser, "HKCU");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupLocation.StartupFolderCommon, "HKLM");
        return list;
    }

    /// <summary>Task Manager's convention: first byte even = enabled (0x02/0x06), odd = disabled (0x03/0x07). Missing value = enabled.</summary>
    public static bool IsApproved(byte[]? value) => value is null || value.Length == 0 || (value[0] & 1) == 0;

    private static void ReadRun(List<StartupEntry> sink, RegistryKey hive, string path, StartupLocation location, string root, string approvalSub)
    {
        using var key = hive.OpenSubKey(path);
        if (key is null)
        {
            return;
        }

        using var approved = hive.OpenSubKey(ApprovedBase + approvalSub);
        foreach (var name in key.GetValueNames().Where(n => !string.IsNullOrEmpty(n)))
        {
            var cmd = key.GetValue(name)?.ToString() ?? string.Empty;
            sink.Add(new StartupEntry(name, cmd, location, IsApproved(approved?.GetValue(name) as byte[]), Publisher(cmd), root, ApprovedBase + approvalSub, name));
        }
    }

    private static void ReadFolder(List<StartupEntry> sink, string folder, StartupLocation location, string root)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return;
        }

        var hive = root == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
        using var approved = hive.OpenSubKey(ApprovedBase + "StartupFolder");
        foreach (var file in Directory.EnumerateFiles(folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            var name = Path.GetFileName(file);
            sink.Add(new StartupEntry(Path.GetFileNameWithoutExtension(file), file, location, IsApproved(approved?.GetValue(name) as byte[]), null, root, ApprovedBase + "StartupFolder", name));
        }
    }

    public static string? ExecutableOf(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }

        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }

    private static string? Publisher(string command)
    {
        try
        {
            var exe = ExecutableOf(command);
            return exe is not null && File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static IReadOnlyList<ServiceInfo> Services()
    {
        var rows = Wmi.Rows(Wmi.Cimv2, "SELECT Name, DisplayName, State, StartMode, DelayedAutoStart, PathName, StartName, Description FROM Win32_Service");
        return [.. rows.Select(r =>
        {
            var name = r.Str("Name") ?? "?";
            var path = r.Str("PathName");
            var ms = path is not null && (path.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase) || path.Contains("svchost", StringComparison.OrdinalIgnoreCase));
            return new ServiceInfo(name, r.Str("DisplayName") ?? name, Translate(r.Str("State")), Translate(r.Str("StartMode")), r.Bool("DelayedAutoStart") == true,
                path, r.Str("StartName"), r.Str("Description"), CriticalServices.Contains(name), ms);
        }).OrderBy(s => s.DisplayName)];
    }

    private static string Translate(string? s) => s switch
    {
        "Running" => "En cours",
        "Stopped" => "Arrêté",
        "Start Pending" => "Démarrage",
        "Stop Pending" => "Arrêt",
        "Paused" => "En pause",
        "Auto" => "Automatique",
        "Manual" => "Manuel",
        "Disabled" => "Désactivé",
        "Boot" => "Démarrage noyau",
        "System" => "Système",
        null => "?",
        _ => s,
    };

    public static IReadOnlyList<InstalledApp> Applications()
    {
        var list = new List<InstalledApp>();
        Read(list, Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "Machine");
        Read(list, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "Machine (32 bits)");
        Read(list, Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "Utilisateur");
        return [.. list.GroupBy(a => (a.Name, a.Version)).Select(g => g.First()).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static void Read(List<InstalledApp> sink, RegistryKey hive, string path, string scope)
    {
        using var root = hive.OpenSubKey(path);
        if (root is null)
        {
            return;
        }

        foreach (var sub in root.GetSubKeyNames())
        {
            using var k = root.OpenSubKey(sub);
            if (k?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name) ||
                k.GetValue("SystemComponent") is int sc && sc == 1 || k.GetValue("ParentKeyName") is not null)
            {
                continue;
            }

            DateTimeOffset? date = null;
            if (k.GetValue("InstallDate") is string d && DateTime.TryParseExact(d, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                date = new DateTimeOffset(dt);
            }

            long? size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
            sink.Add(new InstalledApp(name.Trim(), k.GetValue("DisplayVersion") as string, (k.GetValue("Publisher") as string)?.Trim(), date, size, scope,
                k.GetValue("UninstallString") as string, k.GetValue("InstallLocation") as string));
        }
    }

    /// <summary>Known third-party "booster", "cleaner" and driver-aggregator suites. Listed as information, never removed by Vigie.</summary>
    public static IReadOnlyList<InstalledApp> OptimizerSuites(IReadOnlyList<InstalledApp> apps)
    {
        string[] patterns = ["Driver Booster", "Advanced SystemCare", "Driver Easy", "DriverPack", "Driver Genius", "Driver Talent", "Snappy Driver",
            "Wise Care", "Glary Utilities", "Razer Cortex", "PC Optimizer", "Smart Game Booster", "Ashampoo WinOptimizer", "CCleaner", "Reimage", "Restoro", "Outbyte"];
        return [.. apps.Where(a => patterns.Any(p => a.Name.Contains(p, StringComparison.OrdinalIgnoreCase)))];
    }
}
