namespace Hydrotronics.Application.Alerts;

public static class VpdCalculator
{
    public static double SaturationVaporPressureKpa(double temperatureC)
        => 0.6108 * Math.Exp(17.27 * temperatureC / (temperatureC + 237.3));

    public static double? FromRelativeHumidity(double temperatureC, double relativeHumidityPercent)
    {
        if (relativeHumidityPercent is < 0 or > 100 || double.IsNaN(temperatureC))
        {
            return null;
        }

        return SaturationVaporPressureKpa(temperatureC) * (1.0 - (relativeHumidityPercent / 100.0));
    }
}
