using System.Globalization;
using Vigie.Collectors;
using Vigie.Collectors.Inventory;
using Vigie.Collectors.Machine;
using Vigie.Collectors.Nvidia;
using Vigie.Core.Model;
using Vigie.Core.Operations;

namespace Vigie.Operations.Engine;

public sealed record VolumeFact(char Letter, string? Label, long SizeBytes, long FreeBytes, DriveMedia Media, bool IsSystem, bool Removable)
{
    public double FreePercent => SizeBytes > 0 ? 100.0 * FreeBytes / SizeBytes : 100;
}

public sealed record NicFact(string Name, string? Medium, bool Connected, double? LinkMbps, double? MaxMbps);

public sealed record GpuFact(string Name, string? Driver, int? PcieWidth, int? PcieMaxWidth, int? PcieGeneration, int? PcieMaxGeneration, IReadOnlyList<int> IdlePStates, double? IdleLoadPercent);

public sealed record MemoryFact(long TotalBytes, int Modules, int? Channels, string? Expo, string? KitNote, double CommitPercent, long PagefileBytes);

public sealed record ScheduledTaskFact(bool Found, bool? Enabled, DateTimeOffset? LastRun, int? LastResult);

public sealed record CleanupEstimate(CleanupTarget Target, string Root, int Files, long Bytes, IReadOnlyList<(string Folder, long Bytes)> Largest);

/// <summary>Everything the recommendation engine looks at, read once. Typed facts only: the engine never parses display strings.</summary>
public sealed record MachineSnapshot(
    DateTimeOffset At,
    HardwareInventory Inventory,
    Guid ActivePlan,
    IReadOnlyList<PowerScheme> Plans,
    IReadOnlyList<PowerSettingValue> ActivePlanSettings,
    IReadOnlyList<StartupEntry> Startup,
    IReadOnlyList<InstalledApp> OptimizerSuites,
    GamingSettings Gaming,
    bool HagsSupported,
    IReadOnlyList<SecurityCheck> Security,
    EventScan Events,
    IReadOnlyList<ProblemDevice> ProblemDevices,
    IReadOnlyList<VolumeFact> Volumes,
    IReadOnlyList<NicFact> Nics,
    IReadOnlyList<DisplayMode> Displays,
    IReadOnlyList<GpuFact> NvidiaGpus,
    bool HasDiscreteGpu,
    bool HasBattery,
    MemoryFact Memory,
    ScheduledTaskFact Trim,
    IReadOnlyList<CleanupEstimate> Cleanup,
    DateTimeOffset? BiosDate,
    TimeSpan Uptime,
    IReadOnlyList<string> Errors)
{
    public string? PlanName(Guid id) => Plans.FirstOrDefault(p => p.Id == id)?.Name;

    public uint? ActiveSetting(string label) => ActivePlanSettings.FirstOrDefault(s => s.Label == label)?.Ac;
}

public static class SnapshotBuilder
{
    /// <summary>Reads the machine. Each part is isolated: a failing source leaves an error line, never a crash.</summary>
    public static async Task<MachineSnapshot> CollectAsync(ISystemContext context, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var errors = new List<string>();

        T Safe<T>(string what, Func<T> read, T fallback)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(what);
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                errors.Add($"{what} : {ex.Message}");
                return fallback;
            }
        }

        var inventory = await Task.Run(() => Safe("Inventaire matériel", () => new InventoryCollector().Collect(ct), new HardwareInventory(DateTimeOffset.Now, [])), ct).ConfigureAwait(false);
        var active = Safe("Plan d'alimentation", PowerProfiles.Active, Guid.Empty);
        var plans = Safe("Plans d'alimentation", PowerProfiles.Schemes, []);
        var settings = active == Guid.Empty ? [] : Safe("Réglages du plan", () => PowerProfiles.KeySettings(active), []);
        var startup = Safe("Démarrage", SoftwareInventory.Startup, []);
        var apps = Safe("Applications", SoftwareInventory.Applications, []);
        var suites = Safe("Suites d'optimisation", () => SoftwareInventory.OptimizerSuites(apps), []);
        var gaming = Safe("Réglages jeu", GamingState.Settings, new GamingSettings(null, null, null, null, null, []));
        var hags = Safe("HAGS", () => context.Registry.Get(RegistryRoot.LocalMachine, GamingState.GraphicsDriversKey, "HwSchMode") is not null, false);
        var security = Safe("Sécurité", SecurityStatus.Read, []);
        var events = await Task.Run(() => Safe("Journaux d'événements", () => new EventDiagnostics().Scan(30, ct), new EventScan([], [], ["Lecture impossible"], 0)), ct).ConfigureAwait(false);
        var problems = Safe("Périphériques en erreur", SoftwareInventory.ProblemDevices, []);
        var volumes = Safe("Volumes", () => Volumes(context), []);
        var displays = Safe("Écrans", DisplayModes.Current, []);
        var nics = Safe("Réseau", () => Nics(inventory), []);
        var memory = Safe("Mémoire", () => Memory(inventory), new MemoryFact(0, 0, null, null, null, 0, 0));
        var trim = Safe("Optimisation planifiée", ReadTrimTask, new ScheduledTaskFact(false, null, null, null));
        var cleanup = Safe("Fichiers temporaires", () => Cleanup(context), []);
        progress?.Report("Carte graphique au repos");
        var gpus = await NvidiaAsync(ct).ConfigureAwait(false);

        var hasDiscrete = inventory.Components.Any(c => c.Category == ComponentCategory.Gpu && c.Value("type") == "Dédié");
        var battery = inventory.Components.FirstOrDefault(c => c.Category == ComponentCategory.Power)?.Value("battery");
        DateTimeOffset? bios = DateTime.TryParse(inventory.Components.FirstOrDefault(c => c.Category == ComponentCategory.Motherboard)?.Value("biosDate"),
            CultureInfo.GetCultureInfo("fr-FR"), DateTimeStyles.AssumeLocal, out var bd) ? bd : null;

        return new MachineSnapshot(DateTimeOffset.Now, inventory, active, plans, settings, startup, suites, gaming, hags, security, events, problems, volumes, nics, displays,
            gpus, hasDiscrete, battery is not null && !battery.StartsWith("Aucune", StringComparison.Ordinal), memory, trim, cleanup, bios,
            TimeSpan.FromMilliseconds(Environment.TickCount64), errors);
    }

    private static IReadOnlyList<VolumeFact> Volumes(ISystemContext context)
    {
        var system = char.ToUpperInvariant(Environment.GetFolderPath(Environment.SpecialFolder.Windows)[0]);
        return DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable && d.Name.Length >= 2 && d.Name[1] == ':')
            .Select(d =>
            {
                var letter = char.ToUpperInvariant(d.Name[0]);
                return new VolumeFact(letter, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace, context.Volumes.MediaOf(letter), letter == system, d.DriveType == DriveType.Removable);
            })
            .ToList();
    }

    internal static double? ParseMbps(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !double.TryParse(parts[0].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
        {
            return null;
        }

        return parts[1].StartsWith("Gbit", StringComparison.Ordinal) ? n * 1000 : parts[1].StartsWith("Mbit", StringComparison.Ordinal) ? n : null;
    }

    private static IReadOnlyList<NicFact> Nics(HardwareInventory inventory) =>
        inventory.Components.Where(c => c.Category == ComponentCategory.Network && c.Value("medium") is not null)
            .Select(c => new NicFact(c.Name, c.Value("medium"), c.Value("state") == "Connecté", ParseMbps(c.Value("speed")), ParseMbps(c.Value("maxSpeed"))))
            .ToList();

    private static MemoryFact Memory(HardwareInventory inventory)
    {
        var mem = inventory.Components.FirstOrDefault(c => c.Category == ComponentCategory.Memory && c.Value("modules") is not null);
        var status = new MemoryStatus();
        var ok = MemoryStatus.Read(ref status);
        var channelsText = mem?.Value("channels");
        int? channels = channelsText is null ? null : int.TryParse(channelsText.Split(' ')[0], CultureInfo.InvariantCulture, out var ch) ? ch : null;
        var commitPercent = ok && status.TotalPageFile > 0 ? 100.0 * (status.TotalPageFile - status.AvailPageFile) / status.TotalPageFile : 0;
        var pagefile = ok ? (long)(status.TotalPageFile - status.TotalPhys) : 0;
        return new MemoryFact(ok ? (long)status.TotalPhys : 0, int.TryParse(mem?.Value("modules"), out var mods) ? mods : 0, channels,
            mem?["expo"]?.Value, mem?["expo"]?.Note, commitPercent, Math.Max(0, pagefile));
    }

    private static ScheduledTaskFact ReadTrimTask()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service");
        if (type is null)
        {
            return new ScheduledTaskFact(false, null, null, null);
        }

        dynamic service = Activator.CreateInstance(type)!;
        try
        {
            service.Connect();
            dynamic folder = service.GetFolder(@"\Microsoft\Windows\Defrag");
            dynamic task = folder.GetTask("ScheduledDefrag");
            DateTime last = task.LastRunTime;
            int result = task.LastTaskResult;
            bool enabled = task.Enabled;
            // The Task Scheduler reports 1899-12-30 when the task never ran.
            DateTimeOffset? lastRun = last.Year < 2000 ? null : new DateTimeOffset(last);
            // A manual "Optimize" (Windows or Vigie) does not touch the task's date: the Defrag log has every run.
            if (LastSystemRetrim() is { } retrim && (lastRun is null || retrim > lastRun))
            {
                lastRun = retrim;
            }

            return new ScheduledTaskFact(true, enabled, lastRun, result);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(service);
        }
    }

    /// <summary>Latest successful optimization of the system drive (Application log, Defrag event 258), or null.</summary>
    private static DateTimeOffset? LastSystemRetrim()
    {
        var drive = "(" + (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + ")";
        try
        {
            var query = new System.Diagnostics.Eventing.Reader.EventLogQuery("Application", System.Diagnostics.Eventing.Reader.PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Defrag'] and (EventID=258)]]") { ReverseDirection = true };
            using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(query);
            for (var i = 0; i < 100; i++)
            {
                using var e = reader.ReadEvent();
                if (e is null)
                {
                    return null;
                }

                // Data: operation, volume ("Windows (C:)").
                if (e.Properties.Count > 1 && e.Properties[1].Value is string volume
                    && volume.Contains(drive, StringComparison.OrdinalIgnoreCase) && e.TimeCreated is { } at)
                {
                    return new DateTimeOffset(at);
                }
            }
        }
        catch (Exception ex) when (ex is System.Diagnostics.Eventing.Reader.EventLogException or UnauthorizedAccessException)
        {
            // Log unreadable: the task date alone is used.
        }

        return null;
    }

    private static IReadOnlyList<CleanupEstimate> Cleanup(ISystemContext context)
    {
        var list = new List<CleanupEstimate>();
        foreach (var target in new[] { CleanupTarget.UserTemp, CleanupTarget.WindowsTemp, CleanupTarget.CrashDumps, CleanupTarget.WindowsUpdateDownloads })
        {
            try
            {
                var c = context.Files.Scan(target, TimeSpan.FromDays(7));
                var root = context.Files.RootOf(target);
                // Where the space is, by first-level folder: the user sees what would go before deciding.
                var largest = c.GroupBy(x => Path.GetRelativePath(root, x.Path).Split(Path.DirectorySeparatorChar)[0], StringComparer.OrdinalIgnoreCase)
                    .Select(g => (Folder: g.Key, Bytes: g.Sum(x => x.Bytes))).OrderByDescending(g => g.Bytes).Take(5).ToList();
                list.Add(new CleanupEstimate(target, root, c.Count, c.Sum(x => x.Bytes), largest));
            }
            catch (Exception)
            {
                // Some folders need administrator rights to list; they simply do not appear.
            }
        }

        return list;
    }

    private static async Task<IReadOnlyList<GpuFact>> NvidiaAsync(CancellationToken ct)
    {
        using var nvml = Nvml.TryOpen();
        if (nvml is null)
        {
            return [];
        }

        var result = new List<GpuFact>();
        for (var i = 0; i < nvml.DeviceCount(); i++)
        {
            if (nvml.Device(i) is not { } d)
            {
                continue;
            }

            // Three samples half a second apart: one reading of the P-state says little.
            var states = new List<int>();
            var loads = new List<double>();
            for (var s = 0; s < 3; s++)
            {
                if (nvml.PerformanceState(d) is { } p)
                {
                    states.Add(p);
                }

                if (nvml.UtilizationPercent(d) is { } u)
                {
                    loads.Add(u.Gpu);
                }

                await Task.Delay(500, ct).ConfigureAwait(false);
            }

            result.Add(new GpuFact(nvml.Name(d) ?? "NVIDIA", nvml.DriverVersion(), nvml.PcieWidth(d), nvml.PcieMaxWidth(d), nvml.PcieGeneration(d), nvml.PcieMaxGeneration(d),
                states, loads.Count > 0 ? loads.Average() : null));
        }

        return result;
    }
}

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal partial struct MemoryStatus
{
    public uint Length;
    public uint MemoryLoad;
    public ulong TotalPhys;
    public ulong AvailPhys;
    public ulong TotalPageFile;
    public ulong AvailPageFile;
    public ulong TotalVirtual;
    public ulong AvailVirtual;
    public ulong AvailExtendedVirtual;

    public static bool Read(ref MemoryStatus status)
    {
        status.Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatus>();
        return GlobalMemoryStatusEx(ref status);
    }

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll", SetLastError = true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
