using System.Globalization;

namespace MySpace.ViewModels;

public static class Schedule
{
    /// <summary>"Saturdays 23:00" in Japan → "Saturdays at 16:00 your time" (converted to this PC's time zone).</summary>
    public static string LocalAirTime(string day, string time, string? zone)
    {
        var weekday = Enum.GetValues<DayOfWeek>().FirstOrDefault(d => day.StartsWith(d.ToString(), StringComparison.OrdinalIgnoreCase), (DayOfWeek)(-1));
        if ((int)weekday < 0 || !TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
            return $"{day} {time}";
        try
        {
            var source = TimeZoneInfo.FindSystemTimeZoneById(zone ?? "Asia/Tokyo");
            var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, source);
            var daysAhead = ((int)weekday - (int)now.DayOfWeek + 7) % 7;
            var airing = new DateTimeOffset(now.Date.AddDays(daysAhead) + clock.ToTimeSpan(), source.GetUtcOffset(now.Date.AddDays(daysAhead)));
            var local = airing.ToLocalTime();
            return $"{local.DayOfWeek}s at {local:HH:mm}";
        }
        catch (TimeZoneNotFoundException) { return $"{day} {time}"; }
        catch (InvalidTimeZoneException) { return $"{day} {time}"; }
    }
}
