namespace Stroem.Core;

/// <summary>Local calendar boundaries in Copenhagen.</summary>
public static class CopenhagenDays
{
    /// <summary>Returns UTC boundaries of a local calendar day.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) GetDay(DateOnly day)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        DateTime start = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone);
        DateTime end = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
        return (new DateTimeOffset(start), new DateTimeOffset(end));
    }
    /// <summary>Gets today's local day range using the supplied clock.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Today(TimeProvider? clock = null) => GetDay(LocalDate(clock));
    /// <summary>Gets tomorrow's local day range using the supplied clock.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Tomorrow(TimeProvider? clock = null) => GetDay(LocalDate(clock).AddDays(1));

    private static DateOnly LocalDate(TimeProvider? clock)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        DateTimeOffset local = TimeZoneInfo.ConvertTime((clock ?? TimeProvider.System).GetUtcNow(), zone);
        return DateOnly.FromDateTime(local.DateTime);
    }
}
