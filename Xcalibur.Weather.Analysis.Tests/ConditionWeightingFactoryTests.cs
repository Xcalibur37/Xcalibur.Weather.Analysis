using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.Condition;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for <see cref="ConditionWeightingFactory"/> presets and distance-based selection.
/// </summary>
public class ConditionWeightingFactoryTests
{
    #region Helpers

    private const string Strict = nameof(Strict);
    private const string Balanced = nameof(Balanced);
    private const string Conservative = nameof(Conservative);
    private const string Progressive = nameof(Progressive);
    private const string ForecastHeavy = nameof(ForecastHeavy);
    private const string Lenient = nameof(Lenient);

    private static ConditionWeighting Create(string preset) => preset switch
    {
        Strict => ConditionWeightingFactory.CreateStrict(),
        Balanced => ConditionWeightingFactory.CreateBalanced(),
        Conservative => ConditionWeightingFactory.CreateConservative(),
        Progressive => ConditionWeightingFactory.CreateProgressive(),
        ForecastHeavy => ConditionWeightingFactory.CreateForecastHeavy(),
        Lenient => ConditionWeightingFactory.CreateLenient(),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, null)
    };

    #endregion

    #region Presets

    [Theory]
    [InlineData(Strict, 1.0, 0.7, 0.4, 0.06, 20, 0.08, 25)]
    [InlineData(Balanced, 1.0, 0.6, 0.3, 0.02, 60, 0.04, 50)]
    [InlineData(Conservative, 1.0, 0.4, 0.2, 0.01, 90, 0.03, 60)]
    [InlineData(Progressive, 0.8, 0.8, 0.5, 0.04, 30, 0.05, 40)]
    [InlineData(ForecastHeavy, 0.6, 0.9, 0.6, 0.05, 30, 0.12, 40)]
    [InlineData(Lenient, 1.0, 0.5, 0.3, 0.006, 120, 0.02, 100)]
    public void Preset_HasExpectedValues(string preset, double observation, double shortTerm, double hourly,
        double ageDecay, double maxAge, double distanceDecay, double maxDistance)
    {
        var config = Create(preset);

        config.ObservationWeight.Should().Be(observation);
        config.ShortTermForecastWeight.Should().Be(shortTerm);
        config.HourlyForecastWeight.Should().Be(hourly);
        config.ObservationAgeDecayPerMinute.Should().Be(ageDecay);
        config.MaxObservationAgeMinutes.Should().Be(maxAge);
        config.ObservationDistanceDecayPerKm.Should().Be(distanceDecay);
        config.MaxObservationDistanceKm.Should().Be(maxDistance);
    }

    [Theory]
    [InlineData(Strict)]
    [InlineData(Balanced)]
    [InlineData(Conservative)]
    [InlineData(Progressive)]
    [InlineData(ForecastHeavy)]
    [InlineData(Lenient)]
    public void Preset_WeightsAreWithinUnitRange_AndLimitsArePositive(string preset)
    {
        var config = Create(preset);

        config.ObservationWeight.Should().BeInRange(0.0, 1.0);
        config.ShortTermForecastWeight.Should().BeInRange(0.0, 1.0);
        config.HourlyForecastWeight.Should().BeInRange(0.0, 1.0);
        config.ObservationAgeDecayPerMinute.Should().BePositive();
        config.MaxObservationAgeMinutes.Should().BePositive();
        config.ObservationDistanceDecayPerKm.Should().BePositive();
        config.MaxObservationDistanceKm.Should().BePositive();
    }

    [Theory]
    [InlineData(Strict)]
    [InlineData(Balanced)]
    [InlineData(Conservative)]
    [InlineData(Progressive)]
    [InlineData(ForecastHeavy)]
    [InlineData(Lenient)]
    public void Preset_HourlyForecastNeverOutweighsShortTermForecast(string preset)
    {
        var config = Create(preset);

        config.HourlyForecastWeight.Should().BeLessThan(config.ShortTermForecastWeight,
            "the hourly forecast is the final fallback behind the 15-minute forecast");
    }

    [Theory]
    [InlineData(Strict)]
    [InlineData(Balanced)]
    [InlineData(Conservative)]
    [InlineData(Progressive)]
    [InlineData(ForecastHeavy)]
    [InlineData(Lenient)]
    public void Preset_ReturnsIndependentInstanceOnEachCall(string preset)
    {
        var first = Create(preset);
        var second = Create(preset);
        var expectedWeight = second.ObservationWeight;

        first.ObservationWeight = 0.123;

        first.Should().NotBeSameAs(second);
        second.ObservationWeight.Should().Be(expectedWeight, "mutating one preset instance must not affect another");
    }

    #endregion

    #region CreateForDistance

    [Theory]
    [InlineData(0.0, Strict)]
    [InlineData(2.5, Strict)]
    [InlineData(5.0, Strict)]
    [InlineData(5.01, Balanced)]
    [InlineData(8.5, Balanced)]
    [InlineData(12.0, Balanced)]
    [InlineData(12.01, Progressive)]
    [InlineData(18.0, Progressive)]
    [InlineData(25.0, Progressive)]
    [InlineData(25.01, ForecastHeavy)]
    [InlineData(35.0, ForecastHeavy)]
    [InlineData(50.0, ForecastHeavy)]
    [InlineData(50.01, Lenient)]
    [InlineData(75.0, Lenient)]
    [InlineData(100.0, Lenient)]
    [InlineData(100.01, Lenient)]
    [InlineData(5000.0, Lenient)]
    public void CreateForDistance_SelectsPresetForDistanceBand(double distanceKm, string expectedPreset)
    {
        var config = ConditionWeightingFactory.CreateForDistance(distanceKm);

        config.Should().BeEquivalentTo(Create(expectedPreset));
    }

    [Fact]
    public void CreateForDistance_NoObservation_ReturnsLenient()
    {
        var config = ConditionWeightingFactory.CreateForDistance(null);

        config.Should().BeEquivalentTo(ConditionWeightingFactory.CreateLenient());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void CreateForDistance_UnusableDistance_ReturnsLenient(double distanceKm)
    {
        var config = ConditionWeightingFactory.CreateForDistance(distanceKm);

        config.Should().BeEquivalentTo(ConditionWeightingFactory.CreateLenient());
    }

    [Theory]
    [InlineData(2.5)]
    [InlineData(8.5)]
    [InlineData(18.0)]
    [InlineData(30.0)]
    [InlineData(75.0)]
    public void CreateForDistance_SelectedPreset_KeepsTheObservationItWasSelectedFor(double distanceKm)
    {
        var resolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateForDistance(distanceKm));
        var observation = TestData.Observation(weatherCode: 3, distanceKm: distanceKm);

        var result = resolver.Resolve(observation, null, null, TestData.Now);

        result.QualityScore.Should().BePositive("the observation is within the selected preset's distance limit");
        result.WeatherCode.Should().Be(3);
    }

    #endregion
}
