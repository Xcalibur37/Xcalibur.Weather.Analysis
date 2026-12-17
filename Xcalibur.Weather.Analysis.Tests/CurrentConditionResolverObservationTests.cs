using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.Observations;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using static Xcalibur.Weather.Analysis.Tests.TestData;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for how <see cref="CurrentConditionResolver"/> derives a WMO code from an observation:
/// decoded thunderstorm codes, thunderstorm flags, decoded present weather, condition text, and the
/// low-visibility fog fallback (in that order of precedence).
/// </summary>
public class CurrentConditionResolverObservationTests
{
    #region Helpers

    /// <summary>
    /// Resolves an observation alongside an overcast short-term forecast. The observation (weight 1.0)
    /// outweighs the forecast (0.6) for any code it provides, so an overcast result means the
    /// observation produced no code.
    /// </summary>
    private static int? ResolveObservedCode(WeatherObservation observation) =>
        Resolver().Resolve(observation, ShortTerm((int)WmoCode.Overcast), null, Now).WeatherCode;

    private static WeatherObservation WithConditions(string? conditions)
    {
        var observation = Observation();
        observation.Conditions = conditions;
        return observation;
    }

    #endregion

    #region Thunderstorms

    [Fact]
    public void Resolve_DecodedThunderstormCode_TakesPrecedenceOverThunderstormText()
    {
        var observation = WithConditions("Thunderstorm with Hail");
        observation.WeatherCode = (int)WmoCode.ThunderstormWithSlightHail;

        var code = ResolveObservedCode(observation);

        observation.ThunderStormCondition.Should().Be(ThunderStormCondition.ThunderstormWithHail);
        code.Should().Be((int)WmoCode.ThunderstormWithSlightHail);
    }

    [Fact]
    public void Resolve_ThunderstormText_TakesPrecedenceOverDecodedNonThunderstormCode()
    {
        var observation = WithConditions("TSRA");
        observation.WeatherCode = (int)WmoCode.ContinuousSlightRain;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.Thunderstorm);
    }

    [Theory]
    [InlineData(ThunderStormCondition.ThunderstormWithHail, WmoCode.ThunderstormWithSlightHail)]
    [InlineData(ThunderStormCondition.HeavyThunderstorm, WmoCode.HeavyThunderstorm)]
    [InlineData(ThunderStormCondition.ThunderstormWithSnow, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.Thunderstorm, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.ThunderstormWithRain, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.ThunderstormWithDrizzle, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.LightThunderstorm, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.ThunderstormInVicinity, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.Lightning, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.LightningDistant, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.LightningFrequent, WmoCode.Thunderstorm)]
    [InlineData(ThunderStormCondition.LightningOccasional, WmoCode.Thunderstorm)]
    public void Resolve_ThunderstormCondition_MapsToWmoCode(ThunderStormCondition condition, WmoCode expected)
    {
        var observation = Observation();
        observation.HasThunderstorms = true;
        observation.ThunderStormCondition = condition;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)expected);
    }

    [Fact]
    public void Resolve_ThunderstormFlagWithoutCondition_FallsBackToDecodedCode()
    {
        var observation = Observation((int)WmoCode.ContinuousSlightRain);
        observation.HasThunderstorms = true;
        observation.ThunderStormCondition = ThunderStormCondition.None;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.ContinuousSlightRain);
    }

    [Theory]
    [InlineData("TSRA", WmoCode.Thunderstorm)]
    [InlineData("+TS", WmoCode.HeavyThunderstorm)]
    [InlineData("TSGR", WmoCode.ThunderstormWithSlightHail)]
    [InlineData("VCTS", WmoCode.Thunderstorm)]
    [InlineData("Thunderstorms and Rain", WmoCode.Thunderstorm)]
    [InlineData("Heavy Thunderstorm", WmoCode.HeavyThunderstorm)]
    [InlineData("Thunderstorm with Hail", WmoCode.ThunderstormWithSlightHail)]
    [InlineData("LTG DSNT", WmoCode.Thunderstorm)]
    public void Resolve_ThunderstormConditionText_MapsToThunderstormCode(string conditions, WmoCode expected)
    {
        var code = ResolveObservedCode(WithConditions(conditions));

        code.Should().Be((int)expected);
    }

    #endregion

    #region Decoded Present Weather

    [Theory]
    [InlineData(WmoCode.ClearSky)]
    [InlineData(WmoCode.Overcast)]
    [InlineData(WmoCode.FogSteadySkyInvisible)]
    [InlineData(WmoCode.ContinuousModerateDrizzle)]
    [InlineData(WmoCode.ContinuousHeavyRain)]
    [InlineData(WmoCode.ContinuousSlightSnow)]
    [InlineData(WmoCode.ModerateOrHeavyRainShowers)]
    [InlineData(WmoCode.HeavyThunderstorm)]
    public void Resolve_DecodedPresentWeather_IsUsed(WmoCode decoded)
    {
        var code = ResolveObservedCode(Observation((int)decoded));

        code.Should().Be((int)decoded);
    }

    [Fact]
    public void Resolve_DecodedSkyStateCode_TakesPrecedenceOverConditionText()
    {
        var observation = WithConditions("Rain");
        observation.WeatherCode = (int)WmoCode.ClearSky;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.ClearSky, "a sky-state code is only set by stations that report present weather");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100)]
    [InlineData(255)]
    [InlineData((int)WmoCode.Mist)]
    public void Resolve_UnrecognizedDecodedCode_FallsBackToConditionText(int decoded)
    {
        var observation = WithConditions("Rain");
        observation.WeatherCode = decoded;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.ContinuousModerateRain);
    }

    [Fact]
    public void Resolve_UnrecognizedDecodedCodeWithoutText_ProvidesNoObservedCode()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.Mist), ShortTerm((int)WmoCode.Overcast), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.QualityScore.Should().Be(15.0, "an unrecognized observed code is not condition evidence");
    }

    [Theory]
    [InlineData(WmoCode.SlightOrModerateDuststormSteady)]
    [InlineData(WmoCode.SevereDuststormSteady)]
    public void Resolve_DecodedDuststorm_IsUsedAndDisagreesWithSkyForecast(WmoCode decoded)
    {
        var result = Resolver().Resolve(Observation((int)decoded), ShortTerm((int)WmoCode.ClearSky), null, Now);

        result.WeatherCode.Should().Be((int)decoded);
        result.SourcesDisagree.Should().BeTrue("dust is a separate condition family from sky cover");
    }

    #endregion

    #region Condition Text

    [Theory]
    [InlineData("Blizzard", WmoCode.ContinuousHeavySnow)]
    [InlineData("Heavy Snow", WmoCode.ContinuousHeavySnow)]
    [InlineData("Moderate Snow", WmoCode.ContinuousModerateSnow)]
    [InlineData("Light Snow", WmoCode.ContinuousSlightSnow)]
    [InlineData("Snow", WmoCode.ContinuousModerateSnow)]
    [InlineData("Rain and Snow", WmoCode.ContinuousModerateSnow)]
    [InlineData("Light Rain and Snow", WmoCode.ContinuousSlightRain)]
    [InlineData("Freezing Snow", WmoCode.ContinuousModerateSnow)]
    [InlineData("Snow and Blowing Snow", WmoCode.ContinuousModerateSnow)]
    [InlineData("Light Snow Blowing Snow", WmoCode.ContinuousSlightSnow)]
    [InlineData("Snow Showers", WmoCode.ModerateOrHeavySnowShowers)]
    [InlineData("Light Snow Showers", WmoCode.SlightSnowShowers)]
    [InlineData("Snow Grains", WmoCode.SnowGrains)]
    [InlineData("Snow Pellets", WmoCode.SnowGrains)]
    [InlineData("Small Hail", WmoCode.SnowGrains)]
    [InlineData("Graupel", WmoCode.SnowGrains)]
    [InlineData("Graupel showers", WmoCode.ModerateOrHeavySnowShowers)]
    [InlineData("Sleet", WmoCode.ContinuousModerateSnow)]
    [InlineData("Light Sleet", WmoCode.ContinuousSlightSnow)]
    [InlineData("Ice Pellets", WmoCode.ModerateOrHeavyFreezingRain)]
    [InlineData("Light Ice Pellets", WmoCode.SlightFreezingRain)]
    [InlineData("Heavy Freezing Rain", WmoCode.ModerateOrHeavyFreezingRain)]
    [InlineData("Moderate Freezing Rain", WmoCode.ModerateOrHeavyFreezingRain)]
    [InlineData("Freezing Rain", WmoCode.ModerateOrHeavyFreezingRain)]
    [InlineData("Light Freezing Rain", WmoCode.SlightFreezingRain)]
    [InlineData("Freezing Drizzle", WmoCode.ModerateOrHeavyFreezingDrizzle)]
    [InlineData("Light Freezing Drizzle", WmoCode.SlightFreezingDrizzle)]
    [InlineData("Freezing Fog", WmoCode.DepositingRimeFogSkyVisible)]
    [InlineData("Hail", WmoCode.ModerateOrHeavyRainShowers)]
    [InlineData("Heavy Hail", WmoCode.ViolentRainShowers)]
    [InlineData("Heavy Drizzle", WmoCode.ContinuousHeavyDrizzle)]
    [InlineData("Moderate Drizzle", WmoCode.ContinuousModerateDrizzle)]
    [InlineData("Drizzle", WmoCode.ContinuousModerateDrizzle)]
    [InlineData("Light Drizzle", WmoCode.ContinuousSlightDrizzle)]
    [InlineData("Heavy Rain", WmoCode.ContinuousHeavyRain)]
    [InlineData("Moderate Rain", WmoCode.ContinuousModerateRain)]
    [InlineData("Rain", WmoCode.ContinuousModerateRain)]
    [InlineData("Light Rain", WmoCode.ContinuousSlightRain)]
    [InlineData("Light Rain and Fog/Mist", WmoCode.ContinuousSlightRain)]
    [InlineData("Fog/Mist, Light Rain", WmoCode.ContinuousSlightRain)]
    [InlineData("Rain Showers", WmoCode.ModerateOrHeavyRainShowers)]
    [InlineData("Light Rain Showers", WmoCode.SlightRainShowers)]
    [InlineData("Heavy Rain Showers", WmoCode.ViolentRainShowers)]
    [InlineData("Showers", WmoCode.ModerateOrHeavyRainShowers)]
    [InlineData("Duststorm", WmoCode.SlightOrModerateDuststormSteady)]
    [InlineData("Sand Storm", WmoCode.SlightOrModerateDuststormSteady)]
    [InlineData("Severe Duststorm", WmoCode.SevereDuststormSteady)]
    [InlineData("Fog", WmoCode.FogSteadySkyInvisible)]
    [InlineData("A Few Clouds", WmoCode.MainlyClear)]
    [InlineData("Mostly Clear", WmoCode.MainlyClear)]
    [InlineData("Mostly Sunny", WmoCode.MainlyClear)]
    [InlineData("Clear", WmoCode.ClearSky)]
    [InlineData("Fair", WmoCode.ClearSky)]
    [InlineData("Sunny", WmoCode.ClearSky)]
    [InlineData("Partly Cloudy", WmoCode.PartlyCloudy)]
    [InlineData("Partly Sunny", WmoCode.PartlyCloudy)]
    [InlineData("Mostly Cloudy", WmoCode.PartlyCloudy)]
    [InlineData("Cloudy", WmoCode.Overcast)]
    [InlineData("Overcast", WmoCode.Overcast)]
    [InlineData("HEAVY RAIN", WmoCode.ContinuousHeavyRain)]
    public void Resolve_ConditionText_MapsToWmoCode(string conditions, WmoCode expected)
    {
        var result = Resolver().Resolve(WithConditions(conditions), null, null, Now);

        result.WeatherCode.Should().Be((int)expected);
        result.QualityScore.Should().Be(60.0, "a recognized condition counts as observation evidence");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Windy")]
    [InlineData("Mist")]
    [InlineData("Fog/Mist")]
    [InlineData("Haze")]
    [InlineData("Smoke")]
    [InlineData("Blowing Snow")]
    [InlineData("Drifting Snow")]
    [InlineData("Shallow Fog")]
    [InlineData("Patches of Fog")]
    [InlineData("Partial Fog")]
    [InlineData("Showers in Vicinity")]
    [InlineData("Fog in Vicinity")]
    [InlineData("Funnel Cloud")]
    public void Resolve_UnrecognizedConditionText_ProvidesNoObservedCode(string? conditions)
    {
        var result = Resolver().Resolve(WithConditions(conditions), ShortTerm((int)WmoCode.Overcast), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.QualityScore.Should().Be(15.0, "only the short-term forecast (25 x 0.6) counts as evidence");
        result.SourcesDisagree.Should().BeFalse();
    }

    #endregion

    #region Visibility & Cloud Cover

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(0.99)]
    public void Resolve_LowVisibilityWithoutConditionText_InfersFog(double visibilityKm)
    {
        var observation = Observation();
        observation.VisibilityKm = visibilityKm;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.FogSteadySkyInvisible);
    }

    [Theory]
    // Relative humidity is preferred when reported.
    [InlineData(95.0, null, null, true)]
    [InlineData(90.0, null, null, true)]
    [InlineData(89.9, null, null, false)]
    [InlineData(40.0, null, null, false)]
    [InlineData(95.0, 20.0, 5.0, true)]
    [InlineData(60.0, 10.0, 9.5, false)]
    // Otherwise the dew point depression decides.
    [InlineData(null, 10.0, 9.0, true)]
    [InlineData(null, 10.0, 7.5, true)]
    [InlineData(null, 10.0, 7.4, false)]
    [InlineData(null, 25.0, 5.0, false)]
    [InlineData(double.NaN, 10.0, 9.0, true)]
    // Without humidity information fog is still inferred.
    [InlineData(null, 10.0, null, true)]
    [InlineData(null, null, null, true)]
    public void Resolve_LowVisibility_InfersFogOnlyInHumidAir(double? relativeHumidity, double? temperature, double? dewPoint,
        bool expectFog)
    {
        var observation = Observation();
        observation.VisibilityKm = 0.4;
        observation.RelativeHumidity = relativeHumidity;
        observation.TemperatureCelsius = temperature;
        observation.DewPointCelsius = dewPoint;

        var code = ResolveObservedCode(observation);

        code.Should().Be(expectFog ? (int)WmoCode.FogSteadySkyInvisible : (int)WmoCode.Overcast,
            "low visibility in dry air is haze, smoke or dust rather than fog");
    }

    [Fact]
    public void Resolve_MistTextWithLowVisibility_InfersFogFromVisibility()
    {
        var observation = WithConditions("Fog/Mist");
        observation.VisibilityKm = 0.5;
        observation.RelativeHumidity = 98.0;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.FogSteadySkyInvisible);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(10.0)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    public void Resolve_VisibilityAtOrAboveThresholdOrUnusable_DoesNotInferFog(double visibilityKm)
    {
        var observation = Observation();
        observation.VisibilityKm = visibilityKm;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.Overcast);
    }

    [Fact]
    public void Resolve_ConditionText_TakesPrecedenceOverVisibilityFog()
    {
        var observation = WithConditions("Light Snow");
        observation.VisibilityKm = 0.3;

        var code = ResolveObservedCode(observation);

        code.Should().Be((int)WmoCode.ContinuousSlightSnow);
    }

    [Fact]
    public void Resolve_CloudCoverAlone_DoesNotProduceObservedCode()
    {
        var observation = Observation();
        observation.CloudCoverPercent = 100;
        observation.CloudCover = "Overcast";

        var result = Resolver().Resolve(observation, ShortTerm((int)WmoCode.ClearSky), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky, "a station without a present-weather sensor cannot rule out precipitation");
        result.QualityScore.Should().Be(15.0);
    }

    #endregion
}
