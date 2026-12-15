using Beesharp.Client.Editor.Parameters;

namespace Beesharp.Client.Tests;

public class DurationUnitTests
{
    [Theory]
    [InlineData(0, "0 sec")]
    [InlineData(10, "10 ms")]
    [InlineData(1000, "1 sec")]
    [InlineData(60000, "1 min")]
    [InlineData(600000, "10 min")]
    [InlineData(3661001, "1 hour 1 min 1.001 sec")]
    public void Cards_and_picker_share_readable_units(int milliseconds, string expected) =>
        Assert.Equal(expected, DurationUnit.Display(TimeSpan.FromMilliseconds(milliseconds)));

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
    public void Automatic_unit_avoids_repeating_decimals_after_adding_time()
    {
        Assert.Equal(DurationUnit.Seconds, DurationUnit.For(TimeSpan.FromSeconds(61)));
        Assert.Equal(DurationUnit.Minutes, DurationUnit.For(TimeSpan.FromMinutes(61)));
        Assert.Equal(DurationUnit.Hours, DurationUnit.For(TimeSpan.FromHours(1)));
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
