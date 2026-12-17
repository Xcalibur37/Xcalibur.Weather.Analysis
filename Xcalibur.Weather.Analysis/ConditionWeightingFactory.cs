using Xcalibur.Weather.Models.Implementation.Condition;

namespace Xcalibur.Weather.Analysis;

/// <summary>
/// Factory for creating current condition resolver configuration.
/// Centralizes default weighting values and provides preset configurations.
/// </summary>
public static class ConditionWeightingFactory
{
    /// <summary>
    /// Creates a strict configuration with tight constraints.
    /// Use when only high-quality, very recent data is acceptable.
    /// </summary>
    public static ConditionWeighting CreateStrict()
    {
        return new()
        {
            // Base weights
            ObservationWeight = 1.0,
            ShortTermForecastWeight = 0.7,
            HourlyForecastWeight = 0.4,

            // Very fast decay - only fresh data matters
            // 0.06 gives ~55% at 10 min, ~30% at 20 min
            ObservationAgeDecayPerMinute = 0.06,
            MaxObservationAgeMinutes = 20,        // Discard after 20 minutes

            // Very strict distance limit
            // 0.08 gives ~45% at 10 km, ~20% at 20 km
            ObservationDistanceDecayPerKm = 0.08,
            MaxObservationDistanceKm = 25         // Discard beyond 25 km
        };
    }

    /// <summary>
    /// Creates the default balanced configuration.
    /// Observations have the highest priority with gradual decay for age and distance.
    /// </summary>
    public static ConditionWeighting CreateBalanced()
    {
        return new()
        {
            // Base weights
            ObservationWeight = 1.0,              // Highest priority
            ShortTermForecastWeight = 0.6,        // Medium priority
            HourlyForecastWeight = 0.3,           // Lowest priority

            // Age decay (exponential: exp(-age * decay))
            // 0.02 gives ~81% at 10 min, ~55% at 30 min, ~30% at 60 min
            ObservationAgeDecayPerMinute = 0.02,
            MaxObservationAgeMinutes = 60,        // Discard after 60 minutes

            // Distance decay (exponential: exp(-distance * decay))
            // 0.04 gives ~67% at 10 km, ~45% at 20 km, ~14% at 50 km
            ObservationDistanceDecayPerKm = 0.04,
            MaxObservationDistanceKm = 50         // Discard beyond 50 km
        };
    }

    /// <summary>
    /// Creates a conservative configuration that strongly favors observations.
    /// Use when observation quality is known to be high.
    /// </summary>
    public static ConditionWeighting CreateConservative()
    {
        return new()
        {
            // Base weights - observations heavily favored
            ObservationWeight = 1.0,
            ShortTermForecastWeight = 0.4,
            HourlyForecastWeight = 0.2,

            // Slower decay - observations stay relevant longer
            // 0.01 gives ~90% at 10 min, ~74% at 30 min, ~41% at 90 min
            ObservationAgeDecayPerMinute = 0.01,
            MaxObservationAgeMinutes = 90,        // Discard after 90 minutes

            // Less distance penalty
            // 0.03 gives ~74% at 10 km, ~55% at 20 km, ~16% at 60 km
            ObservationDistanceDecayPerKm = 0.03,
            MaxObservationDistanceKm = 60          // Discard beyond 60 km
        };
    }

    /// <summary>
    /// Creates a progressive configuration that favors recent forecasts.
    /// Use when forecast models are known to be accurate and observations may be sparse.
    /// </summary>
    public static ConditionWeighting CreateProgressive()
    {
        return new()
        {
            // Base weights - forecasts have more influence
            ObservationWeight = 0.8,
            ShortTermForecastWeight = 0.8,
            HourlyForecastWeight = 0.5,

            // Faster decay - observations lose relevance quickly
            // 0.04 gives ~67% at 10 min, ~30% at 30 min
            ObservationAgeDecayPerMinute = 0.04,
            MaxObservationAgeMinutes = 30,        // Discard after 30 minutes

            // Greater distance penalty
            // 0.05 gives ~61% at 10 km, ~37% at 20 km, ~14% at 40 km
            ObservationDistanceDecayPerKm = 0.05,
            MaxObservationDistanceKm = 40          // Discard beyond 40 km
        };
    }

    /// <summary>
    /// Creates a forecast-heavy configuration for distant or unreliable observations.
    /// Use when observation stations are far away (20+ km) or when forecast models
    /// are known to be more accurate than sparse observations.
    /// </summary>
    public static ConditionWeighting CreateForecastHeavy()
    {
        return new()
        {
            // Base weights - forecasts dominate
            ObservationWeight = 0.6,              // Reduced influence
            ShortTermForecastWeight = 0.9,        // Primary source
            HourlyForecastWeight = 0.6,           // Strong backup

            // Aggressive decay - observations lose relevance quickly
            // 0.05 gives ~61% at 10 min, ~22% at 30 min
            ObservationAgeDecayPerMinute = 0.05,
            MaxObservationAgeMinutes = 30,        // Discard after 30 minutes

            // Very steep distance penalty
            // 0.12 gives ~30% at 10 km, ~9% at 20 km
            ObservationDistanceDecayPerKm = 0.12,
            MaxObservationDistanceKm = 40         // Discard beyond 40 km
        };
    }

    /// <summary>
    /// Creates a lenient configuration with wide acceptance.
    /// Use when data may be sparse and any data is better than none.
    /// </summary>
    public static ConditionWeighting CreateLenient()
    {
        return new()
        {
            // Base weights
            ObservationWeight = 1.0,
            ShortTermForecastWeight = 0.5,
            HourlyForecastWeight = 0.3,

            // Minimal decay - old data still valuable
            // 0.006 gives ~94% at 10 min, ~83% at 30 min, ~48% at 120 min
            ObservationAgeDecayPerMinute = 0.006,
            MaxObservationAgeMinutes = 120,       // Discard after 120 minutes (2 hours)

            // Minimal distance penalty
            // 0.02 gives ~82% at 10 km, ~67% at 20 km, ~14% at 100 km
            ObservationDistanceDecayPerKm = 0.02,
            MaxObservationDistanceKm = 100        // Discard beyond 100 km
        };
    }

    /// <summary>
    /// Automatically selects the best configuration based on observation station distance.
    /// Uses distance bands to choose between observation-favoring and forecast-favoring profiles.
    /// 
    /// Distance bands:
    /// - 0-5 km: Strict (very close, trust high-quality observations)
    /// - 5-12 km: Default (nearby, balanced approach)
    /// - 12-25 km: Progressive (medium distance, balance observation and forecast)
    /// - 25-50 km: ForecastHeavy (distant, favor forecast models)
    /// - 50-100 km: Lenient (very distant, minimal observation influence)
    /// - 100+ km or null: Lenient (pure forecast mode with minimal observation)
    /// </summary>
    /// <param name="observationDistanceKm">Distance to nearest observation station in kilometers. 
    /// Pass null if no observation is available.</param>
    /// <returns>Configuration optimized for the given distance.</returns>
    public static ConditionWeighting CreateForDistance(double? observationDistanceKm)
    {
        // No observation available or extremely distant - minimal observation influence
        if (observationDistanceKm is null or > 100) return CreateLenient();

        // Get observation distance in km
        var distance = observationDistanceKm.Value;

        // Select configuration based on distance bands
        return distance switch
        {
            // Very close station (0-5 km / 0-3 mi) - strict, high-quality observations only
            <= 5.0 => CreateStrict(),

            // Close station (5-12 km / 3-7 mi) - balanced, trust observations
            <= 12.0 => CreateBalanced(),

            // Medium distance (12-25 km / 7-16 mi) - balance observation and forecast
            <= 25.0 => CreateProgressive(),

            // Distant station (25-50 km / 16-31 mi) - favor forecast models
            <= 50.0 => CreateForecastHeavy(),

            // Very distant station (50-100 km / 31-62 mi) - lenient, minimal observation penalty
            _ => CreateLenient()
        };
    }
}
