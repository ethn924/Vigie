using Vigie.Collectors.Machine;
using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;

namespace Vigie.Platform.Tests;

/// <summary>The « new PC » profile: file format, winget output, path portability. No machine access.</summary>
public sealed class ProfileFormatTests
{
    [Fact]
    public void Profile_survives_a_save_and_reload()
    {
        var p = new MachineProfile
        {
            CreatedAt = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero),
            Preferences = [new ProfilePreference("taskbar.alignment", ["dword:0"])],
            PowerPlan = new ProfilePowerPlan(Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e"), "Utilisation normale"),
            GameMode = true,
            Apps = [new ProfileApp("Valve.Steam", "Steam")],
            StartupDisabled = ["Discord"],
        };

        var back = MachineProfile.FromJson(p.ToJson());

        Assert.Equal("dword:0", back.Preferences.Single().Values.Single());
        Assert.Equal(p.PowerPlan, back.PowerPlan);
        Assert.True(back.GameMode);
        Assert.Equal("Valve.Steam", back.Apps.Single().Id);
        Assert.Equal("Discord", back.StartupDisabled.Single());
    }

    [Fact]
    public void Profile_reader_refuses_other_files_and_newer_versions()
    {
        Assert.Throws<InvalidDataException>(() => MachineProfile.FromJson("{\"Format\":\"autre\"}"));
        Assert.Throws<InvalidDataException>(() => MachineProfile.FromJson("pas du json"));
        Assert.Throws<InvalidDataException>(() => MachineProfile.FromJson("{\"Format\":\"vigie-profile\",\"Version\":99}"));
    }

    [Fact]
    public void Paths_in_the_user_folder_are_written_relative_to_it()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var exe = Path.Combine(local, "Programs", "Jeu", "jeu.exe");

        var token = ProfileService.Tokenize(exe);

        Assert.StartsWith("%LOCALAPPDATA%\\", token, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.UserName, token, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(exe, ProfileService.Expand(token), ignoreCase: true);
        Assert.Equal(@"D:\Jeux\jeu.exe", ProfileService.Tokenize(@"D:\Jeux\jeu.exe"));
    }

    [Fact]
    public void Winget_export_and_list_are_read_by_identifier()
    {
        const string export = """
            {"Sources":[{"Packages":[{"PackageIdentifier":"Git.Git"},{"PackageIdentifier":"Valve.Steam"},{"PackageIdentifier":"Git.Git"}]}]}
            """;
        const string list = "Nom                ID            Version\r\n--------------------------------------\r\nGit                Git.Git       2.50\r\nSteam 日本語版      Valve.Steam   3.0\r\n";
        const string output = "Le package installé n’est pas disponible à partir d’une source : WinRAR\r\nInstalled package is not available from any source: Realtek Audio Control\r\n";

        var ids = WingetText.ExportedIds(export);
        var names = WingetText.Names(list, ids);

        Assert.Equal(["Git.Git", "Valve.Steam"], ids);
        Assert.Equal("Git", names["Git.Git"]);
        Assert.Equal("Steam 日本語版", names["Valve.Steam"]);
        Assert.Equal(["WinRAR", "Realtek Audio Control"], WingetText.NotInCatalog(output));
    }

    [Fact]
    public void Manual_reinstall_list_keeps_only_programs_the_user_installed()
    {
        InstalledApp App(string name, string publisher) => new(name, "1", publisher, null, null, "Machine", null, null);
        var desktop = new[] { App("WinRAR", "win.rar GmbH"), App("Realtek Audio Driver", "Realtek"), App("Microsoft Visual C++ 2005", "Microsoft Corporation"), App("Jeu de " + Environment.UserName, "Studio") };

        var kept = ProfileService.ManualReinstall(["Paint", "WinRAR", "Realtek Audio Driver", "Microsoft Visual C++ 2005", "Jeu de " + Environment.UserName], desktop);

        Assert.Equal(["WinRAR"], kept);
    }

    [Theory]
    [InlineData("Parsec.ParsecVDD")]
    [InlineData("namazso.PawnIO")]
    [InlineData("Intel.IntelDriverAndSupportAssistant")]
    [InlineData("IObit.DriverBooster")]
    public void App_install_refuses_driver_packages(string id) =>
        Assert.False(new AppInstallOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(AppInstallOperation.Request(id, id)).IsValid);

    [Theory]
    [InlineData("NoDot")]
    [InlineData("Git.Git; del")]
    [InlineData("Git.Git --force")]
    [InlineData("-Git.Git")]
    [InlineData("")]
    public void App_install_refuses_malformed_identifiers(string id) =>
        Assert.False(new AppInstallOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(AppInstallOperation.Request(id, "x")).IsValid);

    [Theory]
    [InlineData("Microsoft.VCRedist.2015+.x64")]
    [InlineData("Microsoft.DotNet.DesktopRuntime.8")]
    [InlineData("Microsoft.EdgeWebView2Runtime")]
    [InlineData("Parsec.ParsecVDD")]
    [InlineData("bad id")]
    public void App_uninstall_refuses_shared_components_drivers_and_bad_ids(string id) =>
        Assert.False(new AppUninstallOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(AppUninstallOperation.Request(id, id)).IsValid);

    [Fact]
    public void App_uninstall_accepts_an_ordinary_application() =>
        Assert.True(new AppUninstallOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(AppUninstallOperation.Request("Valve.Steam", "Steam")).IsValid);

    [Fact]
    public void Windows_preference_accepts_only_whitelisted_values()
    {
        var op = new WindowsPreferenceOperation(new SimulatedSystemContext(new RealSystemContext()));
        var alignment = WindowsPreferences.Find("taskbar.alignment")!;
        var sensitivity = WindowsPreferences.Find("mouse.sensitivity")!;

        Assert.True(op.Validate(WindowsPreferenceOperation.Request(alignment, [RegValue.DWord(0)])).IsValid);
        Assert.True(op.Validate(WindowsPreferenceOperation.Request(alignment, [null])).IsValid);
        Assert.False(op.Validate(WindowsPreferenceOperation.Request(alignment, [RegValue.DWord(7)])).IsValid);
        Assert.False(op.Validate(WindowsPreferenceOperation.Request(alignment, [RegValue.Str("0")])).IsValid);
        Assert.False(op.Validate(OperationRequest.Of(WindowsPreferenceOperation.OpId, ("pref", "registry.anything"), ("v0", "dword:0"))).IsValid);
        Assert.True(op.Validate(WindowsPreferenceOperation.Request(sensitivity, [RegValue.Str("10")])).IsValid);
        Assert.False(op.Validate(WindowsPreferenceOperation.Request(sensitivity, [RegValue.Str("21")])).IsValid);
        Assert.False(op.Validate(WindowsPreferenceOperation.Request(sensitivity, [null])).IsValid);
    }
}

/// <summary>The « new PC » profile against this real Windows: reading only, changes in simulation or restored exactly.</summary>
[Trait("Category", "Machine")]
public sealed class ProfileMachineTests
{
    private static async Task<(TransactionResult Result, TransactionRunner Runner, InMemoryJournal Journal)> Run(ISystemContext ctx, params OperationRequest[] items)
    {
        var journal = new InMemoryJournal();
        var runner = new TransactionRunner(Catalog.Create(), journal);
        var result = await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), "test", items), ctx, null, CancellationToken.None);
        return (result, runner, journal);
    }

    [Fact]
    public async Task Profile_of_this_pc_matches_this_pc_and_holds_nothing_personal()
    {
        var real = new RealSystemContext();
        var startup = SoftwareInventory.Startup();

        var profile = await ProfileService.CaptureAsync(real, startup, SoftwareInventory.Applications(), "test", null, CancellationToken.None);
        var inventory = real.Packages.IsAvailable ? await real.Packages.InventoryAsync(CancellationToken.None) : null;
        var items = ProfileService.Compare(profile, real, startup, inventory);
        var json = profile.ToJson();

        Assert.NotEmpty(profile.Preferences);
        Assert.DoesNotContain(items, i => i.Status == ProfileItemStatus.ToApply);
        Assert.DoesNotContain(Environment.MachineName, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(profile.AppsNotInCatalog, n => n.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), json.Replace(@"\\", @"\"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_different_setting_in_the_profile_is_applied_in_simulation_only()
    {
        var real = new RealSystemContext();
        var pref = WindowsPreferences.Find("taskbar.alignment")!;
        var before = pref.Read(real.Registry);
        var other = before[0]?.Number == 0 ? RegValue.DWord(1) : RegValue.DWord(0);
        var profile = new MachineProfile { Preferences = [new ProfilePreference(pref.Id, [.. WindowsPreferences.Serialize([other])])] };
        var sim = new SimulatedSystemContext(real);

        var item = Assert.Single(ProfileService.Compare(profile, sim, [], null));
        Assert.Equal(ProfileItemStatus.ToApply, item.Status);
        var (result, _, _) = await Run(sim, item.Request!);

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.Equal(other.Number, sim.Registry.Get(RegistryRoot.CurrentUser, pref.Targets[0].Key, pref.Targets[0].Name)?.Number);
        Assert.True(WindowsPreference.Same(before, pref.Read(real.Registry)));
        Assert.Equal(ProfileItemStatus.Same, ProfileService.Compare(profile, sim, [], null).Single().Status);
    }

    [Fact]
    public async Task Real_windows_preference_is_written_then_undone_exactly()
    {
        var real = new RealSystemContext();
        var pref = WindowsPreferences.Find("privacy.tips")!;
        var before = pref.Read(real.Registry);
        var other = before[0]?.Number == 0 ? RegValue.DWord(1) : RegValue.DWord(0);

        var (result, runner, journal) = await Run(real, WindowsPreferenceOperation.Request(pref, [other]));
        try
        {
            Assert.Equal(TransactionStatus.Committed, result.Status);
            Assert.Equal(other.Number, pref.Read(real.Registry)[0]?.Number);
        }
        finally
        {
            var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), real, CancellationToken.None);
            Assert.True(undo.Success, undo.Message);
        }

        Assert.True(WindowsPreference.Same(before, pref.Read(real.Registry)));
    }

    [Fact]
    public async Task Simulated_app_install_then_undo_never_runs_an_installer()
    {
        var real = new RealSystemContext();
        Assert.True(real.Packages.IsAvailable, "winget absent de ce PC");
        var sim = new SimulatedSystemContext(real);
        const string id = "Vigie.Test.NotAPackage";

        var (result, runner, journal) = await Run(sim, AppInstallOperation.Request(id, "Test"));

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.Contains(sim.Changes, c => c.Contains("winget install --id " + id, StringComparison.Ordinal));
        Assert.False(await real.Packages.IsInstalledAsync(id, CancellationToken.None));
        var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), sim, CancellationToken.None);
        Assert.True(undo.Success, undo.Message);
        Assert.False(await sim.Packages.IsInstalledAsync(id, CancellationToken.None));
    }
}

/// <summary>Uninstalling against this real Windows, in simulation only: nothing is removed.</summary>
[Trait("Category", "Machine")]
public sealed class UninstallMachineTests
{
    [Fact]
    public async Task Simulated_uninstall_then_undo_leaves_the_application_installed()
    {
        var real = new RealSystemContext();
        Assert.True(real.Packages.IsAvailable, "winget absent de ce PC");
        var installed = (await real.Packages.InventoryAsync(CancellationToken.None)).Packages.First(p => !AppUninstallOperation.IsProtected(p.Id, p.Name));
        var sim = new SimulatedSystemContext(real);
        var journal = new InMemoryJournal();
        var runner = new TransactionRunner(Catalog.Create(), journal);

        var result = await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), "test", [AppUninstallOperation.Request(installed.Id, installed.Name)]), sim, null, CancellationToken.None);

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.False(await sim.Packages.IsInstalledAsync(installed.Id, CancellationToken.None));
        Assert.True(await real.Packages.IsInstalledAsync(installed.Id, CancellationToken.None));
        var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), sim, CancellationToken.None);
        Assert.True(undo.Success, undo.Message);
        Assert.True(await sim.Packages.IsInstalledAsync(installed.Id, CancellationToken.None));
    }
}
