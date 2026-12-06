using System.Text;
using Vigie.Collectors.Bench;
using Xunit;

namespace Vigie.Platform.Tests;

public class BenchTests
{
    [Fact]
    public void Margin_is_the_student_95_percent_half_width()
    {
        var (mean, margin) = Stats.MeanWithMargin([10, 12, 14]);
        Assert.Equal(12, mean, 6);
        // sd = 2, n = 3, t(2) = 4.303: 4.303 * 2 / sqrt(3)
        Assert.Equal(4.303 * 2 / Math.Sqrt(3), margin!.Value, 3);
        Assert.Null(Stats.MeanWithMargin([5]).Margin);
    }

    [Theory]
    [InlineData(100.0, 2.0, 101.0, 2.0, true, Verdict.WithinMargin)]
    [InlineData(100.0, 1.0, 120.0, 1.0, true, Verdict.Better)]
    [InlineData(100.0, 1.0, 80.0, 1.0, true, Verdict.Worse)]
    [InlineData(10.0, 0.1, 8.0, 0.1, false, Verdict.Better)]
    [InlineData(100.0, null, 102.0, null, true, Verdict.WithinMargin)]
    public void Changes_inside_the_noise_are_not_called_gains(double before, double? mb, double after, double? ma, bool higher, Verdict expected) =>
        Assert.Equal(expected, Stats.Compare(before, mb, after, ma, higher));

    [Fact]
    public void Percentile_interpolates()
    {
        double[] sorted = [1, 2, 3, 4, 5];
        Assert.Equal(3, Stats.Percentile(sorted, 50));
        Assert.Equal(4.96, Stats.Percentile(sorted, 99), 6);
    }

    [Fact]
    public void DiskSpd_report_is_read_after_a_warning_line()
    {
        const string output = """
            WARNING: Error adjusting token privileges for SeManageVolumePrivilege (error code: 1300)
            <Results>
              <TimeSpan>
                <TestTimeSeconds>2.00</TestTimeSeconds>
                <Thread><Id>0</Id><Target><ReadBytes>400000000</ReadBytes><ReadCount>100000</ReadCount></Target></Thread>
                <Thread><Id>1</Id><Target><ReadBytes>400000000</ReadBytes><ReadCount>100000</ReadCount></Target></Thread>
                <Latency>
                  <AverageReadMilliseconds>0.061</AverageReadMilliseconds>
                  <Bucket><Percentile>50</Percentile><ReadMilliseconds>0.045</ReadMilliseconds></Bucket>
                  <Bucket><Percentile>99</Percentile><ReadMilliseconds>0.210</ReadMilliseconds></Bucket>
                </Latency>
              </TimeSpan>
            </Results>
            """;
        var r = DiskBench.Parse(output);
        Assert.Equal(400, r.MegabytesPerSecond, 6);
        Assert.Equal(100_000, r.Iops, 6);
        Assert.Equal(0.061, r.AverageLatencyMs, 6);
        Assert.Equal(0.210, r.P99LatencyMs!.Value, 6);
    }

    [Fact]
    public void PresentMon_csv_keeps_only_the_target_process()
    {
        var csv = new StringBuilder("Application,ProcessID,SwapChainAddress,FrameTime\n");
        for (var i = 0; i < 990; i++)
        {
            csv.Append("game.exe,1,0x1,10.0\n");
        }

        for (var i = 0; i < 10; i++)
        {
            csv.Append("game.exe,1,0x1,40.0\n");
        }

        csv.Append("dwm.exe,2,0x2,1.0\n");
        var s = FrameCapture.Parse(csv.ToString(), "Game.exe");

        Assert.Equal(1000, s.Frames);
        Assert.Equal(1000 / 10.3, s.AverageFps, 3);
        Assert.True(s.OnePercentLowFps < 40, "1 % low reflects the slow frames");
        Assert.NotNull(s.MarginFps);
    }

    [Theory]
    [InlineData("game.exe", true)]
    [InlineData("Cyberpunk2077.exe", true)]
    [InlineData("My Game (x64).exe", true)]
    [InlineData("game.exe --output_file C:\\x", false)]
    [InlineData("\"evil\".exe", false)]
    [InlineData("noextension", false)]
    public void Only_plain_process_names_reach_PresentMon(string name, bool ok) => Assert.Equal(ok, FrameCapture.IsValidProcessName(name));

    [Fact]
    public void Cpu_and_memory_benchmarks_produce_a_positive_score()
    {
        var cpu = CpuBench.Run(false, 2, 0.2);
        Assert.True(cpu.Value > 0);
        Assert.Equal(2, cpu.Runs);
        var mem = MemoryBench.Run(2);
        Assert.True(mem.Value > 0);
    }
}

[Trait("Category", "Machine")]
public class DiskBenchMachineTests
{
    [Fact]
    public async Task DiskSpd_measures_the_system_drive_and_cleans_up()
    {
        var data = Directory.CreateTempSubdirectory("vigie-bench-").FullName;
        try
        {
            var drive = Path.GetPathRoot(data)![0];
            var results = await DiskBench.RunAsync(drive, data, runs: 2, seconds: 2);
            Assert.Equal(3, results.Count);
            Assert.All(results, r => Assert.True(r.Value > 0));
            Assert.False(File.Exists(Path.Combine(DiskBench.TestFolder(drive, data), "vigie-bench.dat")));
        }
        finally
        {
            Directory.Delete(data, true);
        }
    }
}
