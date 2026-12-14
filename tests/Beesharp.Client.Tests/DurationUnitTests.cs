using Beesharp.Client.Editor.Parameters;

namespace Beesharp.Client.Tests;

public class DurationUnitTests
{
    [Theory]
    [InlineData("ms", "90000")]
    [InlineData("s", "90")]
    [InlineData("min", "1.5")]
    [InlineData("h", "0.025")]
    public void Units_convert_without_changing_the_duration(string symbol, string amount)
    {
        var unit = DurationUnit.All.Single(u => u.Symbol == symbol);
        Assert.Equal(amount, unit.Format(TimeSpan.FromSeconds(90)));
        Assert.True(unit.TryParse(amount, out var time));
        Assert.Equal(TimeSpan.FromSeconds(90), time);
        Assert.True(unit.TryParse("1m 30s", out var shorthand));
        Assert.Equal(time, shorthand);
        var precise = TimeSpan.FromTicks(123456789);
        Assert.True(unit.TryParse(unit.Format(precise), out var roundTrip));
        Assert.Equal(precise, roundTrip);
    }

    [Fact]
    public void Slider_keeps_fractional_limits_and_snaps_inside_them()
    {
        var min = TimeSpan.FromMilliseconds(101);
        var max = TimeSpan.FromMilliseconds(2101);
        var unit = DurationUnit.Milliseconds;
        Assert.Equal(min, unit.Snap(min, min, max));
        Assert.Equal(max, unit.Snap(max, min, max));
        Assert.Equal(TimeSpan.FromMilliseconds(410), unit.Snap(TimeSpan.FromMilliseconds(408), min, max));
    }
}
