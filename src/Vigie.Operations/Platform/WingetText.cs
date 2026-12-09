using System.Text.Json;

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
}
