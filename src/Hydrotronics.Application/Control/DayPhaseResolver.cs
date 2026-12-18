namespace Hydrotronics.Application.Control;

public static class DayPhaseResolver
{
    public static bool IsDay(LocalClock clock, IEnumerable<ScheduleSignal> lightSchedules)
    {
        var lights = lightSchedules.Where(s => s.Enabled && s.DesiredOn).ToList();
        if (lights.Count == 0)
        {
            return true;
        }

        return lights.Any(s => ScheduleWindow.InWindow(clock, s.Days, s.StartLocal, s.EndLocal));
    }
}
