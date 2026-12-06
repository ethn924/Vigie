namespace Vigie.Core.Model;

public enum SensorKind
{
    Load,
    Clock,
    Temperature,
    Power,
    Fan,
    Voltage,
    Memory,
    Throughput,
    Control,
    Level,
    Other,
}

/// <summary>A live measurement. <see cref="Value"/> null means the sensor exists but gave no reading this time.</summary>
public sealed record SensorReading(
    string Id,
    ComponentCategory Component,
    string ComponentName,
    SensorKind Kind,
    string Label,
    double? Value,
    string Unit,
    string Source,
    DateTimeOffset At)
{
    public Coverage Coverage => Value is null ? Coverage.ReadError : Coverage.Detected;
}

public sealed record MonitorSnapshot(DateTimeOffset At, IReadOnlyList<SensorReading> Readings, IReadOnlyList<string> UnavailableSources)
{
    public SensorReading? Find(string id) => Readings.FirstOrDefault(r => r.Id == id);

    public double? Value(string id) => Find(id)?.Value;

    public static MonitorSnapshot Empty { get; } = new(DateTimeOffset.MinValue, [], []);
}
