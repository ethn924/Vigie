using Vigie.Operations.Platform;
using Xunit;

namespace Vigie.Platform.Tests;

public class ToolOutputTests
{
    /// <summary>
    /// A tool writing on both output and error at once must not report two lines at the same time: the elevated helper
    /// forwards each report as one pipe line, and overlapping reports once cut a message in two.
    /// </summary>
    [Fact]
    public async Task OutputAndErrorLines_AreReportedOneAtATime()
    {
        var probe = new OverlapProbe();
        var (exit, _) = await SystemTool.RunAsync(
            "cmd.exe",
            ["/d", "/c", "for /l %i in (1,1,300) do @(echo out%i&echo err%i 1>&2)"],
            null,
            probe,
            CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.False(probe.Overlapped);
        Assert.Equal(600, probe.Count);
    }

    private sealed class OverlapProbe : IProgress<string>
    {
        private int _inside;

        public int Count { get; private set; }

        public bool Overlapped { get; private set; }

        public void Report(string value)
        {
            if (Interlocked.Increment(ref _inside) > 1)
            {
                Overlapped = true;
            }

            Thread.SpinWait(5000);
            Count++;
            Interlocked.Decrement(ref _inside);
        }
    }
}
