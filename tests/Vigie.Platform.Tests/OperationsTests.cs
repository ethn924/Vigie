using System.Diagnostics;
using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;

namespace Vigie.Platform.Tests;

/// <summary>Whitelisted operations against this real Windows: simulation never touches it, real runs restore it exactly.</summary>
[Trait("Category", "Machine")]
public sealed class OperationsTests
{
    private const string StartupRunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private static TransactionPlan Plan(params OperationRequest[] items) => new(Guid.NewGuid(), "test", items);

    private static async Task<(TransactionResult Result, TransactionRunner Runner, InMemoryJournal Journal)> Run(ISystemContext ctx, params OperationRequest[] items)
    {
        var journal = new InMemoryJournal();
        var runner = new TransactionRunner(Catalog.Create(), journal);
        var result = await runner.RunAsync(Plan(items), ctx, null, CancellationToken.None);
        return (result, runner, journal);
    }

    [Fact]
    public void Catalog_is_exactly_the_documented_whitelist()
    {
        string[] expected =
        [
            "power.setActivePlan", "startup.setEnabled", "gpu.setPreference", "gaming.setGameMode", "gaming.setHags",
            "gaming.setBackgroundRecording", "storage.optimize", "system.restorePoint", "system.repair", "cleanup.files",
            "network.flushDns", "process.tune", "process.stop", "maintenance.setScheduledTask", "windows.setPreference",
            "apps.install", "vigie.setAutostart", "apps.uninstall", "apps.upgrade", "power.setHibernation", "apps.removePreinstalled",
        ];
        Assert.Equal(expected.Order(), Catalog.Create().Ids.Order());
    }

    [Fact]
    public async Task Simulated_gaming_toggles_change_nothing_in_windows()
    {
        var real = new RealSystemContext();
        var before = real.Registry.Get(RegistryRoot.CurrentUser, GamingState.GameBarKey, "AutoGameModeEnabled");
        var currentlyOn = before?.Number != 0;
        var sim = new SimulatedSystemContext(real);

        var (result, runner, journal) = await Run(sim, OperationRequest.Of(GameModeOperation.OpId, ("enabled", currentlyOn ? "false" : "true")));

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.True(result.Simulated);
        Assert.NotEmpty(sim.Changes);
        Assert.Equal(RegValue.Serialize(before), RegValue.Serialize(real.Registry.Get(RegistryRoot.CurrentUser, GamingState.GameBarKey, "AutoGameModeEnabled")));
        Assert.Equal(currentlyOn ? 0 : 1, sim.Registry.Get(RegistryRoot.CurrentUser, GamingState.GameBarKey, "AutoGameModeEnabled")?.Number);

        var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), sim, CancellationToken.None);
        Assert.True(undo.Success, undo.Message);
        Assert.Equal(RegValue.Serialize(before), RegValue.Serialize(sim.Registry.Get(RegistryRoot.CurrentUser, GamingState.GameBarKey, "AutoGameModeEnabled")));
    }

    [Fact]
    public async Task Simulated_power_plan_switch_leaves_real_plan_active()
    {
        var real = new RealSystemContext();
        var active = real.Power.GetActive();
        var other = real.Power.List().FirstOrDefault(p => p.Id != active);
        if (other is null)
        {
            return; // Only one plan on this PC: nothing to switch to.
        }

        var sim = new SimulatedSystemContext(real);
        var (result, _, _) = await Run(sim, OperationRequest.Of(PowerPlanOperation.OpId, ("plan", other.Id.ToString())));

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.Equal(other.Id, sim.Power.GetActive());
        Assert.Equal(active, real.Power.GetActive());
    }

    [Fact]
    public async Task Real_gpu_preference_is_written_then_undone_exactly()
    {
        var dir = Directory.CreateTempSubdirectory("vigie-test-");
        var exe = Path.Combine(dir.FullName, "jeu-factice.exe");
        await File.WriteAllBytesAsync(exe, [0x4D, 0x5A]);
        var real = new RealSystemContext();
        try
        {
            Assert.Null(real.Registry.Get(RegistryRoot.CurrentUser, GamingState.GpuPreferencesKey, exe));
            var (result, runner, journal) = await Run(real, OperationRequest.Of(GpuPreferenceOperation.OpId, ("exe", exe), ("preference", "2")));

            Assert.Equal(TransactionStatus.Committed, result.Status);
            Assert.Equal("GpuPreference=2;", real.Registry.Get(RegistryRoot.CurrentUser, GamingState.GpuPreferencesKey, exe)?.Text);

            var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), real, CancellationToken.None);
            Assert.True(undo.Success, undo.Message);
            Assert.Null(real.Registry.Get(RegistryRoot.CurrentUser, GamingState.GpuPreferencesKey, exe));
        }
        finally
        {
            real.Registry.Delete(RegistryRoot.CurrentUser, GamingState.GpuPreferencesKey, exe);
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task Real_startup_toggle_writes_task_manager_format_then_undoes()
    {
        var name = "VigieTest-" + Guid.NewGuid().ToString("N")[..8];
        var real = new RealSystemContext();
        try
        {
            var req = OperationRequest.Of(StartupToggleOperation.OpId, ("root", "HKCU"), ("key", StartupRunKey), ("name", name), ("enabled", "false"));
            var (result, runner, journal) = await Run(real, req);

            Assert.Equal(TransactionStatus.Committed, result.Status);
            var written = real.Registry.Get(RegistryRoot.CurrentUser, StartupRunKey, name);
            Assert.NotNull(written?.Bytes);
            Assert.Equal(12, written!.Bytes!.Length);
            Assert.Equal(0x03, written.Bytes[0]);
            Assert.False(SoftwareInventory.IsApproved(written.Bytes));

            var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), real, CancellationToken.None);
            Assert.True(undo.Success, undo.Message);
            Assert.Null(real.Registry.Get(RegistryRoot.CurrentUser, StartupRunKey, name));
        }
        finally
        {
            real.Registry.Delete(RegistryRoot.CurrentUser, StartupRunKey, name);
        }
    }

    [Fact]
    public async Task Startup_toggle_refuses_keys_outside_whitelist()
    {
        var (result, _, _) = await Run(new SimulatedSystemContext(new RealSystemContext()),
            OperationRequest.Of(StartupToggleOperation.OpId, ("root", "HKCU"), ("key", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"), ("name", "x"), ("enabled", "false")));
        Assert.Equal(TransactionStatus.RejectedBeforeChanges, result.Status);
    }

    [Fact]
    public async Task Real_process_priority_is_applied_then_restored()
    {
        using var p = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        try
        {
            var real = new RealSystemContext();
            var before = real.Processes.GetPriority(p.Id);
            var (result, runner, journal) = await Run(real, OperationRequest.Of(ProcessTuningOperation.OpId, ("pid", p.Id.ToString()), ("priority", "BelowNormal")));

            Assert.Equal(TransactionStatus.Committed, result.Status);
            Assert.Equal(ProcessPriority.BelowNormal, real.Processes.GetPriority(p.Id));

            var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), real, CancellationToken.None);
            Assert.True(undo.Success, undo.Message);
            Assert.Equal(before, real.Processes.GetPriority(p.Id));
        }
        finally
        {
            p.Kill();
        }
    }

    private static Process StartPing() =>
        Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;

    [Fact]
    public async Task Real_process_stop_ends_the_named_process()
    {
        using var p = StartPing();
        try
        {
            var (result, _, _) = await Run(new RealSystemContext(), ProcessStopOperation.Request(p.Id, p.ProcessName));
            Assert.Equal(TransactionStatus.Committed, result.Status);
            Assert.True(p.WaitForExit(5000));
        }
        finally
        {
            if (!p.HasExited)
            {
                p.Kill();
            }
        }
    }

    [Fact]
    public async Task Simulated_process_stop_leaves_it_running()
    {
        using var p = StartPing();
        try
        {
            var (result, _, _) = await Run(new SimulatedSystemContext(new RealSystemContext()), ProcessStopOperation.Request(p.Id, p.ProcessName));
            Assert.Equal(TransactionStatus.Committed, result.Status);
            Assert.False(p.HasExited);
        }
        finally
        {
            p.Kill();
        }
    }

    [Fact]
    public async Task Process_stop_refuses_a_number_now_used_by_another_program()
    {
        using var p = StartPing();
        try
        {
            var (result, _, _) = await Run(new RealSystemContext(), ProcessStopOperation.Request(p.Id, "notepad"));
            Assert.Equal(TransactionStatus.RejectedBeforeChanges, result.Status);
            Assert.False(p.HasExited);
        }
        finally
        {
            p.Kill();
        }
    }

    [Fact]
    public async Task Process_stop_refuses_critical_processes_and_vigie_itself()
    {
        var (own, _, _) = await Run(new SimulatedSystemContext(new RealSystemContext()), ProcessStopOperation.Request(Environment.ProcessId, Process.GetCurrentProcess().ProcessName));
        Assert.Equal(TransactionStatus.RejectedBeforeChanges, own.Status);
        if (Process.GetProcessesByName("csrss").FirstOrDefault() is { } csrss)
        {
            var (critical, _, _) = await Run(new SimulatedSystemContext(new RealSystemContext()), ProcessStopOperation.Request(csrss.Id, "csrss"));
            Assert.Equal(TransactionStatus.RejectedBeforeChanges, critical.Status);
        }
    }

    [Fact]
    public async Task Process_tuning_refuses_critical_processes()
    {
        var csrss = Process.GetProcessesByName("csrss").FirstOrDefault();
        if (csrss is null)
        {
            return;
        }

        var (result, _, _) = await Run(new SimulatedSystemContext(new RealSystemContext()),
            OperationRequest.Of(ProcessTuningOperation.OpId, ("pid", csrss.Id.ToString()), ("priority", "Idle")));
        Assert.Equal(TransactionStatus.RejectedBeforeChanges, result.Status);
    }

    [Fact]
    public async Task Cleanup_refuses_young_files_and_never_deletes_in_simulation()
    {
        var real = new RealSystemContext();
        var (young, _, _) = await Run(new SimulatedSystemContext(real), OperationRequest.Of(TempCleanupOperation.OpId, ("target", "UserTemp"), ("minAgeHours", "1")));
        Assert.Equal(TransactionStatus.RejectedBeforeChanges, young.Status);

        var dir = Directory.CreateTempSubdirectory("vigie-test-");
        var file = Path.Combine(dir.FullName, "vieux.tmp");
        await File.WriteAllTextAsync(file, "x");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-10));
        try
        {
            var sim = new SimulatedSystemContext(real);
            var (result, _, _) = await Run(sim, OperationRequest.Of(TempCleanupOperation.OpId, ("target", "UserTemp"), ("minAgeHours", "48")));
            Assert.Equal(TransactionStatus.Committed, result.Status);
            Assert.True(File.Exists(file));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void Real_cleaner_deletes_only_inside_its_root()
    {
        var real = new RealSystemContext();
        var dir = Directory.CreateTempSubdirectory("vigie-test-");
        var inside = Path.Combine(dir.FullName, "vieux.tmp");
        File.WriteAllText(inside, "x");
        var outsideDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VigieTestOutside-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(outsideDir);
        var outside = Path.Combine(outsideDir, "garder.txt");
        File.WriteAllText(outside, "x");
        try
        {
            var report = real.Files.Delete(CleanupTarget.UserTemp,
            [
                new CleanupCandidate(inside, 1, DateTimeOffset.UtcNow.AddDays(-10)),
                new CleanupCandidate(outside, 1, DateTimeOffset.UtcNow.AddDays(-10)),
                new CleanupCandidate(Path.Combine(dir.FullName, "..", "..", "garder.txt"), 1, DateTimeOffset.UtcNow.AddDays(-10)),
            ]);
            Assert.False(File.Exists(inside));
            Assert.True(File.Exists(outside));
            Assert.Equal(1, report.Deleted);
        }
        finally
        {
            Directory.Delete(outsideDir, true);
            dir.Delete(true);
        }
    }

    [Fact]
    public async Task Simulated_scheduled_task_toggle_leaves_real_task_untouched()
    {
        var real = new RealSystemContext();
        var before = real.Tasks.IsEnabled(ScheduledTaskOperation.DriveOptimization);
        if (before is null)
        {
            return; // Task unreadable on this PC.
        }

        var sim = new SimulatedSystemContext(real);
        var (result, _, _) = await Run(sim, OperationRequest.Of(ScheduledTaskOperation.OpId, ("task", ScheduledTaskOperation.DriveOptimization), ("enabled", before.Value ? "false" : "true")));
        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.Equal(!before, sim.Tasks.IsEnabled(ScheduledTaskOperation.DriveOptimization));
        Assert.Equal(before, real.Tasks.IsEnabled(ScheduledTaskOperation.DriveOptimization));

        var (refused, _, _) = await Run(sim, OperationRequest.Of(ScheduledTaskOperation.OpId, ("task", @"\Microsoft\Windows\WindowsUpdate\Scheduled Start"), ("enabled", "false")));
        Assert.Equal(TransactionStatus.RejectedBeforeChanges, refused.Status);
    }

    [Fact]
    public async Task Optimize_never_defragments_an_ssd()
    {
        var real = new RealSystemContext();
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Windows)[0];
        var media = real.Volumes.MediaOf(system);
        var op = Catalog.Create().Create(OptimizeVolumeOperation.OpId, new SimulatedSystemContext(real))!;
        var inspection = await op.InspectAsync(OperationRequest.Of(OptimizeVolumeOperation.OpId, ("drive", system.ToString())), CancellationToken.None);
        if (media == DriveMedia.Ssd)
        {
            Assert.Contains("TRIM", inspection.PlannedState);
        }

        Assert.NotEqual(DriveMedia.Unknown, media);
    }
}
