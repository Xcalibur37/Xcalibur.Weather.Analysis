using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.Observations;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using static Xcalibur.Weather.Analysis.Tests.TestData;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for how <see cref="CurrentConditionResolver"/> resolves measured values, wind direction,
/// accumulations, pass-through fields and source information.
/// </summary>
public class CurrentConditionResolverValueTests
{
    private const double Tolerance = 1e-9;

    #region Helpers

    private static WeatherObservation FullObservation(double ageMinutes = 0)
    {
        var observation = Observation((int)WmoCode.Overcast, ageMinutes, distanceKm: 4.2);
        observation.TemperatureCelsius = 10.0;
        observation.DewPointCelsius = 5.0;
        observation.RelativeHumidity = 70.0;
        observation.PressureHpa = 1010.0;
        observation.WindSpeedKmh = 12.0;
        observation.WindDirectionDegrees = 270.0;
        observation.WindGustKmh = 25.0;
        observation.VisibilityKm = 8.0;
        observation.CloudCoverPercent = 90.0;
        observation.PrecipitationLastHourMm = 1.2;
        return observation;
    }

    private static ShortTermForecastPoint FullShortTerm()
    {
        var shortTerm = ShortTerm((int)WmoCode.Overcast);
        shortTerm.TemperatureCelsius = 20.0;
        shortTerm.ApparentTemperatureCelsius = 19.0;
        shortTerm.DewPointCelsius = 15.0;
        shortTerm.RelativeHumidity = 60.0;
        shortTerm.WindSpeedKmh = 22.0;
        shortTerm.WindDirectionDegrees = 90.0;
        shortTerm.WindGustsKmh = 35.0;
        shortTerm.VisibilityMeters = 12_000.0;
        shortTerm.CloudCoverPercent = 50.0;
        shortTerm.RainMm = 0.4;
        shortTerm.ShowersMm = 0.2;
        shortTerm.SnowfallCm = 0.1;
        return shortTerm;
    }

    private static HourlyForecastPoint FullHourly()
    {
        var hourly = Hourly((int)WmoCode.Overcast);
        hourly.Temperature = 30.0;
        hourly.ApparentTemperature = 29.0;
        hourly.DewPoint = 25.0;
        hourly.RelativeHumidity = 50.0;
        hourly.PressureMsl = 1020.0;
        hourly.WindSpeed = 32.0;
        hourly.WindDirection = 180.0;
        hourly.WindGust = 45.0;
        hourly.Visibility = 20.0;
        hourly.CloudCover = 10.0;
        hourly.PrecipitationProbability = 40.0;
        hourly.Rain = 1.5;
        hourly.Showers = 0.8;
        hourly.Snowfall = 0.6;
        hourly.SnowDepth = 0.25;
        hourly.UVIndex = 6.0;
        return hourly;
    }

    #endregion

    #region Measurement Precedence

    [Fact]
    public void Resolve_FreshObservation_ProvidesMeasurements()
    {
        var observation = FullObservation();

        var result = Resolver().Resolve(observation, FullShortTerm(), FullHourly(), Now);

        result.Temperature.Should().Be(10.0);
        result.ApparentTemperature.Should().Be(observation.ApparentTemperatureCelsius);
        result.DewPoint.Should().Be(5.0);
        result.RelativeHumidity.Should().Be(70.0);
        result.PressureMsl.Should().Be(1010.0);
        result.WindSpeed.Should().Be(12.0);
        result.WindDirection.Should().Be(270.0);
        result.WindGust.Should().Be(25.0);
        result.Visibility.Should().Be(8.0);
        result.CloudCover.Should().Be(90.0);
    }

    [Fact]
    public void Resolve_NoObservation_ShortTermProvidesMeasurements()
    {
        var result = Resolver().Resolve(null, FullShortTerm(), FullHourly(), Now);

        result.Temperature.Should().Be(20.0);
        result.ApparentTemperature.Should().Be(19.0);
        result.DewPoint.Should().Be(15.0);
        result.RelativeHumidity.Should().Be(60.0);
        result.PressureMsl.Should().Be(1020.0, "the short-term forecast has no pressure, so hourly fills it");
        result.WindSpeed.Should().Be(22.0);
        result.WindGust.Should().Be(35.0);
        result.Visibility.Should().Be(12.0, "short-term visibility is converted from metres to kilometres");
        result.CloudCover.Should().Be(50.0);
    }

    [Fact]
    public void Resolve_HourlyOnly_ProvidesMeasurements()
    {
        var result = Resolver().Resolve(null, null, FullHourly(), Now);

        result.Temperature.Should().Be(30.0);
        result.ApparentTemperature.Should().Be(29.0);
        result.DewPoint.Should().Be(25.0);
        result.RelativeHumidity.Should().Be(50.0);
        result.PressureMsl.Should().Be(1020.0);
        result.WindSpeed.Should().Be(32.0);
        result.WindDirection.Should().BeApproximately(180.0, Tolerance);
        result.WindGust.Should().Be(45.0);
        result.Visibility.Should().Be(20.0);
        result.CloudCover.Should().Be(10.0);
    }

    [Fact]
    public void Resolve_StaleObservation_FallsBackToForecastMeasurements()
    {
        var result = Resolver().Resolve(FullObservation(ageMinutes: 90), FullShortTerm(), FullHourly(), Now);

        result.Temperature.Should().Be(20.0);
        result.PressureMsl.Should().Be(1020.0);
        result.Visibility.Should().Be(12.0);
        result.PrecipitationLastHour.Should().BeNull();
    }

    [Fact]
    public void Resolve_MissingObservedFields_AreFilledIndividuallyFromForecasts()
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.TemperatureCelsius = 10.0;
        var shortTerm = ShortTerm();
        shortTerm.DewPointCelsius = 15.0;
        var hourly = Hourly();
        hourly.RelativeHumidity = 50.0;
        hourly.PressureMsl = 1020.0;

        var result = Resolver().Resolve(observation, shortTerm, hourly, Now);

        result.Temperature.Should().Be(10.0);
        result.DewPoint.Should().Be(15.0);
        result.RelativeHumidity.Should().Be(50.0);
        result.PressureMsl.Should().Be(1020.0);
        result.WindSpeed.Should().BeNull();
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Resolve_NonFiniteObservedValue_FallsBackToForecast(double observed)
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.TemperatureCelsius = observed;
        var shortTerm = ShortTerm();
        shortTerm.TemperatureCelsius = 20.0;

        var result = Resolver().Resolve(observation, shortTerm, null, Now);

        result.Temperature.Should().Be(20.0);
    }

    [Fact]
    public void Resolve_NonFiniteShortTermValue_FallsBackToHourly()
    {
        var shortTerm = ShortTerm();
        shortTerm.TemperatureCelsius = double.NaN;
        var hourly = Hourly();
        hourly.Temperature = 30.0;

        var result = Resolver().Resolve(null, shortTerm, hourly, Now);

        result.Temperature.Should().Be(30.0);
    }

    [Fact]
    public void Resolve_ZeroWeightShortTerm_IsSkippedForMeasurements()
    {
        var result = Resolver(NoDecay(shortTerm: 0)).Resolve(null, FullShortTerm(), FullHourly(), Now);

        result.Temperature.Should().Be(30.0);
        result.Rain.Should().Be(1.5);
    }

    [Fact]
    public void Resolve_NoUsableValues_MeasurementsAreNull()
    {
        var result = Resolver().Resolve(null, null, null, Now);

        result.Temperature.Should().BeNull();
        result.ApparentTemperature.Should().BeNull();
        result.PressureMsl.Should().BeNull();
        result.WindDirection.Should().BeNull();
        result.Visibility.Should().BeNull();
    }

    [Fact]
    public void Resolve_ObservationWithoutWind_UsesForecastApparentTemperature()
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.TemperatureCelsius = 10.0;
        observation.RelativeHumidity = 70.0;

        var result = Resolver().Resolve(observation, FullShortTerm(), null, Now);

        observation.ApparentTemperatureCelsius.Should().BeNull();
        result.Temperature.Should().Be(10.0);
        result.ApparentTemperature.Should().Be(19.0);
    }

    #endregion

    #region Wind Direction

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(270.0, 270.0)]
    [InlineData(360.0, 0.0)]
    public void Resolve_ValidObservedWindDirection_IsNormalized(double observed, double expected)
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.WindDirectionDegrees = observed;

        var result = Resolver().Resolve(observation, FullShortTerm(), null, Now);

        result.WindDirection.Should().Be(expected);
    }

    [Theory]
    [InlineData(-10.0)]
    [InlineData(361.0)]
    [InlineData(double.NaN)]
    public void Resolve_InvalidObservedWindDirection_UsesForecast(double observed)
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.WindDirectionDegrees = observed;
        var shortTerm = ShortTerm();
        shortTerm.WindDirectionDegrees = 45.0;

        var result = Resolver().Resolve(observation, shortTerm, null, Now);

        result.WindDirection.Should().BeApproximately(45.0, Tolerance);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(null)]
    public void Resolve_ObservedCalm_HasNoWindDirection(double? observedDirection)
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.WindSpeedKmh = 0.0;
        observation.WindDirectionDegrees = observedDirection;

        var result = Resolver().Resolve(observation, FullShortTerm(), FullHourly(), Now);

        result.WindSpeed.Should().Be(0.0);
        result.WindDirection.Should().BeNull("a calm has no direction, and the forecast direction would contradict the observed speed");
    }

    [Fact]
    public void Resolve_DiscardedObservedCalm_UsesForecastWindDirection()
    {
        var observation = Observation((int)WmoCode.Overcast, ageMinutes: 90);
        observation.WindSpeedKmh = 0.0;
        observation.WindDirectionDegrees = 0.0;
        var shortTerm = ShortTerm();
        shortTerm.WindSpeedKmh = 15.0;
        shortTerm.WindDirectionDegrees = 45.0;

        var result = Resolver().Resolve(observation, shortTerm, null, Now);

        result.WindSpeed.Should().Be(15.0);
        result.WindDirection.Should().BeApproximately(45.0, Tolerance);
    }

    [Fact]
    public void Resolve_ForecastWindDirections_UseWeightedCircularMean()
    {
        var shortTerm = ShortTerm();
        shortTerm.WindDirectionDegrees = 350.0;
        var hourly = Hourly();
        hourly.WindDirection = 10.0;

        var result = Resolver().Resolve(null, shortTerm, hourly, Now);

        // 0.6 at 350 degrees and 0.3 at 10 degrees average across north, not to 236.67 degrees.
        result.WindDirection.Should().BeApproximately(356.636272588377, Tolerance);
    }

    [Fact]
    public void Resolve_OpposingForecastWindDirections_CancelToNull()
    {
        var shortTerm = ShortTerm();
        shortTerm.WindDirectionDegrees = 90.0;
        var hourly = Hourly();
        hourly.WindDirection = 270.0;

        var result = Resolver(NoDecay(1.0, 0.5, 0.5)).Resolve(null, shortTerm, hourly, Now);

        result.WindDirection.Should().BeNull();
    }

    [Fact]
    public void Resolve_InvalidForecastWindDirection_IsIgnored()
    {
        var shortTerm = ShortTerm();
        shortTerm.WindDirectionDegrees = 45.0;
        var hourly = Hourly();
        hourly.WindDirection = 720.0;

        var withValidShortTerm = Resolver().Resolve(null, shortTerm, hourly, Now);
        var hourlyOnly = Resolver().Resolve(null, null, hourly, Now);

        withValidShortTerm.WindDirection.Should().BeApproximately(45.0, Tolerance);
        hourlyOnly.WindDirection.Should().BeNull();
    }

    [Fact]
    public void Resolve_ZeroWeightShortTerm_WindDirectionComesFromHourly()
    {
        var shortTerm = ShortTerm();
        shortTerm.WindDirectionDegrees = 45.0;
        var hourly = Hourly();
        hourly.WindDirection = 200.0;

        var result = Resolver(NoDecay(shortTerm: 0)).Resolve(null, shortTerm, hourly, Now);

        result.WindDirection.Should().BeApproximately(200.0, Tolerance);
    }

    #endregion

    #region Precipitation and Forecast-Only Values

    [Fact]
    public void Resolve_PrecipitationLastHour_ComesOnlyFromObservation()
    {
        var withObservation = Resolver().Resolve(FullObservation(), FullShortTerm(), FullHourly(), Now);
        var withoutObservation = Resolver().Resolve(null, FullShortTerm(), FullHourly(), Now);

        withObservation.PrecipitationLastHour.Should().Be(1.2);
        withoutObservation.PrecipitationLastHour.Should().BeNull("forecast accumulations cover a different window");
    }

    [Fact]
    public void Resolve_NonFiniteObservedPrecipitation_IsNull()
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.PrecipitationLastHourMm = double.NaN;

        var result = Resolver().Resolve(observation, null, null, Now);

        result.PrecipitationLastHour.Should().BeNull();
    }

    [Fact]
    public void Resolve_ProbabilityAndUvIndex_ComeFromHourly()
    {
        var result = Resolver().Resolve(FullObservation(), FullShortTerm(), FullHourly(), Now);

        result.PrecipitationProbability.Should().Be(40.0);
        result.UVIndex.Should().Be(6.0);
    }

    [Fact]
    public void Resolve_ForecastAccumulations_PreferShortTerm()
    {
        var result = Resolver().Resolve(FullObservation(), FullShortTerm(), FullHourly(), Now);

        result.Rain.Should().Be(0.4);
        result.Showers.Should().Be(0.2);
        result.Snowfall.Should().Be(0.1);
        result.SnowDepth.Should().Be(0.25);
    }

    [Fact]
    public void Resolve_MissingShortTermAccumulations_FallBackToHourly()
    {
        var result = Resolver().Resolve(null, ShortTerm(), FullHourly(), Now);

        result.Rain.Should().Be(1.5);
        result.Showers.Should().Be(0.8);
        result.Snowfall.Should().Be(0.6);
        result.SnowDepth.Should().Be(0.25);
    }

    #endregion

    #region Pass-Through Fields

    [Fact]
    public void Resolve_Observation_ProvidesTextFields()
    {
        var observation = Observation();
        observation.Conditions = "Light Rain";
        observation.CloudCover = "Broken";

        var result = Resolver().Resolve(observation, null, null, Now);

        result.Conditions.Should().Be("Light Rain");
        result.CloudCoverDescription.Should().Be("Broken");
        result.HasThunderstorms.Should().BeFalse();
        result.ThunderStormCondition.Should().Be(ThunderStormCondition.None);
    }

    [Fact]
    public void Resolve_ObservedThunderstorm_IsReported()
    {
        var observation = Observation();
        observation.Conditions = "TSRA";

        var result = Resolver().Resolve(observation, null, null, Now);

        result.HasThunderstorms.Should().BeTrue();
        result.ThunderStormCondition.Should().Be(ThunderStormCondition.ThunderstormWithRain);
    }

    [Fact]
    public void Resolve_NoObservation_TextFieldsAreEmpty()
    {
        var result = Resolver().Resolve(null, FullShortTerm(), FullHourly(), Now);

        result.Conditions.Should().BeNull();
        result.CloudCoverDescription.Should().BeNull();
        result.HasThunderstorms.Should().BeFalse();
        result.ThunderStormCondition.Should().Be(ThunderStormCondition.None);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Resolve_IsDayTime_ComesFromShortTerm(bool isDayTime)
    {
        var shortTerm = ShortTerm();
        shortTerm.IsDayTime = isDayTime;

        var result = Resolver().Resolve(null, shortTerm, null, Now);

        result.IsDayTime.Should().Be(isDayTime);
    }

    [Fact]
    public void Resolve_NoShortTerm_IsDayTimeDefaultsToTrue()
    {
        var result = Resolver().Resolve(null, null, null, Now);

        result.IsDayTime.Should().BeTrue();
    }

    [Fact]
    public void Resolve_DateObject_PrefersShortTermThenHourly()
    {
        var shortTerm = ShortTerm();
        shortTerm.DateObject = ForecastTime.AddMinutes(15);
        var hourly = Hourly();

        var both = Resolver().Resolve(null, shortTerm, hourly, Now);
        var hourlyOnly = Resolver().Resolve(null, null, hourly, Now);
        var none = Resolver().Resolve(null, null, null, Now);

        both.DateObject.Should().Be(ForecastTime.AddMinutes(15));
        hourlyOnly.DateObject.Should().Be(ForecastTime);
        none.DateObject.Should().BeNull();
    }

    [Fact]
    public void Resolve_Timestamp_IsReferenceTime()
    {
        var result = Resolver().Resolve(null, null, null, Now);

        result.Timestamp.Should().Be(Now);
    }

    #endregion

    #region Source Info

    [Fact]
    public void Resolve_AllSources_PopulatesSourceInfo()
    {
        var observation = FullObservation(ageMinutes: 20);
        var shortTerm = FullShortTerm();
        shortTerm.DateObject = ForecastTime.AddMinutes(15);

        var result = Resolver().Resolve(observation, shortTerm, FullHourly(), Now);

        var info = result.SourceInfo;
        info.HasObservation.Should().BeTrue();
        info.HasShortTermForecast.Should().BeTrue();
        info.HasHourlyForecast.Should().BeTrue();
        info.ObservationTimestamp.Should().Be(Now.AddMinutes(-20));
        info.ObservationAgeMinutes.Should().BeApproximately(20.0, Tolerance);
        info.ObservationDistanceKm.Should().Be(4.2);
        info.StationId.Should().Be("TEST1");
        info.StationName.Should().Be("Test Station");
        info.ShortTermForecastTimestamp.Should().Be(ForecastTime.AddMinutes(15));
        info.HourlyForecastTimestamp.Should().Be(ForecastTime);
    }

    [Fact]
    public void Resolve_NoObservation_SourceInfoHasNoObservationDetails()
    {
        var result = Resolver().Resolve(null, FullShortTerm(), null, Now);

        var info = result.SourceInfo;
        info.HasObservation.Should().BeFalse();
        info.HasShortTermForecast.Should().BeTrue();
        info.HasHourlyForecast.Should().BeFalse();
        info.ObservationTimestamp.Should().BeNull();
        info.ObservationAgeMinutes.Should().BeNull();
        info.ObservationDistanceKm.Should().BeNull();
        info.StationId.Should().BeNull();
        info.StationName.Should().BeNull();
        info.HourlyForecastTimestamp.Should().BeNull();
    }

    [Fact]
    public void Resolve_ObservationWithoutTimestamp_HasNoAge()
    {
        var observation = Observation((int)WmoCode.Overcast);
        observation.Timestamp = null;

        var result = Resolver().Resolve(observation, null, null, Now);

        result.SourceInfo.HasObservation.Should().BeTrue();
        result.SourceInfo.ObservationAgeMinutes.Should().BeNull();
    }

    [Fact]
    public void Resolve_FutureObservationTimestamp_HasZeroAge()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.Overcast, ageMinutes: -5), null, null, Now);

        result.SourceInfo.ObservationAgeMinutes.Should().Be(0.0);
    }

    #endregion
}
