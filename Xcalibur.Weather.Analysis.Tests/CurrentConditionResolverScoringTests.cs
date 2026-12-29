using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using static Xcalibur.Weather.Analysis.Tests.TestData;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for source disagreement, current and developing confidence, and the quality score
/// produced by <see cref="CurrentConditionResolver"/>. Unless stated otherwise, the effective weights
/// are 1.0 (observation), 0.6 (short-term) and 0.3 (hourly).
/// </summary>
public class CurrentConditionResolverScoringTests
{
    private const double Tolerance = 1e-9;

    private static int? Code(WmoCode? code) => (int?)code;

    #region Source Disagreement

    [Theory]
    [InlineData(WmoCode.ClearSky, WmoCode.ContinuousSlightRain, null)]
    [InlineData(WmoCode.ClearSky, null, WmoCode.ContinuousSlightRain)]
    [InlineData(WmoCode.FogSteadySkyInvisible, WmoCode.Overcast, null)]
    [InlineData(WmoCode.ContinuousSlightRain, WmoCode.ContinuousSlightDrizzle, null)]
    [InlineData(WmoCode.ContinuousSlightSnow, WmoCode.ContinuousSlightRain, null)]
    [InlineData(WmoCode.Thunderstorm, WmoCode.ClearSky, null)]
    public void Resolve_ObservationAndForecastInDifferentFamilies_Disagree(WmoCode observed, WmoCode? shortTerm, WmoCode? hourly)
    {
        var result = Resolver().Resolve(Observation((int)observed), shortTerm is null ? null : ShortTerm(Code(shortTerm)),
            hourly is null ? null : Hourly(Code(hourly)), Now);

        result.SourcesDisagree.Should().BeTrue();
    }

    [Theory]
    [InlineData(WmoCode.ClearSky, WmoCode.Overcast, WmoCode.PartlyCloudy)]
    [InlineData(WmoCode.ContinuousSlightRain, WmoCode.SlightRainShowers, WmoCode.ContinuousHeavyRain)]
    [InlineData(WmoCode.ContinuousSlightRain, WmoCode.SlightFreezingRain, null)]
    [InlineData(WmoCode.ContinuousSlightSnow, WmoCode.SlightSnowShowers, WmoCode.ContinuousModerateSnow)]
    [InlineData(WmoCode.ContinuousSlightDrizzle, WmoCode.ModerateOrHeavyFreezingDrizzle, null)]
    [InlineData(WmoCode.Thunderstorm, WmoCode.ThunderstormWithHeavyHail, null)]
    public void Resolve_ObservationAndForecastInSameFamilyOrBothSkyCover_Agree(WmoCode observed, WmoCode shortTerm, WmoCode? hourly)
    {
        var result = Resolver().Resolve(Observation((int)observed), ShortTerm((int)shortTerm),
            hourly is null ? null : Hourly(Code(hourly)), Now);

        result.SourcesDisagree.Should().BeFalse();
    }

    [Fact]
    public void Resolve_WithoutObservation_ForecastsNeverDisagree()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.ClearSky), Hourly((int)WmoCode.ContinuousHeavyRain), Now);

        result.SourcesDisagree.Should().BeFalse("forecasts are only compared against the observation");
    }

    [Fact]
    public void Resolve_DiscardedObservation_DoesNotDisagree()
    {
        var stale = Observation((int)WmoCode.ClearSky, ageMinutes: 120);

        var result = Resolver().Resolve(stale, ShortTerm((int)WmoCode.ContinuousSlightRain), null, Now);

        result.SourcesDisagree.Should().BeFalse();
    }

    [Fact]
    public void Resolve_ZeroWeightForecast_DoesNotDisagree()
    {
        var result = Resolver(NoDecay(shortTerm: 0)).Resolve(Observation((int)WmoCode.ClearSky),
            ShortTerm((int)WmoCode.ContinuousSlightRain), Hourly((int)WmoCode.ClearSky), Now);

        result.SourcesDisagree.Should().BeFalse();
    }

    [Theory]
    [InlineData(150)]
    [InlineData(-1)]
    public void Resolve_ForecastCodeOutsideFamilies_DoesNotDisagree(int forecastCode)
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm(forecastCode), null, Now);

        result.SourcesDisagree.Should().BeFalse();
    }

    [Fact]
    public void Resolve_ObservedCodeOutsideFamilies_DoesNotDisagree()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.Mist), ShortTerm((int)WmoCode.ContinuousSlightRain), null, Now);

        result.SourcesDisagree.Should().BeFalse();
    }

    #endregion

    #region Current Confidence

    [Fact]
    public void Resolve_ObservationOnly_ConfidenceEqualsObservationWeight()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.Overcast), null, null, Now);

        result.CurrentConfidence.Should().Be(1.0);
    }

    [Fact]
    public void Resolve_ShortTermOnly_ConfidenceEqualsShortTermWeight()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.Overcast), null, Now);

        result.CurrentConfidence.Should().BeApproximately(0.6, Tolerance);
    }

    [Fact]
    public void Resolve_HourlyOnly_ConfidenceEqualsHourlyWeight()
    {
        var result = Resolver().Resolve(null, null, Hourly((int)WmoCode.Overcast), Now);

        result.CurrentConfidence.Should().BeApproximately(0.3, Tolerance);
    }

    [Fact]
    public void Resolve_TwoAgreeingSources_AddCorroborationBonus()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.ClearSky), Hourly((int)WmoCode.ClearSky), Now);

        result.CurrentConfidence.Should().BeApproximately(0.6 + 0.10, Tolerance);
    }

    [Fact]
    public void Resolve_ThreeAgreeingSources_AddFullCorroborationBonus()
    {
        var resolver = Resolver(NoDecay(observation: 0.5));

        var result = resolver.Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.ClearSky), Hourly((int)WmoCode.ClearSky), Now);

        result.CurrentConfidence.Should().BeApproximately(0.6 + 0.10 + 0.05, Tolerance);
    }

    [Fact]
    public void Resolve_CorroborationBonus_IsClampedToOne()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.ClearSky), Hourly((int)WmoCode.ClearSky), Now);

        result.CurrentConfidence.Should().Be(1.0);
    }

    [Fact]
    public void Resolve_SeveritiesInSameFamily_Corroborate()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.ContinuousSlightRain), Hourly((int)WmoCode.SlightRainShowers), Now);

        result.CurrentConfidence.Should().BeApproximately(0.7, Tolerance);
    }

    [Fact]
    public void Resolve_MainlyClearAndPartlyCloudy_Corroborate()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.MainlyClear), Hourly((int)WmoCode.PartlyCloudy), Now);

        result.CurrentConfidence.Should().BeApproximately(0.7, Tolerance);
    }

    [Fact]
    public void Resolve_DifferentSkyCoverFamilies_DoNotCorroborate()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.PartlyCloudy), Hourly((int)WmoCode.Overcast), Now);

        result.CurrentConfidence.Should().BeApproximately(0.6, Tolerance);
    }

    [Fact]
    public void Resolve_Disagreement_ReducesConfidence()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.ContinuousSlightRain), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.CurrentConfidence.Should().BeApproximately(1.0 * 0.90, Tolerance);
    }

    [Fact]
    public void Resolve_ConfidenceComesFromSourcesSupportingSelectedCode()
    {
        // The thunderstorm wins on severity (0.6 x 3.0); only the short-term forecast supports it.
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.Thunderstorm), Hourly((int)WmoCode.ClearSky), Now);

        result.WeatherCode.Should().Be((int)WmoCode.Thunderstorm);
        result.CurrentConfidence.Should().BeApproximately(0.6 * 0.90, Tolerance);
    }

    [Fact]
    public void Resolve_SelectedCodeOutsideFamilies_HasZeroConfidence()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.Mist), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Mist);
        result.CurrentConfidence.Should().Be(0.0);
    }

    [Theory]
    // The "Typical values" table in README.md.
    [InlineData(WmoCode.Overcast, 0, 0, WmoCode.Overcast, WmoCode.Overcast, WmoCode.Overcast, 1.00)]
    [InlineData(WmoCode.ClearSky, 0, 0, WmoCode.ContinuousSlightRain, WmoCode.ContinuousSlightRain, WmoCode.ClearSky, 0.90)]
    [InlineData(null, 0, 0, WmoCode.Overcast, WmoCode.Overcast, WmoCode.Overcast, 0.70)]
    [InlineData(null, 0, 0, WmoCode.Overcast, null, WmoCode.Overcast, 0.60)]
    [InlineData(WmoCode.Overcast, 10, 10, null, null, WmoCode.Overcast, 0.55)]
    [InlineData(WmoCode.ClearSky, 0, 0, WmoCode.Thunderstorm, WmoCode.Overcast, WmoCode.Thunderstorm, 0.54)]
    [InlineData(null, 0, 0, null, WmoCode.Overcast, WmoCode.Overcast, 0.30)]
    [InlineData(null, 0, 0, null, null, WmoCode.ClearSky, 0.00)]
    public void Resolve_BalancedPreset_ProducesDocumentedConfidence(WmoCode? observed, double ageMinutes, double distanceKm,
        WmoCode? shortTerm, WmoCode? hourly, WmoCode expectedCode, double expectedConfidence)
    {
        var resolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateBalanced());

        var result = resolver.Resolve(
            observed is null ? null : Observation(Code(observed), ageMinutes, distanceKm),
            shortTerm is null ? null : ShortTerm(Code(shortTerm)),
            hourly is null ? null : Hourly(Code(hourly)),
            Now);

        result.WeatherCode.Should().Be((int)expectedCode);
        result.CurrentConfidence.Should().BeApproximately(expectedConfidence, 0.005, "the documented values are rounded to two decimals");
    }

    #endregion

    #region Quality Score

    [Fact]
    public void Resolve_AllSourcesWithCodes_QualityIsWeightedSum()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.ClearSky), Hourly((int)WmoCode.ClearSky), Now);

        result.QualityScore.Should().BeApproximately((60 * 1.0) + (25 * 0.6) + (15 * 0.3), Tolerance);
    }

    [Fact]
    public void Resolve_FullWeightsOnAllSources_QualityIsOneHundred()
    {
        var result = Resolver(NoDecay(1, 1, 1)).Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.ClearSky),
            Hourly((int)WmoCode.ClearSky), Now);

        result.QualityScore.Should().Be(100.0);
    }

    [Fact]
    public void Resolve_Disagreement_ReducesQuality()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.ContinuousSlightRain), null, Now);

        result.QualityScore.Should().BeApproximately(((60 * 1.0) + (25 * 0.6)) * 0.90, Tolerance);
    }

    [Fact]
    public void Resolve_ObservationWithoutCondition_EarnsNoQuality()
    {
        var observation = Observation();
        observation.TemperatureCelsius = 18.0;

        var result = Resolver().Resolve(observation, ShortTerm((int)WmoCode.Overcast), null, Now);

        result.QualityScore.Should().BeApproximately(25 * 0.6, Tolerance);
    }

    [Fact]
    public void Resolve_ForecastsWithoutWeatherCodes_EarnNoQuality()
    {
        var shortTerm = ShortTerm();
        shortTerm.TemperatureCelsius = 18.0;
        var hourly = Hourly();
        hourly.Temperature = 18.0;

        var result = Resolver().Resolve(null, shortTerm, hourly, Now);

        result.QualityScore.Should().Be(0.0);
    }

    [Fact]
    public void Resolve_HourlyCodeOutsideFamilies_EarnsNoQuality()
    {
        var result = Resolver().Resolve(null, null, Hourly(150), Now);

        result.QualityScore.Should().Be(0.0);
    }

    [Fact]
    public void Resolve_DecayedObservation_EarnsProportionalQuality()
    {
        var resolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateBalanced());

        var result = resolver.Resolve(Observation((int)WmoCode.ClearSky, ageMinutes: 30), ShortTerm((int)WmoCode.ClearSky), null, Now);

        result.QualityScore.Should().BeApproximately((60 * Math.Exp(-30 * 0.02)) + (25 * 0.6), Tolerance);
    }

    #endregion

    #region Developing Confidence

    [Theory]
    [InlineData(5.0, 0.90)]
    [InlineData(2.0, 0.90)]
    [InlineData(1.99, 0.80)]
    [InlineData(1.0, 0.80)]
    [InlineData(0.99, 0.65)]
    [InlineData(0.01, 0.65)]
    public void Resolve_ShortTermPrecipitation_SetsDevelopingConfidence(double precipitationMm, double expected)
    {
        var shortTerm = ShortTerm((int)WmoCode.ContinuousSlightRain);
        shortTerm.PrecipitationMm = precipitationMm;

        var result = Resolver().Resolve(null, shortTerm, null, Now);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain);
        result.DevelopingConfidence.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Resolve_NoPositivePrecipitationWithValidShortTermCode_DevelopingConfidenceIsModelBased(double? precipitationMm)
    {
        var shortTerm = ShortTerm((int)WmoCode.Overcast);
        shortTerm.PrecipitationMm = precipitationMm;

        var result = Resolver().Resolve(null, shortTerm, null, Now);

        result.DevelopingConfidence.Should().Be(0.70);
    }

    [Fact]
    public void Resolve_ShortTermWithoutCodeButWithCloudCover_DevelopingConfidenceIsCloudBased()
    {
        var shortTerm = ShortTerm();
        shortTerm.CloudCoverPercent = 80;

        var result = Resolver().Resolve(null, shortTerm, Hourly((int)WmoCode.Overcast), Now);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.Overcast);
        result.DevelopingConfidence.Should().Be(0.50);
    }

    [Fact]
    public void Resolve_ShortTermWithoutCodeOrCloudCover_DevelopingConfidenceIsZero()
    {
        var result = Resolver().Resolve(null, ShortTerm(), Hourly((int)WmoCode.Overcast), Now);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.Overcast);
        result.DevelopingConfidence.Should().Be(0.0);
    }

    [Fact]
    public void Resolve_NoShortTermForecast_DevelopingConfidenceIsZero()
    {
        var result = Resolver().Resolve(null, null, Hourly((int)WmoCode.ContinuousSlightRain), Now,
            upcomingHourly: UpcomingHourly((int)WmoCode.ContinuousHeavyRain));

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousHeavyRain);
        result.DevelopingConfidence.Should().Be(0.0);
    }

    [Fact]
    public void Resolve_NoDevelopingCode_DevelopingConfidenceIsZero()
    {
        var shortTerm = ShortTerm();
        shortTerm.PrecipitationMm = 3.0;

        var result = Resolver().Resolve(null, shortTerm, null, Now);

        result.DevelopingWeatherCode.Should().BeNull();
        result.DevelopingConfidence.Should().Be(0.0);
    }

    #endregion
}
