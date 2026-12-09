using System.Text;
using System.Text.Json;

namespace Vigie.Core.Operations;

/// <summary>Everything an operation may touch. Real and simulated implementations share this surface.</summary>
public interface ISystemContext
{
    ExecutionMode Mode { get; }

    bool IsElevated { get; }

    IRegistryStore Registry { get; }

    IPowerPlans Power { get; }

    IVolumeMaintenance Volumes { get; }

    ISystemRepair Repair { get; }

    IRestorePoints RestorePoints { get; }

    IFileCleaner Files { get; }

    IProcessTuning Processes { get; }

    INetworkMaintenance Network { get; }

    IScheduledTasks Tasks { get; }

    /// <summary>Applications from the winget catalog. Contexts that do not offer it report winget as missing.</summary>
    IPackageManager Packages => UnavailablePackages.Instance;

    /// <summary>Tells Windows a desktop setting changed in the registry, so it shows without signing out.</summary>
    IDesktopSettings Desktop => NoDesktopRefresh.Instance;

    /// <summary>Microsoft Store packages of the current user. Contexts that do not offer it report them as unavailable.</summary>
    IAppxPackages Appx => UnavailableAppx.Instance;
}

public enum RegistryRoot
{
    CurrentUser,
    LocalMachine,
}

public enum RegValueKind
{
    String,
    ExpandString,
    DWord,
    QWord,
    Binary,
    MultiString,
}

/// <summary>A registry value with a lossless text form, used in backups and the journal.</summary>
public sealed record RegValue(RegValueKind Kind, string? Text = null, long? Number = null, byte[]? Bytes = null, string[]? Multi = null)
{
    public const string Absent = "<absent>";

    public static RegValue DWord(int value) => new(RegValueKind.DWord, Number: (uint)value);

    public static RegValue DWordU(uint value) => new(RegValueKind.DWord, Number: value);

    public static RegValue Str(string value) => new(RegValueKind.String, Text: value);

    public static RegValue Bin(byte[] value) => new(RegValueKind.Binary, Bytes: value);

    public string Serialize() => Kind switch
    {
        RegValueKind.String => "sz:" + Text,
        RegValueKind.ExpandString => "expand:" + Text,
        RegValueKind.DWord => "dword:" + Number,
        RegValueKind.QWord => "qword:" + Number,
        RegValueKind.Binary => "bin:" + Convert.ToBase64String(Bytes ?? []),
        RegValueKind.MultiString => "multi:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Multi ?? []))),
        _ => throw new NotSupportedException(Kind.ToString()),
    };

    public static string Serialize(RegValue? value) => value?.Serialize() ?? Absent;

    public static RegValue? Parse(string? text)
    {
        if (text is null || text == Absent)
        {
            return null;
        }

        var i = text.IndexOf(':');
        if (i < 0)
        {
            throw new FormatException("Invalid registry backup value.");
        }

        var (prefix, body) = (text[..i], text[(i + 1)..]);
        return prefix switch
        {
            "sz" => new RegValue(RegValueKind.String, Text: body),
            "expand" => new RegValue(RegValueKind.ExpandString, Text: body),
            "dword" => new RegValue(RegValueKind.DWord, Number: long.Parse(body)),
            "qword" => new RegValue(RegValueKind.QWord, Number: long.Parse(body)),
            "bin" => new RegValue(RegValueKind.Binary, Bytes: Convert.FromBase64String(body)),
            "multi" => new RegValue(RegValueKind.MultiString, Multi: JsonSerializer.Deserialize<string[]>(Encoding.UTF8.GetString(Convert.FromBase64String(body)))),
            _ => throw new FormatException($"Unknown registry kind {prefix}."),
        };
    }

    public bool SameAs(RegValue? other) => other is not null && Serialize() == other.Serialize();
}

public interface IRegistryStore
{
    RegValue? Get(RegistryRoot root, string key, string name);

    void Set(RegistryRoot root, string key, string name, RegValue value);

    void Delete(RegistryRoot root, string key, string name);

    IReadOnlyList<string> ValueNames(RegistryRoot root, string key);
}

public sealed record PowerPlan(Guid Id, string Name, bool IsActive, bool IsBuiltIn);

public interface IPowerPlans
{
    IReadOnlyList<PowerPlan> List();

    Guid GetActive();

    void SetActive(Guid id);

    /// <summary>Whether hibernation (and its hiberfil.sys file) is on, or null when Windows does not say.</summary>
    bool? HibernationEnabled => null;

    /// <summary>Size of hiberfil.sys at the root of the system drive, or null when absent or unreadable.</summary>
    long? HibernationFileBytes => null;

    /// <summary>Turns hibernation on or off as « powercfg /hibernate » does (administrator rights).</summary>
    Task<StepResult> SetHibernationAsync(bool enabled, CancellationToken ct) => Task.FromResult(StepResult.Fail("Réglage de l'hibernation indisponible."));
}

public enum VolumeOptimization
{
    Analyze,
    ReTrim,
    Defrag,
}

public enum DriveMedia
{
    Unknown,
    Hdd,
    Ssd,
}

public interface IVolumeMaintenance
{
    DriveMedia MediaOf(char driveLetter);

    Task<StepResult> OptimizeAsync(char driveLetter, VolumeOptimization mode, IProgress<string>? progress, CancellationToken ct);
}

public enum RepairTool
{
    SfcVerifyOnly,
    SfcScanNow,
    DismCheckHealth,
    DismScanHealth,
    DismRestoreHealth,
    ChkdskScan,
}

public sealed record ToolRunResult(int ExitCode, string Summary, string Output, bool Simulated);

public interface ISystemRepair
{
    Task<ToolRunResult> RunAsync(RepairTool tool, char? drive, IProgress<string>? progress, CancellationToken ct);
}

public sealed record RestorePointInfo(uint SequenceNumber, string Description, DateTimeOffset CreatedAt);

public interface IRestorePoints
{
    bool IsProtectionEnabled();

    IReadOnlyList<RestorePointInfo> List();

    Task<StepResult> CreateAsync(string description, CancellationToken ct);
}

public enum CleanupTarget
{
    UserTemp,
    WindowsTemp,
    WindowsUpdateDownloads,
    CrashDumps,
    ThumbnailCache,
}

public sealed record CleanupCandidate(string Path, long Bytes, DateTimeOffset LastWrite);

public sealed record CleanupReport(int Deleted, long BytesFreed, int Skipped, IReadOnlyList<string> Errors);

public interface IFileCleaner
{
    /// <summary>The single folder a target is allowed to delete from. Nothing outside it is ever touched.</summary>
    string RootOf(CleanupTarget target);

    IReadOnlyList<CleanupCandidate> Scan(CleanupTarget target, TimeSpan minimumAge);

    CleanupReport Delete(CleanupTarget target, IReadOnlyList<CleanupCandidate> candidates);
}

public enum ProcessPriority
{
    Idle,
    BelowNormal,
    Normal,
    AboveNormal,
    High,
}

public interface IProcessTuning
{
    ProcessPriority? GetPriority(int pid);

    void SetPriority(int pid, ProcessPriority priority);

    long? GetAffinity(int pid);

    void SetAffinity(int pid, long mask);

    string? NameOf(int pid);

    /// <summary>Asks the program to close (as its window's close button would), then ends it if it is still running after the grace period.</summary>
    /// <returns>How it ended.</returns>
    string Stop(int pid, TimeSpan grace);
}

public interface INetworkMaintenance
{
    Task<StepResult> FlushDnsAsync(CancellationToken ct);
}

/// <summary>Windows Task Scheduler, limited to reading and toggling the Enabled flag of an existing task.</summary>
public interface IScheduledTasks
{
    /// <summary>Null when the task does not exist or cannot be read.</summary>
    bool? IsEnabled(string path);

    void SetEnabled(string path, bool enabled);
}

public sealed record InstalledPackage(string Id, string Name);

/// <summary>What winget sees on this PC: catalog packages, and installed programs it cannot match to its catalog.</summary>
public sealed record PackageInventory(IReadOnlyList<InstalledPackage> Packages, IReadOnlyList<string> NotInCatalog);

/// <summary>winget, limited to listing, installing and uninstalling one catalog package by its exact identifier.</summary>
public interface IPackageManager
{
    bool IsAvailable { get; }

    Task<PackageInventory> InventoryAsync(CancellationToken ct);

    Task<bool> IsInstalledAsync(string id, CancellationToken ct);

    Task<ToolRunResult> InstallAsync(string id, IProgress<string>? progress, CancellationToken ct);

    Task<ToolRunResult> UninstallAsync(string id, IProgress<string>? progress, CancellationToken ct);

    /// <summary>Newer versions the winget catalog offers for installed programs (exact versions only, as « winget upgrade »).</summary>
    Task<IReadOnlyList<PackageUpdate>> UpdatesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<PackageUpdate>>([]);

    /// <summary>Installed version of one exact identifier as winget reports it, or null when winget does not find it.</summary>
    Task<string?> InstalledVersionAsync(string id, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>Updates one exact identifier to the catalog's latest version.</summary>
    Task<ToolRunResult> UpgradeAsync(string id, IProgress<string>? progress, CancellationToken ct) => throw new InvalidOperationException("winget est absent.");

    /// <summary>Installs one exact version over the current one (used to go back after an update).</summary>
    Task<ToolRunResult> InstallVersionAsync(string id, string version, IProgress<string>? progress, CancellationToken ct) => throw new InvalidOperationException("winget est absent.");
}

/// <summary>One available update: installed version (may start with « &lt; » when only a bound is known) and the newer one.</summary>
public sealed record PackageUpdate(string Id, string Name, string Installed, string Available);

/// <summary>An installed Microsoft Store (MSIX/AppX) package of the current user.</summary>
public sealed record AppxPackage(string Name, string FamilyName, string FullName, string? InstallLocation);

/// <summary>The current user's Store packages: list them, remove one, register one back from its files on disk.</summary>
public interface IAppxPackages
{
    bool IsAvailable { get; }

    Task<IReadOnlyList<AppxPackage>> ListAsync(CancellationToken ct);

    Task<ToolRunResult> RemoveAsync(string fullName, CancellationToken ct);

    /// <summary>Registers a package back for the current user from its AppxManifest.xml (files kept by Windows).</summary>
    Task<ToolRunResult> RegisterAsync(string manifestPath, CancellationToken ct);
}

public sealed class UnavailableAppx : IAppxPackages
{
    public static UnavailableAppx Instance { get; } = new();

    public bool IsAvailable => false;

    public Task<IReadOnlyList<AppxPackage>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppxPackage>>([]);

    public Task<ToolRunResult> RemoveAsync(string fullName, CancellationToken ct) => throw new InvalidOperationException("Applications du Store indisponibles.");

    public Task<ToolRunResult> RegisterAsync(string manifestPath, CancellationToken ct) => throw new InvalidOperationException("Applications du Store indisponibles.");
}

public sealed class UnavailablePackages : IPackageManager
{
    public static UnavailablePackages Instance { get; } = new();

    public bool IsAvailable => false;

    public Task<PackageInventory> InventoryAsync(CancellationToken ct) => Task.FromResult(new PackageInventory([], []));

    public Task<bool> IsInstalledAsync(string id, CancellationToken ct) => Task.FromResult(false);

    public Task<ToolRunResult> InstallAsync(string id, IProgress<string>? progress, CancellationToken ct) => throw new InvalidOperationException("winget est absent.");

    public Task<ToolRunResult> UninstallAsync(string id, IProgress<string>? progress, CancellationToken ct) => throw new InvalidOperationException("winget est absent.");
}

/// <summary>Which part of the desktop re-reads its settings after a registry change.</summary>
public enum DesktopArea
{
    None,
    Theme,
    Explorer,
    Mouse,
    Keyboard,
    StickyKeys,
}

public interface IDesktopSettings
{
    void Refresh(DesktopArea area);
}

public sealed class NoDesktopRefresh : IDesktopSettings
{
    public static NoDesktopRefresh Instance { get; } = new();

    public void Refresh(DesktopArea area)
    {
    }
}
