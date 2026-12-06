using System.Text.Json;
using System.Text.Json.Serialization;
using Vigie.Core.Model;

namespace Vigie.Core.Operations;

/// <summary>
/// Line protocol between the app and Vigie.Service (LocalSystem, read-only). The app writes one command per line, the service
/// answers one JSON line. The service never changes anything: it only reads sensors that need system rights.
/// </summary>
public static class ServiceProtocol
{
    public const string PipeName = "Vigie.Service.v1";

    public const string ServiceName = "VigieService";

    public const string Info = "info";

    public const string Sensors = "sensors";

    public const string Disks = "disks";

    public const string Boots = "boots";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}

public sealed record ServiceStatus(string Version, bool HardwareMonitorActive, string? HardwareMonitorNote, bool PawnIoPresent, DateTimeOffset StartedAt);

/// <summary>Health of one physical disk, as Windows' storage reliability counters and the drive's SMART/NVMe log report it.</summary>
public sealed record DiskHealth(
    string Model,
    int? DiskNumber,
    double? TemperatureC,
    double? TemperatureMaxC,
    double? WearPercent,
    double? AvailableSparePercent,
    long? PowerOnHours,
    long? StartStopCount,
    long? ReadErrorsTotal,
    long? WriteErrorsTotal,
    long? ReadErrorsUncorrected,
    long? DataWrittenGb,
    long? DataReadGb,
    string Source,
    string? Note);

public sealed record ServiceDisks(DateTimeOffset At, IReadOnlyList<DiskHealth> Disks, string? Error);

public sealed record ServiceBoot(DateTimeOffset At, double Seconds);

public sealed record ServiceBoots(DateTimeOffset At, IReadOnlyList<ServiceBoot> Boots, string? Error);

public sealed record ServiceSensors(DateTimeOffset At, IReadOnlyList<SensorReading> Readings, string? Error)
{
    public MonitorSnapshot ToSnapshot() => new(At, Readings, Error is null ? [] : [Error]);
}
