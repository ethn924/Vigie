using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vigie.Core.Operations;

public enum JournalPhase
{
    Planned,
    PreconditionFailed,
    Skipped,
    BackedUp,
    Applied,
    Verified,
    Failed,
    RolledBack,
    RollbackFailed,
    Committed,
    Undone,
    UndoFailed,
    Cancelled,
}

public sealed record JournalEntry(
    Guid TransactionId,
    string OperationId,
    JournalPhase Phase,
    DateTimeOffset At,
    bool Simulated,
    string Message,
    IReadOnlyDictionary<string, string>? Parameters = null,
    OperationBackup? Backup = null,
    string? Title = null)
{
    /// <summary>Same transaction, same operation and same parameters: one plan item, even when a plan uses an operation twice.</summary>
    public bool SameItem(JournalEntry other) =>
        TransactionId == other.TransactionId && OperationId == other.OperationId &&
        (Parameters?.Count ?? 0) == (other.Parameters?.Count ?? 0) &&
        (Parameters ?? new Dictionary<string, string>()).All(kv => other.Parameters is not null && other.Parameters.TryGetValue(kv.Key, out var v) && v == kv.Value);
}

public interface IJournal
{
    void Append(JournalEntry entry);

    IReadOnlyList<JournalEntry> ReadAll();
}

public sealed class InMemoryJournal : IJournal
{
    private readonly List<JournalEntry> _entries = [];

    public void Append(JournalEntry entry)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }
    }

    public IReadOnlyList<JournalEntry> ReadAll()
    {
        lock (_entries)
        {
            return [.. _entries];
        }
    }
}

/// <summary>Append-only JSON-lines journal. One line per event, flushed immediately, readable after a crash.</summary>
public sealed class JsonlJournal(string path) : IJournal
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly object Gate = new();

    public string Path { get; } = path;

    public void Append(JournalEntry entry)
    {
        var line = JsonSerializer.Serialize(entry, Options) + Environment.NewLine;
        lock (Gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var fs = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read);
                    using var w = new StreamWriter(fs);
                    w.Write(line);
                    w.Flush();
                    fs.Flush(true);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(50 * (attempt + 1));
                }
            }
        }
    }

    public IReadOnlyList<JournalEntry> ReadAll()
    {
        if (!File.Exists(Path))
        {
            return [];
        }

        var result = new List<JournalEntry>();
        using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(fs);
        while (r.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<JournalEntry>(line, Options) is { } e)
                {
                    result.Add(e);
                }
            }
            catch (JsonException)
            {
                // A torn last line after a crash must not hide the rest of the history.
            }
        }

        return result;
    }
}
