using System.Runtime.InteropServices;
using System.Text;

namespace Vigie.Collectors.Nvidia;

/// <summary>
/// Minimal binding to NVIDIA's Management Library (nvml.dll, installed in System32 by the GeForce driver).
/// Works without administrator rights. Every call returns null when the driver does not expose the value.
/// </summary>
public sealed partial class Nvml : IDisposable
{
    private const string Lib = "nvml.dll";
    private static readonly object InitGate = new();
    private static int _refs;
    private bool _disposed;

    private Nvml()
    {
    }

    [Flags]
    public enum ClockEventReasons : ulong
    {
        None = 0,
        GpuIdle = 0x1,
        ApplicationsClocksSetting = 0x2,
        SwPowerCap = 0x4,
        HwSlowdown = 0x8,
        SyncBoost = 0x10,
        SwThermalSlowdown = 0x20,
        HwThermalSlowdown = 0x40,
        HwPowerBrakeSlowdown = 0x80,
        DisplayClockSetting = 0x100,
    }

    public enum Clock : uint
    {
        Graphics = 0,
        Sm = 1,
        Memory = 2,
        Video = 3,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryInfo
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    public static string? LastError { get; private set; }

    /// <summary>Opens NVML, or returns null with <see cref="LastError"/> set (no NVIDIA driver, old driver...).</summary>
    public static Nvml? TryOpen()
    {
        lock (InitGate)
        {
            try
            {
                if (_refs == 0)
                {
                    var r = nvmlInit_v2();
                    if (r != 0)
                    {
                        LastError = $"nvmlInit a renvoyé {r}";
                        return null;
                    }
                }

                _refs++;
                return new Nvml();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                LastError = "nvml.dll absente : pas de pilote NVIDIA installé.";
                return null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (InitGate)
        {
            if (--_refs == 0)
            {
                nvmlShutdown();
            }
        }
    }

    public int DeviceCount() => nvmlDeviceGetCount_v2(out var n) == 0 ? (int)n : 0;

    public IntPtr? Device(int index) => nvmlDeviceGetHandleByIndex_v2((uint)index, out var h) == 0 ? h : null;

    public string? DriverVersion() => Text((b, n) => nvmlSystemGetDriverVersion(b, n));

    public string? Name(IntPtr d) => Text((b, n) => nvmlDeviceGetName(d, b, n));

    public string? VbiosVersion(IntPtr d) => Text((b, n) => nvmlDeviceGetVbiosVersion(d, b, n));

    public double? TemperatureC(IntPtr d) => nvmlDeviceGetTemperature(d, 0, out var t) == 0 ? t : null;

    public double? SlowdownThresholdC(IntPtr d) => nvmlDeviceGetTemperatureThreshold(d, 1, out var t) == 0 ? t : null;

    public double? PowerW(IntPtr d) => nvmlDeviceGetPowerUsage(d, out var mw) == 0 ? mw / 1000.0 : null;

    public double? PowerLimitW(IntPtr d) => nvmlDeviceGetEnforcedPowerLimit(d, out var mw) == 0 ? mw / 1000.0 : null;

    public double? DefaultPowerLimitW(IntPtr d) => nvmlDeviceGetPowerManagementDefaultLimit(d, out var mw) == 0 ? mw / 1000.0 : null;

    public double? ClockMHz(IntPtr d, Clock c) => nvmlDeviceGetClockInfo(d, c, out var v) == 0 ? v : null;

    public double? MaxClockMHz(IntPtr d, Clock c) => nvmlDeviceGetMaxClockInfo(d, c, out var v) == 0 ? v : null;

    public (double Gpu, double Memory)? UtilizationPercent(IntPtr d) =>
        nvmlDeviceGetUtilizationRates(d, out var u) == 0 ? (u.Gpu, u.Memory) : null;

    public (ulong Total, ulong Used, ulong Free)? Memory(IntPtr d) =>
        nvmlDeviceGetMemoryInfo(d, out var m) == 0 ? (m.Total, m.Used, m.Free) : null;

    public double? FanPercent(IntPtr d) => nvmlDeviceGetFanSpeed(d, out var f) == 0 ? f : null;

    public int? PcieGeneration(IntPtr d) => nvmlDeviceGetCurrPcieLinkGeneration(d, out var g) == 0 ? (int)g : null;

    public int? PcieMaxGeneration(IntPtr d) => nvmlDeviceGetMaxPcieLinkGeneration(d, out var g) == 0 ? (int)g : null;

    public int? PcieWidth(IntPtr d) => nvmlDeviceGetCurrPcieLinkWidth(d, out var w) == 0 ? (int)w : null;

    public int? PcieMaxWidth(IntPtr d) => nvmlDeviceGetMaxPcieLinkWidth(d, out var w) == 0 ? (int)w : null;

    public int? PerformanceState(IntPtr d) => nvmlDeviceGetPerformanceState(d, out var p) == 0 ? (int)p : null;

    public ClockEventReasons? ClockReasons(IntPtr d)
    {
        try
        {
            return nvmlDeviceGetCurrentClocksEventReasons(d, out var r) == 0 ? (ClockEventReasons)r : null;
        }
        catch (EntryPointNotFoundException)
        {
            return nvmlDeviceGetCurrentClocksThrottleReasons(d, out var r) == 0 ? (ClockEventReasons)r : null;
        }
    }

    private static string? Text(Func<byte[], uint, int> call)
    {
        var buffer = new byte[96];
        if (call(buffer, (uint)buffer.Length) != 0)
        {
            return null;
        }

        var s = Encoding.UTF8.GetString(buffer).TrimEnd('\0');
        var end = s.IndexOf('\0');
        return end >= 0 ? s[..end] : s;
    }

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlInit_v2();

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlShutdown();

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetCount_v2(out uint count);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlSystemGetDriverVersion([Out] byte[] version, uint length);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetName(IntPtr device, [Out] byte[] name, uint length);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetVbiosVersion(IntPtr device, [Out] byte[] version, uint length);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetTemperature(IntPtr device, uint sensor, out uint temp);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetTemperatureThreshold(IntPtr device, uint threshold, out uint temp);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint milliwatts);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetClockInfo(IntPtr device, Clock type, out uint mhz);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetMaxClockInfo(IntPtr device, Clock type, out uint mhz);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo memory);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetCurrPcieLinkWidth(IntPtr device, out uint width);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetMaxPcieLinkWidth(IntPtr device, out uint width);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetPerformanceState(IntPtr device, out uint pstate);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetCurrentClocksEventReasons(IntPtr device, out ulong reasons);

    [LibraryImport(Lib)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
}
