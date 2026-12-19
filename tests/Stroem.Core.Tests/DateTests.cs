using Xunit;

namespace Stroem.Core.Tests;

/// <summary>Calendar boundary tests.</summary>
public sealed class DateTests
{
    /// <summary>TC09: Copenhagen days use actual time zone transitions.</summary>
    [Theory]
    [InlineData(2026, 3, 29, 23)]
    [InlineData(2026, 10, 25, 25)]
    public void T001_TC09_DstDay(int year, int month, int day, int hours)
    {
        (DateTimeOffset start, DateTimeOffset end) = CopenhagenDays.GetDay(new DateOnly(year, month, day));
        Assert.Equal(TimeSpan.FromHours(hours), end - start);
        Assert.Equal(TimeSpan.Zero, start.Offset);
        Assert.Equal(TimeSpan.Zero, end.Offset);
    }
    /// <summary>TC09: today and tomorrow use Copenhagen date, not UTC date.</summary>
    [Fact]
    public void T001_TC09_TodayTomorrow()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 3, 28, 23, 30, 0, TimeSpan.Zero));
        (DateTimeOffset start, DateTimeOffset end) = CopenhagenDays.Today(clock);
        Assert.Equal(TimeSpan.FromHours(23), end - start);
        (DateTimeOffset nextStart, DateTimeOffset nextEnd) = CopenhagenDays.Tomorrow(clock);
        Assert.Equal(end, nextStart);
        Assert.Equal(TimeSpan.FromHours(24), nextEnd - nextStart);
    }

    /// <summary>TC09: tomorrow crosses the autumn transition.</summary>
    [Fact]
    public void T001_TC09_TomorrowFall()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero));
        (DateTimeOffset start, DateTimeOffset end) = CopenhagenDays.Tomorrow(clock);
        Assert.Equal(TimeSpan.FromHours(25), end - start);
        Assert.Equal(CopenhagenDays.Today(clock).End, start);
    }

    /// <summary>TC09: repeated local hours correspond to separate UTC instants.</summary>
    [Fact]
    public void T001_TC09_RepeatedHours()
    {
        (DateTimeOffset start, DateTimeOffset end) = CopenhagenDays.GetDay(new DateOnly(2026, 10, 25));
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");
        DateTimeOffset first = start.AddHours(2);
        DateTimeOffset second = start.AddHours(3);
        Assert.True(second < end);
        Assert.Equal(TimeZoneInfo.ConvertTime(first, zone).DateTime, TimeZoneInfo.ConvertTime(second, zone).DateTime);
        Assert.NotEqual(first, second);
    }
}
