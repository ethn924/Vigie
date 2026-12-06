using Vigie.Collectors.Machine;
using Xunit;

namespace Vigie.Platform.Tests;

public class BootLogTests
{
    [Fact]
    public void EmptyLog_WithDiagnosticServiceDisabled_NamesTheService()
    {
        var message = EventDiagnostics.EmptyBootLogMessage(30, 4);
        Assert.Contains("30 jours", message);
        Assert.Contains("(DPS)", message);
        Assert.Contains("désactivé", message);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(null)]
    public void EmptyLog_WithDiagnosticServiceAvailable_DoesNotBlameIt(int? start)
    {
        var message = EventDiagnostics.EmptyBootLogMessage(30, start);
        Assert.Contains("aucun démarrage mesuré", message);
        Assert.DoesNotContain("DPS", message);
    }
}
