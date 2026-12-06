using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Vigie.App.Localization;
using Vigie.Core.Model;
using Vigie.Operations.Engine;

namespace Vigie.App.Services;

/// <summary>
/// Exports the current analysis. By default nothing that identifies the PC or its owner leaves it: serial numbers, MAC and IP
/// addresses, CPU id, user name, computer name and profile paths are masked.
/// </summary>
public static class ReportExporter
{
    public const string Masked = "•••• (masqué)";

    public static string AppVersion => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";

    public static string Mask(string? text, bool includeSensitive)
    {
        if (text is null || includeSensitive)
        {
            return text ?? string.Empty;
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var result = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        foreach (var secret in new[] { Environment.UserName, Environment.MachineName }.Where(s => s.Length >= 3))
        {
            result = result.Replace(secret, "••••", StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    public static string Value(InventoryField f, bool includeSensitive) =>
        f.Sensitive && !includeSensitive ? Masked : f.Value ?? Loc.T("Common_NoData");

    public static string Json(EngineResult r, bool includeSensitive)
    {
        var s = r.Snapshot;
        var doc = new
        {
            generator = $"Vigie {AppVersion}",
            generatedAt = DateTimeOffset.Now,
            sensitiveDataIncluded = includeSensitive,
            overall = RecommendationEngine.Overall(r.Scores),
            scores = r.Scores.Select(x => new { domain = x.Domain.ToString(), score = x.Score, label = x.Label, penalties = x.Penalties }),
            findings = r.Findings.Select(f => new
            {
                f.Id, domain = f.Domain.ToString(), f.Title, description = Mask(f.Description, includeSensitive), severity = f.Severity.ToString(), certainty = f.Certainty.ToString(),
                f.Source, evidence = f.Evidence.Select(e => Mask(e, includeSensitive)), f.PossibleCauses, f.Solutions, f.Confidence,
            }),
            recommendations = r.Recommendations.Select(x => new
            {
                x.Id, x.Title, category = x.Category.ToString(), @class = x.Class.ToString(), problem = Mask(x.Problem, includeSensitive),
                evidence = x.Evidence.Select(e => Mask(e, includeSensitive)), x.Change, x.ExpectedGain, likelihood = x.Likelihood.ToString(), x.Tradeoffs,
                risk = x.Risk.ToString(), reversibility = x.Reversibility.ToString(), x.RequiresReboot, x.RequiresAdmin, operation = x.Operation?.OperationId, x.ManualAction,
            }),
            passed = r.Passed.Select(p => new { p.Id, domain = p.Domain.ToString(), p.Label, detail = Mask(p.Detail, includeSensitive) }),
            inventory = s.Inventory.Components.Select(c => new
            {
                category = c.Category.ToString(), c.Name,
                fields = c.Fields.Select(f => new { f.Key, f.Label, value = Value(f, includeSensitive), coverage = f.Coverage.ToString(), f.Source, reliability = f.Reliability.ToString(), f.Note }),
            }),
            collectionErrors = s.Errors,
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    public static string Csv(EngineResult r, bool includeSensitive)
    {
        static string Q(string? v) => "\"" + (v ?? string.Empty).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var sb = new StringBuilder();
        // Semicolons: what French-locale spreadsheets expect.
        sb.AppendLine("Catégorie;Composant;Clé;Libellé;Valeur;Couverture;Source;Fiabilité;Note");
        foreach (var c in r.Snapshot.Inventory.Components)
        {
            foreach (var f in c.Fields)
            {
                sb.AppendLine(string.Join(';', Q(Loc.Enum(c.Category)), Q(Mask(c.Name, includeSensitive)), Q(f.Key), Q(f.Label), Q(Mask(Value(f, includeSensitive), includeSensitive)),
                    Q(Loc.Enum(f.Coverage)), Q(f.Source), Q(Loc.Enum(f.Reliability)), Q(f.Note)));
            }
        }

        return sb.ToString();
    }

    public static string Html(EngineResult r, bool includeSensitive)
    {
        static string E(string? v) => WebUtility.HtmlEncode(v ?? string.Empty);
        string M(string? v) => E(Mask(v, includeSensitive));
        var overall = RecommendationEngine.Overall(r.Scores);
        var sb = new StringBuilder();
        sb.Append("""
            <!DOCTYPE html><html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Rapport Vigie</title><style>
            :root{--bg:#0f1115;--card:#171a21;--line:#262b36;--text:#e7e9ee;--muted:#9aa1ad;--good:#2bb673;--warn:#f2b33d;--bad:#ef5350;--info:#4fa3f7}
            *{box-sizing:border-box}body{margin:0;font:14px/1.5 "Segoe UI",system-ui,sans-serif;background:var(--bg);color:var(--text)}
            main{max-width:1100px;margin:0 auto;padding:32px 20px}h1{font-size:26px;margin:0 0 4px}h2{font-size:18px;margin:28px 0 10px}
            .muted{color:var(--muted)}.card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:14px 16px;margin:0 0 10px}
            .grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:10px}.score{font-size:28px;font-weight:600}
            .pill{display:inline-block;border-radius:10px;padding:1px 8px;font-size:12px;margin-right:6px;border:1px solid var(--line)}
            .good{color:var(--good)}.warn{color:var(--warn)}.bad{color:var(--bad)}.info{color:var(--info)}
            table{width:100%;border-collapse:collapse;font-size:13px}td,th{text-align:left;padding:5px 8px;border-bottom:1px solid var(--line);vertical-align:top}
            th{color:var(--muted);font-weight:500}ul{margin:4px 0 0 18px;padding:0}
            </style></head><body><main>
            """);
        sb.Append($"<h1>Rapport Vigie</h1><p class=\"muted\">Généré le {DateTimeOffset.Now.ToString("f", CultureInfo.GetCultureInfo("fr-FR"))} par Vigie {E(AppVersion)}. ");
        sb.Append(includeSensitive ? "Contient des données d'identification de ce PC.</p>" : "Données d'identification masquées (numéros de série, adresses MAC/IP, nom d'utilisateur).</p>");

        sb.Append($"<h2>Santé</h2><div class=\"grid\"><div class=\"card\"><div class=\"muted\">Global</div><div class=\"score {Css(overall)}\">{(overall?.ToString(CultureInfo.InvariantCulture) ?? "—")}</div></div>");
        foreach (var s in r.Scores)
        {
            sb.Append($"<div class=\"card\"><div class=\"muted\">{E(Loc.Enum(s.Domain))}</div><div class=\"score {Css(s.Score)}\">{(s.Score?.ToString(CultureInfo.InvariantCulture) ?? "—")}</div><div class=\"muted\">{E(s.Label)}</div></div>");
        }

        sb.Append("</div><p class=\"muted\">Méthode de calcul : docs/SCORES.md du projet Vigie.</p>");

        sb.Append($"<h2>Constats ({r.Findings.Count})</h2>");
        foreach (var f in r.Findings.OrderByDescending(f => f.Severity))
        {
            sb.Append($"<div class=\"card\"><span class=\"pill {Css(f.Severity)}\">{E(Loc.Enum(f.Severity))}</span><span class=\"pill\">{E(Loc.Enum(f.Certainty))}</span><b>{M(f.Title)}</b>");
            sb.Append($"<div>{M(f.Description)}</div><div class=\"muted\">Source : {E(f.Source)}</div><ul>");
            foreach (var e in f.Evidence)
            {
                sb.Append($"<li>{M(e)}</li>");
            }

            sb.Append("</ul>");
            if (f.Solutions.Count > 0)
            {
                sb.Append($"<div class=\"muted\">Solutions : {E(string.Join(" ; ", f.Solutions))}</div>");
            }

            sb.Append("</div>");
        }

        sb.Append("<h2>Recommandations</h2>");
        foreach (var x in r.Recommendations.OrderBy(x => x.Class))
        {
            sb.Append($"<div class=\"card\"><span class=\"pill\">{E(Loc.Enum(x.Class))}</span><span class=\"pill\">{E(Loc.Enum(x.Risk))}</span><span class=\"pill\">{E(Loc.Enum(x.Reversibility))}</span><b>{M(x.Title)}</b>");
            sb.Append($"<div>{M(x.Problem)}</div><div class=\"muted\">Changement : {M(x.Change)} — Gain : {E(x.ExpectedGain)} ({E(Loc.Enum(x.Likelihood))}) — Contreparties : {E(x.Tradeoffs)}</div>");
            if (x.ManualAction is not null)
            {
                sb.Append($"<div class=\"muted\">Action manuelle : {M(x.ManualAction)}</div>");
            }

            sb.Append("</div>");
        }

        sb.Append($"<h2>Contrôles réussis ({r.Passed.Count})</h2><div class=\"card\"><table>");
        foreach (var p in r.Passed)
        {
            sb.Append($"<tr><td>{E(Loc.Enum(p.Domain))}</td><td>{M(p.Label)}</td><td class=\"good\">{M(p.Detail)}</td></tr>");
        }

        sb.Append("</table></div><h2>Inventaire</h2>");
        foreach (var c in r.Snapshot.Inventory.Components)
        {
            sb.Append($"<div class=\"card\"><b>{E(Loc.Enum(c.Category))} — {M(c.Name)}</b><table><tr><th>Donnée</th><th>Valeur</th><th>Couverture</th><th>Source</th></tr>");
            foreach (var f in c.Fields)
            {
                sb.Append($"<tr><td>{E(f.Label)}</td><td>{M(Value(f, includeSensitive))}</td><td>{E(Loc.Enum(f.Coverage))}</td><td class=\"muted\">{E(f.Source)}</td></tr>");
            }

            sb.Append("</table></div>");
        }

        sb.Append("</main></body></html>");
        return sb.ToString();
    }

    private static string Css(int? score) => score switch
    {
        >= 90 => "good",
        >= 75 => "info",
        >= 50 => "warn",
        null => "muted",
        _ => "bad",
    };

    private static string Css(Severity s) => s switch
    {
        Severity.Critical or Severity.High => "bad",
        Severity.Medium or Severity.Low => "warn",
        _ => "info",
    };

    public static void Write(string path, string content) => File.WriteAllText(path, content, new UTF8Encoding(true));
}
