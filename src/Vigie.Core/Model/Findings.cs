namespace Vigie.Core.Model;

public enum Severity
{
    Info,
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>Confirmed = observed fact; Warning = abnormal sign; Hypothesis = plausible explanation not proven.</summary>
public enum Certainty
{
    Confirmed,
    Warning,
    Hypothesis,
}

public enum HealthDomain
{
    Cpu,
    Gpu,
    Memory,
    Storage,
    Thermal,
    Drivers,
    System,
    Network,
    Security,
}

/// <summary>A diagnosed problem or observation, always backed by evidence.</summary>
public sealed record Finding(
    string Id,
    HealthDomain Domain,
    string Title,
    string Description,
    Severity Severity,
    Certainty Certainty,
    string Source,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> PossibleCauses,
    double Confidence,
    IReadOnlyList<string> Solutions,
    string? FixRisk = null,
    string? RecommendationId = null,
    DateTimeOffset? LastSeen = null,
    int Occurrences = 1);
