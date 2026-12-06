using System.Globalization;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using Vigie.Core.Model;

namespace Vigie.Service;

/// <summary>
/// Polls LibreHardwareMonitor once a second and keeps the latest readings. Sensors that need ring-0 access
/// (motherboard Super I/O, CPU package temperature on some models) are read through the PawnIO driver when it is installed.
/// </summary>
public sealed class HardwareSensors(ILogger<HardwareSensors> log) : BackgroundService
{
    private const string Source = "LibreHardwareMonitor (service Vigie)";
    private readonly Lock _gate = new();
    private Computer? _computer;
    private IReadOnlyList<SensorReading> _latest = [];
    private DateTimeOffset _at;

    public bool Active { get; private set; }

    public string? Note { get; private set; }

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public static bool PawnIoPresent()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            return key is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public (DateTimeOffset At, IReadOnlyList<SensorReading> Readings) Latest()
    {
        lock (_gate)
        {
            return (_at, _latest);
        }
    }

    /// <summary>Storage hardware as LibreHardwareMonitor sees it (name and sensors), for the SMART report.</summary>
    public IReadOnlyList<(string Name, IReadOnlyList<SensorReading> Readings)> Storage()
    {
        var (_, readings) = Latest();
        return [.. readings.Where(r => r.Component == ComponentCategory.Storage).GroupBy(r => r.ComponentName).Select(g => (g.Key, (IReadOnlyList<SensorReading>)[.. g]))];
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsStorageEnabled = true,
                IsMemoryEnabled = true,
                IsPsuEnabled = true,
            };
            await Task.Run(_computer.Open, stoppingToken).ConfigureAwait(false);
            Active = true;
            Note = PawnIoPresent() ? null : "Pilote PawnIO absent : capteurs de la carte mère et certaines températures processeur indisponibles.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Active = false;
            Note = "Capteurs matériels indisponibles : " + ex.Message;
            log.LogError(ex, "LibreHardwareMonitor n'a pas pu s'initialiser");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var readings = Poll(_computer);
                lock (_gate)
                {
                    _latest = readings;
                    _at = DateTimeOffset.Now;
                }
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Lecture des capteurs en échec");
            }

            try
            {
                await Task.Delay(1000, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        _computer?.Close();
    }

    private static List<SensorReading> Poll(Computer computer)
    {
        var now = DateTimeOffset.Now;
        var list = new List<SensorReading>();
        foreach (var hw in computer.Hardware)
        {
            Collect(hw, hw, list, now);
        }

        AddAliases(list);
        return list;
    }

    private static void Collect(IHardware root, IHardware hw, List<SensorReading> sink, DateTimeOffset now)
    {
        hw.Update();
        var category = Category(root.HardwareType);
        foreach (var s in hw.Sensors)
        {
            if (Kind(s.SensorType) is not { } kind)
            {
                continue;
            }

            var id = "hw" + s.Identifier.ToString().Replace('/', '.');
            double? value = s.Value is { } v && float.IsFinite(v) ? Math.Round(v, 2) : null;
            sink.Add(new SensorReading(id, category, root.Name, kind, s.Name, value, Unit(s.SensorType), Source, now));
        }

        foreach (var sub in hw.SubHardware)
        {
            Collect(root, sub, sink, now);
        }
    }

    /// <summary>Stable ids the app looks for, whatever the CPU vendor or board.</summary>
    private static void AddAliases(List<SensorReading> list)
    {
        var cpuTemp = list.Where(r => r.Component == ComponentCategory.Cpu && r.Kind == SensorKind.Temperature && r.Value is not null)
            .OrderBy(r => r.Label.Contains("Package", StringComparison.OrdinalIgnoreCase) || r.Label.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(r => r.Value)
            .FirstOrDefault();
        if (cpuTemp is not null)
        {
            list.Add(cpuTemp with { Id = "cpu.temp", Label = "Température processeur (" + cpuTemp.Label + ")" });
        }

        var cpuPower = list.FirstOrDefault(r => r.Component == ComponentCategory.Cpu && r.Kind == SensorKind.Power && r.Label.Contains("Package", StringComparison.OrdinalIgnoreCase) && r.Value is not null);
        if (cpuPower is not null)
        {
            list.Add(cpuPower with { Id = "cpu.power", Label = "Puissance processeur" });
        }

        var i = 0;
        foreach (var fan in list.Where(r => r.Kind == SensorKind.Fan && r.Value is > 0).ToList())
        {
            list.Add(fan with { Id = "fan." + (i++).ToString(CultureInfo.InvariantCulture) });
        }
    }

    private static ComponentCategory Category(HardwareType t) => t switch
    {
        HardwareType.Cpu => ComponentCategory.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => ComponentCategory.Gpu,
        HardwareType.Memory => ComponentCategory.Memory,
        HardwareType.Storage => ComponentCategory.Storage,
        HardwareType.Network => ComponentCategory.Network,
        HardwareType.Psu or HardwareType.Battery => ComponentCategory.Power,
        HardwareType.Cooler => ComponentCategory.Cooling,
        _ => ComponentCategory.Motherboard,
    };

    private static SensorKind? Kind(SensorType t) => t switch
    {
        SensorType.Load => SensorKind.Load,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Power => SensorKind.Power,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Voltage => SensorKind.Voltage,
        SensorType.Data or SensorType.SmallData => SensorKind.Memory,
        SensorType.Throughput => SensorKind.Throughput,
        SensorType.Control => SensorKind.Control,
        SensorType.Level => SensorKind.Level,
        SensorType.Current or SensorType.Frequency or SensorType.Flow or SensorType.Factor or SensorType.Energy => SensorKind.Other,
        _ => null,
    };

    private static string Unit(SensorType t) => t switch
    {
        SensorType.Load or SensorType.Control or SensorType.Level => "%",
        SensorType.Clock => "MHz",
        SensorType.Temperature => "°C",
        SensorType.Power => "W",
        SensorType.Fan => "tr/min",
        SensorType.Voltage => "V",
        SensorType.Current => "A",
        SensorType.Frequency => "Hz",
        SensorType.Data => "Go",
        SensorType.SmallData => "Mo",
        SensorType.Throughput => "o/s",
        SensorType.Flow => "L/h",
        SensorType.Energy => "mWh",
        _ => string.Empty,
    };
}
