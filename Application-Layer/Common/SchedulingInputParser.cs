using System.Globalization;

namespace Application_Layer.Common;

public static class SchedulingInputParser
{
    private static readonly string[] SupportedTimeFormats = [@"hh\:mm\:ss", @"hh\:mm"];

    public static bool TryParseDate(string? value, out DateOnly date)
    {
        return DateOnly.TryParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    public static bool TryParseTimeOfDay(string? value, out TimeSpan time)
    {
        return TimeSpan.TryParseExact(
                value,
                SupportedTimeFormats,
                CultureInfo.InvariantCulture,
                out time)
            && IsValidTimeOfDay(time);
    }

    public static bool IsValidTimeOfDay(TimeSpan time)
    {
        return time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);
    }

    public static int InclusiveDayCount(DateOnly from, DateOnly to)
    {
        return to.DayNumber - from.DayNumber + 1;
    }
}
