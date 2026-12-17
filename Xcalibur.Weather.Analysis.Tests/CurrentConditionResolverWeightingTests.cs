using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.Condition;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using static Xcalibur.Weather.Analysis.Tests.TestData;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for observation weighting in <see cref="CurrentConditionResolver"/>: exponential age and distance decay,
/// discard limits, and normalization of invalid configuration values.
/// </summary>
/// <remarks>
/// With an observation as the only source, the quality score is 60 x the effective observation weight,
/// so it exposes the weight after decay.
/// </remarks>
public class CurrentConditionResolverWeightingTests
{
    #region Helpers

    private const double Tolerance = 1e-9;

    private static ConditionWeighting Config(double observationWeight = 1.0, double shortTermWeight = 0.6,
        double ageDecay = 0.02, double maxAge = 60, double distanceDecay = 0.04, double maxDistance = 50) => new()
    {
        ObservationWeight = observationWeight,
        ShortTermForecastWeight = shortTermWeight,
        HourlyForecastWeight = 0.3,
        ObservationAgeDecayPerMinute = ageDecay,
        MaxObservationAgeMinutes = maxAge,
        ObservationDistanceDecayPerKm = distanceDecay,
        MaxObservationDistanceKm = maxDistance
    };

    private static double ExpectedQuality(double effectiveWeight) => 60.0 * effectiveWeight;

    #endregion

    #region Age Decay

    [Theory]
    [InlineData(0.0)]
    [InlineData(10.0)]
    [InlineData(30.0)]
    [InlineData(60.0)]
    public void Resolve_ObservationAge_DecaysWeightExponentially(double ageMinutes)
    {
        var resolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateBalanced());

        var result = resolver.Resolve(Observation((int)WmoCode.Overcast, ageMinutes), null, null, Now);

        var weight = Math.Exp(-ageMinutes * 0.02);
        result.QualityScore.Should().BeApproximately(ExpectedQuality(weight), Tolerance);
        result.CurrentConfidence.Should().BeApproximately(weight, Tolerance);
    }

    [Fact]
    public void Resolve_ObservationOlderThanMaxAge_IsDiscarded()
    {
        var observation = Observation((int)WmoCode.ContinuousHeavyRain, ageMinutes: 60.5);
        observation.TemperatureCelsius = 30.0;
        var shortTerm = ShortTerm((int)WmoCode.Overcast);
        shortTerm.TemperatureCelsius = 20.0;

        var result = Resolver(Config()).Resolve(observation, shortTerm, null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.Temperature.Should().Be(20.0);
        result.QualityScore.Should().Be(15.0, "only the short-term forecast counts");
        result.SourcesDisagree.Should().BeFalse();
    }

    [Fact]
    public void Resolve_FutureObservation_IsTreatedAsCurrent()
    {
        var result = Resolver(Config()).Resolve(Observation((int)WmoCode.Overcast, ageMinutes: -15), null, null, Now);

        result.QualityScore.Should().Be(60.0, "a future timestamp must not boost or penalize the weight");
        result.SourceInfo.ObservationAgeMinutes.Should().Be(0.0);
    }

    [Fact]
    public void Resolve_ObservationWithoutTimestamp_IsNotAgeDecayedOrDiscarded()
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.Timestamp = null;

        var result = Resolver(Config(maxAge: 0)).Resolve(observation, null, null, Now);

        result.QualityScore.Should().Be(60.0);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-10.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Resolve_NonPositiveOrNonFiniteMaxAge_DiscardsTimestampedObservation(double maxAge)
    {
        var result = Resolver(Config(maxAge: maxAge)).Resolve(Observation((int)WmoCode.Overcast), ShortTerm((int)WmoCode.ClearSky), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.QualityScore.Should().Be(15.0);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Resolve_NonPositiveOrNonFiniteAgeDecay_DisablesAgeDecay(double ageDecay)
    {
        var result = Resolver(Config(ageDecay: ageDecay)).Resolve(Observation((int)WmoCode.Overcast, ageMinutes: 30), null, null, Now);

        result.QualityScore.Should().Be(60.0);
    }

    #endregion

    #region Distance Decay

    [Theory]
    [InlineData(0.0)]
    [InlineData(10.0)]
    [InlineData(25.0)]
    [InlineData(50.0)]
    public void Resolve_ObservationDistance_DecaysWeightExponentially(double distanceKm)
    {
        var resolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateBalanced());

        var result = resolver.Resolve(Observation((int)WmoCode.Overcast, distanceKm: distanceKm), null, null, Now);

        var weight = Math.Exp(-distanceKm * 0.04);
        result.QualityScore.Should().BeApproximately(ExpectedQuality(weight), Tolerance);
        result.CurrentConfidence.Should().BeApproximately(weight, Tolerance);
    }

    [Fact]
    public void Resolve_ObservationBeyondMaxDistance_IsDiscarded()
    {
        var result = Resolver(Config()).Resolve(Observation((int)WmoCode.Overcast, distanceKm: 50.5), ShortTerm((int)WmoCode.ClearSky), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.QualityScore.Should().Be(15.0);
    }

    [Fact]
    public void Resolve_NegativeDistance_IsTreatedAsZero()
    {
        var result = Resolver(Config()).Resolve(Observation((int)WmoCode.Overcast, distanceKm: -5), null, null, Now);

        result.QualityScore.Should().Be(60.0);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Resolve_NonPositiveOrNonFiniteMaxDistance_DiscardsObservationWithDistance(double maxDistance)
    {
        var result = Resolver(Config(maxDistance: maxDistance))
            .Resolve(Observation((int)WmoCode.Overcast, distanceKm: 1), ShortTerm((int)WmoCode.ClearSky), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.QualityScore.Should().Be(15.0);
    }

    [Fact]
    public void Resolve_ObservationWithoutDistance_IsNotDistanceDecayedOrDiscarded()
    {
        var result = Resolver(Config(maxDistance: 0)).Resolve(Observation((int)WmoCode.Overcast), null, null, Now);

        result.QualityScore.Should().Be(60.0);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.1)]
    [InlineData(double.NaN)]
    public void Resolve_NonPositiveOrNonFiniteDistanceDecay_DisablesDistanceDecay(double distanceDecay)
    {
        var result = Resolver(Config(distanceDecay: distanceDecay)).Resolve(Observation((int)WmoCode.Overcast, distanceKm: 20), null, null, Now);

        result.QualityScore.Should().Be(60.0);
    }

    [Fact]
    public void Resolve_AgeAndDistanceDecay_Multiply()
    {
        var resolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateBalanced());

        var result = resolver.Resolve(Observation((int)WmoCode.Overcast, ageMinutes: 30, distanceKm: 10), null, null, Now);

        result.QualityScore.Should().BeApproximately(ExpectedQuality(Math.Exp(-30 * 0.02) * Math.Exp(-10 * 0.04)), Tolerance);
    }

    #endregion

    #region Weight Normalization

    [Fact]
    public void Resolve_ObservationWeightAboveOne_IsClampedToOne()
    {
        var result = Resolver(Config(observationWeight: 2.0)).Resolve(Observation((int)WmoCode.Overcast), null, null, Now);

        result.QualityScore.Should().Be(60.0);
        result.CurrentConfidence.Should().Be(1.0);
    }

    [Fact]
    public void Resolve_ShortTermWeightAboveOne_IsClampedToOne()
    {
        var result = Resolver(NoDecay(shortTerm: 5.0)).Resolve(null, ShortTerm((int)WmoCode.Overcast), null, Now);

        result.QualityScore.Should().Be(25.0);
        result.CurrentConfidence.Should().Be(1.0);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Resolve_NegativeOrNonFiniteObservationWeight_DisablesObservation(double weight)
    {
        var result = Resolver(Config(observationWeight: weight))
            .Resolve(Observation((int)WmoCode.Thunderstorm), ShortTerm((int)WmoCode.Overcast), null, Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.QualityScore.Should().Be(15.0);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Resolve_NegativeOrNonFiniteForecastWeight_DisablesForecast(double weight)
    {
        var result = Resolver(NoDecay(shortTerm: weight, hourly: weight))
            .Resolve(null, ShortTerm((int)WmoCode.Thunderstorm), Hourly((int)WmoCode.Thunderstorm), Now);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.QualityScore.Should().Be(0.0);
    }

    #endregion

    #region Default Configuration

    [Fact]
    public void Constructor_WithoutConfiguration_UsesBalancedPreset()
    {
        var defaultResolver = new CurrentConditionResolver();
        var balancedResolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateBalanced());
        var observation = Observation((int)WmoCode.Overcast, ageMinutes: 30, distanceKm: 10);

        var actual = defaultResolver.Resolve(observation, ShortTerm((int)WmoCode.ContinuousSlightRain), Hourly((int)WmoCode.Overcast), Now);
        var expected = balancedResolver.Resolve(observation, ShortTerm((int)WmoCode.ContinuousSlightRain), Hourly((int)WmoCode.Overcast), Now);

        actual.WeatherCode.Should().Be(expected.WeatherCode);
        actual.QualityScore.Should().Be(expected.QualityScore);
        actual.CurrentConfidence.Should().Be(expected.CurrentConfidence);
        actual.SourcesDisagree.Should().Be(expected.SourcesDisagree);
    }

    #endregion
}
