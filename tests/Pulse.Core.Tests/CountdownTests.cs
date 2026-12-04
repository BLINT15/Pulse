using Pulse.Core.Dates;
using Pulse.Core.Settings;

namespace Pulse.Core.Tests;

public sealed class CountdownTests
{
    // Budapest: UTC+1 in winter, UTC+2 in summer (clocks go forward on the last Sunday of March).
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Central Europe Standard Time");

    private static DateTime Utc(int y, int mo, int d, int h = 0, int mi = 0, int s = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(y, mo, d, h, mi, s, DateTimeKind.Unspecified), Zone);

    private static CountdownDate Date(string name, DateTime local, bool yearly = false, string? id = null) =>
        new() { Id = id ?? name, Name = name, Date = local, Yearly = yearly };

    [Theory]
    [InlineData(CountdownFormat.Seconds, "27 nap 07:49:12", "27n 07:49:12")]
    [InlineData(CountdownFormat.Minutes, "27 nap 7 ó 49 p", "27n 7ó 49p")]
    [InlineData(CountdownFormat.Days, "27 nap", "27 nap")]
    public void The_three_formats(CountdownFormat format, string full, string compact)
    {
        var left = new TimeSpan(27, 7, 49, 11, 400); // 11.4 s shows as 12: a countdown rounds up
        Assert.Equal(full, CountdownText.Long(left, format));
        Assert.Equal(compact, CountdownText.Short(left, format));
    }

    [Theory]
    [InlineData(CountdownFormat.Seconds)]
    [InlineData(CountdownFormat.Minutes)]
    [InlineData(CountdownFormat.Days)]
    public void The_last_day_counts_the_seconds_in_every_format(CountdownFormat format)
    {
        Assert.Equal("07:49:12", CountdownText.Long(new TimeSpan(7, 49, 12), format));
        Assert.Equal("49:12", CountdownText.Short(new TimeSpan(0, 49, 12), format));
        Assert.Equal("23:59:59", CountdownText.Long(TimeSpan.FromSeconds(86399), format));
        Assert.StartsWith("1 nap", CountdownText.Long(TimeSpan.FromSeconds(86400.5), format));
    }

    [Fact]
    public void After_the_date_it_counts_up()
    {
        Assert.Equal("00:00", CountdownText.Long(TimeSpan.Zero, CountdownFormat.Minutes));
        Assert.Equal("01:05", CountdownText.Long(TimeSpan.FromSeconds(-65.7), CountdownFormat.Minutes));
        Assert.Equal("2 nap 3 ó 0 p", CountdownText.Long(-new TimeSpan(2, 3, 0, 30), CountdownFormat.Minutes));
    }

    [Fact]
    public void The_icon_shows_the_largest_unit()
    {
        Assert.Equal(("27", "nap"), CountdownText.Icon(new TimeSpan(27, 7, 0, 0)));
        Assert.Equal(("7", "óra"), CountdownText.Icon(new TimeSpan(7, 49, 0)));
        Assert.Equal(("49", "perc"), CountdownText.Icon(new TimeSpan(0, 49, 12)));
        Assert.Equal(("12", "mp"), CountdownText.Icon(TimeSpan.FromSeconds(11.5)));
    }

    [Fact]
    public void The_text_changes_when_the_next_tick_comes()
    {
        // Seconds: at the next whole second left.
        Assert.Equal(0.3, CountdownText.UntilChange(TimeSpan.FromSeconds(100.3), CountdownFormat.Seconds).TotalSeconds, 3);
        // Minutes: 27 days 7:49:30 shows "49 p" for 31 s more (the seconds round up, so 7:48:59 is the first "48 p").
        Assert.Equal(31, CountdownText.UntilChange(new TimeSpan(27, 7, 49, 30), CountdownFormat.Minutes).TotalSeconds, 3);
        // A day and 30 s left: the minute format turns into the seconds of the last day in 31 s.
        Assert.Equal(31, CountdownText.UntilChange(TimeSpan.FromSeconds(86430), CountdownFormat.Minutes).TotalSeconds, 3);
        // Days: at most a minute, so a changed system clock shows soon.
        Assert.Equal(60, CountdownText.UntilChange(TimeSpan.FromDays(3.5), CountdownFormat.Days).TotalSeconds, 3);
        // Counting up: at the next whole second gone by.
        Assert.Equal(0.7, CountdownText.UntilChange(TimeSpan.FromSeconds(-5.3), CountdownFormat.Minutes).TotalSeconds, 3);
    }

    [Fact]
    public void Daylight_saving_is_counted_in_real_hours()
    {
        // From the evening before the spring change to 6:00 the next day: 11 real hours, not 12.
        var items = CountdownMath.Items([Date("reggel", new DateTime(2027, 3, 28, 6, 0, 0))], Utc(2027, 3, 27, 18), Zone);
        Assert.Equal(TimeSpan.FromHours(11), items[0].Remaining);
    }

    [Fact]
    public void A_yearly_date_counts_to_the_next_one()
    {
        var birthday = Date("Anna", new DateTime(1990, 5, 10, 0, 0, 0), yearly: true);
        var leap = Date("szökőnap", new DateTime(2024, 2, 29, 12, 0, 0), yearly: true);
        var now = new DateTime(2026, 12, 4, 16, 0, 0);

        Assert.Equal(new DateTime(2027, 5, 10), CountdownMath.Occurrence(birthday, now));
        Assert.Equal(new DateTime(2027, 2, 28, 12, 0, 0), CountdownMath.Occurrence(leap, now)); // no February 29 in 2027
        Assert.Equal(new DateTime(2028, 2, 29, 12, 0, 0), CountdownMath.Occurrence(leap, new DateTime(2027, 3, 1)));
        // On the day itself, once the time has come, the next year's.
        Assert.Equal(new DateTime(2027, 5, 10), CountdownMath.Occurrence(birthday, new DateTime(2026, 5, 10, 0, 0, 1)));
    }

    [Fact]
    public void The_taskbar_shows_the_nearest_or_the_chosen_date()
    {
        var now = Utc(2026, 12, 4, 16);
        CountdownDate[] dates =
        [
            Date("Szilveszter", new DateTime(2026, 12, 31, 0, 0, 0)),
            Date("Karácsony", new DateTime(2026, 12, 24, 18, 0, 0)),
            Date("Vizsga", new DateTime(2026, 11, 20, 9, 0, 0)),
            Date("Mikulás", new DateTime(2026, 12, 6, 0, 0, 0)),
        ];
        var items = CountdownMath.Items(dates, now, Zone);

        Assert.Equal(["Mikulás", "Karácsony", "Szilveszter", "Vizsga"], items.Select(i => i.Event.Name));
        Assert.True(items[3].Passed);
        Assert.Equal("Mikulás", CountdownMath.Shown(items, null)!.Event.Name);
        Assert.Equal("Szilveszter", CountdownMath.Shown(items, "Szilveszter")!.Event.Name);
        Assert.Equal("Mikulás", CountdownMath.Shown(items, "deleted")!.Event.Name);

        // Everything passed: the latest one counts up.
        var later = CountdownMath.Items(dates, Utc(2027, 1, 2), Zone);
        Assert.Equal("Szilveszter", CountdownMath.Shown(later, null)!.Event.Name);
        Assert.Null(CountdownMath.Shown([], null));
    }

    [Fact]
    public void Dates_reached_in_a_span_are_found_once()
    {
        CountdownDate[] dates =
        [
            Date("dél", new DateTime(2026, 12, 4, 12, 0, 0)),
            Date("szülinap", new DateTime(2000, 12, 4, 12, 0, 0), yearly: true),
            Date("holnap", new DateTime(2026, 12, 5, 12, 0, 0)),
        ];

        var reached = CountdownMath.Reached(dates, Utc(2026, 12, 4, 11, 59, 59), Utc(2026, 12, 4, 12, 0, 0), Zone);
        Assert.Equal(["dél", "szülinap"], reached.Select(r => r.Event.Name));
        Assert.Equal(new DateTime(2026, 12, 4, 12, 0, 0), reached[1].Target);

        Assert.Empty(CountdownMath.Reached(dates, Utc(2026, 12, 4, 12, 0, 0), Utc(2026, 12, 4, 12, 0, 1), Zone));
    }

    [Fact]
    public void The_service_notifies_when_a_date_comes_and_not_for_old_ones()
    {
        var now = Utc(2026, 12, 4, 11, 59, 58);
        var settings = new CountdownSettings
        {
            Dates = [Date("dél", new DateTime(2026, 12, 4, 12, 0, 0)), Date("tegnap", new DateTime(2026, 12, 3, 12, 0, 0))],
        };
        var reached = new List<string>();
        using var service = new CountdownService(settings, () => now, Zone);
        service.Reached += i => reached.Add(i.Event.Name);
        Assert.Equal("dél", service.State.Shown!.Event.Name);

        now = now.AddSeconds(3);
        service.Configure(settings); // the same as a tick: looks at the time since the last one
        Assert.Equal(["dél"], reached);
        Assert.Equal("tegnap", service.State.Items[1].Event.Name);
        Assert.True(service.State.Shown!.Passed); // nothing upcoming: the latest passed one counts up
    }

    [Theory]
    [InlineData("18:30", 18, 30)]
    [InlineData("8.05", 8, 5)]
    [InlineData("18", 18, 0)]
    [InlineData(" 0:00 ", 0, 0)]
    [InlineData("", 0, 0)]
    public void Times_of_day_are_understood(string text, int h, int m) =>
        Assert.Equal(new TimeSpan(h, m, 0), CountdownText.ParseTime(text));

    [Theory]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("12:5")]
    [InlineData("dél")]
    [InlineData("-1")]
    public void Nonsense_times_are_refused(string text) => Assert.Null(CountdownText.ParseTime(text));

    [Fact]
    public void Settings_keep_the_dates_tidy()
    {
        var s = new CountdownSettings
        {
            Dates =
            [
                new() { Id = "a", Name = "  Szilveszter  ", Date = new DateTime(2026, 12, 31, 0, 0, 59) },
                new() { Id = "a", Name = new string('x', 60), Date = new DateTime(2027, 1, 1) },
                new() { Id = "", Name = "no date" },
            ],
            Shown = "missing",
        }.Normalized();

        Assert.Equal(2, s.Dates.Length);
        Assert.Equal("Szilveszter", s.Dates[0].Name);
        Assert.Equal(new DateTime(2026, 12, 31), s.Dates[0].Date); // to the minute
        Assert.NotEqual("a", s.Dates[1].Id);                         // ids stay unique
        Assert.Equal(CountdownSettings.MaxNameLength, s.Dates[1].Name.Length);
        Assert.Null(s.Shown);
        Assert.Same(s.Dates, s.Normalized().Dates);                  // tidy already: the same array
    }
}
