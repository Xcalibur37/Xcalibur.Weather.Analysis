using System.ComponentModel;
using System.Reflection;
using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using static Xcalibur.Weather.Analysis.Tests.TestData;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for how <see cref="CurrentConditionResolver"/> selects the current weather code:
/// severity-scaled source weights, tie-breaking, and the cap on uncorroborated hourly codes.
/// </summary>
public class CurrentConditionResolverWeatherCodeTests
{
    #region Code Descriptions

    public static TheoryData<WmoCode> AllWmoCodes => new(Enum.GetValues<WmoCode>());

    [Theory]
    [MemberData(nameof(AllWmoCodes))]
    public void Resolve_AnyWmoForecastCode_ReturnsCodeWithDisplayDescription(WmoCode code)
    {
        var result = Resolver().Resolve(null, ShortTerm((int)code), null, Now);

        result.WeatherCode.Should().Be((int)code);
        var description = typeof(WmoCode).GetField(((WmoCode)result.WeatherCode!.Value).ToString())!
            .GetCustomAttribute<DescriptionAttribute>()?.Description;
        description.Should().NotBeNullOrWhiteSpace("consumers display the resolved code by its description");
    }

    #endregion

    #region Source Availability

    [Fact]
    public void Resolve_NoSources_ReturnsClearSkyWithNoConfidenceOrQuality()
    {
        var result = Resolver().Resolve(null, null, null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.CurrentConfidence.Should().Be(0.0);
        result.QualityScore.Should().Be(0.0);
    }

    [Fact]
    public void Resolve_AllSourceWeightsZero_IgnoresEveryCode()
    {
        var resolver = Resolver(NoDecay(observation: 0, shortTerm: 0, hourly: 0));

        var result = resolver.Resolve(Observation(95), ShortTerm(95), Hourly(95), Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.CurrentConfidence.Should().Be(0.0);
        result.QualityScore.Should().Be(0.0);
    }

    [Fact]
    public void Resolve_ObservationOnly_UsesObservedCode()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ContinuousModerateRain), null, null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousModerateRain);
    }

    [Fact]
    public void Resolve_ZeroWeightShortTerm_IsIgnored()
    {
        var resolver = Resolver(NoDecay(shortTerm: 0));

        var result = resolver.Resolve(null, ShortTerm((int)WmoCode.Thunderstorm), Hourly((int)WmoCode.Overcast), Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    #endregion

    #region Weighted Selection

    [Fact]
    public void Resolve_EqualSeverityAndWeight_PrefersObservation()
    {
        var resolver = Resolver(NoDecay(observation: 1, shortTerm: 1, hourly: 1));

        var result = resolver.Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.Overcast),
            Hourly((int)WmoCode.PartlyCloudy), Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
    }

    [Fact]
    public void Resolve_EqualSeverityAndWeightWithoutObservation_PrefersShortTerm()
    {
        var resolver = Resolver(NoDecay(observation: 1, shortTerm: 1, hourly: 1));

        var result = resolver.Resolve(null, ShortTerm((int)WmoCode.Overcast), Hourly((int)WmoCode.PartlyCloudy), Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    [Fact]
    public void Resolve_FreshObservation_OutweighsLightForecastRain()
    {
        // Observation 1.0 x 1.0 beats short-term 0.6 x 1.5 = 0.9.
        var result = Resolver().Resolve(Observation((int)WmoCode.Overcast), ShortTerm((int)WmoCode.ContinuousSlightRain), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    [Fact]
    public void Resolve_ModerateForecastRain_OverridesBenignObservation()
    {
        // Short-term 0.6 x 2.0 = 1.2 beats observation 1.0 x 1.0.
        var result = Resolver().Resolve(Observation((int)WmoCode.Overcast), ShortTerm((int)WmoCode.ContinuousModerateRain), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousModerateRain);
    }

    [Fact]
    public void Resolve_ForecastThunderstorm_OverridesClearObservation()
    {
        // Short-term 0.6 x 3.0 = 1.8 beats observation 1.0 x 1.0.
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.Thunderstorm),
            Hourly((int)WmoCode.Overcast), Now);

        result.WeatherCode.Should().Be((int)WmoCode.Thunderstorm);
    }

    /// <summary>
    /// Pins each severity tier. An observed overcast code (multiplier 1.0) at weight 0.5 competes with the
    /// short-term code. The short-term code must win at 1% above the break-even weight (0.5 / multiplier)
    /// and lose at 1% below it.
    /// </summary>
    [Theory]
    // Thunderstorm tier (3.0), including thunderstorm-after-rain and squall/funnel codes.
    [InlineData(95, 3.0)]
    [InlineData(99, 3.0)]
    [InlineData(91, 3.0)]
    [InlineData(94, 3.0)]
    [InlineData(17, 3.0)]
    [InlineData(19, 3.0)]
    // Heavy winter weather and hail (2.5).
    [InlineData(87, 2.5)]
    [InlineData(90, 2.5)]
    [InlineData(73, 2.5)]
    [InlineData(75, 2.5)]
    [InlineData(86, 2.5)]
    // Heavy rain, rain showers, freezing precipitation, and severe duststorms (2.0).
    [InlineData(63, 2.0)]
    [InlineData(67, 2.0)]
    [InlineData(81, 2.0)]
    [InlineData(84, 2.0)]
    [InlineData(56, 2.0)]
    [InlineData(57, 2.0)]
    [InlineData(33, 2.0)]
    [InlineData(34, 2.0)]
    [InlineData(35, 2.0)]
    // Light to moderate precipitation, slight snow showers, and duststorms (1.5). Code 51 resolves here, not to the light-drizzle tier.
    [InlineData(61, 1.5)]
    [InlineData(62, 1.5)]
    [InlineData(71, 1.5)]
    [InlineData(72, 1.5)]
    [InlineData(51, 1.5)]
    [InlineData(55, 1.5)]
    [InlineData(80, 1.5)]
    [InlineData(85, 1.5)]
    [InlineData(30, 1.5)]
    [InlineData(31, 1.5)]
    [InlineData(32, 1.5)]
    // Light precipitation, fog, snow grains, and recent weather (1.2).
    [InlineData(50, 1.2)]
    [InlineData(45, 1.2)]
    [InlineData(49, 1.2)]
    [InlineData(20, 1.2)]
    [InlineData(29, 1.2)]
    [InlineData(70, 1.2)]
    [InlineData(77, 1.2)]
    // Benign (1.0).
    [InlineData(0, 1.0)]
    [InlineData(2, 1.0)]
    [InlineData(10, 1.0)]
    [InlineData(36, 1.0)]
    [InlineData(58, 1.0)]
    [InlineData(60, 1.0)]
    [InlineData(68, 1.0)]
    [InlineData(76, 1.0)]
    [InlineData(79, 1.0)]
    public void Resolve_ShortTermCode_WinsOnlyAboveItsSeverityScaledBreakEvenWeight(int code, double multiplier)
    {
        const double observationWeight = 0.5;
        var breakEven = observationWeight / multiplier;
        var observation = Observation((int)WmoCode.Overcast);

        var above = Resolver(NoDecay(observation: observationWeight, shortTerm: breakEven * 1.01, hourly: 0))
            .Resolve(observation, ShortTerm(code), null, Now);
        var below = Resolver(NoDecay(observation: observationWeight, shortTerm: breakEven * 0.99, hourly: 0))
            .Resolve(observation, ShortTerm(code), null, Now);

        above.WeatherCode.Should().Be(code);
        below.WeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    #endregion

    #region Hourly Severity Cap

    [Fact]
    public void Resolve_UncorroboratedSevereHourlyCode_IsCappedBelowShortTerm()
    {
        // Uncapped, hourly 0.3 x 3.0 = 0.9 would beat short-term 0.6. Capped at 1.5x it is 0.45.
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.Overcast), Hourly((int)WmoCode.Thunderstorm), Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    [Fact]
    public void Resolve_SevereHourlyCodeCorroboratedByShortTerm_ReceivesFullSeverity()
    {
        // Short-term rain 0.6 x 1.5 = 0.9; hourly heavy rain is corroborated: 0.6 x 2.0 = 1.2.
        var resolver = Resolver(NoDecay(observation: 0.6, shortTerm: 0.6, hourly: 0.6));

        var result = resolver.Resolve(null, ShortTerm((int)WmoCode.ContinuousSlightRain), Hourly((int)WmoCode.ContinuousHeavyRain), Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousHeavyRain);
    }

    [Fact]
    public void Resolve_SevereHourlyCodeCorroboratedByObservation_ReceivesFullSeverity()
    {
        var resolver = Resolver(NoDecay(observation: 0.6, shortTerm: 0.6, hourly: 0.6));

        var result = resolver.Resolve(Observation((int)WmoCode.ContinuousSlightRain), null, Hourly((int)WmoCode.ContinuousHeavyRain), Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousHeavyRain);
    }

    [Fact]
    public void Resolve_SevereHourlyCodeFromDifferentFamily_IsNotCorroborated()
    {
        // Short-term snow 0.6 x 1.5 = 0.9 ties the capped hourly rain 0.6 x 1.5 = 0.9; ties favor the short-term.
        var resolver = Resolver(NoDecay(observation: 0.6, shortTerm: 0.6, hourly: 0.6));

        var result = resolver.Resolve(null, ShortTerm((int)WmoCode.ContinuousSlightSnow), Hourly((int)WmoCode.ContinuousHeavyRain), Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousSlightSnow);
    }

    [Fact]
    public void Resolve_DiscardedObservation_DoesNotCorroborateHourlyCode()
    {
        var resolver = Resolver(NoDecay(observation: 0.6, shortTerm: 0.6, hourly: 0.6));
        var staleRain = Observation((int)WmoCode.ContinuousSlightRain, ageMinutes: 61);

        var result = resolver.Resolve(staleRain, ShortTerm((int)WmoCode.ContinuousSlightSnow), Hourly((int)WmoCode.ContinuousHeavyRain), Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousSlightSnow);
    }

    #endregion
}
