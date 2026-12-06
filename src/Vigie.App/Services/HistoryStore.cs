using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Vigie.Core.Model;
using Vigie.Operations.Engine;

namespace Vigie.App.Services;

public sealed record AnalysisRecord(long Id, DateTimeOffset At, int? Overall, IReadOnlyDictionary<string, int?> Scores, int Findings, int Recommendations);

public sealed record BenchmarkRecord(long Id, DateTimeOffset At, string Kind, string Label, double Value, string Unit, double? Margin, bool HigherIsBetter, string? Details, string? Tag);

/// <summary>Local history (SQLite in %LOCALAPPDATA%\Vigie): analyses and benchmark results, to compare over time and detect regressions.</summary>
public sealed class HistoryStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    public HistoryStore(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString());
        _db.Open();
        Exec("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS analyses (id INTEGER PRIMARY KEY, at TEXT NOT NULL, overall INTEGER, scores TEXT NOT NULL, findings INTEGER NOT NULL, recommendations INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS benchmarks (id INTEGER PRIMARY KEY, at TEXT NOT NULL, kind TEXT NOT NULL, label TEXT NOT NULL, value REAL NOT NULL, unit TEXT NOT NULL,
                margin REAL, higher_is_better INTEGER NOT NULL, details TEXT, tag TEXT);
            CREATE INDEX IF NOT EXISTS ix_bench_kind ON benchmarks(kind, at);
            """);
    }

    private void Exec(string sql, params (string Name, object? Value)[] args)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in args)
            {
                cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            }

            cmd.ExecuteNonQuery();
        }
    }

    public void AddAnalysis(EngineResult r)
    {
        var scores = r.Scores.ToDictionary(s => s.Domain.ToString(), s => s.Score);
        Exec("INSERT INTO analyses (at, overall, scores, findings, recommendations) VALUES ($at, $o, $s, $f, $r)",
            ("$at", r.Snapshot.At.ToString("O", CultureInfo.InvariantCulture)), ("$o", RecommendationEngine.Overall(r.Scores)), ("$s", JsonSerializer.Serialize(scores)),
            ("$f", r.Findings.Count), ("$r", r.Recommendations.Count(x => x.Actionable)));
    }

    public IReadOnlyList<AnalysisRecord> Analyses(int limit = 200)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT id, at, overall, scores, findings, recommendations FROM analyses ORDER BY at DESC LIMIT $l";
            cmd.Parameters.AddWithValue("$l", limit);
            using var rd = cmd.ExecuteReader();
            var list = new List<AnalysisRecord>();
            while (rd.Read())
            {
                list.Add(new AnalysisRecord(rd.GetInt64(0), DateTimeOffset.Parse(rd.GetString(1), CultureInfo.InvariantCulture), rd.IsDBNull(2) ? null : rd.GetInt32(2),
                    JsonSerializer.Deserialize<Dictionary<string, int?>>(rd.GetString(3)) ?? [], rd.GetInt32(4), rd.GetInt32(5)));
            }

            return list;
        }
    }

    public void AddBenchmark(BenchmarkRecord b) =>
        Exec("INSERT INTO benchmarks (at, kind, label, value, unit, margin, higher_is_better, details, tag) VALUES ($at, $k, $l, $v, $u, $m, $h, $d, $t)",
            ("$at", b.At.ToString("O", CultureInfo.InvariantCulture)), ("$k", b.Kind), ("$l", b.Label), ("$v", b.Value), ("$u", b.Unit), ("$m", b.Margin),
            ("$h", b.HigherIsBetter ? 1 : 0), ("$d", b.Details), ("$t", b.Tag));

    public IReadOnlyList<BenchmarkRecord> Benchmarks(string? kind = null, int limit = 500)
    {
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT id, at, kind, label, value, unit, margin, higher_is_better, details, tag FROM benchmarks " +
                (kind is null ? string.Empty : "WHERE kind = $k ") + "ORDER BY at DESC LIMIT $l";
            if (kind is not null)
            {
                cmd.Parameters.AddWithValue("$k", kind);
            }

            cmd.Parameters.AddWithValue("$l", limit);
            using var rd = cmd.ExecuteReader();
            var list = new List<BenchmarkRecord>();
            while (rd.Read())
            {
                list.Add(new BenchmarkRecord(rd.GetInt64(0), DateTimeOffset.Parse(rd.GetString(1), CultureInfo.InvariantCulture), rd.GetString(2), rd.GetString(3), rd.GetDouble(4),
                    rd.GetString(5), rd.IsDBNull(6) ? null : rd.GetDouble(6), rd.GetInt32(7) == 1, rd.IsDBNull(8) ? null : rd.GetString(8), rd.IsDBNull(9) ? null : rd.GetString(9)));
            }

            return list;
        }
    }

    public void Dispose() => _db.Dispose();
}
