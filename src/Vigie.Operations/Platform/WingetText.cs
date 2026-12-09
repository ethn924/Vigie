using System.Text.Json;
using Vigie.Core.Operations;

namespace Vigie.Operations.Platform;

/// <summary>Reads what winget writes: the export file (identifiers) and its text output (names, unmatched programs).</summary>
public static class WingetText
{
    /// <summary>Package identifiers of an « winget export » file, in file order, without duplicates.</summary>
    public static IReadOnlyList<string> ExportedIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var ids = new List<string>();
        if (!doc.RootElement.TryGetProperty("Sources", out var sources) || sources.ValueKind != JsonValueKind.Array)
        {
            return ids;
        }

        foreach (var source in sources.EnumerateArray())
        {
            if (!source.TryGetProperty("Packages", out var packages) || packages.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var p in packages.EnumerateArray())
            {
                if (p.TryGetProperty("PackageIdentifier", out var id) && id.GetString() is { Length: > 0 } s && !ids.Contains(s, StringComparer.OrdinalIgnoreCase))
                {
                    ids.Add(s);
                }
            }
        }

        return ids;
    }

    /// <summary>
    /// Installed programs winget could not match to a catalog (« … not available from any source: Name »), by name.
    /// </summary>
    public static IReadOnlyList<string> NotInCatalog(string exportOutput) =>
        [.. exportOutput.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Contains("source", StringComparison.OrdinalIgnoreCase) && l.Contains(':'))
            .Select(l => l[(l.LastIndexOf(':') + 1)..].Trim())
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Display names from « winget list »: the text before each known identifier on its line. Found by identifier, not
    /// by column position, so wide characters in a name do not shift anything.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Names(string listOutput, IEnumerable<string> ids)
    {
        var lines = listOutput.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            var needle = " " + id + " ";
            foreach (var line in lines)
            {
                var i = (line + " ").IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                if (i > 0)
                {
                    var name = line[..i].Trim().TrimEnd('…').Trim();
                    if (name.Length > 0)
                    {
                        names[id] = name;
                        break;
                    }
                }
            }
        }

        return names;
    }

    /// <summary>
    /// Rows of « winget upgrade »: name, identifier, installed version, available version, and a source column on some
    /// versions of winget. Read from the right of each line, so column widths, wide characters and the language of the
    /// headers do not matter. An installed version winget only bounds (« &lt; 14.1 ») keeps its sign.
    /// </summary>
    public static IReadOnlyList<PackageUpdate> Updates(string output)
    {
        var list = new List<PackageUpdate>();
        foreach (var raw in output.Split('\n'))
        {
            var line = LastSegment(raw);
            var t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (t.Count > 0 && t[^1].Equals("winget", StringComparison.OrdinalIgnoreCase))
            {
                t.RemoveAt(t.Count - 1);
            }

            if (t.Count < 4)
            {
                continue;
            }

            var available = t[^1];
            var installed = t[^2];
            var idIndex = t.Count - 3;
            if (t[idIndex] is "<" or ">")
            {
                installed = t[idIndex] + " " + installed;
                idIndex--;
            }

            if (idIndex < 1 || !IsVersion(available) || !IsVersion(installed.TrimStart('<', '>', ' ')))
            {
                continue;
            }

            var id = t[idIndex];
            if (!IsPackageId(id) || list.Exists(u => u.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var name = string.Join(' ', t.Take(idIndex)).TrimEnd('…').Trim();
            list.Add(new PackageUpdate(id, name.Length > 0 ? name : id, installed, available));
        }

        return list;
    }

    /// <summary>Installed version of <paramref name="id"/> in « winget list --id … --exact »: the token right after the identifier.</summary>
    public static string? ListedVersion(string output, string id)
    {
        foreach (var raw in output.Split('\n'))
        {
            var t = LastSegment(raw).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var i = Array.FindIndex(t, x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (i < 1 || i + 1 >= t.Length)
            {
                continue;
            }

            var v = t[i + 1] is "<" or ">" && i + 2 < t.Length ? t[i + 1] + " " + t[i + 2] : t[i + 1];
            if (IsVersion(v.TrimStart('<', '>', ' ')))
            {
                return v;
            }
        }

        return null;
    }

    /// <summary>A version winget can be asked for exactly: digits and dots, letters, dashes (no bound sign, no spaces).</summary>
    public static bool IsExactVersion(string? v) => v is { Length: > 0 and <= 64 } && v.Any(char.IsDigit) && v.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

    private static bool IsVersion(string v) => IsExactVersion(v);

    /// <summary>What a console line finally shows: spinners rewrite it after « \r », and Windows ends it with « \r\n ».</summary>
    private static string LastSegment(string raw) => raw.Split('\r').Select(x => x.Trim()).LastOrDefault(x => x.Length > 0) ?? string.Empty;

    private static bool IsPackageId(string id) => id.Length is > 2 and <= 128 && id.Contains('.') && char.IsLetterOrDigit(id[0]) && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+');
}
