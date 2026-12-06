using System.Text;
using Vigie.Collectors.Inventory;
using Vigie.Collectors.Live;
using Vigie.Core.Model;
using Xunit.Abstractions;

namespace Vigie.Platform.Tests;

/// <summary>Runs against the real machine, read-only. Asserts invariants, not specific hardware.</summary>
[Trait("Category", "Machine")]
public sealed class MachineCollectorTests(ITestOutputHelper output)
{
    [Fact]
    public void Inventory_fields_always_carry_a_source_and_an_honest_coverage()
    {
        var inv = new InventoryCollector().Collect();
        var sb = new StringBuilder();
        foreach (var c in inv.Components)
        {
            sb.AppendLine($"[{c.Category}] {c.Name}");
            foreach (var f in c.Fields)
            {
                Assert.False(string.IsNullOrWhiteSpace(f.Source), $"{c.Name}/{f.Key} sans source");
                if (f.Value is null)
                {
                    Assert.NotEqual(Coverage.Detected, f.Coverage);
                }

                sb.AppendLine($"  {f.Label} = {(f.Sensitive ? "<masqué>" : f.Value ?? "—")} [{f.Coverage}; {f.Source}]{(f.Note is null ? string.Empty : " — " + f.Note)}");
            }
        }

        output.WriteLine(sb.ToString());
        Assert.Contains(inv.Components, c => c.Category == ComponentCategory.Cpu && c.Value("cores") is not null);
        Assert.Contains(inv.Components, c => c.Category == ComponentCategory.OperatingSystem);
    }

    [Fact]
    public async Task Live_sources_produce_plausible_values()
    {
        ILiveSource[] sources = [new CpuCounterSource(), new MemorySource(), new DiskSource(), new NetworkSource(), new NvidiaSource()];
        try
        {
            foreach (var s in sources)
            {
                s.Read(DateTimeOffset.Now);
            }

            await Task.Delay(1100);
            var now = DateTimeOffset.Now;
            foreach (var s in sources)
            {
                var readings = s.Read(now);
                output.WriteLine($"## {s.Name} : {(s.IsAvailable ? "OK" : "indisponible — " + s.UnavailableReason)}");
                foreach (var r in readings.Where(r => !r.Id.Contains(".thread", StringComparison.Ordinal) || r.Id.Contains("thread0", StringComparison.Ordinal)))
                {
                    output.WriteLine($"  {r.Id} {r.Label} = {r.Value:0.##} {r.Unit}");
                }

                foreach (var r in readings.Where(r => r.Kind == SensorKind.Load && r.Value is not null))
                {
                    Assert.InRange(r.Value!.Value, 0, 100);
                }
            }

            var cpu = sources[0].Read(DateTimeOffset.Now);
            Assert.Contains(cpu, r => r.Id == "cpu.clock.effective" && r.Value > 100);
        }
        finally
        {
            foreach (var s in sources)
            {
                s.Dispose();
            }
        }
    }
}
