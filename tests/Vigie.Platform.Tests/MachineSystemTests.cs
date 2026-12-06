using Vigie.Collectors.Machine;
using Xunit.Abstractions;

namespace Vigie.Platform.Tests;

[Trait("Category", "Machine")]
public sealed class MachineSystemTests(ITestOutputHelper output)
{
    [Fact]
    public void Event_scan_runs_and_every_finding_has_evidence()
    {
        var scan = new EventDiagnostics().Scan(30);
        foreach (var e in scan.Errors)
        {
            output.WriteLine("ERR " + e);
        }

        foreach (var f in scan.Findings)
        {
            output.WriteLine($"{f.Severity} {f.Certainty} {f.Title} x{f.Occurrences} [{f.Source}]");
            Assert.NotEmpty(f.Evidence);
            Assert.InRange(f.Confidence, 0, 1);
        }

        output.WriteLine($"Démarrages mesurés : {scan.BootTimes.Count}");
    }

    [Fact]
    public void Security_checks_are_all_reported()
    {
        var checks = SecurityStatus.Read();
        foreach (var c in checks)
        {
            output.WriteLine($"{c.State,-8} {c.Label} = {c.Value} [{c.Source}]");
        }

        Assert.Contains(checks, c => c.Id.StartsWith("firewall", StringComparison.Ordinal));
        Assert.Contains(checks, c => c.Id == "tpm");
    }

    [Fact]
    public void Software_inventory_reads()
    {
        var drivers = SoftwareInventory.Drivers();
        var problems = SoftwareInventory.ProblemDevices();
        var startup = SoftwareInventory.Startup();
        var services = SoftwareInventory.Services();
        var apps = SoftwareInventory.Applications();
        output.WriteLine($"Pilotes {drivers.Count}, problèmes {problems.Count}, démarrage {startup.Count}, services {services.Count}, applications {apps.Count}");
        foreach (var p in problems)
        {
            output.WriteLine($"  PB {p.Name} : {p.Meaning}");
        }

        foreach (var s in startup)
        {
            output.WriteLine($"  START {(s.Enabled ? "on " : "off")} {s.Location} {s.Name} ({s.Publisher})");
        }

        foreach (var a in SoftwareInventory.OptimizerSuites(apps))
        {
            output.WriteLine($"  SUITE {a.Name} {a.Version}");
        }

        Assert.NotEmpty(drivers);
        Assert.NotEmpty(services);
        Assert.Contains(services, s => s.Critical);
    }

    [Fact]
    public void Power_and_gaming_state_read()
    {
        foreach (var s in PowerProfiles.Schemes())
        {
            output.WriteLine($"PLAN {(s.Active ? "*" : " ")} {s.Name} {s.Id} {s.BuiltInRole}");
        }

        foreach (var v in PowerProfiles.KeySettings(PowerProfiles.Active()))
        {
            output.WriteLine($"  {v.Label} AC={v.Ac} DC={v.Dc} {v.Unit}");
        }

        var g = GamingState.Settings();
        output.WriteLine($"GameMode={g.GameModeEnabled} HAGS={g.HagsEnabled} DVR={g.BackgroundRecording} Capture={g.CaptureEnabled} prefs={g.GpuPreferences.Count} global={g.DirectXGlobal}");
        var games = GamingState.InstalledGames();
        output.WriteLine($"Jeux : {games.Count} — {string.Join(", ", games.Take(15).Select(x => $"{x.Name} ({x.Launcher})"))}");
        Assert.NotEqual(Guid.Empty, PowerProfiles.Active());
    }

    [Fact]
    public async Task Network_ping_gateway_works()
    {
        var gw = NetworkDiagnostics.Gateway();
        Assert.NotNull(gw);
        var p = await NetworkDiagnostics.PingAsync(gw!.ToString(), "Passerelle", 5, 100);
        output.WriteLine($"Passerelle : {p.Received}/{p.Sent} moy {p.AvgMs:0.0} ms gigue {p.JitterMs:0.0}");
        foreach (var dns in NetworkDiagnostics.ConfiguredDns())
        {
            var t = await NetworkDiagnostics.TimeDnsAsync(dns, "configuré", true);
            output.WriteLine($"DNS {t.Server} médiane {t.MedianMs:0.0} ms, échecs {t.Failures}/{t.Attempts}");
        }

        Assert.True(p.Received > 0);
    }

    [Fact]
    public void Processes_sample_twice()
    {
        var pm = new ProcessMonitor();
        pm.Sample();
        Thread.Sleep(500);
        var list = pm.Sample();
        foreach (var p in list.OrderByDescending(p => p.CpuPercent).Take(5))
        {
            output.WriteLine($"{p.Name} {p.CpuPercent}% {p.WorkingSet / 1048576} Mo {(p.Critical ? "CRITIQUE" : string.Empty)}");
        }

        Assert.Contains(list, p => p.Critical);
    }
}
