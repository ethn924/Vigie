using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Vigie.Collectors;
using Vigie.Collectors.Machine;
using Vigie.Core.Operations;

namespace Vigie.Operations.Platform;

/// <summary>The real machine. Every write path here is reached only through a whitelisted operation.</summary>
public sealed class RealSystemContext : ISystemContext
{
    public ExecutionMode Mode => ExecutionMode.Real;

    public bool IsElevated { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public IRegistryStore Registry { get; } = new RealRegistry();

    public IPowerPlans Power { get; } = new RealPower();

    public IVolumeMaintenance Volumes { get; } = new RealVolumes();

    public ISystemRepair Repair { get; } = new RealRepair();

    public IRestorePoints RestorePoints { get; } = new RealRestorePoints();

    public IFileCleaner Files { get; } = new RealFileCleaner();

    public IProcessTuning Processes { get; } = new RealProcesses();

    public INetworkMaintenance Network { get; } = new RealNetwork();

    public IScheduledTasks Tasks { get; } = new RealScheduledTasks();

    public IPackageManager Packages { get; } = new RealPackages();

    public IDesktopSettings Desktop { get; } = new RealDesktop();

    public IAppxPackages Appx { get; } = new RealAppx();
}

/// <summary>Task Scheduler through its COM API. Only the Enabled flag is ever written.</summary>
internal sealed class RealScheduledTasks : IScheduledTasks
{
    private static T WithTask<T>(string path, Func<dynamic, T> action)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Planificateur de tâches indisponible.");
        dynamic service = Activator.CreateInstance(type)!;
        try
        {
            service.Connect();
            var cut = path.LastIndexOf('\\');
            dynamic folder = service.GetFolder(cut <= 0 ? @"\" : path[..cut]);
            dynamic task = folder.GetTask(path[(cut + 1)..]);
            return action(task);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(service);
        }
    }

    public bool? IsEnabled(string path)
    {
        try
        {
            return WithTask(path, t => (bool)t.Enabled);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void SetEnabled(string path, bool enabled) => WithTask<object?>(path, t =>
    {
        t.Enabled = enabled;
        return null;
    });
}

internal sealed class RealRegistry : IRegistryStore
{
    private static RegistryKey Hive(RegistryRoot root) =>
        RegistryKey.OpenBaseKey(root == RegistryRoot.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);

    public RegValue? Get(RegistryRoot root, string key, string name)
    {
        using var hive = Hive(root);
        using var k = hive.OpenSubKey(key);
        if (k is null || !k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var kind = k.GetValueKind(name);
        var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return kind switch
        {
            RegistryValueKind.String => new RegValue(RegValueKind.String, Text: v as string),
            RegistryValueKind.ExpandString => new RegValue(RegValueKind.ExpandString, Text: v as string),
            RegistryValueKind.DWord => new RegValue(RegValueKind.DWord, Number: unchecked((uint)(int)v!)),
            RegistryValueKind.QWord => new RegValue(RegValueKind.QWord, Number: (long)v!),
            RegistryValueKind.Binary => new RegValue(RegValueKind.Binary, Bytes: v as byte[]),
            RegistryValueKind.MultiString => new RegValue(RegValueKind.MultiString, Multi: v as string[]),
            _ => throw new NotSupportedException($"Type de valeur {kind} non géré."),
        };
    }

    public void Set(RegistryRoot root, string key, string name, RegValue value)
    {
        using var hive = Hive(root);
        using var k = hive.CreateSubKey(key, writable: true) ?? throw new InvalidOperationException($"Clé {key} inaccessible.");
        switch (value.Kind)
        {
            case RegValueKind.String:
                k.SetValue(name, value.Text ?? string.Empty, RegistryValueKind.String);
                break;
            case RegValueKind.ExpandString:
                k.SetValue(name, value.Text ?? string.Empty, RegistryValueKind.ExpandString);
                break;
            case RegValueKind.DWord:
                k.SetValue(name, unchecked((int)(uint)(value.Number ?? 0)), RegistryValueKind.DWord);
                break;
            case RegValueKind.QWord:
                k.SetValue(name, value.Number ?? 0, RegistryValueKind.QWord);
                break;
            case RegValueKind.Binary:
                k.SetValue(name, value.Bytes ?? [], RegistryValueKind.Binary);
                break;
            case RegValueKind.MultiString:
                k.SetValue(name, value.Multi ?? [], RegistryValueKind.MultiString);
                break;
        }
    }

    public void Delete(RegistryRoot root, string key, string name)
    {
        using var hive = Hive(root);
        using var k = hive.OpenSubKey(key, writable: true);
        k?.DeleteValue(name, throwOnMissingValue: false);
    }

    public IReadOnlyList<string> ValueNames(RegistryRoot root, string key)
    {
        using var hive = Hive(root);
        using var k = hive.OpenSubKey(key);
        return k?.GetValueNames() ?? [];
    }
}

internal sealed partial class RealPower : IPowerPlans
{
    public IReadOnlyList<PowerPlan> List() =>
        [.. PowerProfiles.Schemes().Select(s => new PowerPlan(s.Id, s.Name, s.Active, s.BuiltInRole is not null))];

    public Guid GetActive() => PowerProfiles.Active();

    public void SetActive(Guid id)
    {
        var r = PowerSetActiveScheme(IntPtr.Zero, ref id);
        if (r != 0)
        {
            throw new InvalidOperationException($"PowerSetActiveScheme a renvoyé {r}.");
        }
    }

    [LibraryImport("powrprof.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    public bool? HibernationEnabled
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
            return key?.GetValue("HibernateEnabled") is int v ? v != 0 : null;
        }
    }

    public long? HibernationFileBytes
    {
        get
        {
            try
            {
                // hiberfil.sys is hidden and system: the default enumeration would skip it.
                var root = System.IO.Path.GetPathRoot(Environment.SystemDirectory)!;
                return new DirectoryInfo(root).EnumerateFiles("hiberfil.sys", new System.IO.EnumerationOptions { AttributesToSkip = 0 }).FirstOrDefault()?.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public async Task<StepResult> SetHibernationAsync(bool enabled, CancellationToken ct)
    {
        var (code, output) = await SystemTool.RunAsync("powercfg.exe", ["/hibernate", enabled ? "on" : "off"], null, null, ct).ConfigureAwait(false);
        return code == 0 ? StepResult.Ok(enabled ? "Hibernation activée." : "Hibernation désactivée.")
            : StepResult.Fail("powercfg a refusé : " + (output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? $"code {code}"));
    }
}

/// <summary>Runs only fixed System32 tools with fixed argument shapes.</summary>
internal static class SystemTool
{
    static SystemTool() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Path(string exe) => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);

    public static Task<(int ExitCode, string Output)> RunAsync(string exe, IReadOnlyList<string> args, Encoding? encoding, IProgress<string>? progress, CancellationToken ct) =>
        RunFileAsync(Path(exe), args, encoding, progress, ct);

    /// <summary>Runs a program given by its full, fixed path (never a name searched in PATH).</summary>
    public static async Task<(int ExitCode, string Output)> RunFileAsync(string file, IReadOnlyList<string> args, Encoding? encoding, IProgress<string>? progress, CancellationToken ct)
    {
        var exe = System.IO.Path.GetFileName(file);
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = encoding ?? Encoding.GetEncoding((int)GetOEMCP()),
            StandardErrorEncoding = encoding ?? Encoding.GetEncoding((int)GetOEMCP()),
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} n'a pas démarré.");
        var output = new StringBuilder();
        void OnLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            var clean = line.Replace("\0", string.Empty).Trim();
            // Output and error lines arrive on two threads at once: report them one at a time, in arrival order.
            lock (output)
            {
                output.AppendLine(clean);
                progress?.Report(clean);
            }
        }

        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }

            throw;
        }

        return (p.ExitCode, output.ToString());
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetOEMCP();
}

internal sealed class RealVolumes : IVolumeMaintenance
{
    public DriveMedia MediaOf(char driveLetter)
    {
        var letter = char.ToUpperInvariant(driveLetter);
        var partition = Wmi.Rows(Wmi.Storage, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition")
            .FirstOrDefault(p => p.Raw("DriveLetter") is char c && char.ToUpperInvariant(c) == letter);
        if (partition?.Long("DiskNumber") is not { } disk)
        {
            return DriveMedia.Unknown;
        }

        var media = Wmi.Rows(Wmi.Storage, $"SELECT MediaType FROM MSFT_PhysicalDisk WHERE DeviceId = '{disk}'").FirstOrDefault()?.Long("MediaType");
        return media switch
        {
            3 => DriveMedia.Hdd,
            4 => DriveMedia.Ssd,
            _ => DriveMedia.Unknown,
        };
    }

    public async Task<StepResult> OptimizeAsync(char driveLetter, VolumeOptimization mode, IProgress<string>? progress, CancellationToken ct)
    {
        var drive = char.ToUpperInvariant(driveLetter) + ":";
        string[] args = mode switch
        {
            VolumeOptimization.ReTrim => [drive, "/L", "/U", "/V"],
            VolumeOptimization.Defrag => [drive, "/O", "/U", "/V"],
            _ => [drive, "/A", "/U", "/V"],
        };
        var (code, output) = await SystemTool.RunAsync("defrag.exe", args, null, progress, ct).ConfigureAwait(false);
        var last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? string.Empty;
        return code == 0 ? StepResult.Ok($"{mode} de {drive} terminé. {last}") : StepResult.Fail($"defrag.exe a renvoyé {code}. {last}");
    }
}

internal sealed class RealRepair : ISystemRepair
{
    public async Task<ToolRunResult> RunAsync(RepairTool tool, char? drive, IProgress<string>? progress, CancellationToken ct)
    {
        var (exe, args, enc) = tool switch
        {
            RepairTool.SfcVerifyOnly => ("sfc.exe", new[] { "/verifyonly" }, Encoding.Unicode),
            RepairTool.SfcScanNow => ("sfc.exe", new[] { "/scannow" }, Encoding.Unicode),
            RepairTool.DismCheckHealth => ("dism.exe", new[] { "/Online", "/Cleanup-Image", "/CheckHealth" }, null),
            RepairTool.DismScanHealth => ("dism.exe", new[] { "/Online", "/Cleanup-Image", "/ScanHealth" }, null),
            RepairTool.DismRestoreHealth => ("dism.exe", new[] { "/Online", "/Cleanup-Image", "/RestoreHealth" }, null),
            RepairTool.ChkdskScan => ("chkdsk.exe", new[] { $"{char.ToUpperInvariant(drive ?? 'C')}:", "/scan" }, null),
            _ => throw new ArgumentOutOfRangeException(nameof(tool)),
        };
        var (code, output) = await SystemTool.RunAsync(exe, args, enc, progress, ct).ConfigureAwait(false);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var summary = string.Join(" ", lines.Where(l => !l.Contains('%') && l.Length > 12).TakeLast(2));
        return new ToolRunResult(code, summary, output, false);
    }
}

internal sealed class RealRestorePoints : IRestorePoints
{
    public bool IsProtectionEnabled()
    {
        var q = Wmi.Query(@"root\default", "SELECT * FROM SystemRestoreConfig");
        if (q.Error is not null)
        {
            return List().Count > 0;
        }

        return q.Rows.FirstOrDefault()?.Long("RPSessionInterval") != 0 || List().Count > 0;
    }

    public IReadOnlyList<RestorePointInfo> List() =>
        [.. Wmi.Rows(@"root\default", "SELECT SequenceNumber, Description, CreationTime FROM SystemRestore")
            .Select(r => new RestorePointInfo((uint)(r.Long("SequenceNumber") ?? 0), r.Str("Description") ?? string.Empty, r.Date("CreationTime") ?? DateTimeOffset.MinValue))
            .OrderBy(r => r.CreatedAt)];

    public Task<StepResult> CreateAsync(string description, CancellationToken ct) => Task.Run(() =>
    {
        using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
        using var inParams = cls.GetMethodParameters("CreateRestorePoint");
        inParams["Description"] = description;
        inParams["RestorePointType"] = 12u; // MODIFY_SETTINGS
        inParams["EventType"] = 100u; // BEGIN_SYSTEM_CHANGE
        using var result = cls.InvokeMethod("CreateRestorePoint", inParams, null);
        var code = Convert.ToUInt32(result?["ReturnValue"] ?? 1u);
        return code == 0 ? StepResult.Ok("Demande de point de restauration acceptée.") : StepResult.Fail($"CreateRestorePoint a renvoyé {code}.");
    }, ct);
}

internal sealed class RealFileCleaner : IFileCleaner
{
    public string RootOf(CleanupTarget target) => target switch
    {
        CleanupTarget.UserTemp => Path.GetTempPath(),
        CleanupTarget.WindowsTemp => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"),
        CleanupTarget.WindowsUpdateDownloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download"),
        CleanupTarget.CrashDumps => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps"),
        CleanupTarget.ThumbnailCache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer"),
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };

    public IReadOnlyList<CleanupCandidate> Scan(CleanupTarget target, TimeSpan minimumAge)
    {
        var root = RootOf(target);
        var list = new List<CleanupCandidate>();
        if (!Directory.Exists(root))
        {
            return list;
        }

        var limit = DateTime.UtcNow - minimumAge;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            foreach (var e in entries)
            {
                // Never follow junctions or symbolic links: they can point at personal folders.
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if (e is DirectoryInfo d)
                {
                    if (target != CleanupTarget.ThumbnailCache)
                    {
                        stack.Push(d.FullName);
                    }

                    continue;
                }

                if (target == CleanupTarget.ThumbnailCache && !(e.Name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (e is FileInfo f && f.LastWriteTimeUtc < limit)
                {
                    list.Add(new CleanupCandidate(f.FullName, f.Length, new DateTimeOffset(f.LastWriteTimeUtc)));
                }
            }
        }

        return list;
    }

    public CleanupReport Delete(CleanupTarget target, IReadOnlyList<CleanupCandidate> candidates)
    {
        var root = RootOf(target);
        int deleted = 0, skipped = 0;
        long freed = 0;
        var errors = new List<string>();
        foreach (var c in candidates)
        {
            try
            {
                var info = new FileInfo(c.Path);
                if (!PathGuard.IsInside(c.Path, root) || !info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    Ancestors(info.Directory, root).Any(d => (d.Attributes & FileAttributes.ReparsePoint) != 0))
                {
                    skipped++;
                    continue;
                }

                var len = info.Length;
                info.Attributes = FileAttributes.Normal;
                info.Delete();
                deleted++;
                freed += len;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or protected: left alone, this is expected for temp files.
                skipped++;
                if (errors.Count < 10)
                {
                    errors.Add($"{Path.GetFileName(c.Path)} : {ex.Message}");
                }
            }
        }

        return new CleanupReport(deleted, freed, skipped, errors);
    }

    private static IEnumerable<DirectoryInfo> Ancestors(DirectoryInfo? dir, string root)
    {
        var r = Path.GetFullPath(root).TrimEnd('\\');
        while (dir is not null && dir.FullName.TrimEnd('\\').Length > r.Length)
        {
            yield return dir;
            dir = dir.Parent;
        }
    }
}

internal sealed class RealProcesses : IProcessTuning
{
    public string Stop(int pid, TimeSpan grace)
    {
        using var p = Process.GetProcessById(pid);
        // A program with a window gets the same request as its close button: it can save its work first.
        if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow() && p.WaitForExit(grace))
        {
            return "Fermé normalement.";
        }

        p.Kill(entireProcessTree: false);
        if (!p.WaitForExit(TimeSpan.FromSeconds(5)))
        {
            throw new InvalidOperationException("Le processus ne s'est pas arrêté.");
        }

        return "Arrêté de force (il ne s'est pas fermé de lui-même).";
    }

    public ProcessPriority? GetPriority(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.PriorityClass switch
            {
                ProcessPriorityClass.Idle => ProcessPriority.Idle,
                ProcessPriorityClass.BelowNormal => ProcessPriority.BelowNormal,
                ProcessPriorityClass.AboveNormal => ProcessPriority.AboveNormal,
                ProcessPriorityClass.High => ProcessPriority.High,
                ProcessPriorityClass.RealTime => null,
                _ => ProcessPriority.Normal,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public void SetPriority(int pid, ProcessPriority priority)
    {
        using var p = Process.GetProcessById(pid);
        p.PriorityClass = priority switch
        {
            ProcessPriority.Idle => ProcessPriorityClass.Idle,
            ProcessPriority.BelowNormal => ProcessPriorityClass.BelowNormal,
            ProcessPriority.AboveNormal => ProcessPriorityClass.AboveNormal,
            ProcessPriority.High => ProcessPriorityClass.High,
            _ => ProcessPriorityClass.Normal,
        };
    }

    public long? GetAffinity(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessorAffinity.ToInt64();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public void SetAffinity(int pid, long mask)
    {
        using var p = Process.GetProcessById(pid);
        p.ProcessorAffinity = new IntPtr(mask);
    }

    public string? NameOf(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

internal sealed class RealNetwork : INetworkMaintenance
{
    public async Task<StepResult> FlushDnsAsync(CancellationToken ct)
    {
        var (code, output) = await SystemTool.RunAsync("ipconfig.exe", ["/flushdns"], null, null, ct).ConfigureAwait(false);
        return code == 0 ? StepResult.Ok("Cache DNS vidé.") : StepResult.Fail(output.Trim());
    }
}

/// <summary>
/// winget at its fixed place (App Installer alias in the user's WindowsApps folder), with fixed argument shapes:
/// export, list one exact identifier, install or uninstall one exact identifier from the winget catalog.
/// </summary>
internal sealed class RealPackages : IPackageManager
{
    private static string Exe => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");

    public bool IsAvailable => File.Exists(Exe);

    private static Task<(int ExitCode, string Output)> Run(IReadOnlyList<string> args, IProgress<string>? progress, CancellationToken ct) =>
        SystemTool.RunFileAsync(Exe, args, Encoding.UTF8, progress, ct);

    public async Task<PackageInventory> InventoryAsync(CancellationToken ct)
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"vigie-winget-{Guid.NewGuid():N}.json");
        try
        {
            var (code, output) = await Run(["export", "-o", file, "--source", "winget", "--disable-interactivity"], null, ct).ConfigureAwait(false);
            if (code != 0 || !File.Exists(file))
            {
                throw new InvalidOperationException("winget n'a pas pu lister les applications : " + LastLine(output));
            }

            var ids = WingetText.ExportedIds(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
            var notInCatalog = WingetText.NotInCatalog(output);
            var (_, list) = await Run(["list", "--source", "winget", "--disable-interactivity"], null, ct).ConfigureAwait(false);
            var names = WingetText.Names(list, ids);
            return new PackageInventory([.. ids.Select(id => new InstalledPackage(id, names.TryGetValue(id, out var n) ? n : id))], notInCatalog);
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    public async Task<bool> IsInstalledAsync(string id, CancellationToken ct)
    {
        var (code, _) = await Run(["list", "--id", id, "--exact", "--source", "winget", "--disable-interactivity"], null, ct).ConfigureAwait(false);
        return code == 0;
    }

    public async Task<ToolRunResult> InstallAsync(string id, IProgress<string>? progress, CancellationToken ct)
    {
        var (code, output) = await Run(["install", "--id", id, "--exact", "--source", "winget", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], progress, ct).ConfigureAwait(false);
        return new ToolRunResult(code, LastLine(output), output, false);
    }

    public async Task<ToolRunResult> UninstallAsync(string id, IProgress<string>? progress, CancellationToken ct)
    {
        var (code, output) = await Run(["uninstall", "--id", id, "--exact", "--source", "winget", "--silent", "--disable-interactivity"], progress, ct).ConfigureAwait(false);
        return new ToolRunResult(code, LastLine(output), output, false);
    }

    public async Task<IReadOnlyList<PackageUpdate>> UpdatesAsync(CancellationToken ct)
    {
        var (code, output) = await Run(["upgrade", "--source", "winget", "--disable-interactivity"], null, ct).ConfigureAwait(false);
        var updates = WingetText.Updates(output);

        // A failed search must not read as « everything is up to date »: winget's own last words are shown instead.
        return updates.Count == 0 && code != 0 ? throw new InvalidOperationException("winget : " + LastLine(output)) : updates;
    }

    public async Task<string?> InstalledVersionAsync(string id, CancellationToken ct)
    {
        var (code, output) = await Run(["list", "--id", id, "--exact", "--source", "winget", "--disable-interactivity"], null, ct).ConfigureAwait(false);
        return code == 0 ? WingetText.ListedVersion(output, id) : null;
    }

    public async Task<ToolRunResult> UpgradeAsync(string id, IProgress<string>? progress, CancellationToken ct)
    {
        var (code, output) = await Run(["upgrade", "--id", id, "--exact", "--source", "winget", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], progress, ct).ConfigureAwait(false);
        return new ToolRunResult(code, LastLine(output), output, false);
    }

    public async Task<ToolRunResult> InstallVersionAsync(string id, string version, IProgress<string>? progress, CancellationToken ct)
    {
        var (code, output) = await Run(["install", "--id", id, "--exact", "--version", version, "--source", "winget", "--silent", "--force", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], progress, ct).ConfigureAwait(false);
        return new ToolRunResult(code, LastLine(output), output, false);
    }

    private static string LastLine(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => l.Any(char.IsLetter)) ?? "aucun message";
}

/// <summary>
/// The current user's Store packages through Windows PowerShell's Appx module, with three fixed commands. The only
/// values inserted are a package full name and a manifest path, both checked against strict patterns first.
/// </summary>
internal sealed partial class RealAppx : IAppxPackages
{
    private static string Exe => System.IO.Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public bool IsAvailable => File.Exists(Exe);

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9.\-]+_[0-9.]+_[A-Za-z0-9]+_[A-Za-z0-9.~\-]*_[a-z0-9]{13}$")]
    public static partial System.Text.RegularExpressions.Regex FullNamePattern();

    private static Task<(int ExitCode, string Output)> Run(string command, CancellationToken ct) =>
        SystemTool.RunFileAsync(Exe, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " + command], Encoding.UTF8, null, ct);

    public async Task<IReadOnlyList<AppxPackage>> ListAsync(CancellationToken ct)
    {
        var (code, output) = await Run("Get-AppxPackage | Where-Object { -not $_.IsFramework } | Select-Object Name,PackageFamilyName,PackageFullName,InstallLocation | ConvertTo-Json -Compress", ct).ConfigureAwait(false);
        if (code != 0)
        {
            throw new InvalidOperationException("Liste des applications du Store illisible.");
        }

        var json = output.Trim();
        if (json.Length == 0)
        {
            return [];
        }

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array ? [.. doc.RootElement.EnumerateArray()] : new List<System.Text.Json.JsonElement> { doc.RootElement };
        string? S(System.Text.Json.JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        return [.. items.Where(e => S(e, "Name") is not null && S(e, "PackageFullName") is not null)
            .Select(e => new AppxPackage(S(e, "Name")!, S(e, "PackageFamilyName") ?? string.Empty, S(e, "PackageFullName")!, S(e, "InstallLocation")))];
    }

    public async Task<ToolRunResult> RemoveAsync(string fullName, CancellationToken ct)
    {
        if (!FullNamePattern().IsMatch(fullName))
        {
            return new ToolRunResult(1, "Nom de paquet refusé.", string.Empty, false);
        }

        var (code, output) = await Run($"Remove-AppxPackage -Package '{fullName}'", ct).ConfigureAwait(false);
        return new ToolRunResult(code, code == 0 ? "Retirée." : LastLine(output), output, false);
    }

    public async Task<ToolRunResult> RegisterAsync(string manifestPath, CancellationToken ct)
    {
        var apps = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + System.IO.Path.DirectorySeparatorChar;
        var full = System.IO.Path.GetFullPath(manifestPath);
        if (!full.StartsWith(apps, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(System.IO.Path.DirectorySeparatorChar + "AppxManifest.xml", StringComparison.OrdinalIgnoreCase)
            || full.Contains('\'') || full.Contains('"') || full.Contains('`') || full.Contains('$'))
        {
            return new ToolRunResult(1, "Emplacement de paquet refusé.", string.Empty, false);
        }

        if (!File.Exists(full))
        {
            return new ToolRunResult(1, "Les fichiers de l'application ne sont plus sur le disque : réinstallez-la depuis le Microsoft Store.", string.Empty, false);
        }

        var (code, output) = await Run($"Add-AppxPackage -DisableDevelopmentMode -Register -Path '{full}'", ct).ConfigureAwait(false);
        return new ToolRunResult(code, code == 0 ? "Réinstallée." : LastLine(output), output, false);
    }

    private static string LastLine(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => l.Any(char.IsLetter)) ?? "aucun message";
}

/// <summary>Makes Windows re-read a setting just written in the registry, the way the Settings app does.</summary>
internal sealed class RealDesktop : IDesktopSettings
{
    private const uint SpiSetKeyboardSpeed = 0x000B;
    private const uint SpiSetKeyboardDelay = 0x0017;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpiSetMouseSpeed = 0x0071;
    private const uint SpiSetStickyKeys = 0x003B;
    private const uint SpifSendChange = 0x02;

    public void Refresh(DesktopArea area)
    {
        switch (area)
        {
            case DesktopArea.Theme:
                Broadcast("ImmersiveColorSet");
                break;
            case DesktopArea.Explorer:
                Broadcast("TraySettings");
                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                break;
            case DesktopArea.Mouse:
                if (Number(@"Control Panel\Mouse", "MouseThreshold1") is { } t1 && Number(@"Control Panel\Mouse", "MouseThreshold2") is { } t2 && Number(@"Control Panel\Mouse", "MouseSpeed") is { } speed)
                {
                    var values = new[] { t1, t2, speed };
                    SystemParametersInfo(SpiSetMouse, 0, values, SpifSendChange);
                }

                if (Number(@"Control Panel\Mouse", "MouseSensitivity") is { } sensitivity)
                {
                    SystemParametersInfo(SpiSetMouseSpeed, 0, (IntPtr)sensitivity, SpifSendChange);
                }

                break;
            case DesktopArea.Keyboard:
                if (Number(@"Control Panel\Keyboard", "KeyboardDelay") is { } delay)
                {
                    SystemParametersInfo(SpiSetKeyboardDelay, (uint)delay, IntPtr.Zero, SpifSendChange);
                }

                if (Number(@"Control Panel\Keyboard", "KeyboardSpeed") is { } rate)
                {
                    SystemParametersInfo(SpiSetKeyboardSpeed, (uint)rate, IntPtr.Zero, SpifSendChange);
                }

                break;
            case DesktopArea.StickyKeys:
                if (Number(@"Control Panel\Accessibility\StickyKeys", "Flags") is { } flags)
                {
                    var sk = new StickyKeys { Size = (uint)Marshal.SizeOf<StickyKeys>(), Flags = (uint)flags };
                    SystemParametersInfo(SpiSetStickyKeys, sk.Size, ref sk, SpifSendChange);
                }

                break;
        }
    }

    private static int? Number(string key, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key);
        return k?.GetValue(name) is string s && int.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static void Broadcast(string area) => SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, area, 0x0002, 1000, out _);

    [StructLayout(LayoutKind.Sequential)]
    private struct StickyKeys
    {
        public uint Size;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SystemParametersInfo(uint action, uint param, int[] values, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref StickyKeys value, uint winIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
