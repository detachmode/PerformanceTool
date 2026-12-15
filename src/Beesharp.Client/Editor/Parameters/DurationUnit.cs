using System.Globalization;
using Beesharp.Services.Scenarios.Spec;

namespace Beesharp.Client.Editor.Parameters;

/// <summary>Presentation only. Converting units never writes back to the stored TimeSpan.</summary>
public sealed record DurationUnit(string Symbol, long Ticks, int DefaultMax)
{
    public static readonly DurationUnit Milliseconds = new("ms", TimeSpan.TicksPerMillisecond, 1000);
    public static readonly DurationUnit Seconds = new("s", TimeSpan.TicksPerSecond, 60);
    public static readonly DurationUnit Minutes = new("min", TimeSpan.TicksPerMinute, 60);
    public static readonly DurationUnit Hours = new("h", TimeSpan.TicksPerHour, 24);
    public static IReadOnlyList<DurationUnit> All { get; } = [Milliseconds, Seconds, Minutes, Hours];

    public static DurationUnit For(TimeSpan? value) => value?.TotalSeconds switch
    {
        >= 3600 when value.Value.Ticks % Hours.Ticks == 0 => Hours,
        >= 60 when value.Value.Ticks % Minutes.Ticks == 0 => Minutes,
        > 0 and < 1 => Milliseconds,
        _ => Seconds
    };

    public static string Display(TimeSpan value)
    {
        if (value == TimeSpan.Zero) return "0 sec";
        var parts = new List<string>(3);
        var hours = value.Ticks / TimeSpan.TicksPerHour;
        if (hours != 0) parts.Add($"{hours} {(hours == 1 ? "hour" : "hours")}");
        if (value.Minutes != 0) parts.Add($"{value.Minutes} min");
        var rest = TimeSpan.FromTicks(value.Ticks % TimeSpan.TicksPerMinute);
        if (rest != TimeSpan.Zero)
            parts.Add(rest.TotalSeconds < 1 ? $"{Milliseconds.Format(rest)} ms" : $"{Seconds.Format(rest)} sec");
        return string.Join(" ", parts);
    }

    private decimal Amount(TimeSpan value) => (decimal)value.Ticks / Ticks;

    // Eleven decimal places in hours resolve a single tick even for repeating fractions.
    public string Format(TimeSpan value) => Amount(value).ToString("0.###########", CultureInfo.InvariantCulture);

    // A stable step during a drag, with exact endpoints even for off-grid bounds.
    public TimeSpan Snap(TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value <= min) return min;
        if (value >= max) return max;
        var span = Amount(max) - Amount(min);
        var step = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)span / 100)));
        var amount = decimal.Round(Amount(value) / step) * step;
        var ticks = Math.Clamp(decimal.Round(amount * Ticks), min.Ticks, max.Ticks);
        return TimeSpan.FromTicks((long)ticks);
    }

    public bool TryParse(string text, out TimeSpan value)
    {
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var amount))
            return DurationFormat.TryParse(text, out value);

        value = default;
        if (amount < Amount(TimeSpan.MinValue) || amount > Amount(TimeSpan.MaxValue)) return false;
        value = TimeSpan.FromTicks((long)decimal.Round(amount * Ticks));
        return true;
    }
}
