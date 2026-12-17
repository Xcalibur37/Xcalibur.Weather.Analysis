using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.Condition;
using Xcalibur.Weather.Models.Implementation.Observations;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using static Xcalibur.Weather.Analysis.Tests.TestData;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for how <see cref="CurrentConditionResolver"/> weights fields that the observation service filled in from
/// nearby stations (<see cref="WeatherObservation.SupplementalSources"/>): each such field carries the contributing
/// station's own age and distance, independently of the primary station.
/// </summary>
public class CurrentConditionResolverSupplementalSourceTests
{
    private const double Tolerance = 1e-9;

    #region Helpers

    private static readonly string[] WindFields =
    [
        nameof(WeatherObservation.WindSpeedKmh),
        nameof(WeatherObservation.WindDirectionDegrees),
        nameof(WeatherObservation.WindGustKmh)
    ];

    private static ObservationContribution Contribution(double ageMinutes, double distanceKm, params string[] fields) => new()
    {
        Source = "METAR",
        StationId = "DONOR",
        StationName = "Donor Station",
        DistanceKm = distanceKm,
        Timestamp = Now.AddMinutes(-ageMinutes),
        Fields = fields
    };

    /// <summary>
    /// Creates a fresh primary observation at the requested location whose present weather came from a donor.
    /// </summary>
    private static WeatherObservation WithDonorCode(int code, ObservationContribution contribution)
    {
        var observation = Observation(code, distanceKm: 0);
        observation.TemperatureCelsius = 10.0;
        observation.SupplementalSources.Add(contribution);
        return observation;
    }

    private static ShortTermForecastPoint ForecastWithMeasurements()
    {
        var shortTerm = ShortTerm((int)WmoCode.Overcast);
        shortTerm.TemperatureCelsius = 20.0;
        shortTerm.WindSpeedKmh = 22.0;
        shortTerm.WindDirectionDegrees = 90.0;
        shortTerm.WindGustsKmh = 35.0;
        shortTerm.VisibilityMeters = 12_000.0;
        shortTerm.CloudCoverPercent = 50.0;
        return shortTerm;
    }

    private static HourlyForecastPoint HourlyWithPressure()
    {
        var hourly = Hourly();
        hourly.PressureMsl = 1020.0;
        return hourly;
    }

    /// <summary>
    /// Creates a primary observation in the shape <c>ObservationSelector.FillPresentWeather</c> leaves it when a donor
    /// reports only a sky state: the donor's text is copied, but the sky code is derived from the primary's own cloud
    /// cover, and both fields are credited to the donor.
    /// </summary>
    private static WeatherObservation WithDerivedSkyCode(double cloudCoverPercent, double primaryAgeMinutes, double primaryDistanceKm,
        double donorAgeMinutes, double donorDistanceKm)
    {
        var observation = Observation(ObservationWeatherCodes.FromCloudCoverPercent(cloudCoverPercent), primaryAgeMinutes,
            primaryDistanceKm);
        observation.TemperatureCelsius = 10.0;
        observation.CloudCoverPercent = cloudCoverPercent;
        observation.Conditions = "Fair";
        observation.SupplementalSources.Add(Contribution(donorAgeMinutes, donorDistanceKm, nameof(WeatherObservation.Conditions),
            nameof(WeatherObservation.WeatherCode)));
        return observation;
    }

    private static ShortTermForecastPoint RainForecast()
    {
        var shortTerm = ShortTerm((int)WmoCode.ContinuousSlightRain);
        shortTerm.CloudCoverPercent = 90.0;
        return shortTerm;
    }

    /// <summary>
    /// The expected weight of a single station under the configuration, mirroring the documented decay model.
    /// </summary>
    private static double StationWeight(ConditionWeighting config, double ageMinutes, double distanceKm) =>
        config.ObservationWeight *
        Math.Exp(-ageMinutes * config.ObservationAgeDecayPerMinute - distanceKm * config.ObservationDistanceDecayPerKm);

    private static ConditionWeighting Preset(string name) => name switch
    {
        nameof(ConditionWeightingFactory.CreateStrict) => ConditionWeightingFactory.CreateStrict(),
        nameof(ConditionWeightingFactory.CreateProgressive) => ConditionWeightingFactory.CreateProgressive(),
        nameof(ConditionWeightingFactory.CreateForecastHeavy) => ConditionWeightingFactory.CreateForecastHeavy(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
    };

    #endregion

    #region Present Weather

    [Fact]
    public void Resolve_DonorWeatherCode_IsWeightedByDonorDistance()
    {
        var config = NoDecay();
        config.ObservationDistanceDecayPerKm = 0.04;
        var donated = WithDonorCode((int)WmoCode.ContinuousModerateRain,
            Contribution(0, 20, nameof(WeatherObservation.WeatherCode), nameof(WeatherObservation.Conditions)));
        var own = Observation((int)WmoCode.ContinuousModerateRain, distanceKm: 0);

        var donatedResult = Resolver(config).Resolve(donated, null, null, Now);
        var ownResult = Resolver(config).Resolve(own, null, null, Now);

        var donorWeight = Math.Exp(-20 * 0.04);
        donatedResult.WeatherCode.Should().Be((int)WmoCode.ContinuousModerateRain);
        donatedResult.CurrentConfidence.Should().BeApproximately(donorWeight, Tolerance);
        donatedResult.QualityScore.Should().BeApproximately(60.0 * donorWeight, Tolerance);
        ownResult.CurrentConfidence.Should().Be(1.0, "the primary station is at the requested location");
        ownResult.QualityScore.Should().Be(60.0);
    }

    [Fact]
    public void Resolve_DonorWeatherCode_IsWeightedByDonorAge()
    {
        var config = NoDecay();
        config.ObservationAgeDecayPerMinute = 0.02;
        var observation = WithDonorCode((int)WmoCode.ContinuousModerateRain, Contribution(30, 5, nameof(WeatherObservation.WeatherCode)));

        var result = Resolver(config).Resolve(observation, null, null, Now);

        result.CurrentConfidence.Should().BeApproximately(Math.Exp(-30 * 0.02), Tolerance);
    }

    [Theory]
    [InlineData(90, 5)]
    [InlineData(0, 60)]
    public void Resolve_DiscardedDonorWeatherCode_IsIgnored(double donorAgeMinutes, double donorDistanceKm)
    {
        var observation = WithDonorCode((int)WmoCode.ContinuousModerateRain,
            Contribution(donorAgeMinutes, donorDistanceKm, nameof(WeatherObservation.WeatherCode)));

        var result = Resolver().Resolve(observation, ShortTerm((int)WmoCode.Overcast), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast, "the donor is too old or too far away to describe current weather");
        result.QualityScore.Should().Be(15.0, "only the short-term forecast (25 x 0.6) counts as evidence");
        result.SourcesDisagree.Should().BeFalse();
        result.Temperature.Should().Be(10.0, "the primary station's own measurements are unaffected");
    }

    [Fact]
    public void Resolve_DiscardedDonorConditionText_IsIgnored()
    {
        var observation = Observation(distanceKm: 0);
        observation.Conditions = "Heavy Rain";
        observation.SupplementalSources.Add(Contribution(90, 5, nameof(WeatherObservation.Conditions)));

        var result = Resolver().Resolve(observation, ShortTerm((int)WmoCode.Overcast), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    [Fact]
    public void Resolve_DiscardedDonorThunderstormText_IsIgnored()
    {
        var observation = Observation(distanceKm: 0);
        observation.Conditions = "TSRA";
        observation.SupplementalSources.Add(Contribution(90, 5, nameof(WeatherObservation.Conditions)));

        var result = Resolver().Resolve(observation, ShortTerm((int)WmoCode.Overcast), null, Now);

        observation.HasThunderstorms.Should().BeTrue();
        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    [Fact]
    public void Resolve_DiscardedDonorVisibility_DoesNotInferFog()
    {
        var observation = Observation(distanceKm: 0);
        observation.VisibilityKm = 0.3;
        observation.SupplementalSources.Add(Contribution(90, 5, nameof(WeatherObservation.VisibilityKm)));

        var result = Resolver().Resolve(observation, ForecastWithMeasurements(), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.Visibility.Should().Be(12.0, "the stale donor visibility falls back to the forecast");
    }

    [Fact]
    public void Resolve_FreshDonorVisibility_InfersFogWithDonorWeight()
    {
        var config = NoDecay();
        config.ObservationDistanceDecayPerKm = 0.04;
        var observation = Observation(distanceKm: 0);
        observation.VisibilityKm = 0.3;
        observation.SupplementalSources.Add(Contribution(0, 10, nameof(WeatherObservation.VisibilityKm)));

        var result = Resolver(config).Resolve(observation, null, null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.FogSteadySkyInvisible);
        result.CurrentConfidence.Should().BeApproximately(Math.Exp(-10 * 0.04), Tolerance);
    }

    [Fact]
    public void Resolve_PrimaryCode_IsUnaffectedByDonorsOfOtherFields()
    {
        var observation = Observation((int)WmoCode.ContinuousModerateRain, distanceKm: 0);
        observation.SupplementalSources.Add(Contribution(90, 5, nameof(WeatherObservation.PressureHpa)));

        var result = Resolver().Resolve(observation, null, null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousModerateRain);
        result.QualityScore.Should().Be(60.0);
    }

    [Fact]
    public void Resolve_DiscardedPrimaryWithFreshDonorCode_UsesDonorCode()
    {
        var observation = Observation((int)WmoCode.ContinuousModerateRain, ageMinutes: 90, distanceKm: 0);
        observation.TemperatureCelsius = 10.0;
        observation.SupplementalSources.Add(Contribution(5, 5, nameof(WeatherObservation.WeatherCode)));

        var result = Resolver().Resolve(observation, ForecastWithMeasurements(), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousModerateRain, "the code was reported by the fresh donor");
        result.Temperature.Should().Be(20.0, "the stale primary station's measurements are discarded");
    }

    [Fact]
    public void Resolve_DonorWithoutTimestamp_IsNotAgeDiscarded()
    {
        var observation = Observation((int)WmoCode.ContinuousModerateRain, distanceKm: 0);
        observation.SupplementalSources.Add(new ObservationContribution
        {
            DistanceKm = 5,
            Fields = [nameof(WeatherObservation.WeatherCode)]
        });

        var result = Resolver().Resolve(observation, ShortTerm((int)WmoCode.Overcast), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousModerateRain);
    }

    #endregion

    #region Derived Sky Codes

    [Theory]
    // The primary (cloud cover) is the weaker station.
    [InlineData(0, 30, 0, 5)]
    [InlineData(30, 0, 0, 10)]
    // The donor (absence of weather) is the weaker station.
    [InlineData(0, 5, 0, 20)]
    [InlineData(0, 10, 45, 5)]
    // Both are equally reliable.
    [InlineData(0, 10, 0, 10)]
    public void Resolve_DerivedSkyCode_IsWeightedByWeakerOfDonorAndCloudCoverStation(double primaryAgeMinutes,
        double primaryDistanceKm, double donorAgeMinutes, double donorDistanceKm)
    {
        var config = ConditionWeightingFactory.CreateBalanced();
        var observation = WithDerivedSkyCode(100, primaryAgeMinutes, primaryDistanceKm, donorAgeMinutes, donorDistanceKm);

        var result = Resolver(config).Resolve(observation, null, null, Now);

        var expected = Math.Min(StationWeight(config, primaryAgeMinutes, primaryDistanceKm),
            StationWeight(config, donorAgeMinutes, donorDistanceKm));
        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.CurrentConfidence.Should().BeApproximately(expected, Tolerance);
        result.QualityScore.Should().BeApproximately(60.0 * expected, Tolerance);
    }

    [Theory]
    [InlineData(5.0, 90, 0)]
    [InlineData(30.0, 90, 0)]
    [InlineData(60.0, 0, 60)]
    [InlineData(100.0, 0, 60)]
    public void Resolve_DerivedSkyCodeFromDiscardedPrimary_IsIgnored(double cloudCoverPercent, double primaryAgeMinutes,
        double primaryDistanceKm)
    {
        var observation = WithDerivedSkyCode(cloudCoverPercent, primaryAgeMinutes, primaryDistanceKm, 0, 5);

        var result = Resolver(ConditionWeightingFactory.CreateBalanced()).Resolve(observation, RainForecast(), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain,
            "the sky state was measured by a station that is too old or too far away");
        result.CloudCover.Should().Be(90.0, "the discarded cloud cover falls back to the forecast");
        result.SourcesDisagree.Should().BeFalse();
        result.CurrentConfidence.Should().BeApproximately(0.6, Tolerance);
        result.QualityScore.Should().BeApproximately(15.0, Tolerance);
    }

    [Theory]
    [InlineData(nameof(ConditionWeightingFactory.CreateStrict), 30)]
    [InlineData(nameof(ConditionWeightingFactory.CreateProgressive), 45)]
    [InlineData(nameof(ConditionWeightingFactory.CreateForecastHeavy), 45)]
    public void Resolve_PresetDiscardsDistantPrimary_DerivedSkyCodeIsIgnored(string preset, double primaryDistanceKm)
    {
        // A complete distant station can outrank a closer incomplete one in the selector, then exceed the preset's range.
        var config = Preset(preset);
        var observation = WithDerivedSkyCode(100, 0, primaryDistanceKm, 0, 10);

        var result = Resolver(config).Resolve(observation, RainForecast(), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain);
        result.SourcesDisagree.Should().BeFalse();
        result.CurrentConfidence.Should().BeApproximately(config.ShortTermForecastWeight, Tolerance);
        result.QualityScore.Should().BeApproximately(25.0 * config.ShortTermForecastWeight, Tolerance);
    }

    [Fact]
    public void Resolve_DerivedSkyCodeFromDistantPrimary_LosesToForecastSkyState()
    {
        var config = ConditionWeightingFactory.CreateBalanced();
        var observation = WithDerivedSkyCode(100, 0, 30, 0, 5);
        var shortTerm = ShortTerm((int)WmoCode.ClearSky);
        shortTerm.CloudCoverPercent = 5.0;

        var result = Resolver(config).Resolve(observation, shortTerm, null, Now);

        // The overcast code is only as reliable as the 30 km cloud cover (0.30), not the 5 km donor (0.82).
        var observedWeight = StationWeight(config, 0, 30);
        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.SourcesDisagree.Should().BeFalse("sky states are not materially different");
        result.CurrentConfidence.Should().BeApproximately(0.6, Tolerance);
        result.QualityScore.Should().BeApproximately(60.0 * observedWeight + 25.0 * 0.6, Tolerance);
    }

    [Fact]
    public void Resolve_DerivedSkyCodeFromNearbyPrimary_BeatsForecastSkyState()
    {
        var config = ConditionWeightingFactory.CreateBalanced();
        var observation = WithDerivedSkyCode(100, 0, 5, 0, 0);
        var shortTerm = ShortTerm((int)WmoCode.ClearSky);
        shortTerm.CloudCoverPercent = 5.0;

        var result = Resolver(config).Resolve(observation, shortTerm, null, Now);

        var observedWeight = StationWeight(config, 0, 5);
        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.CurrentConfidence.Should().BeApproximately(observedWeight, Tolerance);
        result.QualityScore.Should().BeApproximately(60.0 * observedWeight + 25.0 * 0.6, Tolerance);
    }

    [Fact]
    public void Resolve_DerivedSkyCodeFromDonatedCloudCover_IsWeightedByCloudCoverDonor()
    {
        // Donors are applied nearest first: the 5 km station fills the cloud cover, then the 10 km station reports
        // only a sky state, so the code is derived from the first donor's cloud cover.
        var config = ConditionWeightingFactory.CreateBalanced();
        var observation = Observation(ObservationWeatherCodes.FromCloudCoverPercent(70), distanceKm: 0);
        observation.TemperatureCelsius = 10.0;
        observation.CloudCover = "BKN";
        observation.CloudCoverPercent = 70;
        observation.SupplementalSources.Add(Contribution(45, 5, nameof(WeatherObservation.CloudCover),
            nameof(WeatherObservation.CloudCoverPercent)));
        observation.SupplementalSources.Add(Contribution(0, 10, nameof(WeatherObservation.WeatherCode)));

        var result = Resolver(config).Resolve(observation, null, null, Now);

        var expected = StationWeight(config, 45, 5);
        result.WeatherCode.Should().Be((int)WmoCode.PartlyCloudy);
        result.CurrentConfidence.Should().BeApproximately(expected, Tolerance);
        result.QualityScore.Should().BeApproximately(60.0 * expected, Tolerance);
    }

    [Fact]
    public void Resolve_DerivedSkyCodeFromDiscardedCloudCoverDonor_IsIgnored()
    {
        // The progressive preset discards observations older than 30 minutes.
        var config = ConditionWeightingFactory.CreateProgressive();
        var observation = Observation(ObservationWeatherCodes.FromCloudCoverPercent(100), distanceKm: 0);
        observation.TemperatureCelsius = 10.0;
        observation.CloudCoverPercent = 100;
        observation.SupplementalSources.Add(Contribution(45, 5, nameof(WeatherObservation.CloudCoverPercent)));
        observation.SupplementalSources.Add(Contribution(0, 10, nameof(WeatherObservation.WeatherCode)));

        var result = Resolver(config).Resolve(observation, RainForecast(), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain);
        result.CloudCover.Should().Be(90.0);
        result.Temperature.Should().Be(10.0, "the fresh primary's own measurements are still used");
        result.SourcesDisagree.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("OVC")]
    public void Resolve_SkyCodeCopiedWithoutCloudCoverPercent_KeepsDonorWeight(string? cloudCoverText)
    {
        // Without a cloud cover percentage the selector copies the donor's own sky code unchanged.
        var config = ConditionWeightingFactory.CreateBalanced();
        var observation = Observation((int)WmoCode.ClearSky, ageMinutes: 90, distanceKm: 0);
        observation.CloudCover = cloudCoverText;
        observation.SupplementalSources.Add(Contribution(0, 10, nameof(WeatherObservation.WeatherCode)));

        var result = Resolver(config).Resolve(observation, null, null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.CurrentConfidence.Should().BeApproximately(StationWeight(config, 0, 10), Tolerance);
    }

    [Theory]
    [InlineData((int)WmoCode.FogSteadySkyInvisible)]
    [InlineData((int)WmoCode.ContinuousSlightRain)]
    [InlineData((int)WmoCode.ContinuousModerateSnow)]
    [InlineData((int)WmoCode.ThunderstormWithSlightHail)]
    public void Resolve_DonatedWeatherCode_IsNotLimitedByCloudCover(int code)
    {
        // Only sky states are derived from the cloud cover; any other code is the donor's own report.
        var config = ConditionWeightingFactory.CreateBalanced();
        var observation = Observation(code, ageMinutes: 90, distanceKm: 0);
        observation.CloudCoverPercent = 100;
        observation.SupplementalSources.Add(Contribution(0, 10, nameof(WeatherObservation.WeatherCode)));

        var result = Resolver(config).Resolve(observation, null, null, Now);

        result.WeatherCode.Should().Be(code);
        result.CurrentConfidence.Should().BeApproximately(StationWeight(config, 0, 10), Tolerance);
    }

    [Fact]
    public void Resolve_PrimarySkyCodeWithDonatedCloudCover_KeepsPrimaryWeight()
    {
        // The primary reported its own sky state; only the cloud cover measurement came from a donor.
        var config = ConditionWeightingFactory.CreateBalanced();
        var observation = Observation((int)WmoCode.Overcast, distanceKm: 0);
        observation.CloudCoverPercent = 100;
        observation.SupplementalSources.Add(Contribution(0, 20, nameof(WeatherObservation.CloudCoverPercent)));

        var result = Resolver(config).Resolve(observation, null, null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.CurrentConfidence.Should().Be(1.0);
        result.QualityScore.Should().Be(60.0);
        result.CloudCover.Should().Be(100.0);
    }

    #endregion

    #region Measurements

    [Fact]
    public void Resolve_DiscardedDonorWind_FallsBackToForecastWind()
    {
        var observation = Observation((int)WmoCode.Overcast, distanceKm: 0);
        observation.TemperatureCelsius = 10.0;
        observation.WindSpeedKmh = 5.0;
        observation.WindDirectionDegrees = 270.0;
        observation.WindGustKmh = 9.0;
        observation.SupplementalSources.Add(Contribution(90, 5, WindFields));

        var result = Resolver().Resolve(observation, ForecastWithMeasurements(), null, Now);

        result.WindSpeed.Should().Be(22.0);
        result.WindDirection.Should().BeApproximately(90.0, Tolerance);
        result.WindGust.Should().Be(35.0);
        result.Temperature.Should().Be(10.0);
    }

    [Fact]
    public void Resolve_DiscardedDonorPressure_FallsBackToHourlyPressure()
    {
        var observation = Observation((int)WmoCode.Overcast, distanceKm: 0);
        observation.PressureHpa = 1001.0;
        observation.SupplementalSources.Add(Contribution(0, 60, nameof(WeatherObservation.PressureHpa)));

        var result = Resolver().Resolve(observation, null, HourlyWithPressure(), Now);

        result.PressureMsl.Should().Be(1020.0);
    }

    [Fact]
    public void Resolve_DiscardedDonorCloudCover_FallsBackToForecastCloudCover()
    {
        var observation = Observation((int)WmoCode.Overcast, distanceKm: 0);
        observation.CloudCoverPercent = 100.0;
        observation.CloudCover = "Overcast";
        observation.SupplementalSources.Add(Contribution(90, 5, nameof(WeatherObservation.CloudCover),
            nameof(WeatherObservation.CloudCoverPercent)));

        var result = Resolver().Resolve(observation, ForecastWithMeasurements(), null, Now);

        result.CloudCover.Should().Be(50.0);
    }

    [Fact]
    public void Resolve_FreshDonorMeasurements_AreUsed()
    {
        var observation = Observation((int)WmoCode.Overcast, distanceKm: 0);
        observation.WindSpeedKmh = 5.0;
        observation.WindDirectionDegrees = 270.0;
        observation.WindGustKmh = 9.0;
        observation.PressureHpa = 1001.0;
        observation.VisibilityKm = 7.0;
        observation.CloudCoverPercent = 80.0;
        observation.SupplementalSources.Add(Contribution(30, 20, [.. WindFields, nameof(WeatherObservation.PressureHpa)]));
        observation.SupplementalSources.Add(Contribution(10, 10, nameof(WeatherObservation.VisibilityKm),
            nameof(WeatherObservation.CloudCoverPercent)));

        var result = Resolver().Resolve(observation, ForecastWithMeasurements(), HourlyWithPressure(), Now);

        result.WindSpeed.Should().Be(5.0);
        result.WindDirection.Should().Be(270.0);
        result.WindGust.Should().Be(9.0);
        result.PressureMsl.Should().Be(1001.0);
        result.Visibility.Should().Be(7.0);
        result.CloudCover.Should().Be(80.0);
    }

    #endregion
}
