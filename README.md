# Xcalibur.Weather.Analysis

![Version](https://img.shields.io/badge/version-1.0.3-blue)
[![NuGet](https://img.shields.io/nuget/v/Xcalibur.Weather.Analysis.svg)](https://www.nuget.org/packages/Xcalibur.Weather.Analysis/)
![.NET Version](https://img.shields.io/badge/.NET-11.0%20%7C%2010.0-blue)
[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE-2.0.txt)

A .NET analysis library that resolves a single, trustworthy **current weather condition** from multiple, imperfect sources. It fuses direct observations, 15-minute (short-term) model data, and hourly model data into one `CurrentCondition` result with a resolved WMO weather code, a developing condition, a weather trend, confidence values, a quality score, and full source provenance.

**Created by**: Joshua Arzt | **Company**: Xcalibur Systems, LLC.

## What's New

### 1.0.3

- Updated **Xcalibur.Weather.Helpers** to 1.1.11, which also installs **Xcalibur.Weather.Models** and **Xcalibur.Weather.Services** 1.1.11
- **Xcalibur.Weather.Models** is no longer referenced directly, but is still installed automatically. If your project references it directly, update that reference to 1.1.11
- No changes to current condition resolution
- **Breaking for code that reads Meteoalarm alerts**: `MeteoalarmCapInfoResponse.Category` in **Xcalibur.Weather.Models** is now a list

### 1.0.2

- Updated **Xcalibur.Weather.Helpers** to 1.1.10 and **Xcalibur.Weather.Models** to 1.1.9
- Every `WmoCode` value now has a display description, so a resolved code can be turned into text (see [Reading the Result](#reading-the-result))
- No changes to current condition resolution

### 1.0.1

- Added confidence scoring to clarify what to expect from a current condition output (see [Confidence](#confidence))

## Purpose

**Xcalibur.Weather.Analysis** is designed to:

- Resolve one authoritative current condition from observations, 15-minute forecasts, and hourly forecasts
- Weight each source by its evidence level, and decay observation influence by age and by distance from the station
- Ensure safety-critical weather (thunderstorms, heavy precipitation, hail, heavy snow) is never hidden by a lower-priority source
- Detect when sources disagree and surface that disagreement through confidence and quality values
- Look ahead through upcoming forecast points to report a developing condition and a weather trend
- Report how the result was built (which sources were present, station details, observation age and distance)
- Provide ready-made weighting presets for common operating scenarios, including automatic selection by station distance

## 💡 Use Cases

This library is ideal for:

- **Weather Applications**: A single "right now" condition for headers, tiles, and widgets, even when observations are missing or stale
- **Dashboards & UI Development**: Display-ready conditions with confidence and trend indicators (clearing, becoming cloudier, increasing precipitation)
- **Smart Home Systems**: Automations that react to a reliable current condition rather than a single raw feed
- **Alerting & Notifications**: "Rain starting soon" or "storm developing" messaging driven by the developing condition and trend
- **Data Quality Monitoring**: Use the quality score and source-disagreement flag to audit provider reliability
- **Backend Services**: Normalize multi-provider data into one consistent `CurrentCondition` model for APIs
- **Prototyping & MVPs**: Tunable presets that work out of the box with no custom weighting math

## 📋 Table of Contents

- [What's New](#whats-new)
- [Purpose](#purpose)
- [Use Cases](#-use-cases)
- [Features](#features)
- [Installation](#installation)
- [Requirements](#requirements)
- [Usage](#usage)
  - [Basic Resolution](#basic-resolution)
  - [Choosing a Weighting Preset](#choosing-a-weighting-preset)
  - [Automatic Selection by Station Distance](#automatic-selection-by-station-distance)
  - [Custom Weighting](#custom-weighting)
  - [Developing Condition and Trend](#developing-condition-and-trend)
  - [Deterministic Resolution for Testing](#deterministic-resolution-for-testing)
  - [Reading the Result](#reading-the-result)
- [How It Works](#how-it-works)
  - [Evidence Levels](#evidence-levels)
  - [Source Weights and Exponential Decay](#source-weights-and-exponential-decay)
  - [Weather Code Selection](#weather-code-selection)
  - [Observation Text Mapping](#observation-text-mapping)
  - [Developing Condition and Trend Rules](#developing-condition-and-trend-rules)
  - [Confidence](#confidence)
  - [Quality Score](#quality-score)
  - [Field Resolution Rules](#field-resolution-rules)
- [API Overview](#api-overview)
- [Weighting Presets](#weighting-presets)
- [Best Practices](#best-practices)
- [Dependencies](#dependencies)
- [License](#license)
- [Related Projects](#related-projects)
- [Author](#author)

## Features

### Current Condition Resolution
- **Three-level evidence model**: Direct observations, 15-minute model data, and hourly model data are combined with distinct roles
- **Categorical resolution**: Weather codes are *selected*, never averaged, so the result is always a real WMO 4677 code
- **Severity-aware selection**: Thunderstorms, hail, heavy snow, and heavy rain receive severity multipliers so significant weather is always visible
- **Uncorroborated hourly cap**: A model-only severe hourly code cannot override a fresh observation unless another source supports it
- **Source disagreement detection**: Flags when an observation materially conflicts with a forecast and reduces confidence and quality
- **Developing condition and trend**: Looks ahead through upcoming 15-minute and hourly points
- **Provenance**: `ConditionSourceInfo` reports source availability, timestamps, station ID/name, observation age, and distance

### Weighting Configuration
- **Six presets** via `ConditionWeightingFactory`: Strict, Balanced, Conservative, Progressive, ForecastHeavy, and Lenient
- **Distance-based auto-selection** via `CreateForDistance`
- **Exponential age and distance decay** with hard cut-off limits
- **Fully customizable** through the `ConditionWeighting` model

### Robustness
- Invalid values (`NaN`, infinity, negative values) are normalized safely
- Future-dated observations are treated as current rather than inflating confidence
- Circular (vector) averaging for wind direction across the 0°/360° boundary
- Injectable `TimeService` for deterministic tests

## Installation

### .NET CLI
```bash
dotnet add package Xcalibur.Weather.Analysis --version 1.0.3
```

### Package Reference
```xml
<ItemGroup>
  <PackageReference Include="Xcalibur.Weather.Analysis" Version="1.0.3" />
</ItemGroup>
```

## Requirements

- **.NET 11.0** or **.NET 10.0**
- **Xcalibur.Weather.Helpers** 1.1.11 - Weather helper utilities
- **Xcalibur.Weather.Models** 1.1.11 (installed with Helpers) - `CurrentCondition`, `ConditionWeighting`, observation and forecast models
- **Xcalibur.Weather.Services** 1.1.11 (installed with Helpers) - `TimeService`

## Usage

### Basic Resolution

```csharp
using Xcalibur.Weather.Analysis;
using Xcalibur.Weather.Models.Implementation.Condition;

// Uses the Balanced preset by default
var resolver = new CurrentConditionResolver();

CurrentCondition current = resolver.Resolve(
	observation,           // WeatherObservation?       - nearest direct observation
	shortTermForecast,     // ShortTermForecastPoint?   - current 15-minute point
	hourlyForecast);       // HourlyForecastPoint?      - current hourly point

Console.WriteLine($"Code: {current.WeatherCode}");
Console.WriteLine($"Temperature: {current.Temperature}");
Console.WriteLine($"Confidence: {current.CurrentConfidence:P0}");
Console.WriteLine($"Quality: {current.QualityScore:F0}/100");
```

Any of the three sources may be `null`. When no source supplies a weather code, the result falls back to clear sky.

### Choosing a Weighting Preset

```csharp
// Only fresh, nearby data is acceptable
var strict = new CurrentConditionResolver(ConditionWeightingFactory.CreateStrict());

// Observations are known to be high quality
var conservative = new CurrentConditionResolver(ConditionWeightingFactory.CreateConservative());

// Sparse observation network - any data is better than none
var lenient = new CurrentConditionResolver(ConditionWeightingFactory.CreateLenient());
```

### Automatic Selection by Station Distance

```csharp
// Pick the preset that fits how far away the observation station is
ConditionWeighting weighting = ConditionWeightingFactory.CreateForDistance(observation?.DistanceKm);

var resolver = new CurrentConditionResolver(weighting);
var current = resolver.Resolve(observation, shortTermForecast, hourlyForecast);
```

| Station Distance | Preset |
|------------------|--------|
| 0 - 5 km | Strict |
| 5 - 12 km | Balanced |
| 12 - 25 km | Progressive |
| 25 - 50 km | ForecastHeavy |
| 50 - 100 km | Lenient |
| 100+ km or `null` | Lenient |

### Custom Weighting

```csharp
var weighting = new ConditionWeighting
{
	ObservationWeight = 1.0,
	ShortTermForecastWeight = 0.6,
	HourlyForecastWeight = 0.3,

	ObservationAgeDecayPerMinute = 0.02,
	MaxObservationAgeMinutes = 45,

	ObservationDistanceDecayPerKm = 0.04,
	MaxObservationDistanceKm = 40
};

var resolver = new CurrentConditionResolver(weighting);
```

### Developing Condition and Trend

Supply upcoming forecast points (nearest first) to unlock the developing condition and trend:

```csharp
var current = resolver.Resolve(
	observation,
	shortTermForecast,
	hourlyForecast,
	referenceTime: null,                       // defaults to UTC now
	upcomingShortTerm: nextShortTermPoints,    // IReadOnlyList<ShortTermForecastPoint>
	upcomingHourly: nextHourlyPoints);         // IReadOnlyList<HourlyForecastPoint>

switch (current.WeatherTrend)
{
	case WeatherTrend.IncreasingPrecipitation:
		Console.WriteLine($"Precipitation ahead (code {current.DevelopingWeatherCode})");
		break;
	case WeatherTrend.Clearing:
		Console.WriteLine("Conditions are clearing");
		break;
	case WeatherTrend.BecomingCloudier:
		Console.WriteLine("Becoming cloudier");
		break;
	case WeatherTrend.Stable:
		Console.WriteLine("No significant change expected");
		break;
	case WeatherTrend.NoData:
		Console.WriteLine("Not enough data to determine a trend");
		break;
}
```

### Deterministic Resolution for Testing

```csharp
// Pass an explicit reference time...
var current = resolver.Resolve(observation, shortTerm, hourly,
	referenceTime: new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));

// ...and/or inject a TimeService
var resolver = new CurrentConditionResolver(config: null, timeService: fakeTimeService);
```

### Reading the Result

```csharp
// Resolution results
int? code = current.WeatherCode;                       // Resolved current WMO code
int? developing = current.DevelopingWeatherCode;       // Most notable upcoming code
double currentConfidence = current.CurrentConfidence;  // 0.0 - 1.0
double developingConfidence = current.DevelopingConfidence; // 0.0 - 1.0
WeatherTrend trend = current.WeatherTrend;
bool disagree = current.SourcesDisagree;
double quality = current.QualityScore;                 // 0 - 100

// Provenance
ConditionSourceInfo info = current.SourceInfo;
Console.WriteLine($"Observation: {info.HasObservation}, short-term: {info.HasShortTermForecast}, hourly: {info.HasHourlyForecast}");
Console.WriteLine($"Station: {info.StationName} ({info.StationId}), {info.ObservationDistanceKm:F1} km, {info.ObservationAgeMinutes:F0} min old");
```

To display a resolved code as text, read the `Description` attribute of the matching `WmoCode` value:

```csharp
using System.ComponentModel;
using System.Reflection;
using Xcalibur.Weather.Models.Implementation.WeatherForecast;

string? description = current.WeatherCode is { } value
	? typeof(WmoCode).GetField(((WmoCode)value).ToString())?.GetCustomAttribute<DescriptionAttribute>()?.Description
	: null;
```

## How It Works

### Evidence Levels

Sources are not treated as equals. Each one has a distinct purpose:

| Level | Source | Role |
|-------|--------|------|
| 1 | Direct observation | Establishes what is actually happening now |
| 2 | 15-minute forecast | Establishes immediate/developing conditions and fills gaps when observations are unavailable |
| 3 | Hourly forecast | Provides broader model context and is the final fallback |

### Source Weights and Exponential Decay

Forecast weights are used as configured. The observation weight decays with both age and distance:

```
weight_effective = weight_base × exp(-age × decay_age) × exp(-distance × decay_distance)
```

An observation older than `MaxObservationAgeMinutes`, or farther than `MaxObservationDistanceKm`, is discarded entirely (weight `0`). Exponential decay is used instead of linear decay because recent data degrades slowly, old data degrades quickly, and there are no sharp cut-offs inside the limits.

Balanced preset examples:

| Age decay (0.02/min) | Weight | | Distance decay (0.04/km) | Weight |
|----------------------|--------|-|--------------------------|--------|
| 10 min | ~82% | | 10 km | ~67% |
| 30 min | ~55% | | 20 km | ~45% |
| 60 min | ~30% (then discarded) | | 50 km | ~14% (then discarded) |

Observations without a timestamp or distance simply skip the corresponding decay.

Fields filled in from nearby stations (`WeatherObservation.SupplementalSources`) are weighted by the contributing station's own age and distance, so a stale or distant donor is discarded on its own merits.

### Weather Code Selection

Each participating source's weight is scaled by a **severity multiplier**, and the highest result wins. Ties favor the earlier source (observation, then short-term, then hourly).

| Severity Tier | Multiplier |
|---------------|-----------|
| Thunderstorms and thunderstorm variants | 3.0× |
| Hail, ice/snow pellets, moderate-to-heavy snow | 2.5× |
| Moderate-to-heavy rain, freezing rain/drizzle, severe duststorm | 2.0× |
| Light-to-moderate rain, snow, drizzle, duststorm | 1.5× |
| Light drizzle, snow grains, fog, precipitation in the vicinity | 1.2× |
| Clear, cloudy, haze | 1.0× |

An hourly code that is more severe than 1.5× is **capped at 1.5×** unless the observation or short-term forecast supports the same condition family. This prevents a model-only severe code from overriding a fresh observation.

### Observation Text Mapping

Observations are mapped to a WMO code in this order:

1. **Decoded thunderstorm code** (`WeatherObservation.WeatherCode` 95-99), which distinguishes hail
2. **Thunderstorm flags** reported by the observation service
3. **Decoded present weather** (`WeatherObservation.WeatherCode`). Observation services only set sky-state codes (0-3) for stations that report present weather, so they reliably mean no precipitation, fog or thunderstorm. Present weather is decoded from METAR and NWS weather groups, DWD `present_weather`, ECCC SWOB `prsnt_wx_#` (MSC code table) and JMA AMeDAS `weather` (hourly, staffed or weather-sensor stations only)
4. **Condition text** (case-insensitive, specific phrases before generic ones): blizzard → duststorm/sandstorm → snow grains/pellets and graupel → falling snow → sleet and ice pellets → freezing drizzle/rain/fog → hail → drizzle → showers → rain → fog → sky conditions. Intensity wording ("light", "moderate", "heavy") selects the code within each family, and no intensity wording means moderate. Phrases joined by "and", commas or semicolons are mapped separately and the most severe wins. Mist, haze, smoke, blowing or drifting snow, shallow or patchy fog, funnel clouds and phenomena in the vicinity (other than thunderstorms) produce no code
5. **Visibility fallback**: visibility under 1 km infers fog when relative humidity is at least 90% or, if humidity is not reported, the dew point depression is at most 2.5 °C. Fog is also assumed when neither can be determined

If none of these produce a code, the observation does not contribute a weather code (its measurements are still used). Cloud cover alone never produces a code, because a station without a present-weather sensor cannot confirm that no precipitation is falling.

### Developing Condition and Trend Rules

The look-ahead list contains the current hourly code, then upcoming short-term points, then upcoming hourly points. Unrecognized codes are skipped.

- **Developing condition**: The most significant upcoming code that is more severe than, or materially different from, the current code. The earliest point wins ties. When nothing notable is ahead, the short-term (then hourly) code is used.
- **Trend**:
  - `IncreasingPrecipitation` - precipitation is starting or intensifying
  - `Clearing` - precipitation is ending, or the mean cloud rank drops by at least 0.5
  - `BecomingCloudier` - the mean cloud rank rises by at least 0.5 with no precipitation ahead
  - `Stable` - no meaningful change, or a single point with no look-ahead data
  - `NoData` - no look-ahead data and no short-term forecast

### Confidence

- **Current confidence** starts from the strongest effective source weight that supports the selected condition family, then adds a **+0.10** bonus when two sources agree and **+0.05** more when all three agree
- **Disagreement** (an observation materially different from a forecast) multiplies the result by **0.90**
- **Developing confidence** is based on short-term evidence: precipitation ≥ 2 mm → 0.90, ≥ 1 mm → 0.80, any precipitation → 0.65, a valid model code → 0.70, cloud cover only → 0.50
- Values are always clamped to 0.0 - 1.0

#### Interpreting Current Confidence

`CurrentConfidence` is a **heuristic score of how well the sources support the selected condition**. It is not a calibrated probability: `0.70` does not mean a 70% chance that the condition is correct.

Typical values with the **Balanced** preset:

| Situation | Confidence |
|-----------|------------|
| Fresh, nearby observation with forecasts agreeing | ~1.00 |
| Fresh, nearby observation with both forecasts disagreeing | 0.90 |
| Both forecasts agree, no observation | 0.70 |
| 15-minute forecast only | 0.60 |
| Observation only, 10 minutes old and 10 km away | ~0.55 |
| 15-minute thunderstorm code overrides a differing observation and hourly forecast | 0.54 |
| Hourly forecast only | 0.30 |
| No usable data | 0.00 |

The library does not enforce any thresholds. The following bands are a suggested starting point for the Balanced preset:

| Confidence | Level | Suggested handling |
|------------|-------|--------------------|
| 0.85 and above | High | Display normally. Requires a reasonably fresh, nearby observation |
| 0.60 to below 0.85 | Good | Display normally |
| 0.40 to below 0.60 | Fair | A single weaker source or a conflict; consider a subtle indicator |
| Above 0 and below 0.40 | Low | Typically hourly model data, or a stale or distant observation |
| 0 | None | No evidence; treat the condition as unknown |

Keep the following in mind:

- **Zero confidence is not clear sky.** When no source provides a weather code, the result reports clear sky as a placeholder with `0.0` confidence. Show it as unknown
- **Do not hide severe weather because confidence is low.** Severity multipliers can deliberately select a condition that fewer or weaker sources support
- **Presets are not directly comparable.** For example, two agreeing forecasts reach `1.0` with `ForecastHeavy`. `CreateForDistance` can select different presets between requests
- **Cloud differences are neutral.** Partly cloudy and overcast earn no agreement bonus, and also no disagreement penalty
- **Read it alongside other values.** `QualityScore` describes how much evidence is available, and `SourcesDisagree` reports whether the observation conflicts with a forecast

#### Interpreting Developing Confidence

`DevelopingConfidence` is a separate scale with fixed values (`0`, `0.50`, `0.65`, `0.70`, `0.80`, `0.90`), so the bands above do not apply to it.

It is based only on the **current 15-minute forecast point**, even when the developing condition comes from a later look-ahead point, and is `0` when no short-term forecast is supplied. A high value therefore does not necessarily support that specific developing condition.

### Quality Score

Quality describes **evidence availability and reliability** and is intentionally different from confidence. Each source contributes points scaled by its effective weight, and only when it supplies a usable condition:

| Source | Maximum Points |
|--------|---------------|
| Observation | 60 |
| Short-term forecast | 25 |
| Hourly forecast | 15 |

The total (0 - 100) is multiplied by 0.90 when sources disagree.

### Field Resolution Rules

| Field Type | Rule |
|------------|------|
| Temperature, dew point, humidity, wind speed, gusts, visibility | Prefer the observation; fall back to short-term, then hourly |
| Pressure (MSL) | Prefer the observation; fall back to hourly |
| Apparent temperature | Prefer the observation's apparent temperature (derived from its temperature, humidity and wind); fall back to short-term, then hourly |
| Cloud cover | Prefer the observation's total cloud cover percentage; fall back to short-term, then hourly |
| Wind direction | Prefer the observed direction (none when the observation reports calm); otherwise a weighted circular (vector) average of the forecast directions |
| Rain, showers, snowfall | Short-term, then hourly (observations do not provide comparable values) |
| Snow depth | Hourly only |
| Visibility | Short-term meters are converted to kilometers |
| Cloud cover description, conditions text | Taken from the observation |
| Precipitation last hour | Observation only; forecast accumulations are not interchangeable with that window |
| Precipitation probability, UV index | Hourly model output; never blended |
| Thunderstorm flag and condition | Observation service only |
| Day / night | Short-term forecast, defaulting to day |

## API Overview

### CurrentConditionResolver

| Member | Description |
|--------|-------------|
| `CurrentConditionResolver(ConditionWeighting? config = null, TimeService? timeService = null)` | Creates a resolver. Defaults to the Balanced preset and the singleton `TimeService` |
| `Resolve(WeatherObservation?, ShortTermForecastPoint?, HourlyForecastPoint?, DateTimeOffset? referenceTime = null, IReadOnlyList<ShortTermForecastPoint>? upcomingShortTerm = null, IReadOnlyList<HourlyForecastPoint>? upcomingHourly = null)` | Resolves the current `CurrentCondition` from the available sources |

### ConditionWeightingFactory

| Method | Description |
|--------|-------------|
| `CreateStrict()` | Tight constraints; only very recent, very close observations |
| `CreateBalanced()` | Default balanced profile; observations have highest priority |
| `CreateConservative()` | Strongly favors observations with slow decay |
| `CreateProgressive()` | Favors recent forecasts; observations lose relevance faster |
| `CreateForecastHeavy()` | Forecasts dominate; for distant or unreliable observations |
| `CreateLenient()` | Wide acceptance; for sparse data |
| `CreateForDistance(double? observationDistanceKm)` | Selects a preset from the station distance band |

## Weighting Presets

| Preset | Observation | Short-Term | Hourly | Age Decay (/min) | Max Age (min) | Distance Decay (/km) | Max Distance (km) |
|--------|-------------|-----------|--------|------------------|---------------|----------------------|-------------------|
| Strict | 1.0 | 0.7 | 0.4 | 0.06 | 20 | 0.08 | 25 |
| Balanced | 1.0 | 0.6 | 0.3 | 0.02 | 60 | 0.04 | 50 |
| Conservative | 1.0 | 0.4 | 0.2 | 0.01 | 90 | 0.03 | 60 |
| Progressive | 0.8 | 0.8 | 0.5 | 0.04 | 30 | 0.05 | 40 |
| ForecastHeavy | 0.6 | 0.9 | 0.6 | 0.05 | 30 | 0.12 | 40 |
| Lenient | 1.0 | 0.5 | 0.3 | 0.006 | 120 | 0.02 | 100 |

## Best Practices

### Always Supply What You Have
Pass whichever sources are available. Missing sources are handled gracefully; the result reflects this through `SourceInfo`, `CurrentConfidence`, and `QualityScore`.

```csharp
var current = resolver.Resolve(observation: null, shortTermForecast, hourlyForecast);
```

### Provide Look-Ahead Points
A single forecast point cannot establish a trend. Supply `upcomingShortTerm` and `upcomingHourly` (nearest first) to get a meaningful developing condition and trend.

### Match the Preset to Your Data
Use `CreateForDistance` when the observation station varies per request, and a fixed preset when your data quality is consistent.

### Act on Disagreement
When `SourcesDisagree` is `true`, consider showing the observed condition with a softer confidence indicator or surfacing the discrepancy to users.

### Reuse the Resolver
`CurrentConditionResolver` holds only its configuration and time service, so a single instance can be reused for repeated resolutions.

## Dependencies

This library references:
- **Xcalibur.Weather.Helpers** 1.1.11 - Weather helper utilities
- **Xcalibur.Weather.Models** 1.1.11 (via Helpers) - Condition, observation, and forecast models
- **Xcalibur.Weather.Services** 1.1.11 (via Helpers) - Time service

## License

This project is licensed under the Apache License 2.0. See the [LICENSE-2.0.txt](LICENSE-2.0.txt) file for details.

Copyright © 2006 - 2027, Xcalibur Systems, LLC - All Rights Reserved

## Related Projects

- **[Xcalibur.Weather.Helpers](https://www.nuget.org/packages/Xcalibur.Weather.Helpers/)** - Conversion utilities and high-level helpers for weather services
- **[Xcalibur.Weather.Services](https://www.nuget.org/packages/Xcalibur.Weather.Services/)** - HTTP client services for weather APIs and models ([GitHub](https://github.com/Xcalibur37/Xcalibur.Weather.Services))

---

*Part of the Xcalibur Weather ecosystem for comprehensive weather data integration.*

## Author

**Joshua Arzt**  
Xcalibur Systems, LLC
