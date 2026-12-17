using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;
using Xcalibur.Weather.Services;

namespace Xcalibur.Weather.Analysis.Tests;

/// <summary>
/// Serializes tests that replace the clock on the <see cref="TimeService"/> singleton.
/// </summary>
[CollectionDefinition(nameof(TimeServiceCollection), DisableParallelization = true)]
public sealed class TimeServiceCollection;

/// <summary>
/// Tests for the reference time used by <see cref="CurrentConditionResolver"/> when none is supplied.
/// </summary>
[Collection(nameof(TimeServiceCollection))]
public sealed class CurrentConditionResolverTimeTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Start);

    public CurrentConditionResolverTimeTests() => TimeService.Instance.Provider = _clock;

    public void Dispose() => TimeService.Instance.Reset();

    [Fact]
    public void Resolve_WithoutReferenceTime_UsesTimeServiceClock()
    {
        var resolver = new CurrentConditionResolver(timeService: TimeService.Instance);
        var observation = TestData.Observation((int)WmoCode.Overcast);
        observation.Timestamp = Start.AddMinutes(-20);

        var result = resolver.Resolve(observation, null, null);

        result.Timestamp.Should().Be(Start);
        result.SourceInfo.ObservationAgeMinutes.Should().BeApproximately(20.0, 1e-9);
    }

    [Fact]
    public void Resolve_WithoutTimeService_DefaultsToTimeServiceSingleton()
    {
        var resolver = new CurrentConditionResolver();

        var result = resolver.Resolve(null, null, null);

        result.Timestamp.Should().Be(Start);
    }

    [Fact]
    public void Resolve_WithoutReferenceTime_AppliesAgeLimitAgainstTimeServiceClock()
    {
        var resolver = new CurrentConditionResolver(ConditionWeightingFactory.CreateBalanced(), TimeService.Instance);
        var observation = TestData.Observation((int)WmoCode.Overcast);
        observation.Timestamp = Start.AddMinutes(-50);

        var fresh = resolver.Resolve(observation, null, null);
        _clock.Advance(TimeSpan.FromMinutes(15));
        var stale = resolver.Resolve(observation, null, null);

        fresh.QualityScore.Should().BePositive("a 50-minute-old observation is within the 60-minute limit");
        stale.QualityScore.Should().Be(0.0, "the same observation is 65 minutes old after the clock advances");
        stale.Timestamp.Should().Be(Start.AddMinutes(15));
    }

    [Fact]
    public void Resolve_ExplicitReferenceTime_OverridesTimeServiceClock()
    {
        var resolver = new CurrentConditionResolver(timeService: TimeService.Instance);
        var reference = Start.AddHours(-3);

        var result = resolver.Resolve(null, null, null, reference);

        result.Timestamp.Should().Be(reference);
    }
}
