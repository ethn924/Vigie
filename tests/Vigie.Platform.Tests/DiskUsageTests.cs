using Vigie.Collectors.Machine;
using Xunit;

namespace Vigie.Platform.Tests;

public sealed class DiskUsageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vigie-usage-" + Guid.NewGuid().ToString("N"));

    public DiskUsageTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "big", "deep"));
        Directory.CreateDirectory(Path.Combine(_root, "small"));
        File.WriteAllBytes(Path.Combine(_root, "big", "a.bin"), new byte[3000]);
        File.WriteAllBytes(Path.Combine(_root, "big", "deep", "b.bin"), new byte[5000]);
        File.WriteAllBytes(Path.Combine(_root, "small", "c.bin"), new byte[100]);
        File.WriteAllBytes(Path.Combine(_root, "loose.bin"), new byte[700]);
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Sizes_add_up_by_folder_largest_first()
    {
        var scan = DiskUsage.Scan(_root, 2, null, CancellationToken.None);

        Assert.Equal(8800, scan.Bytes);
        Assert.Equal(4, scan.Files);
        Assert.Equal(["big", "Fichiers à la racine de ce dossier", "small"], scan.Children.Select(c => c.Name));
        Assert.Equal(8000, scan.Children[0].Bytes);
        Assert.Equal(2, scan.Children[0].Files);
        Assert.Equal(["b.bin", "a.bin"], scan.LargestFiles.Select(f => f.Name));
        Assert.Equal(0, scan.UnreadableFolders);
        Assert.False(scan.Cancelled);
    }

    [Fact]
    public void A_cancelled_scan_says_so()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var scan = DiskUsage.Scan(_root, 5, null, cts.Token);
        Assert.True(scan.Cancelled);
    }
}
