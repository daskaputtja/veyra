using System.Globalization;
using Veyra.Core.Models;
using Veyra.Presentation.ViewModels;
using Xunit;

namespace Veyra.Core.Tests;

public class CalendarTextTests
{
    private static CalendarEvent Episode(string? title = "Let's Make a Deal", IReadOnlyList<string>? badges = null) =>
        new("e1", "episode", "Let's Make A Deal", "2026-12-14", "2026-12-14", null, false, "s1", 37, 59, title, null, badges);

    [Theory]
    [InlineData("2026-12-14", "Monday, December 14th")]
    [InlineData("2026-12-01", "Tuesday, December 1st")]
    [InlineData("2026-12-02", "Wednesday, December 2nd")]
    [InlineData("2026-12-03", "Thursday, December 3rd")]
    [InlineData("2026-12-11", "Friday, December 11th")]
    [InlineData("2026-12-12", "Saturday, December 12th")]
    [InlineData("2026-12-13", "Sunday, December 13th")]
    [InlineData("2026-12-21", "Monday, December 21st")]
    [InlineData("2026-12-22", "Tuesday, December 22nd")]
    public void Day_headings_read_like_silo(string date, string expected)
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        try
        {
            Assert.Equal(expected, CalendarText.DayHeading(DateOnly.Parse(date, CultureInfo.InvariantCulture)));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Week_ranges_cover_month_and_year_boundaries()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        try
        {
            Assert.Equal("Dec 14 – 20, 2026", CalendarText.WeekRange(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 20)));
            Assert.Equal("Nov 30 – Dec 6, 2026", CalendarText.WeekRange(new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 6)));
            Assert.Equal("Dec 28, 2026 – Jan 3, 2027", CalendarText.WeekRange(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3)));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Episode_line_is_season_episode_and_title_in_capitals()
    {
        Assert.Equal("S37 · E59 · LET'S MAKE A DEAL", CalendarText.Episode(Episode()));
        Assert.Equal("S37 · E59", CalendarText.Episode(Episode(title: null)));
        Assert.Equal("FILM", CalendarText.Episode(Episode() with { Type = "movie" }));
    }

    [Fact]
    public void Badges_are_shown_as_labels()
    {
        Assert.Equal("NEW SEASON", CalendarText.Badge(["new_season"]));
        Assert.Equal("FINALE", CalendarText.Badge(["", "finale"]));
        Assert.Null(CalendarText.Badge(null));
        Assert.Null(CalendarText.Badge([]));
    }

    [Fact]
    public void Air_time_is_local_and_compact()
    {
        var at = new DateTimeOffset(2026, 12, 14, 21, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 14, 21, 0, 0)));
        Assert.Equal("9:00PM", CalendarText.Time(Episode() with { AirAt = at }));
        Assert.Equal(string.Empty, CalendarText.Time(Episode()));
    }
}
