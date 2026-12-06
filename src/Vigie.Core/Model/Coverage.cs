namespace Vigie.Core.Model;

/// <summary>How much of a piece of information the machine actually exposed.</summary>
public enum Coverage
{
    Detected,
    Partial,
    NotAvailable,
    NotSupported,
    ReadError,
}

/// <summary>How far the source of a value can be trusted.</summary>
public enum Reliability
{
    High,
    Medium,
    Low,
}

/// <summary>
/// One labelled value of the inventory. A value is never shown without its source and coverage;
/// when nothing could be read, <see cref="Value"/> is null and <see cref="Coverage"/> says why.
/// </summary>
public sealed record InventoryField(
    string Key,
    string Label,
    string? Value,
    Coverage Coverage,
    string Source,
    Reliability Reliability = Reliability.High,
    string? Note = null,
    bool Sensitive = false)
{
    public static InventoryField Of(string key, string label, string? value, string source,
        Reliability reliability = Reliability.High, string? note = null, bool sensitive = false) =>
        new(key, label, string.IsNullOrWhiteSpace(value) ? null : value.Trim(),
            string.IsNullOrWhiteSpace(value) ? Coverage.NotAvailable : Coverage.Detected,
            source, reliability, note, sensitive);

    public static InventoryField Missing(string key, string label, string source, Coverage coverage, string note) =>
        new(key, label, null, coverage, source, Reliability.High, note);
}

/// <summary>A device or logical part of the machine (one CPU, one disk, one adapter...).</summary>
public sealed record HardwareComponent(
    ComponentCategory Category,
    string Name,
    IReadOnlyList<InventoryField> Fields)
{
    public InventoryField? this[string key] => Fields.FirstOrDefault(f => f.Key == key);

    public string? Value(string key) => this[key]?.Value;
}

public enum ComponentCategory
{
    Cpu,
    Gpu,
    Memory,
    Motherboard,
    Storage,
    Volume,
    Network,
    Display,
    Audio,
    Usb,
    Input,
    Power,
    Cooling,
    OperatingSystem,
    Security,
}

public sealed record HardwareInventory(DateTimeOffset CollectedAt, IReadOnlyList<HardwareComponent> Components)
{
    public IEnumerable<HardwareComponent> Of(ComponentCategory category) => Components.Where(c => c.Category == category);

    public IReadOnlyDictionary<Coverage, int> CoverageCounts() =>
        Enum.GetValues<Coverage>().ToDictionary(c => c, c => Components.SelectMany(x => x.Fields).Count(f => f.Coverage == c));
}
