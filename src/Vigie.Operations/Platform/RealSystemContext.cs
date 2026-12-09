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
}

/// <summary>Runs only fixed System32 tools with fixed argument shapes.</summary>
internal static class SystemTool
{
    static SystemTool() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Path(string exe) => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);

    public static async Task<(int ExitCode, string Output)> RunAsync(string exe, IReadOnlyList<string> args, Encoding? encoding, IProgress<string>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Path(exe))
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
