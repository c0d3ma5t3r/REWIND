using Rewind.Core.Ripping.MakeMkv;

namespace Rewind.Core.Tests;

public class RobotLineTests
{
    [Fact]
    public void Splits_quoted_fields_with_commas()
    {
        var l = RobotLine.Parse("DRV:0,2,999,12,\"BD-RE ASUS, Inc.\",\"LABEL\",\"/dev/sr0\"")!;
        Assert.Equal("DRV", l.Kind);
        Assert.Equal(["0", "2", "999", "12", "BD-RE ASUS, Inc.", "LABEL", "/dev/sr0"], l.Fields);
    }

    [Fact]
    public void Unescapes_quotes_inside_strings()
    {
        var l = RobotLine.Parse("TINFO:0,2,0,\"The \\\"Quoted\\\" Movie\"")!;
        Assert.Equal("The \"Quoted\" Movie", l.Field(3));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no colon here")]
    [InlineData("lower:1,2")]
    public void Ignores_lines_that_are_not_robot_output(string line) => Assert.Null(RobotLine.Parse(line));
}
