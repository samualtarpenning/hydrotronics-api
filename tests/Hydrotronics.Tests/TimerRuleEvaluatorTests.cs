using Hydrotronics.TimersService.Contracts;
using Hydrotronics.TimersService.Domain;
using Hydrotronics.TimersService.Exceptions;

namespace Hydrotronics.Tests;

public class TimerRuleEvaluatorTests
{
    [Fact]
    public void WindowContainsSameDayAndOvernightWrap()
    {
        Assert.True(TimeMath.Contains(new TimeOnly(8, 0, 0), new TimeOnly(6, 0, 0), new TimeOnly(22, 0, 0)));
        Assert.False(TimeMath.Contains(new TimeOnly(22, 0, 0), new TimeOnly(6, 0, 0), new TimeOnly(22, 0, 0)));
        Assert.True(TimeMath.Contains(new TimeOnly(21, 0, 0), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
        Assert.True(TimeMath.Contains(new TimeOnly(5, 59, 59), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
        Assert.False(TimeMath.Contains(new TimeOnly(6, 0, 0), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
        Assert.False(TimeMath.Contains(new TimeOnly(12, 0, 0), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
    }

    [Fact]
    public void OvernightWindowUsesTheStartDayAfterMidnight()
    {
        var days = DayNames.Normalize(["Monday"]);
        var monday = new DateOnly(2026, 12, 21);
        var tuesday = monday.AddDays(1);
        Assert.True(TimeMath.DayMatchesWindow(days, monday, new TimeOnly(21, 0, 0), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
        Assert.True(TimeMath.DayMatchesWindow(days, tuesday, new TimeOnly(2, 0, 0), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
        Assert.False(TimeMath.DayMatchesWindow(days, tuesday, new TimeOnly(21, 0, 0), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
        Assert.False(TimeMath.DayMatchesWindow(days, monday, new TimeOnly(2, 0, 0), new TimeOnly(20, 0, 0), new TimeOnly(6, 0, 0)));
    }

    [Fact]
    public void IntervalPulsesAtSecondGranularityInsideTheActiveWindow()
    {
        var rule = Interval("pump", on: 2, off: 3, start: "06:00:00", end: "06:00:10");
        var photoperiod = new Photoperiod(TimeMath.DefaultPhotoperiodStart, TimeMath.DefaultPhotoperiodEnd);
        var date = new DateOnly(2026, 12, 22);

        Assert.True(TimerRuleEvaluator.Contribute(rule, date, new TimeOnly(6, 0, 0), photoperiod).DesiredOn);
        Assert.True(TimerRuleEvaluator.Contribute(rule, date, new TimeOnly(6, 0, 1), photoperiod).DesiredOn);
        Assert.False(TimerRuleEvaluator.Contribute(rule, date, new TimeOnly(6, 0, 2), photoperiod).DesiredOn);
        Assert.False(TimerRuleEvaluator.Contribute(rule, date, new TimeOnly(6, 0, 4), photoperiod).DesiredOn);
        Assert.True(TimerRuleEvaluator.Contribute(rule, date, new TimeOnly(6, 0, 5), photoperiod).DesiredOn);
        Assert.False(TimerRuleEvaluator.Contribute(rule, date, new TimeOnly(5, 59, 59), photoperiod).Applies);
        Assert.False(TimerRuleEvaluator.Contribute(rule, date, new TimeOnly(6, 0, 10), photoperiod).Applies);
    }

    [Fact]
    public void HigherPriorityWinsWhenRulesConflict()
    {
        var low = Window("lights", "Day", "06:00:00", "22:00:00", desiredOn: true, priority: 1);
        var high = Window("lights", "Force off", "12:00:00", "13:00:00", desiredOn: false, priority: 10);
        var photoperiod = new Photoperiod(new TimeOnly(6, 0, 0), new TimeOnly(22, 0, 0));
        var date = new DateOnly(2026, 12, 22);

        var noon = TimerRuleEvaluator.Winner([low, high], DeviceKinds.Lights, date, new TimeOnly(12, 30, 0), photoperiod);
        Assert.NotNull(noon);
        Assert.False(noon!.Value.DesiredOn);
        Assert.Equal(high.Id, noon.Value.RuleId);

        var morning = TimerRuleEvaluator.Winner([low, high], DeviceKinds.Lights, date, new TimeOnly(8, 0, 0), photoperiod);
        Assert.NotNull(morning);
        Assert.True(morning!.Value.DesiredOn);
        Assert.Equal(low.Id, morning.Value.RuleId);
    }

    [Fact]
    public void PreviewBuildsATwentyFourHourTimeline()
    {
        var lights = Window("lights", "Photoperiod", "06:00:00", "08:00:00", desiredOn: true, priority: 1);
        var preview = TimerRuleEvaluator.PreviewDay([lights], DeviceKinds.Lights, new DateOnly(2026, 12, 22));
        Assert.Single(preview);
        Assert.Equal(6 * 3600, preview[0].StartSecond);
        Assert.Equal(8 * 3600, preview[0].EndSecond);
        Assert.Equal(lights.Id, preview[0].Contribution.RuleId);
        Assert.Equal("Photoperiod", preview[0].Contribution.RuleName);
        Assert.Equal(TimerModes.Window, preview[0].Contribution.Mode);
    }

    [Fact]
    public void PreviewSplitsIntervalOnAndOffPulses()
    {
        var pump = Interval("pump", on: 2, off: 2, start: "01:00:00", end: "01:00:08");
        var preview = TimerRuleEvaluator.PreviewDay([pump], DeviceKinds.Pump, new DateOnly(2026, 12, 22));
        Assert.Equal(4, preview.Count);
        Assert.True(preview[0].Contribution.DesiredOn);
        Assert.False(preview[1].Contribution.DesiredOn);
        Assert.Equal(3600, preview[0].StartSecond);
        Assert.Equal(3602, preview[0].EndSecond);
        Assert.Equal(3602, preview[1].StartSecond);
        Assert.Equal(3604, preview[1].EndSecond);
    }

    [Theory]
    [InlineData("Monday")]
    [InlineData("mon")]
    [InlineData("Mon")]
    [InlineData("MON")]
    [InlineData("1")]
    public void DayNamesAcceptFullAbbreviationsAndIsoNumbers(string day)
    {
        var normalized = DayNames.Normalize([day]);
        Assert.Equal(["Monday"], normalized);
    }

    [Fact]
    public void PreviewSegmentsCoverTheFullDay()
    {
        var lights = Window("lights", "Photoperiod", "06:00:00", "08:00:00", desiredOn: true, priority: 1);
        var segments = TimerRuleEvaluator.PreviewSegments([lights], DeviceKinds.Lights, new DateOnly(2026, 12, 22));
        Assert.Equal(0, segments[0].StartSecond);
        Assert.Equal(86400, segments[^1].EndSecond);
        Assert.Equal(86400, segments.Sum(item => item.EndSecond - item.StartSecond));
        Assert.Contains(segments, item => item.Source == "default" && !item.On);
        Assert.Contains(segments, item => item.Source == "rule" && item.On && item.RuleId == lights.Id);
    }

    [Fact]
    public void ValidatorRejectsInvalidTimesEmptyDaysAndShortPulses()
    {
        var invalidTime = Assert.Throws<TimersValidationException>(() => TimerRuleValidator.Validate(new TimerRuleWriteRequest
        {
            DeviceKind = "lights",
            Name = "Bad",
            Mode = "Window",
            StartTime = "25:00:00",
            EndTime = "06:00:00",
            DesiredOn = true
        }));
        Assert.Contains("HH:mm:ss", invalidTime.Message, StringComparison.Ordinal);

        var emptyDays = Assert.Throws<TimersValidationException>(() => TimerRuleValidator.Validate(new TimerRuleWriteRequest
        {
            DeviceKind = "fan",
            Name = "Bad",
            Mode = "Window",
            DaysOfWeek = [],
            StartTime = "06:00:00",
            EndTime = "07:00:00",
            DesiredOn = true
        }));
        Assert.Contains("daysOfWeek", emptyDays.Message, StringComparison.Ordinal);

        var shortPulse = Assert.Throws<TimersValidationException>(() => TimerRuleValidator.Validate(new TimerRuleWriteRequest
        {
            DeviceKind = "pump",
            Name = "Bad",
            Mode = "Interval",
            OnSeconds = 0,
            OffSeconds = 10
        }));
        Assert.Contains("onSeconds", shortPulse.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OverlapDetectionReportsSharedCoverage()
    {
        var left = Window("exhaust", "A", "06:00:00", "10:00:00", true, 1);
        var right = Window("exhaust", "B", "09:00:00", "12:00:00", true, 2);
        var separate = Window("exhaust", "C", "13:00:00", "14:00:00", true, 1);
        Assert.True(TimerRuleEvaluator.Overlaps(left, right));
        Assert.False(TimerRuleEvaluator.Overlaps(left, separate));
        var conflict = Assert.Throws<TimersConflictException>(() => TimerRuleValidator.EnsureNoOverlap(right, [left]));
        Assert.Contains("overlaps", conflict.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(left.Name, conflict.Message, StringComparison.Ordinal);
    }

    private static EvaluatedRule Window(string kind, string name, string start, string end, bool desiredOn, int priority) => new()
    {
        Id = Guid.NewGuid(),
        ActuatorId = DeviceKinds.DefaultActuatorId(kind),
        DeviceKind = DeviceKinds.Normalize(kind),
        Name = name,
        Enabled = true,
        Priority = priority,
        Mode = TimerModes.Window,
        DaysOfWeek = DayNames.Normalize(null),
        StartTime = TimeMath.ParseClock(start, "startTime"),
        EndTime = TimeMath.ParseClock(end, "endTime"),
        DesiredOn = desiredOn,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };

    private static EvaluatedRule Interval(string kind, int on, int off, string start, string end) => new()
    {
        Id = Guid.NewGuid(),
        ActuatorId = DeviceKinds.DefaultActuatorId(kind),
        DeviceKind = DeviceKinds.Normalize(kind),
        Name = "Pulse",
        Enabled = true,
        Priority = 1,
        Mode = TimerModes.Interval,
        DaysOfWeek = DayNames.Normalize(null),
        OnSeconds = on,
        OffSeconds = off,
        WindowStart = TimeMath.ParseClock(start, "windowStart"),
        WindowEnd = TimeMath.ParseClock(end, "windowEnd"),
        DesiredOn = true,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };
}
