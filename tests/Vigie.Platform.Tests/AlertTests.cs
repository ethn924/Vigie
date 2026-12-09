using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;

namespace Vigie.Platform.Tests;

/// <summary>Background alerts: only measured values, only lasting problems, once per cooldown.</summary>
public sealed class AlertTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);
    private static readonly AlertThresholds Limits = new();

    private static MonitorSnapshot Live(DateTimeOffset at, params (string Id, double? Value)[] values) =>
        new(at, [.. values.Select(v => new SensorReading(v.Id, ComponentCategory.Cpu, "test", SensorKind.Temperature, v.Id, v.Value, "°C", "capteur de test", at))], []);

    [Fact]
    public void A_missing_or_unread_sensor_raises_nothing()
    {
        var e = new AlertEvaluator();

        for (var i = 0; i < 5; i++)
        {
            Assert.Empty(e.Evaluate(T0.AddSeconds(30 * i), Live(T0, ("cpu.temp", null)), [], null, Limits));
            Assert.Empty(e.Evaluate(T0.AddSeconds(30 * i), Live(T0), [], null, Limits));
        }
    }

    [Fact]
    public void A_hot_processor_is_announced_once_it_lasts_then_not_again_before_the_cooldown()
    {
        var e = new AlertEvaluator();

        Assert.Empty(e.Evaluate(T0, Live(T0, ("cpu.temp", 95)), [], null, Limits));
        var alert = Assert.Single(e.Evaluate(T0.AddSeconds(30), Live(T0, ("cpu.temp", 96)), [], null, Limits));
        Assert.Empty(e.Evaluate(T0.AddMinutes(30), Live(T0, ("cpu.temp", 97)), [], null, Limits));
        Assert.Single(e.Evaluate(T0.AddMinutes(62), Live(T0, ("cpu.temp", 97)), [], null, Limits));

        Assert.Equal(AlertTarget.Dashboard, alert.Target);
        Assert.Contains("96 °C", alert.Text, StringComparison.Ordinal);
        Assert.Contains("capteur de test", alert.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_short_peak_is_not_announced()
    {
        var e = new AlertEvaluator();

        Assert.Empty(e.Evaluate(T0, Live(T0, ("cpu.temp", 95)), [], null, Limits));
        Assert.Empty(e.Evaluate(T0.AddSeconds(30), Live(T0, ("cpu.temp", 70)), [], null, Limits));
        Assert.Empty(e.Evaluate(T0.AddSeconds(60), Live(T0, ("cpu.temp", 95)), [], null, Limits));
    }

    [Fact]
    public void Memory_must_stay_full_longer_than_a_temperature()
    {
        var e = new AlertEvaluator();

        for (var i = 0; i < 3; i++)
        {
            Assert.Empty(e.Evaluate(T0.AddSeconds(30 * i), Live(T0, ("mem.load", 97)), [], null, Limits));
        }

        Assert.Single(e.Evaluate(T0.AddSeconds(90), Live(T0, ("mem.load", 97)), [], null, Limits));
    }

    [Fact]
    public void A_processor_held_back_under_load_is_announced_but_not_when_idle()
    {
        var idle = new AlertEvaluator();
        var busy = new AlertEvaluator();

        for (var i = 0; i < 6; i++)
        {
            Assert.Empty(idle.Evaluate(T0.AddSeconds(30 * i), Live(T0, ("cpu.load", 5), ("cpu.perfLimit", 40)), [], null, Limits));
        }

        for (var i = 0; i < 3; i++)
        {
            Assert.Empty(busy.Evaluate(T0.AddSeconds(30 * i), Live(T0, ("cpu.load", 90), ("cpu.perfLimit", 70)), [], null, Limits));
        }

        var alert = Assert.Single(busy.Evaluate(T0.AddSeconds(90), Live(T0, ("cpu.load", 90), ("cpu.perfLimit", 70)), [], null, Limits));
        Assert.Contains("70 %", alert.Text, StringComparison.Ordinal);
        Assert.Empty(new AlertEvaluator().Evaluate(T0, Live(T0, ("cpu.load", 90), ("cpu.perfLimit", 100)), [], null, Limits));
    }

    [Fact]
    public void A_nearly_full_disk_leads_to_the_disk_space_page_twice_a_day_at_most()
    {
        var e = new AlertEvaluator();
        DriveSpace[] full = [new("C:", 20L << 30, 500L << 30), new("D:", 400L << 30, 1000L << 30)];

        var alert = Assert.Single(e.Evaluate(T0, null, full, null, Limits));
        Assert.Empty(e.Evaluate(T0.AddHours(6), null, full, null, Limits));
        Assert.Single(e.Evaluate(T0.AddHours(13), null, full, null, Limits));

        Assert.Equal(AlertTarget.Storage, alert.Target);
        Assert.Contains("C:", alert.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void Disk_health_alerts_need_a_measured_problem()
    {
        DiskHealth Disk(long? errors, double? wear, double? spare, double? temp) =>
            new("SSD test", 0, temp, null, wear, spare, null, null, null, null, errors, null, null, "compteurs de test", null);
        var e = new AlertEvaluator();

        Assert.Empty(e.Evaluate(T0, null, [], [Disk(null, null, null, null), Disk(0, 12, 100, 40)], Limits));
        var alerts = e.Evaluate(T0, null, [], [Disk(3, 95, 5, 75)], Limits);

        Assert.Equal(4, alerts.Count);
        Assert.All(alerts, a => Assert.Equal(AlertTarget.Maintenance, a.Target));
        Assert.All(alerts, a => Assert.Contains("compteurs de test", a.Text, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"C:\Programmes\Autre.exe")]
    [InlineData("Vigie.exe")]
    [InlineData(@"C:\Vigie\Vigie.exe"" --autre")]
    public void Autostart_accepts_only_the_path_of_vigie_itself(string exe) =>
        Assert.False(new VigieAutostartOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(VigieAutostartOperation.Request(true, exe)).IsValid);
}

/// <summary>Vigie's own start with Windows, written for real then undone exactly.</summary>
[Trait("Category", "Machine")]
public sealed class AutostartMachineTests
{
    [Fact]
    public async Task Real_autostart_is_written_then_undone_exactly()
    {
        var folder = Directory.CreateTempSubdirectory("vigie-test-");
        var exe = Path.Combine(folder.FullName, "Vigie.exe");
        await File.WriteAllBytesAsync(exe, []);
        var real = new RealSystemContext();
        var before = real.Registry.Get(RegistryRoot.CurrentUser, VigieAutostartOperation.RunKey, VigieAutostartOperation.ValueName);
        var journal = new InMemoryJournal();
        var runner = new TransactionRunner(Catalog.Create(), journal);
        try
        {
            var result = await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), "test", [VigieAutostartOperation.Request(true, exe)]), real, null, CancellationToken.None);
            Assert.Equal(TransactionStatus.Committed, result.Status);
            Assert.Equal(VigieAutostartOperation.Command(exe), real.Registry.Get(RegistryRoot.CurrentUser, VigieAutostartOperation.RunKey, VigieAutostartOperation.ValueName)?.Text);
        }
        finally
        {
            if (journal.ReadAll().SingleOrDefault(x => x.Phase == JournalPhase.Committed) is { } committed)
            {
                var undo = await runner.UndoAsync(committed, real, CancellationToken.None);
                Assert.True(undo.Success, undo.Message);
            }

            folder.Delete(true);
        }

        Assert.Equal(RegValue.Serialize(before), RegValue.Serialize(real.Registry.Get(RegistryRoot.CurrentUser, VigieAutostartOperation.RunKey, VigieAutostartOperation.ValueName)));
    }
}
