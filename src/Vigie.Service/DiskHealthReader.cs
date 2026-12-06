using Vigie.Collectors;
using Vigie.Core.Model;
using Vigie.Core.Operations;

namespace Vigie.Service;

/// <summary>
/// Disk health from Windows' storage reliability counters (MSFT_StorageReliabilityCounter, readable only with system rights),
/// completed by the SMART / NVMe log values LibreHardwareMonitor decodes (wear, spare, data written).
/// </summary>
public sealed class DiskHealthReader(HardwareSensors sensors)
{
    public ServiceDisks Read()
    {
        try
        {
            var disks = Wmi.Rows(Wmi.Storage, "SELECT DeviceId, FriendlyName FROM MSFT_PhysicalDisk")
                .Select(r => (Id: r.Str("DeviceId"), Name: r.Str("FriendlyName") ?? "Disque"))
                .ToList();
            var counters = Wmi.Rows(Wmi.Storage,
                    "SELECT DeviceId, Temperature, TemperatureMax, Wear, ReadErrorsTotal, ReadErrorsUncorrected, WriteErrorsTotal, PowerOnHours, StartStopCycleCount FROM MSFT_StorageReliabilityCounter")
                .ToDictionary(r => r.Str("DeviceId") ?? string.Empty, r => r);
            var lhm = sensors.Storage();

            var list = new List<DiskHealth>();
            foreach (var (id, name) in disks)
            {
                counters.TryGetValue(id ?? string.Empty, out var c);
                var smart = lhm.FirstOrDefault(s => string.Equals(s.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)).Readings ?? [];
                double? Lhm(SensorKind kind, params string[] labels) =>
                    smart.FirstOrDefault(r => r.Kind == kind && labels.Any(l => r.Label.Contains(l, StringComparison.OrdinalIgnoreCase)))?.Value;

                // Windows reports 0 for counters a drive does not implement: 0 is kept only where it is a real reading.
                double? temp = c?.Long("Temperature") is > 0 and var t ? t : Lhm(SensorKind.Temperature, "Temperature");
                double? wear = c?.Long("Wear") is { } w && (w > 0 || smart.Count == 0) ? w : null;
                double? remaining = Lhm(SensorKind.Level, "Percentage Used") ?? (Lhm(SensorKind.Level, "Remaining Life") is { } rl ? 100 - rl : null);
                var sources = new List<string>();
                if (c is not null)
                {
                    sources.Add("Compteurs de fiabilité Windows");
                }

                if (smart.Count > 0)
                {
                    sources.Add("SMART / journal NVMe (LibreHardwareMonitor)");
                }

                list.Add(new DiskHealth(
                    name,
                    int.TryParse(id, out var n) ? n : null,
                    temp,
                    c?.Long("TemperatureMax") is > 0 and var tm ? tm : null,
                    wear ?? remaining,
                    Lhm(SensorKind.Level, "Available Spare"),
                    c?.Long("PowerOnHours") is > 0 and var h ? h : null,
                    c?.Long("StartStopCycleCount") is > 0 and var ss ? ss : null,
                    c?.Long("ReadErrorsTotal"),
                    c?.Long("WriteErrorsTotal"),
                    c?.Long("ReadErrorsUncorrected"),
                    Lhm(SensorKind.Memory, "Data Written") is { } dw ? (long)dw : null,
                    Lhm(SensorKind.Memory, "Data Read") is { } dr ? (long)dr : null,
                    sources.Count == 0 ? "Aucune source" : string.Join(" + ", sources),
                    c is null && smart.Count == 0 ? "Ni compteurs Windows ni SMART lisibles pour ce disque (souvent un disque USB ou virtuel)." : null));
            }

            return new ServiceDisks(DateTimeOffset.Now, list, null);
        }
        catch (Exception ex)
        {
            return new ServiceDisks(DateTimeOffset.Now, [], ex.Message);
        }
    }
}
