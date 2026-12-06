using Vigie.Core.Model;

namespace Vigie.Core.Operations;

public enum ExecutionMode
{
    Real,
    Simulation,
}

public sealed record ValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static ValidationResult Ok { get; } = new(true, []);

    public static ValidationResult Fail(params string[] errors) => new(false, errors);
}

/// <summary>What an operation sees before touching anything: current state, target state, preconditions and risks.</summary>
public sealed record Inspection(
    bool PreconditionsMet,
    IReadOnlyList<string> Preconditions,
    string CurrentState,
    string PlannedState,
    IReadOnlyList<string> Risks,
    bool AlreadyInTargetState = false);

/// <summary>Serializable state captured before a change, enough to put things back.</summary>
public sealed record OperationBackup(string OperationId, IReadOnlyDictionary<string, string?> State)
{
    public string? Get(string key) => State.TryGetValue(key, out var v) ? v : null;
}

public sealed record StepResult(bool Success, string Message)
{
    public static StepResult Ok(string message) => new(true, message);

    public static StepResult Fail(string message) => new(false, message);
}

/// <summary>
/// A whitelisted change to Windows. Every implementation reads through and writes through the
/// <see cref="ISystemContext"/> it was built with, so the same code runs for real or in simulation.
/// </summary>
public interface IOperation
{
    string Id { get; }

    string Title { get; }

    Reversibility Reversibility { get; }

    bool RequiresReboot(OperationRequest request);

    bool RequiresElevation(OperationRequest request);

    ValidationResult Validate(OperationRequest request);

    Task<Inspection> InspectAsync(OperationRequest request, CancellationToken ct);

    Task<OperationBackup> BackupAsync(OperationRequest request, CancellationToken ct);

    Task<StepResult> ApplyAsync(OperationRequest request, IProgress<string>? progress, CancellationToken ct);

    Task<StepResult> VerifyAsync(OperationRequest request, CancellationToken ct);

    Task<StepResult> RollbackAsync(OperationBackup backup, CancellationToken ct);
}

/// <summary>The whitelist: only operations registered here can ever run.</summary>
public interface IOperationCatalog
{
    IReadOnlyCollection<string> Ids { get; }

    IOperation? Create(string operationId, ISystemContext context);
}

public sealed class OperationCatalog : IOperationCatalog
{
    private readonly Dictionary<string, Func<ISystemContext, IOperation>> _factories = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Ids => _factories.Keys;

    public OperationCatalog Register(string id, Func<ISystemContext, IOperation> factory)
    {
        if (!_factories.TryAdd(id, factory))
        {
            throw new InvalidOperationException($"Operation {id} registered twice.");
        }

        return this;
    }

    public IOperation? Create(string operationId, ISystemContext context) =>
        _factories.TryGetValue(operationId, out var f) ? f(context) : null;
}
