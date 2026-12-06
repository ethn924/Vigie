using System.Management;
using System.Runtime.InteropServices;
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
            // SELECT *: the key (ObjectId) must be in each row for the association below.
            var query = Wmi.Query(Wmi.Storage, "SELECT * FROM MSFT_PhysicalDisk");
            if (query.Error is { } diskError)
            {
                return new ServiceDisks(DateTimeOffset.Now, [], diskError);
            }

            var lhm = sensors.Storage();
            var list = new List<DiskHealth>();
            foreach (var row in query.Rows)
            {
                var id = row.Str("DeviceId");
                var name = row.Str("FriendlyName") ?? "Disque";
                var (c, counterError) = Counter(row);
                var smart = lhm.FirstOrDefault(s => string.Equals(s.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)).Readings ?? [];
                double? Lhm(SensorKind kind, params string[] labels) =>
                    smart.FirstOrDefault(r => r.Kind == kind && labels.Any(l => r.Label.Contains(l, StringComparison.OrdinalIgnoreCase)))?.Value;

                // Windows reports 0 for counters a drive does not implement: 0 is kept only where it is a real reading.
                double? temp = c?.Long("Temperature") is > 0 and var t ? t : Lhm(SensorKind.Temperature, "Temperature");
                // A wear of 0 counts only when the drive fills its counters at all (USB bridges report all zeros).
                var countersFilled = c?.Long("Temperature") is > 0 || c?.Long("PowerOnHours") is > 0;
                double? wear = c?.Long("Wear") is { } w && (w > 0 || (countersFilled && smart.Count == 0)) ? w : null;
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
                    Note(c is not null, smart.Count > 0, counterError)));
            }

            return new ServiceDisks(DateTimeOffset.Now, list, null);
        }
        catch (Exception ex)
        {
            return new ServiceDisks(DateTimeOffset.Now, [], ex.Message);
        }
    }

    /// <summary>
    /// The counters are reached through the disk (association MSFT_PhysicalDiskToStorageReliabilityCounter), as
    /// Get-StorageReliabilityCounter does: their own DeviceId does not match the disk's.
    /// </summary>
    private static (ManagementBaseObject? Counter, string? Error) Counter(ManagementBaseObject disk)
    {
        if (disk is not ManagementObject mo)
        {
            return (null, null);
        }

        try
        {
            using var related = mo.GetRelated("MSFT_StorageReliabilityCounter");
            foreach (var c in related)
            {
                return (c, null);
            }

            return (null, null);
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException)
        {
            return (null, ex.Message.Trim());
        }
    }

    internal static string? Note(bool counters, bool smart, string? counterError) => (counters, smart) switch
    {
        (false, false) => "Ni compteurs Windows ni SMART lisibles pour ce disque (souvent un disque USB ou virtuel)."
            + (counterError is null ? string.Empty : $" Compteurs Windows : {counterError}"),
        (false, true) => "Compteurs de fiabilité Windows non fournis pour ce disque : heures de fonctionnement et erreurs non disponibles."
            + (counterError is null ? string.Empty : $" ({counterError})"),
        _ => null,
    };
}
