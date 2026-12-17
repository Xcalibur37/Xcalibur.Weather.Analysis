using Xcalibur.Weather.Models.Implementation.Condition;
using Xcalibur.Weather.Models.Implementation.Observations;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Shared builders for resolver tests. Every resolver call passes <see cref="Now"/> as the reference time,
/// so tests never depend on the system clock.
/// </summary>
internal static class TestData
{
    /// <summary>
    /// Fixed reference time used by every test.
    /// </summary>
    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Forecast valid time used by the forecast point builders.
    /// </summary>
    public static readonly DateTime ForecastTime = new(2026, 6, 15, 12, 0, 0);

    /// <summary>
    /// Creates a weighting without age or distance decay, so the effective weights equal the base weights.
    /// Defaults match the balanced preset's base weights (1.0 / 0.6 / 0.3).
    /// </summary>
    public static ConditionWeighting NoDecay(double observation = 1.0, double shortTerm = 0.6, double hourly = 0.3) => new()
    {
        ObservationWeight = observation,
        ShortTermForecastWeight = shortTerm,
        HourlyForecastWeight = hourly,
        ObservationAgeDecayPerMinute = 0.0,
        MaxObservationAgeMinutes = 60,
        ObservationDistanceDecayPerKm = 0.0,
        MaxObservationDistanceKm = 50
    };

    /// <summary>
    /// Creates a resolver, using <see cref="NoDecay"/> when no configuration is supplied.
    /// </summary>
    public static CurrentConditionResolver Resolver(ConditionWeighting? config = null) => new(config ?? NoDecay());

    /// <summary>
    /// Creates an observation taken <paramref name="ageMinutes"/> before <see cref="Now"/>.
    /// </summary>
    public static WeatherObservation Observation(int? weatherCode = null, double ageMinutes = 0, double? distanceKm = null) => new()
    {
        StationId = "TEST1",
        StationName = "Test Station",
        Timestamp = Now.AddMinutes(-ageMinutes),
        DistanceKm = distanceKm,
        WeatherCode = weatherCode
    };

    /// <summary>
    /// Creates a 15-minute forecast point.
    /// </summary>
    public static ShortTermForecastPoint ShortTerm(int? weatherCode = null) => new()
    {
        DateObject = ForecastTime,
        WeatherCode = weatherCode
    };

    /// <summary>
    /// Creates an hourly forecast point.
    /// </summary>
    public static HourlyForecastPoint Hourly(int? weatherCode = null) => new()
    {
        DateObject = ForecastTime,
        WeatherCode = weatherCode
    };

    /// <summary>
    /// Creates upcoming 15-minute points (nearest first) with the given codes.
    /// </summary>
    public static ShortTermForecastPoint[] UpcomingShortTerm(params int[] codes)
    {
        var points = new ShortTermForecastPoint[codes.Length];
        for (var i = 0; i < codes.Length; i++)
        {
            points[i] = new ShortTermForecastPoint { DateObject = ForecastTime.AddMinutes(15 * (i + 1)), WeatherCode = codes[i] };
        }

        return points;
    }

    /// <summary>
    /// Creates upcoming hourly points (nearest first) with the given codes.
    /// </summary>
    public static HourlyForecastPoint[] UpcomingHourly(params int[] codes)
    {
        var points = new HourlyForecastPoint[codes.Length];
        for (var i = 0; i < codes.Length; i++)
        {
            points[i] = new HourlyForecastPoint { DateObject = ForecastTime.AddHours(i + 1), WeatherCode = codes[i] };
        }

        return points;
    }
}
