namespace DisputePortal.Disputes.Domain;

/// <summary>
/// South African business days: Monday to Friday, excluding public holidays. Used for SLA deadlines.
/// </summary>
/// <remarks>
/// Public holidays follow the Public Holidays Act 36 of 1994: ten fixed dates plus Good Friday and Family Day, which
/// depend on Easter. When a holiday falls on a Sunday, the following Monday is a holiday; if that Monday is already a
/// holiday (Christmas on a Sunday), the next free weekday is used, as with 27 December 2016 and 2022.
/// Holidays declared at short notice, such as election days, are supplied as <c>additionalHolidays</c>.
/// </remarks>
public sealed class SouthAfricanCalendar
{
    /// <summary>
    /// South African Standard Time. It has been UTC+2 all year round since 1944 (no daylight saving), so a fixed offset
    /// is exact and avoids depending on the operating system's time zone database.
    /// </summary>
    public static readonly TimeSpan Offset = TimeSpan.FromHours(2);

    /// <summary>The South African calendar date of a moment, whatever offset it was recorded in.</summary>
    public static DateOnly DateOf(DateTimeOffset moment) => DateOnly.FromDateTime(moment.ToOffset(Offset).DateTime);

    private static readonly (int Month, int Day)[] FixedHolidays =
    [
        (1, 1),   // New Year's Day
        (3, 21),  // Human Rights Day
        (4, 27),  // Freedom Day
        (5, 1),   // Workers' Day
        (6, 16),  // Youth Day
        (8, 9),   // National Women's Day
        (9, 24),  // Heritage Day
        (12, 16), // Day of Reconciliation
        (12, 25), // Christmas Day
        (12, 26), // Day of Goodwill
    ];

    private readonly HashSet<DateOnly> _additionalHolidays;

    public SouthAfricanCalendar(IEnumerable<DateOnly>? additionalHolidays = null) =>
        _additionalHolidays = [.. additionalHolidays ?? []];

    /// <summary>All public holidays in a year, including Sunday substitutes, in date order.</summary>
    public static IReadOnlyList<DateOnly> PublicHolidays(int year)
    {
        var easterSunday = EasterSunday(year);
        var holidays = new SortedSet<DateOnly>(FixedHolidays.Select(h => new DateOnly(year, h.Month, h.Day)))
        {
            easterSunday.AddDays(-2), // Good Friday
            easterSunday.AddDays(1),  // Family Day
        };

        foreach (var holiday in holidays.Where(d => d.DayOfWeek == DayOfWeek.Sunday).ToList())
        {
            var substitute = holiday.AddDays(1);
            while (holidays.Contains(substitute))
            {
                substitute = substitute.AddDays(1);
            }

            holidays.Add(substitute);
        }

        return [.. holidays];
    }

    /// <summary>
    /// Easter Sunday in the Gregorian calendar, using the anonymous Gregorian algorithm (Meeus/Jones/Butcher). Easter is
    /// the first Sunday after the ecclesiastical full moon on or after 21 March.
    /// </summary>
    public static DateOnly EasterSunday(int year)
    {
        var a = year % 19;                      // position in the 19-year lunar cycle
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = ((19 * a) + b - d - g + 15) % 30;   // days from 21 March to the paschal full moon
        var i = c / 4;
        var k = c % 4;
        var l = (32 + (2 * e) + (2 * i) - h - k) % 7; // days from the full moon to the next Sunday
        var m = (a + (11 * h) + (22 * l)) / 451;
        var month = (h + l - (7 * m) + 114) / 31;
        var day = ((h + l - (7 * m) + 114) % 31) + 1;
        return new DateOnly(year, month, day);
    }

    public bool IsPublicHoliday(DateOnly date) =>
        _additionalHolidays.Contains(date) || PublicHolidays(date.Year).Contains(date);

    public bool IsBusinessDay(DateOnly date) =>
        date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !IsPublicHoliday(date);

    /// <summary>
    /// Adds whole business days, keeping the South African time of day. Friday 15:00 plus one business day is
    /// Monday 15:00, or Tuesday 15:00 if Monday is a public holiday.
    /// </summary>
    public DateTimeOffset AddBusinessDays(DateTimeOffset start, int businessDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(businessDays);

        var local = start.ToOffset(Offset);
        var date = DateOnly.FromDateTime(local.DateTime);
        for (var added = 0; added < businessDays;)
        {
            date = date.AddDays(1);
            if (IsBusinessDay(date))
            {
                added++;
            }
        }

        return new DateTimeOffset(date.ToDateTime(TimeOnly.FromDateTime(local.DateTime)), Offset);
    }

    /// <summary>
    /// Moves a moment that falls on a weekend or public holiday forward to the same time on the next business day,
    /// so a deadline never lands on a day nobody is working.
    /// </summary>
    public DateTimeOffset NextBusinessDayIfClosed(DateTimeOffset moment)
    {
        var local = moment.ToOffset(Offset);
        var date = DateOnly.FromDateTime(local.DateTime);
        while (!IsBusinessDay(date))
        {
            date = date.AddDays(1);
        }

        return new DateTimeOffset(date.ToDateTime(TimeOnly.FromDateTime(local.DateTime)), Offset);
    }
}
