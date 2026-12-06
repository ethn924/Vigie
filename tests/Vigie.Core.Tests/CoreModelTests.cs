using Vigie.Core.Operations;

namespace Vigie.Core.Tests;

public sealed class CoreModelTests
{
    [Theory]
    [InlineData("sz:hello world")]
    [InlineData("expand:%TEMP%\\x")]
    [InlineData("dword:4294967295")]
    [InlineData("qword:123456789012")]
    [InlineData("bin:AgAAAAAAAAA=")]
    public void Registry_values_round_trip_through_their_text_form(string text)
    {
        Assert.Equal(text, RegValue.Parse(text)!.Serialize());
    }

    [Fact]
    public void Multi_string_and_absent_values_round_trip()
    {
        var v = new RegValue(RegValueKind.MultiString, Multi: ["a", "b;c"]);
        Assert.Equal(["a", "b;c"], RegValue.Parse(v.Serialize())!.Multi!);
        Assert.Null(RegValue.Parse(RegValue.Absent));
        Assert.Equal(RegValue.Absent, RegValue.Serialize(null));
    }

    [Theory]
    [InlineData(@"C:\T\a.tmp", @"C:\T", true)]
    [InlineData(@"C:\T\sub\a.tmp", @"C:\T\", true)]
    [InlineData(@"C:\T", @"C:\T", false)]
    [InlineData(@"C:\T\..\Windows\x", @"C:\T", false)]
    [InlineData(@"C:\Temp2\x", @"C:\Temp", false)]
    [InlineData("", @"C:\T", false)]
    public void Path_guard_refuses_anything_outside_the_root(string path, string root, bool expected)
    {
        Assert.Equal(expected, PathGuard.IsInside(path, root));
    }
}
