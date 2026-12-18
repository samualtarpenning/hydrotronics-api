namespace Hydrotronics.Domain;

public static class Weekdays
{
    public static Weekday From(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => Weekday.Sunday,
        DayOfWeek.Monday => Weekday.Monday,
        DayOfWeek.Tuesday => Weekday.Tuesday,
        DayOfWeek.Wednesday => Weekday.Wednesday,
        DayOfWeek.Thursday => Weekday.Thursday,
        DayOfWeek.Friday => Weekday.Friday,
        DayOfWeek.Saturday => Weekday.Saturday,
        _ => Weekday.None
    };

    public static bool Includes(Weekday mask, DayOfWeek day) => (mask & From(day)) != 0;
}
