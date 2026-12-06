using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vigie.Core.Operations;

/// <summary>What the app asks the elevated helper to do: run a plan, or undo one committed item of its own journal.</summary>
public enum ElevatedAction
{
    Run,
    Undo,
}

/// <summary>
/// Passed on the helper's command line (base64 JSON). It carries no secret: the nonce only pairs the helper with the pipe the app
/// opened, and both sides check the other's process id. The helper re-validates every item against the whitelist.
/// </summary>
public sealed record ElevatedRequest(
    int Version,
    ElevatedAction Action,
    string Nonce,
    string PipeName,
    int ParentProcessId,
    bool Simulate,
    TransactionPlan? Plan,
    Guid? UndoTransactionId = null,
    string? UndoOperationId = null);

/// <summary>One line on the pipe from the helper to the app.</summary>
public sealed record ElevatedMessage(string Kind, TransactionProgress? Progress = null, TransactionResult? Result = null, StepResult? Undo = null, string? Error = null)
{
    public const string ProgressKind = "progress";
    public const string ResultKind = "result";
    public const string UndoKind = "undo";
    public const string ErrorKind = "error";
}

public static class ElevatedProtocol
{
    public const int Version = 1;

    public const string RequestSwitch = "--request";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false,
    };

    public static string Encode(ElevatedRequest request) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(request, Json));

    public static ElevatedRequest Decode(string argument)
    {
        var request = JsonSerializer.Deserialize<ElevatedRequest>(Convert.FromBase64String(argument), Json) ?? throw new FormatException("Requête vide.");
        if (request.Version != Version)
        {
            throw new FormatException($"Version de protocole {request.Version} non prise en charge.");
        }

        if (request.Nonce.Length < 32 || !request.PipeName.EndsWith(request.Nonce, StringComparison.Ordinal))
        {
            throw new FormatException("Requête mal formée.");
        }

        return request;
    }

    public static string Line(ElevatedMessage message) => JsonSerializer.Serialize(message, Json);

    public static ElevatedMessage Parse(string line) => JsonSerializer.Deserialize<ElevatedMessage>(line, Json) ?? throw new FormatException("Message vide.");

    public static Encoding Encoding { get; } = new UTF8Encoding(false);
}
