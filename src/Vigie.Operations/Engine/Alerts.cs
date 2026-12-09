using System.Globalization;
using Vigie.Collectors;
using Vigie.Core.Model;
using Vigie.Core.Operations;

namespace Vigie.Operations.Engine;

public sealed record AlertThresholds(double CpuTempC = 90, double GpuTempC = 85, double MemoryPercent = 95, double DiskFreePercent = 10, double DiskTempC = 70, double CpuPerfLimitPercent = 85);

/// <summary>Where the alert leads when clicked.</summary>
public enum AlertTarget
{
    Dashboard,
    Storage,
    Maintenance,
    Optimize,
    Updates,
}

/// <param name="Key">Same key, same problem: it is announced again only after its cooldown.</param>
public sealed record Alert(string Key, string Title, string Text, AlertTarget Target, DateTimeOffset At);

public sealed record DriveSpace(string Name, long FreeBytes, long TotalBytes);

/// <summary>
/// Decides which problems are worth a notification. Only measured values raise an alert (a missing sensor raises
/// nothing); a temperature or memory load must last several readings in a row; each problem is announced once per
/// cooldown, so a hot game session gives one notification, not one a minute.
/// </summary>
public sealed class AlertEvaluator(int sustainedReadings = 2)
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    private readonly Dictionary<string, int> _streak = [];
    private readonly Dictionary<string, DateTimeOffset> _announced = [];

    public static TimeSpan LoadCooldown { get; } = TimeSpan.FromHours(1);

    public static TimeSpan DiskSpaceCooldown { get; } = TimeSpan.FromHours(12);

    public static TimeSpan DiskHealthCooldown { get; } = TimeSpan.FromHours(24);

    public IReadOnlyList<Alert> Evaluate(DateTimeOffset now, MonitorSnapshot? live, IReadOnlyList<DriveSpace> drives, IReadOnlyList<DiskHealth>? disks, AlertThresholds t)
    {
        var alerts = new List<Alert>();
        if (live is not null)
        {
            Sustained(alerts, now, live.Find("cpu.temp"), t.CpuTempC, "temp.cpu", "Processeur très chaud",
                (v, src) => $"Processeur à {v:0} °C depuis plusieurs mesures (seuil {t.CpuTempC:0} °C). Vérifiez la ventilation et la poussière. Source : {src}.");
            Sustained(alerts, now, live.Find("gpu0.temp"), t.GpuTempC, "temp.gpu", "Carte graphique très chaude",
                (v, src) => $"Carte graphique à {v:0} °C depuis plusieurs mesures (seuil {t.GpuTempC:0} °C). Source : {src}.");
            // Held back under real load only: a limit while idle is the power plan saving energy, not a problem.
            var busy = live.Value("cpu.load") is >= 50;
            var limit = live.Find("cpu.perfLimit");
            Sustained(alerts, now, busy && limit?.Value is { } l ? limit with { Value = 100 - l } : null, 100 - t.CpuPerfLimitPercent, "cpu.throttle", "Processeur bridé",
                (v, src) => $"Sous forte charge, le processeur est limité à {100 - v:0} % de sa performance nominale depuis plusieurs mesures : chaleur, budget d'énergie ou plan d'alimentation. Source : {src}.", 2);
            Sustained(alerts, now, live.Find("mem.load"), t.MemoryPercent, "mem.load", "Mémoire presque pleine",
                (v, src) => $"Mémoire utilisée à {v:0} % (seuil {t.MemoryPercent:0} %). La page Processus montre ce qui la consomme. Source : {src}.", 2);
        }

        foreach (var d in drives.Where(d => d.TotalBytes > 0))
        {
            var percent = 100.0 * d.FreeBytes / d.TotalBytes;
            if (percent < t.DiskFreePercent)
            {
                Announce(alerts, now, $"disk.free.{d.Name}", DiskSpaceCooldown, $"Disque {d.Name} presque plein",
                    $"{Units.Bytes(d.FreeBytes)} libres sur {Units.Bytes(d.TotalBytes)} ({percent.ToString("0.#", Fr)} %, seuil {t.DiskFreePercent:0} %). La page Espace disque montre ce qui prend la place. Source : Windows (volume).",
                    AlertTarget.Storage);
            }
        }

        foreach (var disk in disks ?? [])
        {
            var id = $"{disk.Model}#{disk.DiskNumber}";
            if (disk.ReadErrorsUncorrected is > 0)
            {
                Announce(alerts, now, "disk.errors." + id, DiskHealthCooldown, "Erreurs de lecture sur un disque",
                    $"{disk.Model} signale {disk.ReadErrorsUncorrected} erreur(s) de lecture non corrigée(s). Sauvegardez vos données. Source : {disk.Source}.", AlertTarget.Maintenance);
            }

            if (disk.WearPercent is >= 90)
            {
                Announce(alerts, now, "disk.wear." + id, DiskHealthCooldown, "Disque en fin de vie",
                    $"{disk.Model} est usé à {disk.WearPercent:0} %. Prévoyez son remplacement et sauvegardez vos données. Source : {disk.Source}.", AlertTarget.Maintenance);
            }

            if (disk.AvailableSparePercent is <= 10)
            {
                Announce(alerts, now, "disk.spare." + id, DiskHealthCooldown, "Réserve d'un SSD presque épuisée",
                    $"{disk.Model} n'a plus que {disk.AvailableSparePercent:0} % de réserve. Sauvegardez vos données. Source : {disk.Source}.", AlertTarget.Maintenance);
            }

            if (disk.TemperatureC is { } temp && temp >= t.DiskTempC)
            {
                Announce(alerts, now, "disk.temp." + id, LoadCooldown, "Disque très chaud",
                    $"{disk.Model} à {temp:0} °C (seuil {t.DiskTempC:0} °C). Source : {disk.Source}.", AlertTarget.Maintenance);
            }
        }

        return alerts;
    }

    private void Sustained(List<Alert> alerts, DateTimeOffset now, SensorReading? reading, double limit, string key, string title, Func<double, string, string> text, int extra = 0)
    {
        if (reading?.Value is not { } v || v < limit)
        {
            _streak[key] = 0;
            return;
        }

        _streak[key] = _streak.GetValueOrDefault(key) + 1;
        if (_streak[key] >= sustainedReadings + extra)
        {
            Announce(alerts, now, key, LoadCooldown, title, text(v, reading.Source), AlertTarget.Dashboard);
        }
    }

    private void Announce(List<Alert> alerts, DateTimeOffset now, string key, TimeSpan cooldown, string title, string text, AlertTarget target)
    {
        if (_announced.TryGetValue(key, out var last) && now - last < cooldown)
        {
            return;
        }

        _announced[key] = now;
        alerts.Add(new Alert(key, title, text, target, now));
    }
}
