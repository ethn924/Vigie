using Vigie.Collectors.Machine;
using Xunit;

namespace Vigie.Platform.Tests;

public class GameDetectionTests
{
    [Fact]
    public void Largest_program_wins_but_installers_crash_reporters_and_anti_cheat_are_ignored()
    {
        var root = Directory.CreateTempSubdirectory("vigie-game-").FullName;
        try
        {
            void Make(string relative, int size)
            {
                var path = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, new byte[size]);
            }

            Make("Launcher.exe", 1_000);
            Make(Path.Combine("Game", "Binaries", "Win64", "Game-Win64-Shipping.exe"), 50_000);
            Make("UnityCrashHandler64.exe", 90_000);
            Make(Path.Combine("_CommonRedist", "vcredist", "VC_redist.x64.exe"), 200_000);
            Make(Path.Combine("EasyAntiCheat", "EasyAntiCheat_EOS_Setup.exe"), 150_000);

            var exe = GamingState.GuessExecutable(root);

            Assert.NotNull(exe);
            Assert.Equal("Game-Win64-Shipping.exe", Path.GetFileName(exe));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Missing_folder_gives_no_guess() => Assert.Null(GamingState.GuessExecutable(Path.Combine(Path.GetTempPath(), "vigie-absent-" + Guid.NewGuid())));
}
