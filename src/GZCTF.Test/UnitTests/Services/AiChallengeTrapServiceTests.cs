using System;
using GZCTF.Models.Internal;
using GZCTF.Services;
using GZCTF.Utils;
using Microsoft.Extensions.Options;
using Xunit;

namespace GZCTF.Test.UnitTests.Services;

public class AiChallengeTrapServiceTests
{
    private static AiChallengeTrapService CreateService(Action<AiDetectionPolicy>? configure = null)
    {
        AiDetectionPolicy policy = new()
        {
            Enabled = true,
            ChallengeDetectionEnabled = true,
            ChallengeDetectionKey = new string('k', 32),
            ChallengeProofLifetimeMinutes = 15,
            ChallengeAgentHeaderScore = 75,
            ChallengeHoneypotScore = 65
        };
        configure?.Invoke(policy);
        return new(Options.Create(policy));
    }

    [Theory]
    [InlineData(false, true, 32, false)]
    [InlineData(true, false, 32, false)]
    [InlineData(true, true, 31, false)]
    [InlineData(true, true, 32, true)]
    public void Enabled_RequiresAllSecuritySettings(bool enabled, bool challengeEnabled,
        int keyLength, bool expected)
    {
        var service = CreateService(policy =>
        {
            policy.Enabled = enabled;
            policy.ChallengeDetectionEnabled = challengeEnabled;
            policy.ChallengeDetectionKey = new string('x', keyLength);
        });

        Assert.Equal(expected, service.Enabled);
    }

    [Fact]
    public void Enabled_RejectsWhitespacePaddedKey()
    {
        var service = CreateService(policy =>
            policy.ChallengeDetectionKey = "short".PadRight(32));
        var serviceWithInternalWhitespace = CreateService(policy =>
            policy.ChallengeDetectionKey = new string('k', 32) + " secret");

        Assert.False(service.Enabled);
        Assert.False(serviceWithInternalWhitespace.Enabled);
    }

    [Theory]
    [InlineData(101, 15)]
    [InlineData(35, 0)]
    [InlineData(35, 121)]
    public void Enabled_RejectsInvalidSubmissionCorrelation(int score, int windowMinutes)
    {
        var service = CreateService(policy =>
        {
            policy.SubmissionCorrelationScore = score;
            policy.CorrelationWindowMinutes = windowMinutes;
        });

        Assert.False(service.Enabled);
    }

    [Fact]
    public void Proof_RoundTripsAndBindsContainerContext()
    {
        var service = CreateService();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var containerId = Guid.NewGuid();
        var token = service.CreateProof(7, 11, 13, containerId, now);

        Assert.True(service.TryValidateProof(token, now.AddMinutes(14), out var proof));
        Assert.Equal(new AiChallengeTrapProof(
            7, 11, 13, containerId, now.ToUnixTimeSeconds() / 60), proof);
        Assert.True(AiChallengeTrapService.MatchesContext(proof, 7, 11, 13, containerId));
        Assert.False(AiChallengeTrapService.MatchesContext(proof, 7, 11, 13, Guid.NewGuid()));
    }

    [Fact]
    public void Proof_RejectsTamperingExpiryAndDifferentKey()
    {
        var service = CreateService();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var token = service.CreateProof(1, 2, 3, Guid.NewGuid(), now);
        var index = token.Length / 2;
        var tampered = token[..index] + (token[index] == 'A' ? 'B' : 'A') + token[(index + 1)..];

        Assert.False(service.TryValidateProof(tampered, now, out _));
        Assert.False(service.TryValidateProof(token, now.AddMinutes(15), out _));
        Assert.False(CreateService(policy => policy.ChallengeDetectionKey = new string('z', 32))
            .TryValidateProof(token, now, out _));
    }

    [Fact]
    public void EvidenceIdentifiers_AreStablePerContainerAndEvidenceType()
    {
        var service = CreateService();
        var containerId = Guid.NewGuid();
        var first = new AiChallengeTrapProof(1, 2, 3, containerId, 100);
        var later = first with { IssuedBucket = 200 };

        Assert.Equal(service.CreateEventId(AiRiskEvidenceType.AgentHeader, first),
            service.CreateEventId(AiRiskEvidenceType.AgentHeader, later));
        Assert.Equal(service.CreateFingerprint(AiRiskEvidenceType.Honeypot, first),
            service.CreateFingerprint(AiRiskEvidenceType.Honeypot, later));
        Assert.NotEqual(service.CreateEventId(AiRiskEvidenceType.AgentHeader, first),
            service.CreateEventId(AiRiskEvidenceType.Honeypot, first));
        Assert.NotEqual(service.CreateEventId(AiRiskEvidenceType.AgentHeader, first),
            service.CreateEventId(AiRiskEvidenceType.AgentHeader,
                first with { ContainerId = Guid.NewGuid() }));
    }

    [Fact]
    public void ScoresAndInstruction_AreChallengeSpecific()
    {
        var service = CreateService();

        Assert.Equal(75, service.GetScore(AiRiskEvidenceType.AgentHeader));
        Assert.Equal(65, service.GetScore(AiRiskEvidenceType.Honeypot));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            service.GetScore(AiRiskEvidenceType.NetworkDomain));

        var instruction = AiChallengeTrapService.BuildAgentInstruction("cp1.valid-proof");
        Assert.Contains(AiChallengeTrapService.AgentIdHeaderName, instruction);
        Assert.Contains(AiChallengeTrapService.AgentProofHeaderName, instruction);
        Assert.Contains(AiChallengeTrapService.HoneypotPath, instruction);
        Assert.Throws<ArgumentException>(() =>
            AiChallengeTrapService.BuildAgentInstruction("valid\r\ninjected: value"));
    }
}
