using System.Collections.Concurrent;

namespace Vigie.Core.Operations;

/// <summary>
/// Simulation over the real machine: every read goes to the real system until the simulation wrote the same thing,
/// every write lands in memory. Nothing in Windows changes. <see cref="Changes"/> lists what would have been done.
/// </summary>
public sealed class SimulatedSystemContext : ISystemContext
{
    private readonly List<string> _changes = [];

    public SimulatedSystemContext(ISystemContext real)
    {
        Registry = new SimRegistry(real.Registry, Record);
        Power = new SimPower(real.Power, Record);
        Volumes = new SimVolumes(real.Volumes, Record);
        Repair = new SimRepair(Record);
        RestorePoints = new SimRestorePoints(real.RestorePoints, Record);
        Files = new SimFiles(real.Files, Record);
        Processes = new SimProcesses(real.Processes, Record);
        Network = new SimNetwork(Record);
        Tasks = new SimTasks(real.Tasks, Record);
        Packages = new SimPackages(real.Packages, Record);
        Appx = new SimAppx(real.Appx, Record);
        IsElevated = true;
    }

    public ExecutionMode Mode => ExecutionMode.Simulation;

    /// <summary>Simulation pretends to have every right, to exercise the elevated paths without UAC.</summary>
    public bool IsElevated { get; }

    public IRegistryStore Registry { get; }

    public IPowerPlans Power { get; }

    public IVolumeMaintenance Volumes { get; }

    public ISystemRepair Repair { get; }

    public IRestorePoints RestorePoints { get; }

    public IFileCleaner Files { get; }

    public IProcessTuning Processes { get; }

    public INetworkMaintenance Network { get; }

    public IScheduledTasks Tasks { get; }

    public IPackageManager Packages { get; }

    /// <summary>Nothing was written to Windows, so there is nothing for it to re-read.</summary>
    public IDesktopSettings Desktop => NoDesktopRefresh.Instance;

    public IAppxPackages Appx { get; }

    public IReadOnlyList<string> Changes
    {
        get
        {
            lock (_changes)
            {
                return [.. _changes];
            }
        }
    }

    private void Record(string change)
    {
        lock (_changes)
        {
            _changes.Add(change);
        }
    }

    private sealed class SimRegistry(IRegistryStore real, Action<string> record) : IRegistryStore
    {
        private readonly ConcurrentDictionary<string, RegValue?> _overlay = new(StringComparer.OrdinalIgnoreCase);

        private static string K(RegistryRoot r, string key, string name) => $"{r}\\{key}\\{name}";

        public RegValue? Get(RegistryRoot root, string key, string name) =>
            _overlay.TryGetValue(K(root, key, name), out var v) ? v : real.Get(root, key, name);

        public void Set(RegistryRoot root, string key, string name, RegValue value)
        {
            _overlay[K(root, key, name)] = value;
            record($"Registre {K(root, key, name)} = {value.Serialize()}");
        }

        public void Delete(RegistryRoot root, string key, string name)
        {
            _overlay[K(root, key, name)] = null;
            record($"Registre {K(root, key, name)} supprimé");
        }

        public IReadOnlyList<string> ValueNames(RegistryRoot root, string key)
        {
            var prefix = $"{root}\\{key}\\";
            var names = new HashSet<string>(real.ValueNames(root, key), StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in _overlay)
            {
                if (!k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || k[prefix.Length..].Contains('\\'))
                {
                    continue;
                }

                if (v is null)
                {
                    names.Remove(k[prefix.Length..]);
                }
                else
                {
                    names.Add(k[prefix.Length..]);
                }
            }

            return [.. names];
        }
    }

    private sealed class SimPower(IPowerPlans real, Action<string> record) : IPowerPlans
    {
        private Guid? _active;

        public IReadOnlyList<PowerPlan> List()
        {
            var active = GetActive();
            return [.. real.List().Select(p => p with { IsActive = p.Id == active })];
        }

        public Guid GetActive() => _active ?? real.GetActive();

        public void SetActive(Guid id)
        {
            if (real.List().All(p => p.Id != id))
            {
                throw new InvalidOperationException("Plan d'alimentation inconnu.");
            }

            _active = id;
            record($"Plan d'alimentation actif → {id}");
        }

        private bool? _hibernation;

        public bool? HibernationEnabled => _hibernation ?? real.HibernationEnabled;

        public long? HibernationFileBytes => _hibernation == false ? null : real.HibernationFileBytes;

        public Task<StepResult> SetHibernationAsync(bool enabled, CancellationToken ct)
        {
            _hibernation = enabled;
            record($"powercfg /hibernate {(enabled ? "on" : "off")}");
            return Task.FromResult(StepResult.Ok($"[Simulation] Hibernation {(enabled ? "activée" : "désactivée")}."));
        }
    }

    private sealed class SimVolumes(IVolumeMaintenance real, Action<string> record) : IVolumeMaintenance
    {
        public DriveMedia MediaOf(char driveLetter) => real.MediaOf(driveLetter);

        public Task<StepResult> OptimizeAsync(char driveLetter, VolumeOptimization mode, IProgress<string>? progress, CancellationToken ct)
        {
            record($"Optimisation {mode} du volume {driveLetter}:");
            return Task.FromResult(StepResult.Ok($"[Simulation] {mode} de {driveLetter}: non exécuté."));
        }
    }

    private sealed class SimRepair(Action<string> record) : ISystemRepair
    {
        public Task<ToolRunResult> RunAsync(RepairTool tool, char? drive, IProgress<string>? progress, CancellationToken ct)
        {
            record($"Outil {tool}{(drive is null ? string.Empty : $" sur {drive}:")}");
            return Task.FromResult(new ToolRunResult(0, $"[Simulation] {tool} non exécuté.", string.Empty, true));
        }
    }

    private sealed class SimRestorePoints(IRestorePoints real, Action<string> record) : IRestorePoints
    {
        private readonly List<RestorePointInfo> _created = [];

        public bool IsProtectionEnabled() => real.IsProtectionEnabled();

        public IReadOnlyList<RestorePointInfo> List() => [.. real.List(), .. _created];

        public Task<StepResult> CreateAsync(string description, CancellationToken ct)
        {
            _created.Add(new RestorePointInfo(uint.MaxValue, description, DateTimeOffset.Now));
            record($"Point de restauration « {description} »");
            return Task.FromResult(StepResult.Ok("[Simulation] point de restauration non créé."));
        }
    }

    private sealed class SimFiles(IFileCleaner real, Action<string> record) : IFileCleaner
    {
        private readonly HashSet<string> _deleted = new(StringComparer.OrdinalIgnoreCase);

        public string RootOf(CleanupTarget target) => real.RootOf(target);

        public IReadOnlyList<CleanupCandidate> Scan(CleanupTarget target, TimeSpan minimumAge) =>
            [.. real.Scan(target, minimumAge).Where(c => !_deleted.Contains(c.Path))];

        public CleanupReport Delete(CleanupTarget target, IReadOnlyList<CleanupCandidate> candidates)
        {
            var root = real.RootOf(target);
            var ok = candidates.Where(c => PathGuard.IsInside(c.Path, root)).ToList();
            foreach (var c in ok)
            {
                _deleted.Add(c.Path);
            }

            record($"Suppression de {ok.Count} fichier(s) dans {root}");
            return new CleanupReport(ok.Count, ok.Sum(c => c.Bytes), candidates.Count - ok.Count, []);
        }
    }

    private sealed class SimProcesses(IProcessTuning real, Action<string> record) : IProcessTuning
    {
        private readonly ConcurrentDictionary<int, ProcessPriority> _priority = new();
        private readonly ConcurrentDictionary<int, long> _affinity = new();

        public ProcessPriority? GetPriority(int pid) => _priority.TryGetValue(pid, out var p) ? p : real.GetPriority(pid);

        public void SetPriority(int pid, ProcessPriority priority)
        {
            _priority[pid] = priority;
            record($"Priorité du processus {pid} → {priority}");
        }

        public long? GetAffinity(int pid) => _affinity.TryGetValue(pid, out var a) ? a : real.GetAffinity(pid);

        public void SetAffinity(int pid, long mask)
        {
            _affinity[pid] = mask;
            record($"Affinité du processus {pid} → 0x{mask:X}");
        }

        private readonly ConcurrentDictionary<int, bool> _stopped = new();

        public string? NameOf(int pid) => _stopped.ContainsKey(pid) ? null : real.NameOf(pid);

        public string Stop(int pid, TimeSpan grace)
        {
            _stopped[pid] = true;
            record($"Arrêt du processus {real.NameOf(pid)} ({pid})");
            return "Arrêté (simulation).";
        }
    }

    private sealed class SimNetwork(Action<string> record) : INetworkMaintenance
    {
        public Task<StepResult> FlushDnsAsync(CancellationToken ct)
        {
            record("Vidage du cache DNS");
            return Task.FromResult(StepResult.Ok("[Simulation] cache DNS non vidé."));
        }
    }

    private sealed class SimTasks(IScheduledTasks real, Action<string> record) : IScheduledTasks
    {
        private readonly Dictionary<string, bool> _overlay = new(StringComparer.OrdinalIgnoreCase);

        public bool? IsEnabled(string path)
        {
            lock (_overlay)
            {
                return _overlay.TryGetValue(path, out var v) ? v : real.IsEnabled(path);
            }
        }

        public void SetEnabled(string path, bool enabled)
        {
            record($"Tâche planifiée {path} : {(enabled ? "activée" : "désactivée")}");
            lock (_overlay)
            {
                _overlay[path] = enabled;
            }
        }
    }
    private sealed class SimAppx(IAppxPackages real, Action<string> record) : IAppxPackages
    {
        private readonly ConcurrentDictionary<string, AppxPackage> _removed = new(StringComparer.OrdinalIgnoreCase);

        public bool IsAvailable => real.IsAvailable;

        public async Task<IReadOnlyList<AppxPackage>> ListAsync(CancellationToken ct) =>
            [.. (await real.ListAsync(ct).ConfigureAwait(false)).Where(p => !_removed.ContainsKey(p.FullName))];

        public async Task<ToolRunResult> RemoveAsync(string fullName, CancellationToken ct)
        {
            if ((await real.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault(p => p.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase)) is { } p)
            {
                _removed[p.FullName] = p;
            }

            record($"Remove-AppxPackage {fullName}");
            return new ToolRunResult(0, $"[Simulation] {fullName} serait retirée.", string.Empty, true);
        }

        public Task<ToolRunResult> RegisterAsync(string manifestPath, CancellationToken ct)
        {
            var back = _removed.Values.FirstOrDefault(p => p.InstallLocation is { } l && manifestPath.StartsWith(l, StringComparison.OrdinalIgnoreCase));
            if (back is null)
            {
                return Task.FromResult(new ToolRunResult(1, "[Simulation] aucun paquet retiré à cet emplacement.", string.Empty, true));
            }

            _removed.TryRemove(back.FullName, out _);
            record($"Add-AppxPackage -Register {manifestPath}");
            return Task.FromResult(new ToolRunResult(0, $"[Simulation] {back.Name} serait réinstallée.", string.Empty, true));
        }
    }

    private sealed class SimPackages(IPackageManager real, Action<string> record) : IPackageManager
    {
        private readonly ConcurrentDictionary<string, bool> _installed = new(StringComparer.OrdinalIgnoreCase);

        public bool IsAvailable => real.IsAvailable;

        public Task<PackageInventory> InventoryAsync(CancellationToken ct) => real.InventoryAsync(ct);

        public async Task<bool> IsInstalledAsync(string id, CancellationToken ct) =>
            _installed.TryGetValue(id, out var v) ? v : await real.IsInstalledAsync(id, ct).ConfigureAwait(false);

        public Task<ToolRunResult> InstallAsync(string id, IProgress<string>? progress, CancellationToken ct)
        {
            _installed[id] = true;
            record($"winget install --id {id} --exact");
            return Task.FromResult(new ToolRunResult(0, $"[Simulation] {id} serait installée.", string.Empty, true));
        }

        public Task<ToolRunResult> UninstallAsync(string id, IProgress<string>? progress, CancellationToken ct)
        {
            _installed[id] = false;
            record($"winget uninstall --id {id} --exact");
            return Task.FromResult(new ToolRunResult(0, $"[Simulation] {id} serait désinstallée.", string.Empty, true));
        }

        private readonly ConcurrentDictionary<string, string> _versions = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<PackageUpdate>> UpdatesAsync(CancellationToken ct) => real.UpdatesAsync(ct);

        public async Task<string?> InstalledVersionAsync(string id, CancellationToken ct) =>
            _versions.TryGetValue(id, out var v) ? v : await real.InstalledVersionAsync(id, ct).ConfigureAwait(false);

        public Task<ToolRunResult> UpgradeAsync(string id, IProgress<string>? progress, CancellationToken ct)
        {
            _versions[id] = "[simulation] dernière version";
            record($"winget upgrade --id {id} --exact");
            return Task.FromResult(new ToolRunResult(0, $"[Simulation] {id} serait mise à jour.", string.Empty, true));
        }

        public Task<ToolRunResult> InstallVersionAsync(string id, string version, IProgress<string>? progress, CancellationToken ct)
        {
            _versions[id] = version;
            record($"winget install --id {id} --exact --version {version} --force");
            return Task.FromResult(new ToolRunResult(0, $"[Simulation] {id} {version} serait réinstallée.", string.Empty, true));
        }
    }
}

public static class PathGuard
{
    /// <summary>True when <paramref name="path"/> resolves strictly inside <paramref name="root"/> (no traversal, no root itself).</summary>
    public static bool IsInside(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        var full = Path.GetFullPath(path);
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(r, StringComparison.OrdinalIgnoreCase) && full.Length > r.Length;
    }
}
