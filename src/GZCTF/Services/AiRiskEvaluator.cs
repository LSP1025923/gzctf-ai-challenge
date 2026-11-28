using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GZCTF.Models.Internal;
using GZCTF.Models.Request.Game;
using Microsoft.Extensions.Options;

namespace GZCTF.Services;

/// <summary>
/// Validates host names and produces explainable scores from network metadata.
/// It deliberately does not inspect packet contents or make a cheating verdict.
/// </summary>
public class AiRiskEvaluator(IOptions<AiDetectionPolicy> options)
{
    private static readonly IdnMapping Idn = new();
    private readonly AiDetectionPolicy _policy = options.Value;

    public bool Enabled => _policy.Enabled && HasValidKey(_policy.FingerprintKey) &&
                           _policy.CorrelationWindowMinutes is >= 1 and <= 120 &&
                           _policy.MaxClockSkewMinutes is >= 0 and <= 60 &&
                           _policy.MaxEventAgeHours is >= 1 and <= 720 &&
                           _policy.MediumRiskThreshold is >= 0 and <= 100 &&
                           _policy.HighRiskThreshold is >= 0 and <= 100 &&
                           _policy.HighRiskThreshold >= _policy.MediumRiskThreshold &&
                           _policy.BaseScore is >= 0 and <= 100 &&
                           _policy.AmbiguousAttributionPenalty is >= 0 and <= 100 &&
                           _policy.SubmissionCorrelationScore is >= 0 and <= 100 &&
                           GetProviderDomains().Length > 0;
    public int CorrelationWindowMinutes => _policy.CorrelationWindowMinutes;

    public bool TryEvaluate(AiTrafficObservationModel observation, out AiRiskEvaluation evaluation,
        out string errorCode)
    {
        evaluation = default;
        errorCode = string.Empty;

        if (!HasValidKey(_policy.FingerprintKey))
        {
            errorCode = "fingerprint_key_not_configured";
            return false;
        }

        if (!TryNormalizeHost(observation.DestinationHost, out var host))
        {
            errorCode = "invalid_host";
            return false;
        }

        var matchedDomain = GetProviderDomains()
            .Where(domain => HostMatches(host, domain))
            .OrderByDescending(domain => domain.Length)
            .FirstOrDefault();

        if (matchedDomain is null)
        {
            errorCode = "not_ai_provider";
            return false;
        }

        var score = _policy.BaseScore;
        List<string> reasons = ["AI_PROVIDER_DOMAIN"];

        var attributionAmbiguous = observation.AttributionAmbiguous || observation.UserId is null;
        if (attributionAmbiguous)
        {
            score -= _policy.AmbiguousAttributionPenalty;
            reasons.Add("SHARED_NETWORK_IDENTITY");
        }

        score = Math.Clamp(score, 0, 100);
        evaluation = new(
            host,
            matchedDomain,
            score,
            GetLevel(score),
            reasons,
            BuildFingerprint(host, observation, attributionAmbiguous));
        return true;
    }

    public bool IsTimestampAllowed(DateTimeOffset observedAtUtc, DateTimeOffset now)
    {
        var utc = observedAtUtc.ToUniversalTime();
        return utc <= now.AddMinutes(_policy.MaxClockSkewMinutes) &&
               utc >= now.AddHours(-_policy.MaxEventAgeHours);
    }

    public int CorrelateSubmissionScore(int currentScore) =>
        Math.Clamp(currentScore + _policy.SubmissionCorrelationScore, 0, 100);

    public AiRiskLevel GetLevel(int score) => score >= _policy.HighRiskThreshold
        ? AiRiskLevel.High
        : score >= _policy.MediumRiskThreshold
            ? AiRiskLevel.Medium
            : AiRiskLevel.Low;

    internal string[] GetProviderDomains() => (_policy.ProviderDomains ?? string.Empty)
        .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(rule => TryNormalizeHost(rule, out var normalized) ? normalized : null)
        .Where(rule => rule is not null)
        .Cast<string>()
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    internal static bool HostMatches(string host, string domain) =>
        host.Equals(domain, StringComparison.Ordinal) || host.EndsWith('.' + domain, StringComparison.Ordinal);

    private static bool HasValidKey(string? key) =>
        key is { Length: >= 32 } && !key.Any(char.IsWhiteSpace);

    internal static bool TryNormalizeHost(string? value, out string host)
    {
        host = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 254 || value != value.Trim() ||
            value.Any(char.IsControl) || value.Contains("://", StringComparison.Ordinal) ||
            value.IndexOfAny(['/', '\\', '@', ':', '?', '#']) >= 0)
            return false;

        var input = value.EndsWith('.') ? value[..^1] : value;
        if (input.Length is 0 or > 253 || input.Contains("..", StringComparison.Ordinal))
            return false;

        try
        {
            var labels = input.Split('.');
            if (labels.Any(label => label.Length == 0))
                return false;

            var asciiLabels = labels.Select(label => Idn.GetAscii(label)).ToArray();
            if (asciiLabels.Any(label => label.Length is 0 or > 63 ||
                                         label.StartsWith('-') || label.EndsWith('-') ||
                                         label.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))))
                return false;

            host = string.Join('.', asciiLabels).ToLowerInvariant();
            return host.Length <= 253;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private string BuildFingerprint(string host, AiTrafficObservationModel observation, bool attributionAmbiguous)
    {
        var canonical = string.Join('|',
            host,
            observation.ParticipationId,
            observation.UserId,
            observation.ObservedAtUtc.ToUniversalTime().ToUnixTimeMilliseconds(),
            observation.Protocol.ToLowerInvariant(),
            observation.DestinationPort,
            observation.BytesSent,
            observation.BytesReceived,
            attributionAmbiguous);
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(_policy.FingerprintKey));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical)));
    }
}

public readonly record struct AiRiskEvaluation(
    string DestinationHost,
    string MatchedDomain,
    int Score,
    AiRiskLevel Level,
    List<string> Reasons,
    string Fingerprint);
