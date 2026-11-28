using System;
using System.Text.Json;
using GZCTF.Models;
using GZCTF.Models.Internal;
using GZCTF.Models.Request.Game;
using GZCTF.Services;
using GZCTF.Utils;
using Microsoft.Extensions.Options;
using Xunit;

namespace GZCTF.Test.UnitTests.Services;

public class AiRiskEvaluatorTests
{
    private static AiRiskEvaluator CreateEvaluator(Action<AiDetectionPolicy>? configure = null)
    {
        var policy = new AiDetectionPolicy
        {
            Enabled = true,
            FingerprintKey = new string('k', 32),
            ProviderDomains = "openai.com,claude.ai",
            BaseScore = 50,
            AmbiguousAttributionPenalty = 20,
            MediumRiskThreshold = 40,
            HighRiskThreshold = 70,
            MaxClockSkewMinutes = 5,
            MaxEventAgeHours = 24
        };
        configure?.Invoke(policy);
        return new(Options.Create(policy));
    }

    private static AiTrafficObservationModel Observation(string host) => new()
    {
        EventId = Guid.NewGuid(),
        ParticipationId = 1,
        UserId = Guid.NewGuid(),
        ObservedAtUtc = DateTimeOffset.UtcNow,
        DestinationHost = host,
        Protocol = "tls",
        DestinationPort = 443
    };

    [Theory]
    [InlineData("openai.com")]
    [InlineData("api.openai.com")]
    [InlineData("API.OpenAI.COM.")]
    public void TryEvaluate_MatchesProviderAtLabelBoundary(string host)
    {
        var evaluator = CreateEvaluator();

        Assert.True(evaluator.TryEvaluate(Observation(host), out var result, out _));
        Assert.Equal("openai.com", result.MatchedDomain);
        Assert.Contains("AI_PROVIDER_DOMAIN", result.Reasons);
    }

    [Theory]
    [InlineData("notopenai.com")]
    [InlineData("openai.com.evil.example")]
    [InlineData("openai.co")]
    public void TryEvaluate_DoesNotMatchPartialSuffix(string host)
    {
        var evaluator = CreateEvaluator();

        Assert.False(evaluator.TryEvaluate(Observation(host), out _, out var code));
        Assert.Equal("not_ai_provider", code);
    }

    [Theory]
    [InlineData(" https://openai.com")]
    [InlineData("https://openai.com")]
    [InlineData("openai.com:443")]
    [InlineData("openai.com/path")]
    [InlineData("user@openai.com")]
    [InlineData("openai..com")]
    [InlineData("-openai.com")]
    public void TryEvaluate_RejectsNonHostnameInput(string host)
    {
        var evaluator = CreateEvaluator();

        Assert.False(evaluator.TryEvaluate(Observation(host), out _, out var code));
        Assert.Equal("invalid_host", code);
    }

    [Fact]
    public void TryEvaluate_AmbiguousAttributionLowersScoreAndDropsUserCertainty()
    {
        var evaluator = CreateEvaluator();
        var observation = Observation("chat.openai.com");
        observation.AttributionAmbiguous = true;

        Assert.True(evaluator.TryEvaluate(observation, out var result, out _));
        Assert.Equal(30, result.Score);
        Assert.Equal(AiRiskLevel.Low, result.Level);
        Assert.Contains("SHARED_NETWORK_IDENTITY", result.Reasons);
    }

    [Fact]
    public void TryEvaluate_MissingUserIsTreatedAsAmbiguousTeamAttribution()
    {
        var evaluator = CreateEvaluator();
        var observation = Observation("chat.openai.com");
        observation.UserId = null;

        Assert.True(evaluator.TryEvaluate(observation, out var result, out _));
        Assert.Equal(30, result.Score);
        Assert.Contains("SHARED_NETWORK_IDENTITY", result.Reasons);
    }

    [Fact]
    public void TryEvaluate_RequiresStableFingerprintKey()
    {
        var evaluator = CreateEvaluator(policy => policy.FingerprintKey = "short");
        var paddedEvaluator = CreateEvaluator(policy => policy.FingerprintKey = "short".PadRight(32));

        Assert.False(evaluator.Enabled);
        Assert.False(paddedEvaluator.Enabled);
        Assert.False(evaluator.TryEvaluate(Observation("openai.com"), out _, out var code));
        Assert.Equal("fingerprint_key_not_configured", code);
    }

    [Theory]
    [InlineData(0, 5, 24)]
    [InlineData(121, 5, 24)]
    [InlineData(15, -1, 24)]
    [InlineData(15, 61, 24)]
    [InlineData(15, 5, 0)]
    [InlineData(15, 5, 721)]
    public void Enabled_RejectsOutOfRangeTimePolicy(int correlationWindow, int clockSkew, int eventAge)
    {
        var evaluator = CreateEvaluator(policy =>
        {
            policy.CorrelationWindowMinutes = correlationWindow;
            policy.MaxClockSkewMinutes = clockSkew;
            policy.MaxEventAgeHours = eventAge;
        });

        Assert.False(evaluator.Enabled);
    }

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(120, 60, 720)]
    public void Enabled_AcceptsTimePolicyBoundaries(int correlationWindow, int clockSkew, int eventAge)
    {
        var evaluator = CreateEvaluator(policy =>
        {
            policy.CorrelationWindowMinutes = correlationWindow;
            policy.MaxClockSkewMinutes = clockSkew;
            policy.MaxEventAgeHours = eventAge;
        });

        Assert.True(evaluator.Enabled);
    }

    [Fact]
    public void TryEvaluate_ProducesStableButPayloadSensitiveFingerprint()
    {
        var evaluator = CreateEvaluator();
        var observation = Observation("api.openai.com");

        Assert.True(evaluator.TryEvaluate(observation, out var first, out _));
        Assert.True(evaluator.TryEvaluate(observation, out var second, out _));
        Assert.Equal(first.Fingerprint, second.Fingerprint);

        observation.BytesSent++;
        Assert.True(evaluator.TryEvaluate(observation, out var changed, out _));
        Assert.NotEqual(first.Fingerprint, changed.Fingerprint);
    }

    [Fact]
    public void IsTimestampAllowed_UsesConfiguredPastAndFutureBounds()
    {
        var evaluator = CreateEvaluator();
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

        Assert.True(evaluator.IsTimestampAllowed(now.AddHours(-24), now));
        Assert.True(evaluator.IsTimestampAllowed(now.AddMinutes(5), now));
        Assert.False(evaluator.IsTimestampAllowed(now.AddHours(-24).AddMilliseconds(-1), now));
        Assert.False(evaluator.IsTimestampAllowed(now.AddMinutes(5).AddMilliseconds(1), now));
    }

    [Theory]
    [InlineData("prompt")]
    [InlineData("url")]
    [InlineData("body")]
    public void JsonContract_RejectsUnknownSensitiveObservationFields(string field)
    {
        var json = $$"""
                     {
                       "EventId": "{{Guid.NewGuid()}}",
                       "ParticipationId": 1,
                       "ObservedAtUtc": "2026-11-13T12:00:00Z",
                       "DestinationHost": "api.openai.com",
                       "{{field}}": "sensitive-value"
                     }
                     """;

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<AiTrafficObservationModel>(json, AppDbContext.JsonOptions));
    }

    [Fact]
    public void JsonContract_RejectsUnknownBatchFields()
    {
        const string json = """
                            {
                              "CollectorId": "collector-1",
                              "Events": [],
                              "sourceIp": "192.0.2.1"
                            }
                            """;

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<AiTrafficBatchModel>(json, AppDbContext.JsonOptions));
    }

    [Fact]
    public void JsonContract_DeserializesValidMinimalBatch()
    {
        var eventId = Guid.NewGuid();
        var json = $$"""
                     {
                       "CollectorId": "collector-1",
                       "Events": [
                         {
                           "EventId": "{{eventId}}",
                           "ParticipationId": 42,
                           "ObservedAtUtc": "2026-11-13T12:00:00Z",
                           "DestinationHost": "api.openai.com"
                         }
                       ]
                     }
                     """;

        var batch = JsonSerializer.Deserialize<AiTrafficBatchModel>(json, AppDbContext.JsonOptions);

        Assert.NotNull(batch);
        Assert.Equal("collector-1", batch.CollectorId);
        var observation = Assert.Single(batch.Events);
        Assert.Equal(eventId, observation.EventId);
        Assert.Equal(42, observation.ParticipationId);
        Assert.Equal("api.openai.com", observation.DestinationHost);
        Assert.Equal("tls", observation.Protocol);
        Assert.Equal(443, observation.DestinationPort);
    }
}
