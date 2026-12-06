namespace Vigie.Core.Model;

public enum RecommendationClass
{
    Safe,
    Moderate,
    Advanced,
    NotRecommended,
    NotApplicable,
    NoImprovementExpected,
}

public enum RecommendationCategory
{
    Performance,
    Stability,
    Power,
    Thermal,
    Maintenance,
    Security,
}

public enum RiskLevel
{
    None,
    Low,
    Medium,
    High,
}

public enum Reversibility
{
    Reversible,
    PartiallyReversible,
    Irreversible,

    /// <summary>Maintenance that changes no setting (TRIM, scan, restore point): nothing to put back.</summary>
    NoStateChange,
}

public enum GainLikelihood
{
    Unlikely,
    Possible,
    Likely,
    Certain,
}

/// <summary>A concrete, parameterised request to run one whitelisted operation.</summary>
public sealed record OperationRequest(string OperationId, IReadOnlyDictionary<string, string> Parameters)
{
    public static OperationRequest Of(string id, params (string Key, string Value)[] parameters) =>
        new(id, parameters.ToDictionary(p => p.Key, p => p.Value));

    public string? Get(string key) => Parameters.TryGetValue(key, out var v) ? v : null;
}

/// <summary>Everything the user needs to decide on a change: problem, proof, effect, risk and way back.</summary>
public sealed record Recommendation(
    string Id,
    string Title,
    RecommendationCategory Category,
    RecommendationClass Class,
    string Problem,
    IReadOnlyList<string> Evidence,
    string Change,
    string HowItWorks,
    string ExpectedGain,
    GainLikelihood Likelihood,
    string Tradeoffs,
    RiskLevel Risk,
    Reversibility Reversibility,
    IReadOnlyList<string> Preconditions,
    bool RequiresReboot,
    bool RequiresAdmin,
    OperationRequest? Operation = null,
    string? ManualAction = null,
    string? OfficialLink = null)
{
    /// <summary>Only safe, reversible, actionable changes may join the one-click plan without a separate confirmation.</summary>
    public bool EligibleForAutomaticPlan =>
        Class == RecommendationClass.Safe && Operation is not null && Reversibility is Reversibility.Reversible or Reversibility.NoStateChange && !RequiresReboot;

    public bool Actionable => Operation is not null &&
        Class is RecommendationClass.Safe or RecommendationClass.Moderate or RecommendationClass.Advanced;
}
