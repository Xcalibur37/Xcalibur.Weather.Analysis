using System.Runtime.CompilerServices;
using Xcalibur.Weather.Helpers;
using Xcalibur.Weather.Services;
using Xcalibur.Weather.Models.Implementation.Condition;
using Xcalibur.Weather.Models.Implementation.Observations;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;

namespace Xcalibur.Weather.Analysis;

/// <summary>
/// Resolves the current weather condition from three levels of evidence:
///
/// Level 1 - Direct observations
/// Level 2 - Short-term / 15-minute model data
/// Level 3 - Hourly model data
///
/// Sources are not treated as equal. They have different purposes:
///
/// Observations:
///     Establish what is actually happening now.
///
/// 15-minute forecast:
///     Establishes immediate/developing conditions and fills gaps where
///     direct observations are unavailable.
///
/// Hourly forecast:
///     Provides broader model context and serves as the final fallback.
///
/// Weather conditions are resolved categorically rather than averaged.
///
/// Instantaneous physical measurements prefer direct observations and
/// use forecast data only when the observation is unavailable.
///
/// Accumulated measurements are never blindly averaged across sources
/// with different temporal semantics.
/// </summary>
public sealed class CurrentConditionResolver
{
    #region Constants

    /// <summary>
    /// Maximum severity multiplier granted to an hourly code that no other source corroborates.
    /// Prevents a model-only severe code from overriding a fresh observation.
    /// </summary>
    private const double UncorroboratedHourlySeverityCap = 1.5;

    /// <summary>
    /// Observed visibility (km) below which fog is inferred when the observation text gives no condition.
    /// </summary>
    private const double FogVisibilityThresholdKm = 1.0;

    /// <summary>
    /// Minimum relative humidity (%) for low visibility to be inferred as fog. Drier air points to haze, smoke or dust.
    /// </summary>
    private const double FogMinRelativeHumidity = 90.0;

    /// <summary>
    /// Maximum dew point depression (°C) for low visibility to be inferred as fog when humidity is not reported.
    /// </summary>
    private const double FogMaxDewPointDepressionCelsius = 2.5;

    /// <summary>
    /// Number of lookahead codes collected on the stack before falling back to a heap buffer.
    /// </summary>
    private const int LookaheadStackCapacity = 64;

    /// <summary>
    /// Minimum change in mean cloud rank (0 = clear, 1 = partly cloudy, 2 = overcast)
    /// before the trend is reported as clearing or becoming cloudier.
    /// </summary>
    private const double CloudTrendThreshold = 0.5;

    /// <summary>
    /// Multiplier applied to confidence and quality when the observation materially disagrees with a forecast.
    /// </summary>
    private const double DisagreementPenalty = 0.90;

    /// <summary>
    /// Confidence bonus when two sources agree, and an additional bonus when all three agree.
    /// </summary>
    private const double TwoSourceAgreementBonus = 0.10;
    private const double ThreeSourceAgreementBonus = 0.05;

    /// <summary>
    /// Maximum quality points contributed by each source (totals 100).
    /// </summary>
    private const double ObservationQualityPoints = 60.0;
    private const double ShortTermQualityPoints = 25.0;
    private const double HourlyQualityPoints = 15.0;

    #endregion

    #region Fields

    private readonly ConditionWeighting _config;
    private readonly TimeService _timeService;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates a new current-condition resolver.
    /// </summary>
    /// <param name="config">
    /// Weighting configuration. The default configuration is used when
    /// none is supplied.
    /// </param>
    /// <param name="timeService">
    /// Time service for UTC time access. Defaults to the singleton instance.
    /// Injectable for deterministic testing.
    /// </param>
    public CurrentConditionResolver(ConditionWeighting? config = null, TimeService? timeService = null)
    {
        _config = config ?? ConditionWeightingFactory.CreateBalanced();
        _timeService = timeService ?? TimeService.Instance;
    }

    #endregion

    #region Public Methods

    /// <summary>
    /// Resolves the current weather condition from the available sources.
    /// </summary>
    /// <param name="observation">Most relevant direct weather observation, when available.</param>
    /// <param name="shortTermForecast">Current/immediate 15-minute forecast point.</param>
    /// <param name="hourlyForecast">Current hourly forecast point.</param>
    /// <param name="referenceTime">Time against which observation age is calculated.
    /// Defaults to UTC now.</param>
    /// <param name="upcomingShortTerm">Optional upcoming 15-minute points (nearest first), used for developing condition and trend.</param>
    /// <param name="upcomingHourly">Optional upcoming hourly points (nearest first), used for developing condition and trend.</param>
    /// <returns>The resolved current condition.</returns>
    public CurrentCondition Resolve(WeatherObservation? observation, ShortTermForecastPoint? shortTermForecast,
        HourlyForecastPoint? hourlyForecast, DateTimeOffset? referenceTime = null,
        IReadOnlyList<ShortTermForecastPoint>? upcomingShortTerm = null, IReadOnlyList<HourlyForecastPoint>? upcomingHourly = null)
    {
        var now = referenceTime ?? new DateTimeOffset(_timeService.UtcNow, TimeSpan.Zero);

        // The observation code is derived once, along with the field that produced it, so it can be weighted by
        // the station that actually reported it (present weather may have been filled in from a nearby station).
        var observedCode = GetObservationWeatherCode(observation, out var observedCodeSource);

        // The effective source weights are calculated once and shared by every step below.
        var weights = CalculateSourceWeights(observation, observedCodeSource, now);

        // A source only participates with a code and a positive weight; this is resolved once for every step below.
        var codes = new SourceCodes(
            weights.ConditionWeight > 0 ? observedCode : null,
            weights.ShortTermWeight > 0 ? ToWmo(shortTermForecast?.WeatherCode) : null,
            weights.HourlyWeight > 0 ? ToWmo(hourlyForecast?.WeatherCode) : null);

        // The lookahead codes are collected once (on the stack for typical horizons) and shared by the
        // developing condition and trend resolution.
        var capacity = 1 + (upcomingShortTerm?.Count ?? 0) + (upcomingHourly?.Count ?? 0);
        Span<WmoCode> buffer = capacity <= LookaheadStackCapacity ? stackalloc WmoCode[LookaheadStackCapacity] : new WmoCode[capacity];
        var lookaheadCodes = CollectLookaheadCodes(buffer, codes.Hourly, upcomingShortTerm, upcomingHourly);

        // The current and developing weather codes are resolved from the available sources.
        var resolution = ResolveCondition(codes, shortTermForecast, hourlyForecast, weights, lookaheadCodes);

        // The final condition is built from the resolved codes, confidence, and quality score.
        return BuildCurrentCondition(observation, shortTermForecast, hourlyForecast, resolution, weights, now);
    }

    #endregion

    #region Core Resolution

    /// <summary>
    /// Resolves the current and developing weather conditions from the available sources.
    /// </summary>
    /// <param name="codes">The participating source codes.</param>
    /// <param name="shortTermForecast">The short term forecast.</param>
    /// <param name="hourlyForecast">The hourly forecast.</param>
    /// <param name="weights">The effective source weights.</param>
    /// <param name="lookaheadCodes">Forward-looking codes (current hourly code followed by upcoming points).</param>
    /// <returns>The resolution result.</returns>
    private static ConditionResolutionResult ResolveCondition(in SourceCodes codes, ShortTermForecastPoint? shortTermForecast,
        HourlyForecastPoint? hourlyForecast, in SourceWeights weights, ReadOnlySpan<WmoCode> lookaheadCodes)
    {
        // The current weather code is resolved from the available sources using a weighted selection process.
        var currentCode = ResolveCurrentWeatherCode(codes, weights);

        // The developing code is the most notable upcoming condition, falling back to the immediate forecast.
        var developingCode =
            ResolveLookaheadCode(currentCode, lookaheadCodes) ??
            ResolveDevelopingWeatherCode(shortTermForecast, hourlyForecast);

        // Sources disagree if the observation and forecast sources indicate materially different weather conditions.
        var sourcesDisagree = SourcesDisagree(codes);

        // The trend is derived from the current condition and the upcoming forecast codes.
        var trend = ResolveWeatherTrend(shortTermForecast, currentCode, lookaheadCodes);

        // The final resolution result is built from the resolved codes, confidence, and quality score.
        return new ConditionResolutionResult
        {
            CurrentWeatherCode = (int?)currentCode,
            CurrentConfidence = CalculateCurrentConfidence(currentCode, codes, weights, sourcesDisagree),
            DevelopingWeatherCode = (int?)developingCode,
            DevelopingConfidence = CalculateDevelopingConfidence(shortTermForecast, developingCode),
            SourcesDisagree = sourcesDisagree,
            QualityScore = CalculateQualityScore(codes, weights, sourcesDisagree),
            Trend = trend,
            IsObserved = codes.Observed.HasValue
        };
    }

    #endregion

    #region Current Weather Code Selection

    /// <summary>
    /// Resolves the current weather code from the available sources using a weighted selection process.
    /// </summary>
    /// <param name="codes">The participating source codes.</param>
    /// <param name="weights">The effective source weights.</param>
    /// <returns>The selected WMO code, or <see cref="WmoCode.ClearSky"/> when no source provides one.</returns>
    private static WmoCode? ResolveCurrentWeatherCode(in SourceCodes codes, in SourceWeights weights)
    {
        /*
         * PRIORITY OVERRIDE - SIGNIFICANT WEATHER EVENTS
         *
         * Thunderstorms, heavy precipitation, and other significant weather
         * events reported by ANY source take precedence over normal hierarchy.
         *
         * This ensures severe weather is immediately visible even if it's only
         * detected by forecast models (which can see radar/satellite data).
         */

        var (observed, shortTerm, hourly) = codes;

        /*
         * HIGHEST-WEIGHTED SOURCE SELECTION
         *
         * Each source's weight is scaled by a severity multiplier and the highest
         * result wins. Ties favor the earlier source (observation, short-term, hourly).
         *
         * Weather severity affects weight through a graduated multiplier:
         * - Thunderstorms (highest priority): 3.0x
         * - Heavy snow/hail: 2.5x
         * - Heavy rain, severe duststorm: 2.0x
         * - Moderate precipitation, slight snow showers, duststorm: 1.5x
         * - Light precipitation, fog, snow grains: 1.2x
         * - Clouds/clear: 1.0x (no boost)
         *
         * This ensures safety-critical conditions take precedence while respecting
         * the relative severity of different weather phenomena.
         */

        var bestWeight = 0.0;
        WmoCode? selectedCode = null;

        // Evaluate observed data
        if (observed.HasValue)
        {
            Consider(observed.Value, weights.ConditionWeight * GetWeatherSeverityMultiplier(observed.Value),
                ref bestWeight, ref selectedCode);
        }

        // Evaluate short-term forecast data
        if (shortTerm.HasValue)
        {
            Consider(shortTerm.Value, weights.ShortTermWeight * GetWeatherSeverityMultiplier(shortTerm.Value),
                ref bestWeight, ref selectedCode);
        }

        // Evaluate hourly forecast data, applying a severity multiplier and capping uncorroborated severe codes
        if (hourly.HasValue)
        {
            // Severe hourly codes only receive the full boost when another source corroborates them.
            var multiplier = GetWeatherSeverityMultiplier(hourly.Value);
            if (multiplier > UncorroboratedHourlySeverityCap && !IsCorroborated(hourly.Value, observed, shortTerm))
            {
                multiplier = UncorroboratedHourlySeverityCap;
            }

            // Consider the hourly forecast data with the adjusted multiplier
            Consider(hourly.Value, weights.HourlyWeight * multiplier, ref bestWeight, ref selectedCode);
        }

        // Return the highest-weighted code, or clear sky if none available
        return selectedCode ?? WmoCode.ClearSky;
    }

    /// <summary>
    /// Records the candidate when its weight strictly exceeds the best weight so far.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Consider(WmoCode code, double weight, ref double bestWeight, ref WmoCode? selectedCode)
    {
        if (weight <= bestWeight) return;
        bestWeight = weight;
        selectedCode = code;
    }

    /// <summary>
    /// Determines whether the observation or short-term code belongs to the same condition family as the candidate code.
    /// </summary>
    /// <param name="code">The candidate code.</param>
    /// <param name="observedCode">The observed code.</param>
    /// <param name="shortTermCode">The short term code.</param>
    /// <returns>
    ///   <c>true</c> if another source supports the candidate's condition family; otherwise, <c>false</c>.
    /// </returns>
    private static bool IsCorroborated(WmoCode code, WmoCode? observedCode, WmoCode? shortTermCode)
    {
        var family = GetConditionFamily(code);
        return family != WmoFamily.Unknown && (SupportsFamily(observedCode, family) || SupportsFamily(shortTermCode, family));
    }

    /// <summary>
    /// Returns a weight multiplier based on weather severity.
    /// Higher severity weather conditions receive higher multipliers to ensure they
    /// take precedence even when coming from lower-weighted sources.
    /// </summary>
    /// <param name="weatherCode">WMO 4677 weather code</param>
    /// <returns>
    /// Multiplier value (1.0 = no boost, higher = more severe)
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double GetWeatherSeverityMultiplier(WmoCode weatherCode)
    {
        // Patterns are evaluated top to bottom, so earlier ranges win where ranges overlap
        // (for example, code 51 resolves to the "drizzle" tier below, not the "light drizzle" tier).
        return weatherCode switch
        {
            // CRITICAL: Thunderstorms (highest priority for safety)
            >= WmoCode.Thunderstorm and <= WmoCode.ThunderstormWithHeavyHail => 3.0,  // Thunderstorms with heavy precipitation
            >= WmoCode.SlightRainAfterThunderstorm and <= WmoCode.ModerateOrHeavySnowAfterThunderstorm => 3.0,  // Rain with lightning
            >= WmoCode.ThunderstormNoPrecipitation and <= WmoCode.FunnelClouds => 3.0,  // Thunderstorm variants

            // SEVERE: Heavy winter weather and hail
            >= WmoCode.SlightSnowPelletShowers and <= WmoCode.ModerateOrHeavyHailShowers => 2.5,  // Hail, ice pellets, snow pellets
            >= WmoCode.ContinuousModerateSnow and <= WmoCode.ContinuousHeavySnow => 2.5,  // Moderate to heavy snow
            WmoCode.ModerateOrHeavySnowShowers => 2.5,  // Moderate or heavy snow showers

            // HIGH: Heavy rain, freezing precipitation and severe duststorms
            >= WmoCode.ContinuousModerateRain and <= WmoCode.ModerateOrHeavyFreezingRain => 2.0,  // Moderate to heavy rain (includes freezing rain)
            >= WmoCode.ModerateOrHeavyRainShowers and <= WmoCode.ModerateOrHeavyRainAndSnowShowers => 2.0,  // Heavy rain showers
            >= WmoCode.SlightFreezingDrizzle and <= WmoCode.ModerateOrHeavyFreezingDrizzle => 2.0,  // Freezing drizzle
            >= WmoCode.SevereDuststormDecreasing and <= WmoCode.SevereDuststormIncreasing => 2.0,  // Severe duststorm/sandstorm

            // MODERATE: Light-moderate precipitation
            >= WmoCode.ContinuousSlightRain and <= WmoCode.IntermittentModerateRain => 1.5,  // Light to moderate rain
            >= WmoCode.ContinuousSlightSnow and <= WmoCode.IntermittentModerateSnow => 1.5,  // Light to moderate snow
            >= WmoCode.ContinuousSlightDrizzle and <= WmoCode.ContinuousHeavyDrizzle => 1.5,  // Drizzle
            WmoCode.SlightRainShowers => 1.5,
            WmoCode.SlightSnowShowers => 1.5,  // Matches slight continuous snow
            >= WmoCode.SlightOrModerateDuststormDecreasing and <= WmoCode.SlightOrModerateDuststormIncreasing => 1.5,  // Duststorm/sandstorm

            // LIGHT: Light precipitation and fog
            >= WmoCode.IntermittentSlightDrizzle and <= WmoCode.ContinuousSlightDrizzle => 1.2,  // Light drizzle
            >= WmoCode.FogSteadySkyInvisible and <= WmoCode.DepositingRimeFogSkyInvisible => 1.2,  // Fog
            >= WmoCode.RecentDrizzleOrSnowGrains and <= WmoCode.RecentThunderstorm => 1.2,  // Precipitation in vicinity
            WmoCode.IntermittentSlightSnow => 1.2,
            WmoCode.SnowGrains => 1.2,  // METAR SG/GS and small hail

            // BENIGN: Clouds, clear, haze
            _ => 1.0  // No boost for clear, cloudy, etc.
        };
    }

    #endregion

    #region Observation Mapping

    /// <summary>
    /// Maps a direct weather observation to the corresponding WMO 4677 weather code.
    /// </summary>
    /// <param name="observation">The observation.</param>
    /// <param name="source">The observation field the code was derived from.</param>
    /// <returns>The WMO code, or <c>null</c> when none can be derived.</returns>
    private static WmoCode? GetObservationWeatherCode(WeatherObservation? observation, out ObservedCodeSource source)
    {
        source = ObservedCodeSource.None;
        if (observation is null) return null;

        // A decoded thunderstorm code is the most specific (it distinguishes hail).
        if (observation.WeatherCode is >= (int)WmoCode.Thunderstorm and <= (int)WmoCode.ThunderstormWithHeavyHail)
        {
            source = ObservedCodeSource.WeatherCode;
            return (WmoCode)observation.WeatherCode.Value;
        }

        // Thunderstorms are parsed from the condition text by the observation model.
        if (observation.HasThunderstorms && MapThunderstormToWmoCode(observation.ThunderStormCondition) is { } thunderstormCode)
        {
            source = ObservedCodeSource.Conditions;
            return thunderstormCode;
        }

        // Present weather decoded by the observation service. A sky-state code (0-3) is only set by stations
        // that report present weather, so it reliably means no precipitation, fog or thunderstorm is occurring.
        // Unrecognized codes fall through to the text and visibility checks.
        if (observation.WeatherCode is { } decoded && IsValidWmoWeatherCode((WmoCode)decoded))
        {
            source = ObservedCodeSource.WeatherCode;
            return (WmoCode)decoded;
        }

        // Textual observation.
        if (MapObservedConditionsToWmo(observation.Conditions) is { } code)
        {
            source = ObservedCodeSource.Conditions;
            return code;
        }

        // Visibility fallback for fog. Cloud cover alone is not used: a station without a present-weather
        // sensor cannot confirm that no precipitation is falling.
        if (observation.VisibilityKm.IsUsableNumber() && observation.VisibilityKm!.Value < FogVisibilityThresholdKm &&
            IsHumidEnoughForFog(observation))
        {
            source = ObservedCodeSource.Visibility;
            return WmoCode.FogSteadySkyInvisible;
        }

        // No valid weather code could be derived from the observation.
        return null;
    }

    /// <summary>
    /// Determines whether the observed humidity supports fog. Low visibility in dry air is haze, smoke or dust.
    /// When neither humidity nor a dew point depression is available, fog is assumed.
    /// </summary>
    /// <param name="observation">The observation.</param>
    private static bool IsHumidEnoughForFog(WeatherObservation observation)
    {
        if (observation.RelativeHumidity.IsUsableNumber()) return observation.RelativeHumidity!.Value >= FogMinRelativeHumidity;

        if (observation.TemperatureCelsius.IsUsableNumber() && observation.DewPointCelsius.IsUsableNumber())
        {
            return observation.TemperatureCelsius!.Value - observation.DewPointCelsius!.Value <= FogMaxDewPointDepressionCelsius;
        }

        return true;
    }

    /// <summary>
    /// Maps a textual weather condition to the corresponding WMO 4677 weather code.
    /// </summary>
    /// <param name="conditions">The observed condition text.</param>
    /// <returns>The WMO code, or <c>null</c> when the text is not recognized.</returns>
    /// <remarks>
    /// The mapping follows the conventions of the observation decoders (<c>ObservationWeatherCodes</c>), so a
    /// text-only report resolves to the same code as an equivalent decoded report: no intensity word means
    /// moderate, blowing/drifting snow, shallow/patchy fog, mist and vicinity phenomena produce no code.
    /// Phrases joined by "and" or commas (e.g. "Light Rain and Fog/Mist") are mapped separately and the most
    /// severe wins (ties keep the first). A phrase without intensity wording inherits the previous phrase's
    /// intensity, so "Light Rain and Snow" is not upgraded to moderate snow.
    /// </remarks>
    private static WmoCode? MapObservedConditionsToWmo(string? conditions)
    {
        if (string.IsNullOrWhiteSpace(conditions)) return null;

        WmoCode? best = null;
        var bestSeverity = 0.0;
        var intensity = Intensity.Unspecified;
        var remaining = conditions.AsSpan();

        while (!remaining.IsEmpty)
        {
            var separator = FindPhraseSeparator(remaining, out var separatorLength);
            var phrase = separator < 0 ? remaining : remaining[..separator];
            remaining = separator < 0 ? [] : remaining[(separator + separatorLength)..];

            var phraseIntensity = GetIntensity(phrase);
            if (phraseIntensity != Intensity.Unspecified) intensity = phraseIntensity;

            if (MapConditionPhrase(phrase, intensity) is not { } code) continue;

            var severity = GetWeatherSeverityMultiplier(code);
            if (severity <= bestSeverity) continue;

            best = code;
            bestSeverity = severity;
        }

        return best;
    }

    /// <summary>
    /// Maps a single condition phrase to a WMO code. Checks are order-sensitive: more specific phrases are tested first.
    /// </summary>
    /// <param name="phrase">The phrase.</param>
    /// <param name="intensity">The intensity that applies to the phrase.</param>
    private static WmoCode? MapConditionPhrase(ReadOnlySpan<char> phrase, Intensity intensity)
    {
        var light = intensity == Intensity.Light;

        // Phenomena in the vicinity are not occurring at the station; funnel clouds are not a sky state.
        if (Has(phrase, "vicinity") || Has(phrase, "funnel") || Has(phrase, "tornado") || Has(phrase, "waterspout")) return null;

        if (Has(phrase, "blizzard")) return WmoCode.ContinuousHeavySnow;

        if (Has(phrase, "duststorm") || Has(phrase, "dust storm") || Has(phrase, "sandstorm") || Has(phrase, "sand storm"))
        {
            return intensity == Intensity.Heavy ? WmoCode.SevereDuststormSteady : WmoCode.SlightOrModerateDuststormSteady;
        }

        // Snow grains and snow pellets / small hail (METAR SG/GS).
        if (Has(phrase, "snow grain") || Has(phrase, "snow pellet") || Has(phrase, "small hail")) return WmoCode.SnowGrains;

        if (Has(phrase, "graupel"))
        {
            if (!Has(phrase, "shower")) return WmoCode.SnowGrains;
            return light ? WmoCode.SlightSnowShowers : WmoCode.ModerateOrHeavySnowShowers;
        }

        // Falling snow is checked before freezing precipitation so "freezing snow" resolves to snow.
        if (HasFallingSnow(phrase))
        {
            if (Has(phrase, "shower")) return light ? WmoCode.SlightSnowShowers : WmoCode.ModerateOrHeavySnowShowers;
            return ByIntensity(intensity, WmoCode.ContinuousSlightSnow, WmoCode.ContinuousModerateSnow, WmoCode.ContinuousHeavySnow);
        }

        // Sleet follows the DWD decoder (rain and snow mixed, reported as snow).
        if (Has(phrase, "sleet"))
        {
            return ByIntensity(intensity, WmoCode.ContinuousSlightSnow, WmoCode.ContinuousModerateSnow, WmoCode.ContinuousHeavySnow);
        }

        // Ice pellets follow the METAR decoder (PL is reported as freezing rain).
        if (Has(phrase, "ice pellet")) return light ? WmoCode.SlightFreezingRain : WmoCode.ModerateOrHeavyFreezingRain;

        if (Has(phrase, "freezing"))
        {
            if (Has(phrase, "drizzle")) return light ? WmoCode.SlightFreezingDrizzle : WmoCode.ModerateOrHeavyFreezingDrizzle;
            if (Has(phrase, "rain")) return light ? WmoCode.SlightFreezingRain : WmoCode.ModerateOrHeavyFreezingRain;
            if (Has(phrase, "fog")) return WmoCode.DepositingRimeFogSkyVisible;
        }

        // Hail without thunder follows the METAR decoder (GR is reported as rain showers).
        if (Has(phrase, "hail")) return intensity == Intensity.Heavy ? WmoCode.ViolentRainShowers : WmoCode.ModerateOrHeavyRainShowers;

        if (Has(phrase, "drizzle"))
        {
            return ByIntensity(intensity, WmoCode.ContinuousSlightDrizzle, WmoCode.ContinuousModerateDrizzle, WmoCode.ContinuousHeavyDrizzle);
        }

        if (Has(phrase, "shower"))
        {
            return ByIntensity(intensity, WmoCode.SlightRainShowers, WmoCode.ModerateOrHeavyRainShowers, WmoCode.ViolentRainShowers);
        }

        if (Has(phrase, "rain"))
        {
            return ByIntensity(intensity, WmoCode.ContinuousSlightRain, WmoCode.ContinuousModerateRain, WmoCode.ContinuousHeavyRain);
        }

        // Mist (including NWS "Fog/Mist") and shallow/patchy/partial fog produce no code, matching the decoders;
        // the visibility fallback decides whether it is dense enough to be fog.
        if (Has(phrase, "mist")) return null;
        if (Has(phrase, "fog"))
        {
            return Has(phrase, "shallow") || Has(phrase, "patch") || Has(phrase, "partial") ? null : WmoCode.FogSteadySkyInvisible;
        }

        // Sky conditions, most specific first ("mostly clear" before "clear", "mostly cloudy" before "cloud").
        if (Has(phrase, "few clouds") || Has(phrase, "mostly clear") || Has(phrase, "mostly sunny")) return WmoCode.MainlyClear;
        if (Has(phrase, "partly") || Has(phrase, "mostly cloudy")) return WmoCode.PartlyCloudy;
        if (Has(phrase, "clear") || Has(phrase, "fair") || Has(phrase, "sunny")) return WmoCode.ClearSky;
        if (Has(phrase, "cloud") || Has(phrase, "overcast")) return WmoCode.Overcast;

        return null;
    }

    /// <summary>
    /// Finds the next phrase separator (" and ", a comma or a semicolon).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="length">The separator length.</param>
    /// <returns>The separator index, or -1 when there is none.</returns>
    private static int FindPhraseSeparator(ReadOnlySpan<char> text, out int length)
    {
        const string and = " and ";
        var andIndex = text.IndexOf(and, StringComparison.OrdinalIgnoreCase);
        var punctuationIndex = text.IndexOfAny(',', ';');

        if (punctuationIndex >= 0 && (andIndex < 0 || punctuationIndex < andIndex))
        {
            length = 1;
            return punctuationIndex;
        }

        length = and.Length;
        return andIndex;
    }

    /// <summary>
    /// Determines whether the phrase reports falling snow. Blowing and drifting snow (METAR BLSN/DRSN) is lying snow
    /// lifted by the wind, so it does not count.
    /// </summary>
    /// <param name="phrase">The phrase.</param>
    private static bool HasFallingSnow(ReadOnlySpan<char> phrase)
    {
        var offset = 0;
        while (offset < phrase.Length)
        {
            var index = phrase[offset..].IndexOf("snow", StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;

            index += offset;
            var before = phrase[..index].TrimEnd();
            if (!before.EndsWith("blowing", StringComparison.OrdinalIgnoreCase) &&
                !before.EndsWith("drifting", StringComparison.OrdinalIgnoreCase)) return true;

            offset = index + 4;
        }

        return false;
    }

    /// <summary>
    /// Reads the intensity wording of a phrase. Whole words are matched so "lightning" is not read as "light".
    /// </summary>
    /// <param name="phrase">The phrase.</param>
    private static Intensity GetIntensity(ReadOnlySpan<char> phrase)
    {
        if (HasWord(phrase, "heavy") || HasWord(phrase, "severe") || HasWord(phrase, "violent")) return Intensity.Heavy;
        if (HasWord(phrase, "light") || HasWord(phrase, "slight")) return Intensity.Light;
        return HasWord(phrase, "moderate") ? Intensity.Moderate : Intensity.Unspecified;
    }

    /// <summary>
    /// Case-insensitive substring check.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Has(ReadOnlySpan<char> value, string token) => value.Contains(token, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Case-insensitive whole-word check.
    /// </summary>
    private static bool HasWord(ReadOnlySpan<char> value, string word)
    {
        var offset = 0;
        while (offset < value.Length)
        {
            var index = value[offset..].IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return false;

            index += offset;
            var end = index + word.Length;
            if ((index == 0 || !char.IsLetter(value[index - 1])) && (end == value.Length || !char.IsLetter(value[end]))) return true;

            offset = index + 1;
        }

        return false;
    }

    /// <summary>
    /// Selects a WMO code by intensity. Unspecified intensity is moderate, matching the decoders.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WmoCode ByIntensity(Intensity intensity, WmoCode light, WmoCode moderate, WmoCode heavy) =>
        intensity switch
        {
            Intensity.Light => light,
            Intensity.Heavy => heavy,
            _ => moderate
        };

    /// <summary>
    /// Maps a thunderstorm condition to the corresponding WMO 4677 weather code.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <returns>The WMO code, or <c>null</c> when the condition is not a thunderstorm.</returns>
    private static WmoCode? MapThunderstormToWmoCode(ThunderStormCondition condition)
    {
        /*
         * WmoCode.Thunderstorm = slight/moderate thunderstorm without hail,
         *          with rain and/or snow.
         * WmoCode.ThunderstormWithSlightHail = slight/moderate thunderstorm with hail.
         * WmoCode.HeavyThunderstorm = heavy thunderstorm without hail,
         *          with rain and/or snow.
         * WmoCode.ThunderstormWithHeavyHail = heavy thunderstorm with hail.
         *
         * Hail is mapped to ThunderstormWithSlightHail, matching the METAR decoder (TSGR is 96; only +TSGR is 99).
         * The text gives no reliable intensity for the hail itself.
         */

        return condition switch
        {
            ThunderStormCondition.ThunderstormWithHail => WmoCode.ThunderstormWithSlightHail,
            ThunderStormCondition.ThunderstormWithSnow => WmoCode.Thunderstorm,
            ThunderStormCondition.HeavyThunderstorm => WmoCode.HeavyThunderstorm,

            ThunderStormCondition.Lightning or
            ThunderStormCondition.LightningDistant or
            ThunderStormCondition.LightningFrequent or
            ThunderStormCondition.LightningOccasional or
            ThunderStormCondition.LightThunderstorm or
            ThunderStormCondition.ThunderstormInVicinity or
            ThunderStormCondition.ThunderstormWithRain or
            ThunderStormCondition.ThunderstormWithDrizzle or
            ThunderStormCondition.Thunderstorm => WmoCode.Thunderstorm,
            _ => null
        };
    }

    #endregion

    #region Condition Families

    /// <summary>
    /// Groups WMO weather codes into broad condition families.
    /// Severity differences are intentionally ignored. Showers are merged with their
    /// continuous counterparts (rain showers with rain, snow showers with snow).
    /// </summary>
    /// <param name="weatherCode">The weather code.</param>
    /// <returns>The family, or <see cref="WmoFamily.Unknown"/> for unmapped codes.</returns>
    private static WmoFamily GetConditionFamily(WmoCode weatherCode) =>
        weatherCode switch
        {
            WmoCode.ClearSky => WmoFamily.Clear,
            WmoCode.MainlyClear or WmoCode.PartlyCloudy => WmoFamily.PartlyCloudy,
            WmoCode.Overcast => WmoFamily.Overcast,
            >= WmoCode.SlightOrModerateDuststormDecreasing and <= WmoCode.SevereDuststormIncreasing => WmoFamily.Dust,
            WmoCode.FogSteadySkyInvisible or WmoCode.DepositingRimeFogSkyVisible => WmoFamily.Fog,
            >= WmoCode.ContinuousSlightDrizzle and <= WmoCode.ModerateOrHeavyFreezingDrizzle => WmoFamily.Drizzle,
            >= WmoCode.ContinuousSlightRain and <= WmoCode.ModerateOrHeavyFreezingRain => WmoFamily.Rain,
            >= WmoCode.ContinuousSlightSnow and <= WmoCode.SnowGrains => WmoFamily.Snow,
            >= WmoCode.SlightRainShowers and <= WmoCode.ViolentRainShowers => WmoFamily.Rain,
            >= WmoCode.SlightSnowShowers and <= WmoCode.ModerateOrHeavySnowShowers => WmoFamily.Snow,
            >= WmoCode.Thunderstorm and <= WmoCode.ThunderstormWithHeavyHail => WmoFamily.Thunderstorm,
            _ => WmoFamily.Unknown
        };

    /// <summary>
    /// Determines whether the family is a sky-cover family (clear, partly cloudy, overcast).
    /// </summary>
    /// <param name="family">The family.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsCloudFamily(WmoFamily family) => family is WmoFamily.Clear or WmoFamily.PartlyCloudy or WmoFamily.Overcast;

    /// <summary>
    /// Determines whether the family is a precipitation family (drizzle, rain, snow, thunderstorm).
    /// </summary>
    /// <param name="family">The family.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsPrecipitationFamily(WmoFamily family) => family is >= WmoFamily.Drizzle and <= WmoFamily.Thunderstorm;

    /// <summary>
    /// Determines whether the weather code belongs to the specified condition family.
    /// </summary>
    /// <param name="weatherCode">The weather code.</param>
    /// <param name="family">The family.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool SupportsFamily(WmoCode? weatherCode, WmoFamily family) =>
        weatherCode.HasValue && GetConditionFamily(weatherCode.Value) == family;

    /// <summary>
    /// Determines whether two condition families represent a materially different weather state.
    /// </summary>
    /// <param name="firstFamily">The first family.</param>
    /// <param name="secondFamily">The second family.</param>
    /// <returns><c>true</c> when the families are valid, different, and not both sky-cover families.</returns>
    private static bool AreMateriallyDifferent(WmoFamily firstFamily, WmoFamily secondFamily)
    {
        // Invalid or identical families are never materially different. Rain/rain showers and
        // snow/snow showers already share a family (see GetConditionFamily), so they are covered here.
        if (firstFamily == WmoFamily.Unknown || secondFamily == WmoFamily.Unknown || firstFamily == secondFamily) return false;

        // Clear, partly cloudy, and overcast are different display states but not materially different weather regimes.
        return !(IsCloudFamily(firstFamily) && IsCloudFamily(secondFamily));
    }

    /// <summary>
    /// Determines whether the code is a recognized WMO weather code.
    /// Open-Meteo/WMO codes occupy the standard 0 - 99 range, but not every integer in that range
    /// is meaningful. Only codes represented by the condition-family mapping are accepted.
    /// </summary>
    /// <param name="code">The code.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidWmoWeatherCode(WmoCode code) => GetConditionFamily(code) != WmoFamily.Unknown;

    /// <summary>
    /// Converts a raw WMO code from a forecast point to <see cref="WmoCode"/>.
    /// </summary>
    /// <param name="code">The raw code.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WmoCode? ToWmo(int? code) => (WmoCode?)code;

    #endregion

    #region Developing Condition & Trend

    /// <summary>
    /// Builds the forward-looking code list: the current hourly code first (when it carries weight),
    /// then upcoming short-term points, then upcoming hourly points (each nearest first).
    /// Unrecognized codes are skipped.
    /// </summary>
    /// <param name="buffer">The destination buffer; must hold the current code plus every upcoming point.</param>
    /// <param name="currentHourly">The participating current hourly code.</param>
    /// <param name="upcomingShortTerm">Upcoming 15-minute points.</param>
    /// <param name="upcomingHourly">Upcoming hourly points.</param>
    /// <returns>The filled portion of <paramref name="buffer"/>.</returns>
    private static ReadOnlySpan<WmoCode> CollectLookaheadCodes(Span<WmoCode> buffer, WmoCode? currentHourly,
        IReadOnlyList<ShortTermForecastPoint>? upcomingShortTerm, IReadOnlyList<HourlyForecastPoint>? upcomingHourly)
    {
        var count = 0;

        // The current hourly code is a forward-looking signal when it was not selected as the current condition.
        if (currentHourly is { } hourly && IsValidWmoWeatherCode(hourly)) buffer[count++] = hourly;

        if (upcomingShortTerm is not null)
        {
            // Consider the upcoming short-term forecast data
            for (var i = 0; i < upcomingShortTerm.Count; i++)
            {
                if (ToWmo(upcomingShortTerm[i].WeatherCode) is { } code && IsValidWmoWeatherCode(code)) buffer[count++] = code;
            }
        }

        if (upcomingHourly is not null)
        {
            // Consider the upcoming hourly forecast data
            for (var i = 0; i < upcomingHourly.Count; i++)
            {
                if (ToWmo(upcomingHourly[i].WeatherCode) is { } code && IsValidWmoWeatherCode(code)) buffer[count++] = code;
            }
        }

        return buffer[..count];
    }

    /// <summary>
    /// Finds the most significant upcoming code that is materially different from, or more severe than, the current code.
    /// Ties resolve to the earliest point. Returns null when nothing notable is coming.
    /// </summary>
    /// <param name="currentCode">The current code.</param>
    /// <param name="lookaheadCodes">The forward-looking codes.</param>
    private static WmoCode? ResolveLookaheadCode(WmoCode? currentCode, ReadOnlySpan<WmoCode> lookaheadCodes)
    {
        if (!currentCode.HasValue || lookaheadCodes.IsEmpty) return null;

        var currentFamily = GetConditionFamily(currentCode.Value);
        var currentSeverity = GetWeatherSeverityMultiplier(currentCode.Value);

        WmoCode? best = null;
        var bestSeverity = 0.0;

        foreach (var code in lookaheadCodes)
        {
            var severity = GetWeatherSeverityMultiplier(code);

            // A code is notable if it is a different kind of weather or more severe than now.
            // Only strictly more severe codes replace the best candidate, so the earliest wins ties.
            var notable = severity > currentSeverity || AreMateriallyDifferent(currentFamily, GetConditionFamily(code));
            if (!notable || severity <= bestSeverity) continue;

            best = code;
            bestSeverity = severity;
        }

        return best;
    }

    /// <summary>
    /// Resolves the developing weather condition from the short-term and hourly forecasts.
    /// Used when no notable upcoming condition was found.
    /// </summary>
    /// <param name="shortTermForecast">The short term forecast.</param>
    /// <param name="hourlyForecast">The hourly forecast.</param>
    private static WmoCode? ResolveDevelopingWeatherCode(ShortTermForecastPoint? shortTermForecast, HourlyForecastPoint? hourlyForecast)
    {
        /*
         * The developing condition belongs primarily to the short-term
         * forecast.
         *
         * A true temporal trend requires multiple forecast points.
         * This value therefore represents the condition indicated by
         * the immediate forecast point rather than a calculated trend.
         */

        // Prefer the short-term code; fall back to the hourly forecast.
        return ToWmo(shortTermForecast?.WeatherCode ?? hourlyForecast?.WeatherCode);
    }

    /// <summary>
    /// Derives the trend by comparing the current code with upcoming forecast codes.
    /// Without upcoming data a single point cannot establish a trend, so the result is Stable (or NoData).
    /// </summary>
    /// <param name="shortTermForecast">The short term forecast.</param>
    /// <param name="currentCode">The current code.</param>
    /// <param name="lookaheadCodes">The forward-looking codes.</param>
    private static WeatherTrend ResolveWeatherTrend(ShortTermForecastPoint? shortTermForecast, WmoCode? currentCode,
        ReadOnlySpan<WmoCode> lookaheadCodes)
    {
        if (!currentCode.HasValue || lookaheadCodes.IsEmpty)
        {
            return shortTermForecast is null ? WeatherTrend.NoData : WeatherTrend.Stable;
        }

        var currentFamily = GetConditionFamily(currentCode.Value);
        if (currentFamily == WmoFamily.Unknown) return WeatherTrend.Stable;

        var currentSeverity = GetWeatherSeverityMultiplier(currentCode.Value);
        var currentIsPrecipitating = IsPrecipitationFamily(currentFamily);

        // Summarize the upcoming codes: strongest precipitation severity, and mean sky-cover rank.
        var anyPrecipitation = false;
        var maxSeverity = 0.0;
        var cloudCount = 0;
        var cloudRankSum = 0;

        foreach (var code in lookaheadCodes)
        {
            var family = GetConditionFamily(code);

            if (IsPrecipitationFamily(family))
            {
                anyPrecipitation = true;
                maxSeverity = Math.Max(maxSeverity, GetWeatherSeverityMultiplier(code));
            }
            else if (IsCloudFamily(family))
            {
                // Sky-cover family values double as a cloudiness rank (clear < partly cloudy < overcast).
                cloudCount++;
                cloudRankSum += (int)family;
            }
        }

        // Precipitation is starting or intensifying.
        if (anyPrecipitation && (!currentIsPrecipitating || maxSeverity > currentSeverity)) return WeatherTrend.IncreasingPrecipitation;

        // Precipitation is ending.
        if (currentIsPrecipitating && !anyPrecipitation) return WeatherTrend.Clearing;

        // Sky-cover trend only applies when currently cloud-family, with no precipitation ahead.
        if (!IsCloudFamily(currentFamily) || anyPrecipitation || cloudCount == 0) return WeatherTrend.Stable;

        var meanRank = (double)cloudRankSum / cloudCount;
        var currentRank = (int)currentFamily;
        if (meanRank - currentRank >= CloudTrendThreshold) return WeatherTrend.BecomingCloudier;
        return currentRank - meanRank >= CloudTrendThreshold ? WeatherTrend.Clearing : WeatherTrend.Stable;
    }

    #endregion

    #region Confidence & Quality Scoring

    /// <summary>
    /// Determines whether the sources disagree on the current weather condition.
    /// Only the observation is compared against the forecasts; forecasts are not compared with each other.
    /// </summary>
    /// <param name="codes">The participating source codes.</param>
    private static bool SourcesDisagree(in SourceCodes codes)
    {
        // Without a weighted observation there is nothing to compare against.
        if (codes.Observed is not { } observed) return false;

        // The observed family is the reference point for disagreement.
        var observedFamily = GetConditionFamily(observed);
        if (observedFamily == WmoFamily.Unknown) return false;

        // Disagreement occurs when any forecast source indicates a materially different condition family than the observation.
        return DiffersFromObserved(codes.ShortTerm, observedFamily) || DiffersFromObserved(codes.Hourly, observedFamily);
    }

    /// <summary>
    /// Determines whether a participating forecast code is materially different from the observed family.
    /// </summary>
    /// <param name="forecastCode">The forecast code.</param>
    /// <param name="observedFamily">The observed family.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool DiffersFromObserved(WmoCode? forecastCode, WmoFamily observedFamily) =>
        forecastCode.HasValue && AreMateriallyDifferent(observedFamily, GetConditionFamily(forecastCode.Value));

    /// <summary>
    /// Calculates the confidence level for the current weather condition based on source agreement and weights.
    /// </summary>
    /// <param name="currentCode">The current code.</param>
    /// <param name="codes">The participating source codes.</param>
    /// <param name="weights">The effective source weights.</param>
    /// <param name="sourcesDisagree">if set to <c>true</c> [sources disagree].</param>
    private static double CalculateCurrentConfidence(WmoCode? currentCode, in SourceCodes codes, in SourceWeights weights,
        bool sourcesDisagree)
    {
        if (!currentCode.HasValue) return 0.0;

        // Determine the condition family of the current code. If it's invalid, return zero confidence.
        var currentFamily = GetConditionFamily(currentCode.Value);
        if (currentFamily == WmoFamily.Unknown) return 0.0;

        /*
         * Confidence starts from the strongest source weight that supports
         * the selected condition, then increases when multiple sources
         * agree (corroboration bonus).
         */

        var confidence = 0.0;
        var agreeingSources = 0;

        // Count each weighted source that supports the current family and raise the confidence floor to its weight.
        AddSupport(codes.Observed, weights.ConditionWeight, currentFamily, ref confidence, ref agreeingSources);
        AddSupport(codes.ShortTerm, weights.ShortTermWeight, currentFamily, ref confidence, ref agreeingSources);
        AddSupport(codes.Hourly, weights.HourlyWeight, currentFamily, ref confidence, ref agreeingSources);

        // Corroboration.
        if (agreeingSources >= 2) confidence += TwoSourceAgreementBonus;
        if (agreeingSources >= 3) confidence += ThreeSourceAgreementBonus;

        // Material disagreement reduces confidence but does not change source precedence.
        if (sourcesDisagree) confidence *= DisagreementPenalty;

        // Confidence is clamped to the 0.0 - 1.0 range.
        return Math.Clamp(confidence, 0.0, 1.0);
    }

    /// <summary>
    /// Counts a participating source that supports the family and raises the confidence floor to its weight.
    /// Weights are already normalized to 0.0 - 1.0 by <see cref="CalculateSourceWeights"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSupport(WmoCode? code, double weight, WmoFamily family, ref double confidence, ref int agreeingSources)
    {
        if (!SupportsFamily(code, family)) return;

        // Raise the confidence floor to the source's weight, then count it as an agreeing source.
        confidence = Math.Max(confidence, weight);
        agreeingSources++;
    }

    /// <summary>
    /// Calculates the confidence level for the developing weather condition based on the short-term forecast and its developing code.
    /// </summary>
    /// <param name="shortTermForecast">The short term forecast.</param>
    /// <param name="developingCode">The developing code.</param>
    private static double CalculateDevelopingConfidence(ShortTermForecastPoint? shortTermForecast, WmoCode? developingCode)
    {
        if (shortTermForecast is null || !developingCode.HasValue) return 0.0;

        // Forecast precipitation amount is the strongest evidence that something is developing.
        if (shortTermForecast.PrecipitationMm.IsUsableNumber())
        {
            var precipitation = Math.Max(0.0, shortTermForecast.PrecipitationMm!.Value);

            switch (precipitation)
            {
                case >= 2.0:
                    return 0.90;
                case >= 1.0:
                    return 0.80;
                case > 0:
                    return 0.65;
            }
        }

        /*
         * A model-provided weather code is stronger evidence than
         * cloud-cover-only inference.
         */

        if (ToWmo(shortTermForecast.WeatherCode) is { } code && IsValidWmoWeatherCode(code)) return 0.70;

        // Cloud-cover-only inference is deliberately weaker.
        return shortTermForecast.CloudCoverPercent.IsUsableNumber() ? 0.50 : 0.0;
    }

    /// <summary>
    /// Calculates the quality score (0-100).
    /// </summary>
    /// <param name="codes">The participating source codes.</param>
    /// <param name="weights">The effective source weights.</param>
    /// <param name="sourcesDisagree">if set to <c>true</c> [sources disagree].</param>
    private static double CalculateQualityScore(in SourceCodes codes, in SourceWeights weights, bool sourcesDisagree)
    {
        /*
         * Quality represents evidence availability and reliability.
         * It is intentionally different from CurrentConfidence.
         */

        var score = 0.0;

        // Only count an observation as condition evidence when it actually contains a usable condition.
        if (codes.Observed.HasValue) score += ObservationQualityPoints * weights.ConditionWeight;

        // Only count a short-term forecast as condition evidence when it actually contains a condition.
        if (codes.ShortTerm.HasValue) score += ShortTermQualityPoints * weights.ShortTermWeight;

        // Only count an hourly forecast as condition evidence when it actually contains a recognized condition.
        if (codes.Hourly is { } hourly && IsValidWmoWeatherCode(hourly)) score += HourlyQualityPoints * weights.HourlyWeight;

        // Material disagreement reduces quality score but does not change source precedence.
        if (sourcesDisagree) score *= DisagreementPenalty;

        // Quality score is clamped to the 0.0 - 100.0 range.
        return Math.Clamp(score, 0.0, 100.0);
    }

    #endregion

    #region Source Weights

    /// <summary>
    /// Calculates effective source weights after applying observation decay.
    /// **Exponential Decay Model**:
    /// The resolver uses exponential decay for both age and distance:
    /// weight_effective = weight_base × exp(-age × decay_age) × exp(-distance × decay_distance)
    /// Exponential decay is used instead of linear decay because:
    /// 1. It better models information degradation in physical systems
    /// 2. Recent data degrades slowly, old data degrades quickly
    /// 3. Avoids sharp cutoffs that would occur with linear decay
    /// **Decay Parameters**:
    /// Default age decay of 0.02 gives:
    /// - 10 min old: 82% weight
    /// - 30 min old: 55% weight
    /// - 60 min old: 30% weight (then discarded)
    /// Default distance decay of 0.04 gives:
    /// - 10 km away: 67% weight
    /// - 20 km away: 45% weight
    /// - 50 km away: 14% weight (then discarded)
    /// Presets (Conservative, Progressive, Strict, Lenient) adjust these
    /// decay rates for different operational scenarios.
    /// **Supplemental stations**:
    /// Fields the observation service filled in from nearby stations (see
    /// <see cref="WeatherObservation.SupplementalSources"/>) are weighted by the contributing
    /// station's own age and distance, so a stale or distant donor is discarded on its own merits.
    /// A donated sky-state code derived from the cloud cover is limited to the weight of the station that
    /// measured the cloud cover.
    /// </summary>
    /// <param name="observation">The observation.</param>
    /// <param name="codeSource">The observation field the observed code was derived from.</param>
    /// <param name="now">The reference time.</param>
    /// <returns>The effective weights for observation, short-term, and hourly sources.</returns>
    private SourceWeights CalculateSourceWeights(WeatherObservation? observation, ObservedCodeSource codeSource, DateTimeOffset now)
    {
        // Forecast weights are not decayed.
        var shortTermWeight = NormalizeWeight(_config.ShortTermForecastWeight);
        var hourlyWeight = NormalizeWeight(_config.HourlyForecastWeight);

        // If there is no observation, only the forecast weights are used.
        if (observation is null) return new SourceWeights(0.0, shortTermWeight, hourlyWeight, 0.0, 0.0, 0.0, 0.0, 0.0);

        var observationWeight = CalculateStationWeight(observation.Timestamp, observation.DistanceKm, now);
        var weatherCodeWeight = observationWeight;
        var weatherCodeSupplemented = false;
        var conditionsWeight = observationWeight;
        var windWeight = observationWeight;
        var pressureWeight = observationWeight;
        var visibilityWeight = observationWeight;
        var cloudCoverWeight = observationWeight;

        // Each field is filled by at most one station, so the contributing station's weight replaces the primary's.
        var contributions = observation.SupplementalSources;
        for (var i = 0; i < contributions.Count; i++)
        {
            var contribution = contributions[i];
            var weight = CalculateStationWeight(contribution.Timestamp, contribution.DistanceKm, now);
            var fields = contribution.Fields;

            for (var j = 0; j < fields.Count; j++)
            {
                switch (fields[j])
                {
                    case nameof(WeatherObservation.WeatherCode):
                        weatherCodeWeight = weight;
                        weatherCodeSupplemented = true;
                        break;
                    case nameof(WeatherObservation.Conditions): conditionsWeight = weight; break;
                    case nameof(WeatherObservation.WindSpeedKmh): windWeight = weight; break;
                    case nameof(WeatherObservation.PressureHpa): pressureWeight = weight; break;
                    case nameof(WeatherObservation.VisibilityKm): visibilityWeight = weight; break;
                    case nameof(WeatherObservation.CloudCoverPercent): cloudCoverWeight = weight; break;
                }
            }
        }

        // When a donor reports only a sky state, the observation service derives the sky code from the cloud cover
        // (ObservationSelector.FillPresentWeather): the donor only confirms that no weather is occurring. The code
        // is then no more reliable than the station that measured that cloud cover.
        if (weatherCodeSupplemented && ObservationWeatherCodes.IsSkyCode(observation.WeatherCode) &&
            observation.CloudCoverPercent.HasValue)
        {
            weatherCodeWeight = Math.Min(weatherCodeWeight, cloudCoverWeight);
        }

        // The observed condition carries the weight of the station whose field produced it.
        var conditionWeight = codeSource switch
        {
            ObservedCodeSource.WeatherCode => weatherCodeWeight,
            ObservedCodeSource.Conditions => conditionsWeight,
            ObservedCodeSource.Visibility => visibilityWeight,
            _ => observationWeight
        };

        return new SourceWeights(observationWeight, shortTermWeight, hourlyWeight, conditionWeight, windWeight, pressureWeight,
            visibilityWeight, cloudCoverWeight);
    }

    /// <summary>
    /// Calculates the decayed weight of a single observing station, or 0.0 when it is too old or too far away.
    /// </summary>
    /// <param name="timestamp">The station's observation time.</param>
    /// <param name="distanceKm">The station's distance from the requested location.</param>
    /// <param name="now">The reference time.</param>
    private double CalculateStationWeight(DateTimeOffset? timestamp, double? distanceKm, DateTimeOffset now)
    {
        // Normalize the observation weight to the valid range of 0.0 to 1.0.
        var observationWeight = NormalizeWeight(_config.ObservationWeight);

        /*
         * Observation age decay.
         *
         * Exponential decay: weight = base × exp(-age × decayRate)
         *
         * Why exponential vs. linear?
         * - Recent data degrades slowly, old data degrades quickly (45 min: ~41% weight)
         * - Models atmospheric information degradation accurately
         */

        if (timestamp.HasValue)
        {
            // Future observations are treated as current rather than allowing them to artificially increase confidence.
            var ageMinutes = Math.Max(0.0, (now - timestamp.Value).TotalMinutes);
            var maxAge = NormalizeNonNegative(_config.MaxObservationAgeMinutes);
            var decay = NormalizeNonNegative(_config.ObservationAgeDecayPerMinute);

            // If the observation is too old, it is discarded. Otherwise, apply exponential decay based on age.
            if (maxAge <= 0.0 || ageMinutes > maxAge) return 0.0;
            if (decay > 0.0) observationWeight *= Math.Exp(-ageMinutes * decay);
        }

        /*
         * Observation distance decay.
         *
         * Exponential decay: weight = current × exp(-distance × decayRate)
         *
         * Spatial decorrelation length in meteorology:
         * - Temperature: 10-50 km typical
         * - Precipitation: 5-20 km typical
         * - Terrain effects can create sharp gradients
         */

        if (distanceKm.HasValue)
        {
            var distance = Math.Max(0.0, distanceKm.Value);
            var maxDistance = NormalizeNonNegative(_config.MaxObservationDistanceKm);
            var decay = NormalizeNonNegative(_config.ObservationDistanceDecayPerKm);

            // If the observation is too far away, it is discarded. Otherwise, apply exponential decay based on distance.
            if (maxDistance <= 0.0 || distance > maxDistance) return 0.0;
            if (decay > 0.0) observationWeight *= Math.Exp(-distance * decay);
        }

        return observationWeight;
    }

    /// <summary>
    /// Normalizes a weight to the valid range of 0.0 to 1.0. NaN and infinity yield 0.0.
    /// </summary>
    /// <param name="weight">The weight.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double NormalizeWeight(double weight) => double.IsFinite(weight) ? Math.Clamp(weight, 0.0, 1.0) : 0.0;

    /// <summary>
    /// Normalizes a value to be non-negative, treating NaN and infinity as zero.
    /// </summary>
    /// <param name="value">The value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double NormalizeNonNegative(double value) => double.IsFinite(value) && value >= 0.0 ? value : 0.0;

    #endregion

    #region Value Resolution

    /// <summary>
    /// Resolves a measurement by source precedence: observation, then short-term forecast, then hourly forecast.
    /// Forecast values fill gaps rather than being blended into an actual observation.
    /// Used for both instantaneous measurements and accumulated precipitation, because
    /// accumulations from different temporal windows must never be averaged.
    /// </summary>
    /// <param name="observationValue">The observation value.</param>
    /// <param name="observationWeight">The effective weight of the station that reported the observation value.</param>
    /// <param name="shortTermValue">The short term value.</param>
    /// <param name="hourlyValue">The hourly value.</param>
    /// <param name="weights">The effective source weights.</param>
    /// <returns>The first usable, weighted value, or <c>null</c> when no source has one.</returns>
    private static double? ResolveByPrecedence(double? observationValue, double observationWeight, double? shortTermValue,
        double? hourlyValue, in SourceWeights weights)
    {
        // Direct observation is the most authoritative source.
        if (observationWeight > 0 && observationValue.IsUsableNumber()) return observationValue;

        // Short-term forecast is the next best source.
        if (weights.ShortTermWeight > 0 && shortTermValue.IsUsableNumber()) return shortTermValue;

        // Hourly forecast is the last resort.
        if (weights.HourlyWeight > 0 && hourlyValue.IsUsableNumber()) return hourlyValue;

        // No usable data is available from any source.
        return null;
    }

    /// <summary>
    /// Resolves wind direction.
    /// Wind direction is circular data and cannot be averaged as a normal scalar. For example, 350° and 10° are approximately
    /// 20° apart, not 340° apart.
    /// A valid observation is preferred; an observed calm has no direction. If no observation exists, forecast sources
    /// are combined using a circular weighted mean.
    /// </summary>
    /// <param name="observedSpeed">The observed wind speed.</param>
    /// <param name="observedDirection">The observed wind direction.</param>
    /// <param name="shortTermValue">The short term value.</param>
    /// <param name="hourlyValue">The hourly value.</param>
    /// <param name="weights">The effective source weights.</param>
    private static double? ResolveWindDirection(double? observedSpeed, double? observedDirection, double? shortTermValue,
        double? hourlyValue, in SourceWeights weights)
    {
        if (weights.WindWeight > 0)
        {
            // Calm is reported with a 0° direction (e.g. METAR 00000KT), which is not a north wind.
            if (observedSpeed.IsUsableNumber() && observedSpeed!.Value <= 0.0) return null;

            // Direct observation is the best representation of current wind direction.
            if (IsUsableDirection(observedDirection)) return NormalizeDirection(observedDirection!.Value);
        }

        // Combine forecast sources as weighted unit vectors (circular mean).
        var sin = 0.0;
        var cos = 0.0;
        var totalWeight = 0.0;

        // Add each forecast source to the running sums.
        AddDirection(ref sin, ref cos, ref totalWeight, shortTermValue, weights.ShortTermWeight);
        AddDirection(ref sin, ref cos, ref totalWeight, hourlyValue, weights.HourlyWeight);

        // If no usable forecast data is available, there is no meaningful wind direction.
        if (totalWeight <= 0) return null;

        // A near-zero resultant vector means the sources cancel out, so no meaningful average exists.
        if (Math.Sqrt((sin * sin) + (cos * cos)) < 1e-9) return null;

        // Convert the resultant vector back to degrees and wrap into 0°-360°.
        return NormalizeDirection(double.RadiansToDegrees(Math.Atan2(sin, cos)));
    }

    /// <summary>
    /// Adds a weighted wind direction vector to the running sine/cosine sums.
    /// </summary>
    /// <param name="sin">The running sine sum.</param>
    /// <param name="cos">The running cosine sum.</param>
    /// <param name="totalWeight">The running total weight.</param>
    /// <param name="direction">The direction in degrees.</param>
    /// <param name="weight">The source weight.</param>
    private static void AddDirection(ref double sin, ref double cos, ref double totalWeight, double? direction, double weight)
    {
        // If the direction is not usable or the weight is non-positive, skip this source.
        if (weight <= 0 || !IsUsableDirection(direction)) return;

        var (sine, cosine) = Math.SinCos(double.DegreesToRadians(NormalizeDirection(direction!.Value)));
        sin += sine * weight;
        cos += cosine * weight;
        totalWeight += weight;
    }

    /// <summary>
    /// Determines whether the value is a usable compass direction (0° to 360° inclusive).
    /// </summary>
    /// <param name="value">The value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsUsableDirection(double? value) => value.IsUsableNumber() && value!.Value >= 0.0 && value.Value <= 360.0;

    /// <summary>
    /// Wraps a direction into the range [0°, 360°).
    /// </summary>
    /// <param name="direction">The direction in degrees.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double NormalizeDirection(double direction)
    {
        direction %= 360.0;
        return direction < 0 ? direction + 360.0 : direction;
    }

    #endregion

    #region Result Building

    /// <summary>
    /// Builds the current condition from the available observation and forecast data.
    /// </summary>
    /// <param name="observation">The observation.</param>
    /// <param name="shortTermForecast">The short term forecast.</param>
    /// <param name="hourlyForecast">The hourly forecast.</param>
    /// <param name="resolution">The resolution.</param>
    /// <param name="weights">The effective source weights.</param>
    /// <param name="now">The reference time.</param>
    private static CurrentCondition BuildCurrentCondition(WeatherObservation? observation, ShortTermForecastPoint? shortTermForecast,
        HourlyForecastPoint? hourlyForecast, ConditionResolutionResult resolution, in SourceWeights weights, DateTimeOffset now)
    {
        return new CurrentCondition
        {
            Timestamp = now,
            DateObject = shortTermForecast?.DateObject ?? hourlyForecast?.DateObject,

            /*
             * Instantaneous physical measurements.
             *
             * Prefer the actual observation and use forecast data only
             * when the observation is unavailable.
             */

            Temperature = ResolveByPrecedence(observation?.TemperatureCelsius, weights.ObservationWeight,
                    shortTermForecast?.TemperatureCelsius, hourlyForecast?.Temperature, weights),

            // The observed apparent temperature is derived from the observed temperature, humidity and wind,
            // so it stays consistent with the observed temperature shown alongside it.
            ApparentTemperature = ResolveByPrecedence(observation?.ApparentTemperatureCelsius, weights.ObservationWeight,
                    shortTermForecast?.ApparentTemperatureCelsius, hourlyForecast?.ApparentTemperature, weights),

            DewPoint = ResolveByPrecedence(observation?.DewPointCelsius, weights.ObservationWeight,
                    shortTermForecast?.DewPointCelsius, hourlyForecast?.DewPoint, weights),

            RelativeHumidity = ResolveByPrecedence(observation?.RelativeHumidity, weights.ObservationWeight,
                    shortTermForecast?.RelativeHumidity, hourlyForecast?.RelativeHumidity, weights),

            // Every observation source reports sea-level pressure (MSL or QNH).
            PressureMsl = ResolveByPrecedence(observation?.PressureHpa, weights.PressureWeight,
                    null, hourlyForecast?.PressureMsl, weights),

            WindSpeed = ResolveByPrecedence(observation?.WindSpeedKmh, weights.WindWeight,
                    shortTermForecast?.WindSpeedKmh, hourlyForecast?.WindSpeed, weights),

            WindDirection = ResolveWindDirection(observation?.WindSpeedKmh, observation?.WindDirectionDegrees,
                    shortTermForecast?.WindDirectionDegrees, hourlyForecast?.WindDirection, weights),

            WindGust = ResolveByPrecedence(observation?.WindGustKmh, weights.WindWeight,
                    shortTermForecast?.WindGustsKmh, hourlyForecast?.WindGust, weights),

            // Short-term visibility is in meters; observation and hourly values are in kilometers.
            Visibility = ResolveByPrecedence(observation?.VisibilityKm, weights.VisibilityWeight,
                    shortTermForecast?.VisibilityMeters / 1000.0, hourlyForecast?.Visibility, weights),

            /*
             * Cloud cover.
             *
             * WeatherObservation.CloudCoverPercent is the observed total cover;
             * WeatherObservation.CloudCover is only a textual description.
             */

            CloudCover = ResolveByPrecedence(observation?.CloudCoverPercent, weights.CloudCoverWeight,
                    shortTermForecast?.CloudCoverPercent, hourlyForecast?.CloudCover, weights),
            CloudCoverDescription = observation?.CloudCover,
            Conditions = observation?.Conditions,

            /*
             * This property specifically represents precipitation
             * accumulated during the last hour.
             *
             * Forecast accumulations are not interchangeable with
             * that observation window.
             */

            PrecipitationLastHour = weights.ObservationWeight > 0 && observation?.PrecipitationLastHourMm.IsUsableNumber() == true
                ? observation.PrecipitationLastHourMm
                : null,

            /*
             * Probability is model output and is not blended.
             */

            PrecipitationProbability = hourlyForecast?.PrecipitationProbability,

            /*
             * These values retain their source's forecast semantics.
             */

            Rain = ResolveByPrecedence(null, 0.0, shortTermForecast?.RainMm, hourlyForecast?.Rain, weights),
            Showers = ResolveByPrecedence(null, 0.0, shortTermForecast?.ShowersMm, hourlyForecast?.Showers, weights),
            Snowfall = ResolveByPrecedence(null, 0.0, shortTermForecast?.SnowfallCm, hourlyForecast?.Snowfall, weights),
            SnowDepth = ResolveByPrecedence(null, 0.0, null, hourlyForecast?.SnowDepth, weights),
            UVIndex = hourlyForecast?.UVIndex,

            /*
             * Thunderstorms come exclusively from the observation service.
             */

            HasThunderstorms = observation?.HasThunderstorms ?? false,
            ThunderStormCondition = observation?.ThunderStormCondition ?? ThunderStormCondition.None,

            // Resolution results
            WeatherCode = resolution.CurrentWeatherCode,
            DevelopingWeatherCode = resolution.DevelopingWeatherCode,
            CurrentConfidence = resolution.CurrentConfidence,
            DevelopingConfidence = resolution.DevelopingConfidence,
            WeatherTrend = resolution.Trend,
            SourcesDisagree = resolution.SourcesDisagree,
            QualityScore = resolution.QualityScore,
            SourceInfo = BuildSourceInfo(observation, shortTermForecast, hourlyForecast, now),

            // Day / Night
            IsDayTime = shortTermForecast?.IsDayTime ?? true,
        };
    }

    /// <summary>
    /// Builds the source information (availability, timestamps, station details) for the current condition.
    /// </summary>
    /// <param name="observation">The observation.</param>
    /// <param name="shortTermForecast">The short term forecast.</param>
    /// <param name="hourlyForecast">The hourly forecast.</param>
    /// <param name="now">The reference time.</param>
    private static ConditionSourceInfo BuildSourceInfo(WeatherObservation? observation, ShortTermForecastPoint? shortTermForecast,
        HourlyForecastPoint? hourlyForecast, DateTimeOffset now)
    {
        var info = new ConditionSourceInfo
        {
            HasObservation = observation is not null,
            HasShortTermForecast = shortTermForecast is not null,
            HasHourlyForecast = hourlyForecast is not null,
            ShortTermForecastTimestamp = shortTermForecast?.DateObject,
            HourlyForecastTimestamp = hourlyForecast?.DateObject
        };

        if (observation is null) return info;

        // Populate observation details
        info.ObservationTimestamp = observation.Timestamp;
        info.ObservationDistanceKm = observation.DistanceKm;
        info.StationId = observation.StationId;
        info.StationName = observation.StationName;

        // Calculate the age of the observation in minutes, ensuring it is non-negative.
        if (observation.Timestamp.HasValue)
        {
            info.ObservationAgeMinutes = Math.Max(0.0, (now - observation.Timestamp.Value).TotalMinutes);
        }

        // Return the populated source information
        return info;
    }

    #endregion

    #region Internal Types

    /// <summary>
    /// Effective runtime weights for the three evidence sources.
    ///
    /// This is deliberately private to the resolver. These weights
    /// are implementation details and are not part of the public
    /// weather-condition model.
    /// </summary>
    /// <param name="ObservationWeight">Weight of the primary observing station after decay.</param>
    /// <param name="ShortTermWeight">Weight for short-term forecast source.</param>
    /// <param name="HourlyWeight">Weight for hourly forecast source.</param>
    /// <param name="ConditionWeight">Weight of the station that reported the observed condition.</param>
    /// <param name="WindWeight">Weight of the station that reported the observed wind.</param>
    /// <param name="PressureWeight">Weight of the station that reported the observed pressure.</param>
    /// <param name="VisibilityWeight">Weight of the station that reported the observed visibility.</param>
    /// <param name="CloudCoverWeight">Weight of the station that reported the observed cloud cover.</param>
    private readonly record struct SourceWeights(double ObservationWeight, double ShortTermWeight, double HourlyWeight,
        double ConditionWeight, double WindWeight, double PressureWeight, double VisibilityWeight, double CloudCoverWeight);

    /// <summary>
    /// Codes of the sources that participate in condition resolution. A code is <c>null</c> when its
    /// source has no code or a non-positive effective weight.
    /// </summary>
    /// <param name="Observed">The observed code.</param>
    /// <param name="ShortTerm">The short-term forecast code.</param>
    /// <param name="Hourly">The hourly forecast code.</param>
    private readonly record struct SourceCodes(WmoCode? Observed, WmoCode? ShortTerm, WmoCode? Hourly);

    /// <summary>
    /// The observation field an observed condition code was derived from.
    /// </summary>
    private enum ObservedCodeSource : byte
    {
        None,
        WeatherCode,
        Conditions,
        Visibility
    }

    /// <summary>
    /// Intensity wording found in a condition phrase.
    /// </summary>
    private enum Intensity : byte
    {
        Unspecified,
        Light,
        Moderate,
        Heavy
    }

    #endregion
}
