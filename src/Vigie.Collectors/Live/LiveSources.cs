using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Vigie.Collectors.Nvidia;
using Vigie.Core.Model;

namespace Vigie.Collectors.Live;

/// <summary>A periodic source of measurements. Never throws from <see cref="Read"/>: a failure marks it unavailable.</summary>
public interface ILiveSource : IDisposable
{
    string Name { get; }

    bool IsAvailable { get; }

    string? UnavailableReason { get; }

    IReadOnlyList<SensorReading> Read(DateTimeOffset now);
}

public abstract class LiveSourceBase : ILiveSource
{
    public abstract string Name { get; }

    public bool IsAvailable { get; protected set; } = true;

    public string? UnavailableReason { get; protected set; }

    public IReadOnlyList<SensorReading> Read(DateTimeOffset now)
    {
        if (!IsAvailable)
        {
            return [];
        }

        try
        {
            return ReadCore(now);
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            UnavailableReason = ex.Message;
            return [];
        }
    }

    public virtual void Dispose() => GC.SuppressFinalize(this);

    protected abstract IReadOnlyList<SensorReading> ReadCore(DateTimeOffset now);

    protected static double Clamp(double v, double min = 0, double max = 100) => Math.Max(min, Math.Min(max, v));
}

/// <summary>CPU load and effective clock from "Processor Information" counters (same method as the Task Manager).</summary>
public sealed class CpuCounterSource : LiveSourceBase
{
    private const string Src = "Compteurs Windows (Processor Information)";
    private readonly PerformanceCounter? _utility;
    private readonly PerformanceCounter? _performance;
    private readonly PerformanceCounter? _nominal;
    private readonly PerformanceCounter? _limit;
    private readonly List<(string Instance, PerformanceCounter Utility, PerformanceCounter Performance)> _cores = [];

    public CpuCounterSource()
    {
        try
        {
            const string cat = "Processor Information";
            _utility = new PerformanceCounter(cat, "% Processor Utility", "_Total", true);
            _performance = new PerformanceCounter(cat, "% Processor Performance", "_Total", true);
            _nominal = new PerformanceCounter(cat, "Processor Frequency", "_Total", true);
            var instances = new PerformanceCounterCategory(cat).GetInstanceNames()
                .Where(i => !i.EndsWith("_Total", StringComparison.Ordinal))
                .Select(i => (Name: i, Parts: i.Split(',')))
                .Where(x => x.Parts.Length == 2 && int.TryParse(x.Parts[1], out _))
                .OrderBy(x => int.Parse(x.Parts[0])).ThenBy(x => int.Parse(x.Parts[1]))
                .Select(x => x.Name);
            foreach (var i in instances)
            {
                _cores.Add((i, new PerformanceCounter(cat, "% Processor Utility", i, true), new PerformanceCounter(cat, "% Processor Performance", i, true)));
            }

            _utility.NextValue();
            _performance.NextValue();
            try
            {
                // How much of its nominal performance the processor may give right now: below 100 %, something
                // (temperature, power budget, power plan, firmware) holds it back.
                _limit = new PerformanceCounter(cat, "% Performance Limit", "_Total", true);
                _limit.NextValue();
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                _limit = null;
            }

            foreach (var c in _cores)
            {
                c.Utility.NextValue();
                c.Performance.NextValue();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            IsAvailable = false;
            UnavailableReason = "Compteurs de performance processeur indisponibles : " + ex.Message;
        }
    }

    public override string Name => "Processeur (compteurs)";

    public string CpuName { get; set; } = "Processeur";

    protected override IReadOnlyList<SensorReading> ReadCore(DateTimeOffset now)
    {
        var nominal = _nominal!.NextValue();
        var list = new List<SensorReading>
        {
            R("cpu.load", "Charge totale", SensorKind.Load, Clamp(_utility!.NextValue()), "%", now),
        };
        var perf = _performance!.NextValue();
        list.Add(R("cpu.clock.effective", "Fréquence effective moyenne", SensorKind.Clock, nominal * perf / 100.0, "MHz", now));
        if (_limit is not null)
        {
            list.Add(R("cpu.perfLimit", "Limite de performance (100 % = aucune limite)", SensorKind.Load, _limit.NextValue(), "%", now));
        }
        var index = 0;
        foreach (var (_, utility, performance) in _cores)
        {
            list.Add(R($"cpu.thread{index}.load", $"Thread {index}", SensorKind.Load, Clamp(utility.NextValue()), "%", now));
            list.Add(R($"cpu.thread{index}.clock", $"Thread {index}", SensorKind.Clock, nominal * performance.NextValue() / 100.0, "MHz", now));
            index++;
        }

        return list;
    }

    private SensorReading R(string id, string label, SensorKind kind, double value, string unit, DateTimeOffset now) =>
        new(id, ComponentCategory.Cpu, CpuName, kind, label, value, unit, Src, now);

    public override void Dispose()
    {
        _utility?.Dispose();
        _performance?.Dispose();
        _nominal?.Dispose();
        foreach (var c in _cores)
        {
            c.Utility.Dispose();
            c.Performance.Dispose();
        }

        base.Dispose();
    }
}

/// <summary>Physical memory, commit charge and page file usage.</summary>
public sealed partial class MemorySource : LiveSourceBase
{
    private const string Src = "GlobalMemoryStatusEx + compteurs Memory";
    private readonly PerformanceCounter? _committed;
    private readonly PerformanceCounter? _limit;
    private readonly PerformanceCounter? _cache;
    private readonly PerformanceCounter? _pagefile;

    public MemorySource()
    {
        try
        {
            _committed = new PerformanceCounter("Memory", "Committed Bytes", true);
            _limit = new PerformanceCounter("Memory", "Commit Limit", true);
            _cache = new PerformanceCounter("Memory", "Cache Bytes", true);
            _pagefile = new PerformanceCounter("Paging File", "% Usage", "_Total", true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            UnavailableReason = "Compteurs mémoire partiels : " + ex.Message;
        }
    }

    public override string Name => "Mémoire";

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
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
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    protected override IReadOnlyList<SensorReading> ReadCore(DateTimeOffset now)
    {
        var s = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref s))
        {
            throw new InvalidOperationException("GlobalMemoryStatusEx a échoué.");
        }

        var list = new List<SensorReading>
        {
            R("mem.load", "Mémoire utilisée", SensorKind.Load, s.MemoryLoad, "%", now),
            R("mem.used", "Mémoire utilisée", SensorKind.Memory, (s.TotalPhys - s.AvailPhys) / 1073741824.0, "Go", now),
            R("mem.available", "Mémoire disponible", SensorKind.Memory, s.AvailPhys / 1073741824.0, "Go", now),
            R("mem.total", "Mémoire totale (visible par Windows)", SensorKind.Memory, s.TotalPhys / 1073741824.0, "Go", now),
        };
        if (_committed is not null && _limit is not null)
        {
            list.Add(R("mem.committed", "Mémoire engagée", SensorKind.Memory, _committed.NextValue() / 1073741824.0, "Go", now));
            list.Add(R("mem.commitLimit", "Limite d'engagement", SensorKind.Memory, _limit.NextValue() / 1073741824.0, "Go", now));
        }

        if (_cache is not null)
        {
            list.Add(R("mem.cache", "Cache système", SensorKind.Memory, _cache.NextValue() / 1073741824.0, "Go", now));
        }

        if (_pagefile is not null)
        {
            list.Add(R("mem.pagefile", "Fichier d'échange utilisé", SensorKind.Load, _pagefile.NextValue(), "%", now));
        }

        return list;
    }

    private static SensorReading R(string id, string label, SensorKind kind, double value, string unit, DateTimeOffset now) =>
        new(id, ComponentCategory.Memory, "Mémoire vive", kind, label, value, unit, Src, now);

    public override void Dispose()
    {
        _committed?.Dispose();
        _limit?.Dispose();
        _cache?.Dispose();
        _pagefile?.Dispose();
        base.Dispose();
    }
}

/// <summary>Per physical disk activity, throughput and latency.</summary>
public sealed class DiskSource : LiveSourceBase
{
    private const string Src = "Compteurs Windows (PhysicalDisk)";
    private readonly List<(string Instance, PerformanceCounter Idle, PerformanceCounter Read, PerformanceCounter Write, PerformanceCounter Latency)> _disks = [];

    public DiskSource()
    {
        try
        {
            var cat = new PerformanceCounterCategory("PhysicalDisk");
            foreach (var i in cat.GetInstanceNames().Where(i => i != "_Total").OrderBy(i => i))
            {
                var c = (i,
                    new PerformanceCounter("PhysicalDisk", "% Idle Time", i, true),
                    new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", i, true),
                    new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", i, true),
                    new PerformanceCounter("PhysicalDisk", "Avg. Disk sec/Transfer", i, true));
                c.Item2.NextValue();
                c.Item3.NextValue();
                c.Item4.NextValue();
                c.Item5.NextValue();
                _disks.Add(c);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            IsAvailable = false;
            UnavailableReason = "Compteurs disque indisponibles : " + ex.Message;
        }
    }

    public override string Name => "Disques (compteurs)";

    protected override IReadOnlyList<SensorReading> ReadCore(DateTimeOffset now)
    {
        var list = new List<SensorReading>();
        foreach (var (instance, idle, read, write, latency) in _disks)
        {
            var key = instance.Split(' ')[0];
            var name = $"Disque {instance}";
            list.Add(new SensorReading($"disk{key}.active", ComponentCategory.Storage, name, SensorKind.Load, "Activité", Clamp(100 - idle.NextValue()), "%", Src, now));
            list.Add(new SensorReading($"disk{key}.read", ComponentCategory.Storage, name, SensorKind.Throughput, "Lecture", read.NextValue() / 1048576.0, "Mo/s", Src, now));
            list.Add(new SensorReading($"disk{key}.write", ComponentCategory.Storage, name, SensorKind.Throughput, "Écriture", write.NextValue() / 1048576.0, "Mo/s", Src, now));
            list.Add(new SensorReading($"disk{key}.latency", ComponentCategory.Storage, name, SensorKind.Other, "Latence moyenne", latency.NextValue() * 1000.0, "ms", Src, now));
        }

        return list;
    }

    public override void Dispose()
    {
        foreach (var d in _disks)
        {
            d.Idle.Dispose();
            d.Read.Dispose();
            d.Write.Dispose();
            d.Latency.Dispose();
        }

        base.Dispose();
    }
}

/// <summary>Throughput of physical network adapters, from interface byte counters.</summary>
public sealed class NetworkSource : LiveSourceBase
{
    private const string Src = "NetworkInterface (statistiques IP)";
    private readonly Dictionary<string, (long Rx, long Tx, DateTimeOffset At)> _last = [];
    private HashSet<string> _physical = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _physicalAt = DateTimeOffset.MinValue;

    public override string Name => "Réseau";

    /// <summary>Only real adapters count: Hyper-V switches, tunnels and WAN miniports would double the traffic.</summary>
    private void RefreshPhysical(DateTimeOffset now)
    {
        if (now - _physicalAt < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _physicalAt = now;
        _physical = new HashSet<string>(
            Wmi.Rows(Wmi.StandardCimv2, "SELECT DeviceID, HardwareInterface FROM MSFT_NetAdapter WHERE HardwareInterface = TRUE")
                .Select(r => r.Str("DeviceID")).OfType<string>(),
            StringComparer.OrdinalIgnoreCase);
    }

    protected override IReadOnlyList<SensorReading> ReadCore(DateTimeOffset now)
    {
        RefreshPhysical(now);
        var list = new List<SensorReading>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || !_physical.Contains(n.Id))
            {
                continue;
            }

            var s = n.GetIPStatistics();
            if (_last.TryGetValue(n.Id, out var prev))
            {
                var dt = (now - prev.At).TotalSeconds;
                if (dt > 0)
                {
                    list.Add(new SensorReading($"net.{n.Id}.rx", ComponentCategory.Network, n.Name, SensorKind.Throughput, "Réception", Math.Max(0, (s.BytesReceived - prev.Rx) * 8 / dt / 1e6), "Mbit/s", Src, now));
                    list.Add(new SensorReading($"net.{n.Id}.tx", ComponentCategory.Network, n.Name, SensorKind.Throughput, "Émission", Math.Max(0, (s.BytesSent - prev.Tx) * 8 / dt / 1e6), "Mbit/s", Src, now));
                }
            }

            _last[n.Id] = (s.BytesReceived, s.BytesSent, now);
        }

        return list;
    }
}

/// <summary>NVIDIA GPUs through NVML: load, clocks, temperature, power, fans, VRAM and the reasons clocks are held back.</summary>
public sealed class NvidiaSource : LiveSourceBase
{
    private const string Src = "NVML (pilote NVIDIA)";
    private readonly Nvml? _nvml;
    private readonly List<(IntPtr Handle, string Name)> _devices = [];

    public NvidiaSource()
    {
        _nvml = Nvml.TryOpen();
        if (_nvml is null)
        {
            IsAvailable = false;
            UnavailableReason = Nvml.LastError;
            return;
        }

        for (var i = 0; i < _nvml.DeviceCount(); i++)
        {
            if (_nvml.Device(i) is { } h)
            {
                _devices.Add((h, _nvml.Name(h) ?? $"GPU NVIDIA {i}"));
            }
        }

        if (_devices.Count == 0)
        {
            IsAvailable = false;
            UnavailableReason = "Aucun GPU NVIDIA renvoyé par NVML.";
        }
    }

    public override string Name => "GPU NVIDIA (NVML)";

    protected override IReadOnlyList<SensorReading> ReadCore(DateTimeOffset now)
    {
        var list = new List<SensorReading>();
        for (var i = 0; i < _devices.Count; i++)
        {
            var (h, name) = _devices[i];
            var p = $"gpu{i}";
            void Add(string id, string label, SensorKind kind, double? value, string unit) =>
                list.Add(new SensorReading($"{p}.{id}", ComponentCategory.Gpu, name, kind, label, value, unit, Src, now));

            var util = _nvml!.UtilizationPercent(h);
            var mem = _nvml.Memory(h);
            Add("load", "Utilisation GPU", SensorKind.Load, util?.Gpu, "%");
            Add("memctrl", "Contrôleur mémoire", SensorKind.Load, util?.Memory, "%");
            Add("temp", "Température GPU", SensorKind.Temperature, _nvml.TemperatureC(h), "°C");
            Add("power", "Consommation", SensorKind.Power, _nvml.PowerW(h), "W");
            Add("powerLimit", "Limite de puissance", SensorKind.Power, _nvml.PowerLimitW(h), "W");
            Add("clock.core", "Fréquence GPU", SensorKind.Clock, _nvml.ClockMHz(h, Nvml.Clock.Graphics), "MHz");
            Add("clock.mem", "Fréquence mémoire", SensorKind.Clock, _nvml.ClockMHz(h, Nvml.Clock.Memory), "MHz");
            Add("fan", "Ventilateurs", SensorKind.Fan, _nvml.FanPercent(h), "%");
            Add("vram.used", "VRAM utilisée", SensorKind.Memory, mem is { } m ? m.Used / 1073741824.0 : null, "Go");
            Add("vram.total", "VRAM totale", SensorKind.Memory, mem is { } t ? t.Total / 1073741824.0 : null, "Go");
            Add("pstate", "État de performance (P-state)", SensorKind.Level, _nvml.PerformanceState(h), "P");
            Add("pcie.gen", "Génération PCIe actuelle", SensorKind.Level, _nvml.PcieGeneration(h), "");
            Add("limiters", "Limiteurs de fréquence actifs", SensorKind.Other, _nvml.ClockReasons(h) is { } r ? (double)(ulong)r : null, "flags");
        }

        return list;
    }

    public static IReadOnlyList<string> DescribeLimiters(double? flags)
    {
        if (flags is null)
        {
            return [];
        }

        var r = (Nvml.ClockEventReasons)(ulong)flags.Value;
        var list = new List<string>();
        if (r.HasFlag(Nvml.ClockEventReasons.GpuIdle))
        {
            list.Add("Repos (normal)");
        }

        if (r.HasFlag(Nvml.ClockEventReasons.SwPowerCap))
        {
            list.Add("Limite de puissance");
        }

        if (r.HasFlag(Nvml.ClockEventReasons.SwThermalSlowdown) || r.HasFlag(Nvml.ClockEventReasons.HwThermalSlowdown))
        {
            list.Add("Limite thermique");
        }

        if (r.HasFlag(Nvml.ClockEventReasons.HwSlowdown) || r.HasFlag(Nvml.ClockEventReasons.HwPowerBrakeSlowdown))
        {
            list.Add("Ralentissement matériel (alimentation / signal externe)");
        }

        if (r.HasFlag(Nvml.ClockEventReasons.ApplicationsClocksSetting))
        {
            list.Add("Fréquences imposées par une application");
        }

        if (r.HasFlag(Nvml.ClockEventReasons.DisplayClockSetting))
        {
            list.Add("Réglage d'horloge d'affichage");
        }

        const ulong known = 0x1FF;
        var unknown = (ulong)r & ~known;
        if (unknown != 0)
        {
            list.Add($"Motif non documenté par NVML (0x{unknown:X})");
        }

        return list;
    }

    public override void Dispose()
    {
        _nvml?.Dispose();
        base.Dispose();
    }
}
