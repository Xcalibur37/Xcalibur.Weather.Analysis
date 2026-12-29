using FluentAssertions;
using Xcalibur.Weather.Models.Implementation.Condition;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using static Xcalibur.Weather.Analysis.Tests.TestData;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Tests for the developing weather code and the weather trend produced by <see cref="CurrentConditionResolver"/>.
/// </summary>
/// <remarks>
/// Most tests set the current condition with a fresh observation and pass a short-term forecast without a code,
/// so the upcoming points alone drive the developing code and trend.
/// </remarks>
public class CurrentConditionResolverTrendTests
{
    #region Helpers

    private static CurrentCondition ResolveWithUpcoming(int currentCode, int[] upcomingShortTerm, int[]? upcomingHourly = null) =>
        Resolver().Resolve(Observation(currentCode), ShortTerm(), null, Now,
            UpcomingShortTerm(upcomingShortTerm), upcomingHourly is null ? null : UpcomingHourly(upcomingHourly));

    #endregion

    #region Developing Weather Code

    [Fact]
    public void Resolve_UpcomingPrecipitation_BecomesDevelopingCode()
    {
        var result = ResolveWithUpcoming((int)WmoCode.ClearSky, [(int)WmoCode.ClearSky, (int)WmoCode.ClearSky, (int)WmoCode.ContinuousSlightRain]);

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain);
    }

    [Fact]
    public void Resolve_MostSevereUpcomingCode_IsDeveloping()
    {
        var result = ResolveWithUpcoming((int)WmoCode.ClearSky,
            [(int)WmoCode.ContinuousSlightRain, (int)WmoCode.Thunderstorm, (int)WmoCode.ContinuousModerateRain]);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.Thunderstorm);
    }

    [Fact]
    public void Resolve_EqualSeverityUpcomingCodes_EarliestWins()
    {
        var result = ResolveWithUpcoming((int)WmoCode.ClearSky, [(int)WmoCode.ContinuousModerateRain, (int)WmoCode.ContinuousHeavyRain]);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousModerateRain);
    }

    [Fact]
    public void Resolve_UpcomingHourlyPoints_FollowUpcomingShortTermPoints()
    {
        var tie = ResolveWithUpcoming((int)WmoCode.ClearSky, [(int)WmoCode.ContinuousHeavyRain], [(int)WmoCode.ContinuousModerateRain]);
        var moreSevere = ResolveWithUpcoming((int)WmoCode.ClearSky, [(int)WmoCode.ContinuousSlightRain], [(int)WmoCode.Thunderstorm]);

        tie.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousHeavyRain, "short-term points come first, so they win ties");
        moreSevere.DevelopingWeatherCode.Should().Be((int)WmoCode.Thunderstorm);
    }

    [Fact]
    public void Resolve_DifferentFamilyAtLowerSeverity_IsNotable()
    {
        var result = ResolveWithUpcoming((int)WmoCode.ContinuousModerateRain, [(int)WmoCode.ContinuousSlightSnow]);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousSlightSnow);
    }

    [Fact]
    public void Resolve_SameFamilyAtLowerSeverity_IsNotNotable()
    {
        var result = ResolveWithUpcoming((int)WmoCode.ContinuousHeavyRain, [(int)WmoCode.ContinuousSlightRain]);

        result.DevelopingWeatherCode.Should().BeNull();
    }

    [Fact]
    public void Resolve_SkyCoverChangeOnly_FallsBackToShortTermCode()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.PartlyCloudy), null, Now,
            UpcomingShortTerm((int)WmoCode.Overcast, (int)WmoCode.Overcast));

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.DevelopingWeatherCode.Should().Be((int)WmoCode.PartlyCloudy, "sky-cover changes are not materially different weather");
    }

    [Fact]
    public void Resolve_NoUpcomingData_DevelopingFallsBackToShortTermCode()
    {
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.Overcast), null, Now);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.Overcast);
    }

    [Fact]
    public void Resolve_NoShortTermCode_DevelopingFallsBackToHourlyCode()
    {
        var result = Resolver().Resolve(null, ShortTerm(), Hourly((int)WmoCode.PartlyCloudy), Now);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.PartlyCloudy);
    }

    [Fact]
    public void Resolve_CurrentHourlyCode_IsTreatedAsUpcomingSignal()
    {
        // The short-term overcast (0.6) is the current condition; the hourly rain (0.3 x 1.5) is a forward-looking signal.
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.Overcast), Hourly((int)WmoCode.ContinuousSlightRain), Now);

        result.WeatherCode.Should().Be((int)WmoCode.Overcast);
        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain);
        result.WeatherTrend.Should().Be(WeatherTrend.IncreasingPrecipitation);
    }

    [Fact]
    public void Resolve_ZeroHourlyWeight_ExcludesCurrentHourlyFromLookahead()
    {
        var result = Resolver(NoDecay(hourly: 0)).Resolve(null, ShortTerm((int)WmoCode.Overcast), Hourly((int)WmoCode.ContinuousSlightRain), Now);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.Overcast);
        result.WeatherTrend.Should().Be(WeatherTrend.Stable);
    }

    [Fact]
    public void Resolve_UpcomingCodesOutsideFamilies_AreIgnored()
    {
        var result = ResolveWithUpcoming((int)WmoCode.ClearSky, [150, -1], [200]);

        result.DevelopingWeatherCode.Should().BeNull();
        result.WeatherTrend.Should().Be(WeatherTrend.Stable);
    }

    [Fact]
    public void Resolve_UpcomingPointsWithoutCodes_AreIgnored()
    {
        var upcoming = new[] { ShortTerm(), ShortTerm((int)WmoCode.ContinuousSlightRain) };

        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm(), null, Now, upcoming);

        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain);
    }

    [Theory]
    // The current hourly code takes one slot, so 63 upcoming points fill the 64-entry stack buffer.
    [InlineData(31, 32)]
    [InlineData(32, 32)]
    [InlineData(96, 168)]
    public void Resolve_LongLookahead_ConsidersEveryPoint(int shortTermCount, int hourlyCount)
    {
        var shortTerm = Enumerable.Repeat((int)WmoCode.ClearSky, shortTermCount).ToArray();
        var hourly = Enumerable.Repeat((int)WmoCode.ClearSky, hourlyCount).ToArray();
        hourly[^1] = (int)WmoCode.Thunderstorm;

        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm(), Hourly((int)WmoCode.ClearSky), Now,
            UpcomingShortTerm(shortTerm), UpcomingHourly(hourly));

        result.WeatherCode.Should().Be((int)WmoCode.ClearSky);
        result.DevelopingWeatherCode.Should().Be((int)WmoCode.Thunderstorm, "the last upcoming point is the only notable one");
        result.WeatherTrend.Should().Be(WeatherTrend.IncreasingPrecipitation);
    }

    #endregion

    #region Weather Trend

    [Fact]
    public void Resolve_NoShortTermAndNoLookahead_TrendIsNoData()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), null, null, Now);

        result.WeatherTrend.Should().Be(WeatherTrend.NoData);
    }

    [Fact]
    public void Resolve_ShortTermWithoutLookahead_TrendIsStable()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), ShortTerm((int)WmoCode.ContinuousSlightRain), null, Now);

        result.WeatherTrend.Should().Be(WeatherTrend.Stable, "a single forecast point cannot establish a trend");
    }

    [Fact]
    public void Resolve_LookaheadWithoutShortTerm_StillProducesTrend()
    {
        var result = Resolver().Resolve(Observation((int)WmoCode.ClearSky), null, null, Now,
            upcomingHourly: UpcomingHourly((int)WmoCode.ContinuousSlightRain));

        result.WeatherTrend.Should().Be(WeatherTrend.IncreasingPrecipitation);
    }

    [Theory]
    // Precipitation starting or intensifying.
    [InlineData(WmoCode.ClearSky, new[] { 61 }, WeatherTrend.IncreasingPrecipitation)]
    [InlineData(WmoCode.Overcast, new[] { 0, 95 }, WeatherTrend.IncreasingPrecipitation)]
    [InlineData(WmoCode.ContinuousSlightRain, new[] { 65 }, WeatherTrend.IncreasingPrecipitation)]
    [InlineData(WmoCode.ContinuousSlightRain, new[] { 71 }, WeatherTrend.Stable)]
    // Precipitation continuing or easing.
    [InlineData(WmoCode.ContinuousSlightRain, new[] { 61, 80 }, WeatherTrend.Stable)]
    [InlineData(WmoCode.ContinuousHeavyRain, new[] { 61 }, WeatherTrend.Stable)]
    [InlineData(WmoCode.Thunderstorm, new[] { 65 }, WeatherTrend.Stable)]
    // Precipitation ending.
    [InlineData(WmoCode.ContinuousSlightRain, new[] { 3, 0 }, WeatherTrend.Clearing)]
    [InlineData(WmoCode.ContinuousSlightRain, new[] { 45 }, WeatherTrend.Clearing)]
    [InlineData(WmoCode.Thunderstorm, new[] { 2 }, WeatherTrend.Clearing)]
    // Sky-cover changes (rank: clear 0, partly cloudy 1, overcast 2; threshold 0.5).
    [InlineData(WmoCode.ClearSky, new[] { 3, 3 }, WeatherTrend.BecomingCloudier)]
    [InlineData(WmoCode.ClearSky, new[] { 0, 2 }, WeatherTrend.BecomingCloudier)]
    [InlineData(WmoCode.ClearSky, new[] { 0, 0, 2 }, WeatherTrend.Stable)]
    [InlineData(WmoCode.Overcast, new[] { 0, 1 }, WeatherTrend.Clearing)]
    [InlineData(WmoCode.Overcast, new[] { 3, 2 }, WeatherTrend.Clearing)]
    [InlineData(WmoCode.Overcast, new[] { 3, 3, 2 }, WeatherTrend.Stable)]
    [InlineData(WmoCode.MainlyClear, new[] { 2 }, WeatherTrend.Stable)]
    // Sky cover with no sky-cover codes ahead, and fog now.
    [InlineData(WmoCode.ClearSky, new[] { 45 }, WeatherTrend.Stable)]
    [InlineData(WmoCode.FogSteadySkyInvisible, new[] { 3 }, WeatherTrend.Stable)]
    public void Resolve_UpcomingCodes_DetermineTrend(WmoCode current, int[] upcoming, WeatherTrend expected)
    {
        var result = ResolveWithUpcoming((int)current, upcoming);

        result.WeatherCode.Should().Be((int)current);
        result.WeatherTrend.Should().Be(expected);
    }

    [Fact]
    public void Resolve_CurrentCodeOutsideFamilies_TrendIsStable()
    {
        // Only a forecast code can be outside the families; an unrecognized observed code is ignored.
        var result = Resolver().Resolve(null, ShortTerm((int)WmoCode.Mist), null, Now,
            UpcomingShortTerm((int)WmoCode.ContinuousSlightRain));

        result.WeatherCode.Should().Be((int)WmoCode.Mist);
        result.DevelopingWeatherCode.Should().Be((int)WmoCode.ContinuousSlightRain);
        result.WeatherTrend.Should().Be(WeatherTrend.Stable);
    }

    #endregion
}
