using Vigie.Collectors.Inventory;
using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Vigie.Operations.Ops;

namespace Vigie.Platform.Tests;

/// <summary>Engine rules on hand-made snapshots: no dependency on this PC.</summary>
public sealed class EngineRuleTests
{
    private static readonly Guid ThirdParty = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static MachineSnapshot Healthy(Func<MachineSnapshot, MachineSnapshot>? change = null)
    {
        var s = new MachineSnapshot(
            At: new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero),
            Inventory: new HardwareInventory(DateTimeOffset.Now, [new HardwareComponent(ComponentCategory.Cpu, "CPU", []), new HardwareComponent(ComponentCategory.Gpu, "GPU", [])]),
            ActivePlan: PowerProfiles.Balanced,
            Plans: [new PowerScheme(PowerProfiles.Balanced, "Utilisation normale", true, "Équilibré (Windows)")],
            ActivePlanSettings: [new PowerSettingValue("État minimal du processeur", 5, 5, "%"), new PowerSettingValue("État maximal du processeur", 100, 100, "%")],
            Startup: [],
            OptimizerSuites: [],
            Gaming: new GamingSettings(true, true, false, false, null, []),
            HagsSupported: true,
            Security: [new SecurityCheck("defender", "Defender", CheckState.Ok, "Actif", "test")],
            Events: new EventScan([], [], [], 30),
            ProblemDevices: [],
            Volumes: [new VolumeFact('C', "Système", 1_000_000_000_000, 400_000_000_000, DriveMedia.Ssd, true, false)],
            Nics: [new NicFact("Ethernet", "Ethernet", true, 1000, 1000)],
            Displays: [new DisplayMode(@"\\.\DISPLAY1", "NVIDIA GeForce RTX 4070", 2560, 1440, 165, true, 165)],
            NvidiaGpus: [],
            HasDiscreteGpu: true,
            HasBattery: false,
            Memory: new MemoryFact(32L << 30, 2, 2, "Actif (au-delà du JEDEC)", null, 40, 8L << 30),
            Trim: new ScheduledTaskFact(true, true, new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero), 0),
            Cleanup: [],
            BiosDate: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            Uptime: TimeSpan.FromDays(1),
            Errors: []);
        return change is null ? s : change(s);
    }

    [Fact]
    public void Healthy_machine_has_nothing_to_do_and_scores_full()
    {
        var r = RecommendationEngine.Evaluate(Healthy());
        Assert.True(r.NothingToDo);
        Assert.Empty(r.Findings);
        Assert.NotEmpty(r.Passed);
        Assert.All(r.Advice, a => Assert.Null(a.Operation));
        Assert.Null(r.Scores.Single(x => x.Domain == HealthDomain.Thermal).Score);
        Assert.Equal(100, RecommendationEngine.Overall(r.Scores));
    }

    [Fact]
    public async Task Healthy_machine_optimize_concludes_nothing_left()
    {
        var r = RecommendationEngine.Evaluate(Healthy());
        var optimizer = new Optimizer(new FakeContext(), Catalog.Create(), new InMemoryJournal(), null);
        var plan = optimizer.BuildPlan(r);
        Assert.True(plan.IsEmpty);
        var report = await optimizer.ExecuteAsync(r, plan, simulate: false, null, CancellationToken.None);
        Assert.Equal(Optimizer.NothingLeft, report.Conclusion);
    }

    [Fact]
    public void Third_party_plan_pinning_cpu_proposes_balanced_as_moderate()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with
        {
            ActivePlan = ThirdParty,
            Plans = [.. s.Plans, new PowerScheme(ThirdParty, "Booster Plan", true, null)],
            ActivePlanSettings = [new PowerSettingValue("État minimal du processeur", 100, 100, "%"), new PowerSettingValue("État maximal du processeur", 100, 100, "%")],
        }));
        var rec = Assert.Single(r.Recommendations, x => x.Id == "power.balanced");
        Assert.Equal(RecommendationClass.Moderate, rec.Class);
        Assert.False(rec.EligibleForAutomaticPlan);
        Assert.Equal(PowerProfiles.Balanced.ToString(), rec.Operation!.Get("plan"));
    }

    [Fact]
    public void Power_saver_on_desktop_is_fixed_automatically()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with
        {
            ActivePlan = PowerProfiles.PowerSaver,
            Plans = [.. s.Plans, new PowerScheme(PowerProfiles.PowerSaver, "Économie", true, "Économie d'énergie (Windows)")],
            ActivePlanSettings = [new PowerSettingValue("État maximal du processeur", 70, 70, "%")],
        }));
        Assert.Contains(r.Automatic, x => x.Id == "power.balanced");
        Assert.Contains(r.Findings, f => f.Id == "power.maxState");
        Assert.True(r.Scores.Single(x => x.Domain == HealthDomain.Cpu).Score < 100);
    }

    [Fact]
    public void Low_refresh_rate_is_reported_with_manual_fix()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with { Displays = [new DisplayMode(@"\\.\DISPLAY1", "NVIDIA GeForce RTX 4070", 2560, 1440, 60, true, 165)] }));
        Assert.Contains(r.Findings, f => f.Title.Contains("60 Hz", StringComparison.Ordinal));
        var rec = Assert.Single(r.Recommendations, x => x.Id.StartsWith("display.refresh", StringComparison.Ordinal));
        Assert.Null(rec.Operation);
        Assert.NotNull(rec.ManualAction);
    }

    [Fact]
    public void Monitor_on_motherboard_output_is_high_severity()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with { Displays = [new DisplayMode(@"\\.\DISPLAY1", "AMD Radeon(TM) Graphics", 2560, 1440, 144, true, 144)] }));
        Assert.Contains(r.Findings, f => f.Title == "Écran branché sur la carte mère" && f.Severity == Severity.High);
    }

    [Fact]
    public void Disabled_game_mode_is_an_automatic_safe_fix()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with { Gaming = s.Gaming with { GameModeEnabled = false } }));
        var rec = Assert.Single(r.Automatic);
        Assert.Equal(GameModeOperation.OpId, rec.Operation!.OperationId);
    }

    [Fact]
    public void Hags_is_never_proposed_when_driver_lacks_support()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with { HagsSupported = false, Gaming = s.Gaming with { HagsEnabled = false } }));
        Assert.DoesNotContain(r.Recommendations, x => x.Id == "gaming.hags");
    }

    [Fact]
    public void Almost_full_system_drive_is_high_severity()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with { Volumes = [new VolumeFact('C', null, 1000, 40, DriveMedia.Ssd, true, false)] }));
        Assert.Contains(r.Findings, f => f.Id == "storage.free.C" && f.Severity == Severity.High);
    }

    [Fact]
    public void Cleanup_is_safe_but_never_automatic_because_irreversible()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with
        {
            Cleanup = [new CleanupEstimate(CleanupTarget.UserTemp, @"C:\Temp", 10, 2L << 30, [("gros", 2L << 30)])],
        }));
        var rec = Assert.Single(r.Recommendations, x => x.Id == "cleanup.UserTemp");
        Assert.Equal(RecommendationClass.Safe, rec.Class);
        Assert.False(rec.EligibleForAutomaticPlan);
        Assert.Contains(rec.Evidence, e => e.Contains("gros", StringComparison.Ordinal));
    }

    [Fact]
    public void Ssd_is_only_ever_trimmed()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with { Trim = new ScheduledTaskFact(true, false, null, null) }));
        Assert.Contains(r.Automatic, x => x.Id == "maintenance.optimizeTask");
        Assert.Contains(r.Automatic, x => x.Id == "storage.trim" && x.Operation!.OperationId == OptimizeVolumeOperation.OpId);
        Assert.Contains(r.Advice, x => x.Id == "myth.ssdDefrag" && x.Class == RecommendationClass.NotRecommended);
    }

    [Fact]
    public void Startup_entries_skip_security_and_microsoft()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with
        {
            Startup =
            [
                new StartupEntry("SecurityHealth", "x", StartupLocation.RunLocalMachine, true, "Microsoft Corporation", "HKLM", "k", "SecurityHealth"),
                new StartupEntry("Teams", "x", StartupLocation.RunCurrentUser, true, "Microsoft Corporation", "HKCU", "k", "Teams"),
                new StartupEntry("RgbTool", "x", StartupLocation.RunCurrentUser, true, "Vendor", "HKCU", "k", "RgbTool"),
                new StartupEntry("Off", "x", StartupLocation.RunCurrentUser, false, "Vendor", "HKCU", "k", "Off"),
            ],
        }));
        var rec = Assert.Single(r.Recommendations, x => x.Id.StartsWith("startup.", StringComparison.Ordinal));
        Assert.Equal("startup.RgbTool", rec.Id);
        Assert.Equal(RecommendationClass.Moderate, rec.Class);
    }

    [Fact]
    public void Security_problems_lower_the_score_and_old_bios_is_advanced_manual()
    {
        var r = RecommendationEngine.Evaluate(Healthy(s => s with
        {
            Security = [new SecurityCheck("defender.rtp", "Protection en temps réel", CheckState.Bad, "Désactivée", "test")],
            BiosDate = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero),
        }));
        Assert.Equal(80, r.Scores.Single(x => x.Domain == HealthDomain.Security).Score);
        var bios = Assert.Single(r.Recommendations, x => x.Id == "firmware.bios");
        Assert.Equal(RecommendationClass.Advanced, bios.Class);
        Assert.Null(bios.Operation);
    }

    [Fact]
    public void Penalty_weighs_hypotheses_half_and_repeats_capped()
    {
        Finding F(Severity sev, Certainty c, int n) => new("x", HealthDomain.System, "t", "d", sev, c, "s", ["e"], [], 1, [], Occurrences: n);
        Assert.Equal(40, RecommendationEngine.Penalty(F(Severity.Critical, Certainty.Confirmed, 1)));
        Assert.Equal(5, RecommendationEngine.Penalty(F(Severity.Medium, Certainty.Hypothesis, 1)));
        Assert.Equal(40, RecommendationEngine.Penalty(F(Severity.High, Certainty.Confirmed, 50)));
    }

    [Fact]
    public void Link_speed_text_parses_french_formats()
    {
        Assert.Equal(2500, SnapshotBuilder.ParseMbps("2,5 Gbit/s"));
        Assert.Equal(1000, SnapshotBuilder.ParseMbps("1 Gbit/s"));
        Assert.Equal(100, SnapshotBuilder.ParseMbps("100 Mbit/s"));
        Assert.Null(SnapshotBuilder.ParseMbps("Wi-Fi 7"));
    }

    private sealed class FakeContext : ISystemContext
    {
        public ExecutionMode Mode => ExecutionMode.Real;

        public bool IsElevated => false;

        public IRegistryStore Registry => throw new NotSupportedException();

        public IPowerPlans Power => throw new NotSupportedException();

        public IVolumeMaintenance Volumes => throw new NotSupportedException();

        public ISystemRepair Repair => throw new NotSupportedException();

        public IRestorePoints RestorePoints => throw new NotSupportedException();

        public IFileCleaner Files => throw new NotSupportedException();

        public IProcessTuning Processes => throw new NotSupportedException();

        public INetworkMaintenance Network => throw new NotSupportedException();

        public IScheduledTasks Tasks => throw new NotSupportedException();
    }
}
