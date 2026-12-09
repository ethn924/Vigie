using Vigie.Core.Model;
using Vigie.Core.Operations;
using Vigie.Operations.Ops;
using Vigie.Operations.Platform;

namespace Vigie.Platform.Tests;

public sealed class UpdateFormatTests
{
    // « winget upgrade --source winget » in French: no source column, a bounded version, a spinner before the header.
    private const string French = "\r   - \r   | \rNom                    ID                       Version          Disponible\n" +
        "------------------------------------------------------------------------------\n" +
        "Blender                 BlenderFoundation.Blender 5.2.0           5.3.1\n" +
        "Antigravity 2.36.0      Google.Antigravity       2.36.0           2.39.0\n" +
        "Driver Booster 14       IObit.DriverBooster      < 14.1.0.572     14.1.0.572\n" +
        "Éditeur très long nom…  Some.Tool                1.0              1.1\n" +
        "43 mises à niveau disponibles.\n\n" +
        "2 package(s) a(ont) des numéros de version qui ne peuvent pas être déterminés. Utilisez --include-unknown pour afficher tous les résultats.\n";

    [Fact]
    public void Updates_are_read_from_the_right_whatever_the_language_and_widths()
    {
        var updates = WingetText.Updates(French);

        Assert.Equal(["BlenderFoundation.Blender", "Google.Antigravity", "IObit.DriverBooster", "Some.Tool"], updates.Select(u => u.Id));
        Assert.Equal(new PackageUpdate("Google.Antigravity", "Antigravity 2.36.0", "2.36.0", "2.39.0"), updates[1]);
        Assert.Equal("< 14.1.0.572", updates[2].Installed);
        Assert.Equal("Éditeur très long nom", updates[3].Name);
    }

    [Fact]
    public void Windows_line_endings_are_read_like_the_others()
    {
        var updates = WingetText.Updates(French.Replace("\n", "\r\n"));

        Assert.Equal(4, updates.Count);
        Assert.Equal("2.41.0", WingetText.ListedVersion("Git  Git.Git  2.41.0  winget\r\n", "Git.Git"));
    }

    [Fact]
    public void A_source_column_is_ignored()
    {
        var updates = WingetText.Updates("Name   Id            Version Available Source\n---\nGit    Git.Git       2.40.0  2.41.0    winget\n");

        Assert.Equal(new PackageUpdate("Git.Git", "Git", "2.40.0", "2.41.0"), Assert.Single(updates));
    }

    [Fact]
    public void Nothing_is_invented_from_messages_or_headers()
    {
        Assert.Empty(WingetText.Updates("Aucune mise à niveau disponible.\nNom ID Version Disponible\n"));
    }

    [Fact]
    public void Listed_version_is_the_token_after_the_identifier()
    {
        Assert.Equal("2.41.0", WingetText.ListedVersion("Nom ID Version\n---\nGit  Git.Git  2.41.0  winget\n", "Git.Git"));
        Assert.Equal("< 14.1", WingetText.ListedVersion("Driver Booster  IObit.DriverBooster  < 14.1  winget\n", "IObit.DriverBooster"));
        Assert.Null(WingetText.ListedVersion("Aucun package installé ne correspond.\n", "Git.Git"));
    }

    [Theory]
    [InlineData("2.41.0", true)]
    [InlineData("1.0-beta+3", true)]
    [InlineData("< 14.1", false)]
    [InlineData("2.0; rm", false)]
    [InlineData("", false)]
    public void Only_exact_versions_can_be_asked_back(string version, bool exact) => Assert.Equal(exact, WingetText.IsExactVersion(version));

    [Fact]
    public void Driver_tools_are_refused_and_ordinary_applications_accepted()
    {
        var op = new AppUpgradeOperation(new SimulatedSystemContext(new RealSystemContext()));

        Assert.False(op.Validate(AppUpgradeOperation.Request("IObit.DriverBooster", "Driver Booster 14", "14.0", "14.1")).IsValid);
        Assert.False(op.Validate(AppUpgradeOperation.Request("bad id", "x", "1", "2")).IsValid);
        Assert.True(op.Validate(AppUpgradeOperation.Request("Valve.Steam", "Steam", "2.10", "2.11")).IsValid);
    }

    [Fact]
    public async Task Undo_refuses_to_guess_a_previous_version_winget_only_bounded()
    {
        var op = new AppUpgradeOperation(new SimulatedSystemContext(new RealSystemContext()));

        var undo = await op.RollbackAsync(new OperationBackup(AppUpgradeOperation.OpId, new Dictionary<string, string?> { ["id"] = "Some.Tool", ["version"] = "< 14.1" }), CancellationToken.None);

        Assert.False(undo.Success);
    }
}

/// <summary>Updating against this real Windows, in simulation only: nothing is installed.</summary>
[Trait("Category", "Machine")]
public sealed class UpdateMachineTests
{
    [Fact]
    public async Task Simulated_update_then_undo_puts_the_previous_version_back()
    {
        var real = new RealSystemContext();
        Assert.True(real.Packages.IsAvailable, "winget absent de ce PC");
        var update = (await real.Packages.UpdatesAsync(CancellationToken.None)).FirstOrDefault(u => WingetText.IsExactVersion(u.Installed) && !AppInstallOperation.IsDriverPackage(u.Id, u.Name));
        Assert.True(update is not null, "aucune mise à jour à version exacte sur ce PC");
        var before = await real.Packages.InstalledVersionAsync(update.Id, CancellationToken.None);
        var sim = new SimulatedSystemContext(real);
        var journal = new InMemoryJournal();
        var runner = new TransactionRunner(Catalog.Create(), journal);

        var result = await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), "test", [AppUpgradeOperation.Request(update.Id, update.Name, update.Installed, update.Available)]), sim, null, CancellationToken.None);

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.NotEqual(before, await sim.Packages.InstalledVersionAsync(update.Id, CancellationToken.None));
        Assert.Equal(before, await real.Packages.InstalledVersionAsync(update.Id, CancellationToken.None));
        var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), sim, CancellationToken.None);
        Assert.True(undo.Success, undo.Message);
        Assert.Equal(before, await sim.Packages.InstalledVersionAsync(update.Id, CancellationToken.None));
    }
}

/// <summary>Hibernation against this real Windows, in simulation only: powercfg is never run.</summary>
[Trait("Category", "Machine")]
public sealed class HibernationMachineTests
{
    [Fact]
    public async Task Simulated_switch_then_undo_gives_the_same_state_back()
    {
        var real = new RealSystemContext();
        Assert.True(real.Power.HibernationEnabled is not null, "état de l'hibernation illisible sur ce PC");
        var before = real.Power.HibernationEnabled!.Value;
        var sim = new SimulatedSystemContext(real);
        var journal = new InMemoryJournal();
        var runner = new TransactionRunner(Catalog.Create(), journal);

        var result = await runner.RunAsync(new TransactionPlan(Guid.NewGuid(), "test", [HibernationOperation.Request(!before)]), sim, null, CancellationToken.None);

        Assert.Equal(TransactionStatus.Committed, result.Status);
        Assert.Equal(!before, sim.Power.HibernationEnabled);
        Assert.Equal(before, real.Power.HibernationEnabled);
        var undo = await runner.UndoAsync(journal.ReadAll().Single(e => e.Phase == JournalPhase.Committed), sim, CancellationToken.None);
        Assert.True(undo.Success, undo.Message);
        Assert.Equal(before, sim.Power.HibernationEnabled);
    }

    [Theory]
    [InlineData("oui")]
    [InlineData("")]
    public void Only_true_or_false_is_accepted(string value) =>
        Assert.False(new HibernationOperation(new SimulatedSystemContext(new RealSystemContext())).Validate(OperationRequest.Of(HibernationOperation.OpId, ("enabled", value))).IsValid);
}
