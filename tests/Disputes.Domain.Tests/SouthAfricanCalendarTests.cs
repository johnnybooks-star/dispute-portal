namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>Public holidays and business-day arithmetic, checked against real South African calendars.</summary>
public sealed class SouthAfricanCalendarTests
{
    private readonly SouthAfricanCalendar _calendar = new();

    [Theory]
    [InlineData(2000, 4, 23)]
    [InlineData(2024, 3, 31)]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 5)]
    [InlineData(2027, 3, 28)]
    [InlineData(2038, 4, 25)] // latest possible date
    [InlineData(2285, 3, 22)] // earliest possible date
    public void Easter_sunday_is_calculated_correctly(int year, int month, int day) =>
        SouthAfricanCalendar.EasterSunday(year).ShouldBe(new DateOnly(year, month, day));

    [Fact]
    public void Public_holidays_2026_include_the_monday_after_womens_day_on_a_sunday() =>
        SouthAfricanCalendar.PublicHolidays(2026).ShouldBe(
        [
            new(2026, 1, 1), new(2026, 3, 21), new(2026, 4, 3), new(2026, 4, 6), new(2026, 4, 27), new(2026, 5, 1),
            new(2026, 6, 16), new(2026, 8, 9), new(2026, 8, 10), new(2026, 9, 24), new(2026, 12, 16),
            new(2026, 12, 25), new(2026, 12, 26),
        ]);

    [Fact]
    public void Public_holidays_2027_include_two_sunday_substitutes() =>
        SouthAfricanCalendar.PublicHolidays(2027).ShouldBe(
        [
            new(2027, 1, 1), new(2027, 3, 21), new(2027, 3, 22), new(2027, 3, 26), new(2027, 3, 29), new(2027, 4, 27),
            new(2027, 5, 1), new(2027, 6, 16), new(2027, 8, 9), new(2027, 9, 24), new(2027, 12, 16), new(2027, 12, 25),
            new(2027, 12, 26), new(2027, 12, 27),
        ]);

    [Theory]
    [InlineData(2016)]
    [InlineData(2022)]
    public void Christmas_on_a_sunday_makes_27_december_a_holiday(int year)
    {
        // 26 December is already the Day of Goodwill, so the Sunday substitute moves to the next free day.
        var holidays = SouthAfricanCalendar.PublicHolidays(year);
        holidays.ShouldContain(new DateOnly(year, 12, 26));
        holidays.ShouldContain(new DateOnly(year, 12, 27));
    }

    [Fact]
    public void Weekends_and_public_holidays_are_not_business_days()
    {
        _calendar.IsBusinessDay(new DateOnly(2026, 12, 11)).ShouldBeTrue();  // Friday
        _calendar.IsBusinessDay(new DateOnly(2026, 12, 12)).ShouldBeFalse(); // Saturday
        _calendar.IsBusinessDay(new DateOnly(2026, 12, 13)).ShouldBeFalse(); // Sunday
        _calendar.IsBusinessDay(new DateOnly(2026, 12, 16)).ShouldBeFalse(); // Day of Reconciliation
    }

    [Fact]
    public void Declared_holidays_can_be_added_by_configuration()
    {
        var declared = new DateOnly(2026, 11, 2);
        var calendar = new SouthAfricanCalendar([declared]);

        calendar.IsPublicHoliday(declared).ShouldBeTrue();
        _calendar.IsPublicHoliday(declared).ShouldBeFalse();
    }

    [Fact]
    public void Adding_a_business_day_on_friday_lands_on_monday_at_the_same_time() =>
        _calendar.AddBusinessDays(At(2026, 12, 11, 15, 0), 1).ShouldBe(At(2026, 12, 14, 15, 0));

    [Fact]
    public void Business_days_skip_public_holidays() =>
        _calendar.AddBusinessDays(At(2026, 12, 15, 9, 30), 1).ShouldBe(At(2026, 12, 17, 9, 30));

    [Fact]
    public void Business_days_skip_the_christmas_weekend() =>
        // Thu 24 counts, Fri 25 to Sun 27 do not, Mon 28 and Tue 29 count.
        _calendar.AddBusinessDays(At(2026, 12, 23, 10, 0), 3).ShouldBe(At(2026, 12, 29, 10, 0));

    [Fact]
    public void Business_days_follow_the_south_african_date_not_the_utc_date()
    {
        // 23:00 UTC on Thursday is already 01:00 on Friday in South Africa.
        var thursdayNightUtc = new DateTimeOffset(2026, 12, 10, 23, 0, 0, TimeSpan.Zero);

        _calendar.AddBusinessDays(thursdayNightUtc, 1).ShouldBe(At(2026, 12, 14, 1, 0));
    }

    [Fact]
    public void Adding_zero_business_days_changes_nothing() =>
        _calendar.AddBusinessDays(At(2026, 12, 11, 15, 0), 0).ShouldBe(At(2026, 12, 11, 15, 0));

    [Fact]
    public void Negative_business_days_are_rejected() =>
        Should.Throw<ArgumentOutOfRangeException>(() => _calendar.AddBusinessDays(TestData.Now, -1));

    [Fact]
    public void A_moment_on_a_closed_day_moves_to_the_next_business_day() =>
        // Good Friday 2026, then a weekend, then Family Day: the next business day is Tuesday.
        _calendar.NextBusinessDayIfClosed(At(2026, 4, 3, 9, 0)).ShouldBe(At(2026, 4, 7, 9, 0));

    [Fact]
    public void A_moment_on_a_business_day_is_unchanged() =>
        _calendar.NextBusinessDayIfClosed(At(2026, 12, 11, 9, 0)).ShouldBe(At(2026, 12, 11, 9, 0));

    private static DateTimeOffset At(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, SouthAfricanCalendar.Offset);
}
