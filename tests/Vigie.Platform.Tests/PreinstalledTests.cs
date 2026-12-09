using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Engine;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;

namespace Vigie.Platform.Tests;

public sealed class PreinstalledListTests
{
    [Theory]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.Windows.Photos")]
    [InlineData("Microsoft.WindowsCalculator")]
    [InlineData("Microsoft.WindowsNotepad")]
    [InlineData("Microsoft.WindowsTerminal")]
    [InlineData("Microsoft.Paint")]
    [InlineData("Microsoft.ScreenSketch")]
    [InlineData("Microsoft.GamingApp")]
    [InlineData("Microsoft.XboxGamingOverlay")]
    [InlineData("Microsoft.HEVCVideoExtension")]
    [InlineData("Microsoft.ZuneMusic")]
    [InlineData("NVIDIACorp.NVIDIAControlPanel")]
    [InlineData("RealtekSemiconductorCorp.RealtekAudioControl")]
    [InlineData("SpotifyAB.SpotifyMusic")]
    [InlineData("")]
    public void Essentials_and_unknown_packages_are_refused(string name)
    {
        Assert.Null(PreinstalledApps.Find(name));
        Assert.False(new PreinstalledRemoveOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(PreinstalledRemoveOperation.Request(name)).IsValid);
    }

    [Theory]
    [InlineData("Microsoft.YourPhone")]
    [InlineData("MicrosoftWindows.Client.WebExperience")]
    [InlineData("king.com.CandyCrushSaga")]
    [InlineData("Clipchamp.Clipchamp")]
    public void Listed_extras_are_accepted(string name) =>
        Assert.True(new PreinstalledRemoveOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(PreinstalledRemoveOperation.Request(name)).IsValid);

    [Fact]
    public void Every_entry_has_a_label_and_a_reason_and_appears_once()
    {
        Assert.All(PreinstalledApps.All, a => Assert.False(string.IsNullOrWhiteSpace(a.Label) || string.IsNullOrWhiteSpace(a.Why)));
        Assert.Equal(PreinstalledApps.All.Count, PreinstalledApps.All.Select(a => a.Name.ToLowerInvariant()).Distinct().Count());
    }

    [Theory]
    [InlineData("Microsoft.YourPhone_1.25012.64.0_x64__8wekyb3d8bbwe", true)]
    [InlineData("Microsoft.549981C3F5F10_4.2204.13303.0_neutral_~_8wekyb3d8bbwe", true)]
    [InlineData("x'; Remove-Item C:/ -Recurse; '", false)]
    [InlineData("Microsoft.YourPhone", false)]
    public void Only_real_package_full_names_reach_the_command(string fullName, bool accepted) =>
        Assert.Equal(accepted, RealAppx.FullNamePattern().IsMatch(fullName));
}

/// <summary>Preinstalled applications against this real Windows, in simulation only: nothing is removed.</summary>
[Trait("Category", "Machine")]
public sealed class PreinstalledMachineTests
{
    [Fact]
    public async Task Simulated_removal_then_undo_gives_the_application_back()
    {
        var real = new RealSystemContext();
        var packages = await real.Appx.ListAsync(CancellationToken.None);
        Assert.NotEmpty(packages);
        var target = packages.FirstOrDefault(p => PreinstalledApps.Find(p.Name) is not null);
        Assert.True(target is not null, "aucune application préinstallée de la liste sur ce PC");
        var sim = new SimulatedSystemContext(real);
        var journal = new InMemoryJournal();
        var runner = new TransactionRunner(Catalog.Create(), journal);

        var result = await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), "test", [PreinstalledRemoveOperation.Request(target.Name)]), sim, null, CancellationToken.None);

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.DoesNotContain(await sim.Appx.ListAsync(CancellationToken.None), p => p.Name == target.Name);
        Assert.Contains(await real.Appx.ListAsync(CancellationToken.None), p => p.Name == target.Name);
        var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), sim, CancellationToken.None);
        Assert.True(undo.Success, undo.Message);
        Assert.Contains(await sim.Appx.ListAsync(CancellationToken.None), p => p.Name == target.Name);
    }
}

public sealed class PreinstalledProfileTests
{
    private static readonly AppxPackage Phone = new("Microsoft.YourPhone", "Microsoft.YourPhone_8wekyb3d8bbwe", "Microsoft.YourPhone_1.0.0.0_x64__8wekyb3d8bbwe", null);
    private static readonly AppxPackage Widgets = new("MicrosoftWindows.Client.WebExperience", "MicrosoftWindows.Client.WebExperience_cw5n1h2txyewy", "MicrosoftWindows.Client.WebExperience_1.0.0.0_x64__cw5n1h2txyewy", null);
    private static readonly AppxPackage Store = new("Microsoft.WindowsStore", "Microsoft.WindowsStore_8wekyb3d8bbwe", "Microsoft.WindowsStore_1.0.0.0_x64__8wekyb3d8bbwe", null);

    [Fact]
    public void Extras_the_old_pc_no_longer_had_are_offered_for_removal_and_nothing_else()
    {
        var profile = new MachineProfile { PreinstalledKept = ["Microsoft.YourPhone"] };

        var items = ProfileService.Compare(profile, new SimulatedSystemContext(new RealSystemContext()), [], null, [Phone, Widgets, Store]);

        Assert.Equal(2, items.Count);
        Assert.Equal(ProfileItemStatus.Same, items.Single(i => i.Label == "Mobile connecté").Status);
        var widgets = items.Single(i => i.Label == "Widgets");
        Assert.Equal(ProfileItemStatus.ToApply, widgets.Status);
        Assert.Equal(PreinstalledRemoveOperation.OpId, widgets.Request!.OperationId);
    }

    [Fact]
    public void A_profile_that_never_read_them_offers_nothing()
    {
        var old = MachineProfile.FromJson("""{"Format":"vigie-profile","Version":1}""");

        Assert.Null(old.PreinstalledKept);
        Assert.Empty(ProfileService.Compare(old, new SimulatedSystemContext(new RealSystemContext()), [], null, [Phone, Widgets]));
        Assert.Equal(["Microsoft.YourPhone"], MachineProfile.FromJson(new MachineProfile { PreinstalledKept = ["Microsoft.YourPhone"] }.ToJson()).PreinstalledKept);
    }
}
