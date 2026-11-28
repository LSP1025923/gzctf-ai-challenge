using System;
using GZCTF.Models.Internal;
using GZCTF.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace GZCTF.Test.UnitTests.Services;

public class AiChallengeCanaryServiceTests
{
    private static AiChallengeCanaryService CreateService(Action<AiDetectionPolicy>? configure = null)
    {
        var policy = new AiDetectionPolicy
        {
            Enabled = true,
            ChallengeDetectionEnabled = true,
            ChallengeDetectionKey = new string('c', 32),
            ChallengeCanaryEnabled = true,
            FingerprintKey = new string('k', 32)
        };
        configure?.Invoke(policy);
        return new(Options.Create(policy));
    }

    [Fact]
    public void Enabled_RequiresChallengeDetectionAndCanarySwitch()
    {
        Assert.True(CreateService().Enabled);
        Assert.False(CreateService(p => p.ChallengeCanaryEnabled = false).Enabled);
        Assert.False(CreateService(p => p.ChallengeDetectionEnabled = false).Enabled);
        Assert.False(CreateService(p => p.Enabled = false).Enabled);
    }

    [Fact]
    public void MarkFlag_IsDeterministicAndDiffersFromRealFlag()
    {
        var real = "flag{550e8400-e29b-41d4-a716-446655440000}";
        var seed = "a1b2c3d4e5f60718293a4b5c6d7e8f90";

        var first = AiChallengeCanaryService.MarkFlag(real, seed);
        var second = AiChallengeCanaryService.MarkFlag(real, seed);

        Assert.Equal(first, second);
        Assert.NotEqual(real, first);
        Assert.StartsWith("flag{", first);
        Assert.EndsWith("}", first);
        Assert.Equal(real.Length, first.Length);
    }

    [Fact]
    public void MarkFlag_DifferentContainersProduceDifferentMarks()
    {
        var real = "flag{550e8400-e29b-41d4-a716-446655440000}";

        var left = AiChallengeCanaryService.MarkFlag(real, "aaaa0000aaaa0000aaaa0000aaaa0000");
        var right = AiChallengeCanaryService.MarkFlag(real, "bbbb1111bbbb1111bbbb1111bbbb1111");

        Assert.NotEqual(left, right);
        Assert.NotEqual(real, left);
        Assert.NotEqual(real, right);
    }

    [Fact]
    public void MarkFlag_WithoutHexCharactersStillDiffers()
    {
        var real = "flag{some-plain-text-flag}";
        var marked = AiChallengeCanaryService.MarkFlag(real, "0123456789abcdef0123456789abcdef");

        Assert.NotEqual(real, marked);
        Assert.Equal(real.Length, marked.Length);
        Assert.StartsWith("flag{", marked);
    }

    [Fact]
    public void MarkFlag_WithoutBracesStillDiffers()
    {
        var real = "plainflag";
        var marked = AiChallengeCanaryService.MarkFlag(real, "0123456789abcdef0123456789abcdef");

        Assert.NotEqual(real, marked);
    }

    [Fact]
    public void IsMarkedFlag_AcceptsGeneratedMarkAndRejectsOthers()
    {
        var real = "flag{550e8400-e29b-41d4-a716-446655440000}";
        var seed = "c001c0dec001c0dec001c0dec001c0de";
        var marked = AiChallengeCanaryService.MarkFlag(real, seed);

        Assert.True(AiChallengeCanaryService.IsMarkedFlag(real, seed, marked));
        Assert.False(AiChallengeCanaryService.IsMarkedFlag(real, seed, real));
        Assert.False(AiChallengeCanaryService.IsMarkedFlag(real, seed, "flag{00000000-0000-0000-0000-000000000000}"));
        Assert.False(AiChallengeCanaryService.IsMarkedFlag(real, seed, string.Empty));
    }

    [Fact]
    public void CreateSubmissionEventId_IsDeterministicAndNonEmpty()
    {
        var service = CreateService();

        var first = service.CreateSubmissionEventId(42);
        var second = service.CreateSubmissionEventId(42);

        Assert.Equal(first, second);
        Assert.NotEqual(Guid.Empty, first);
        Assert.NotEqual(first, service.CreateSubmissionEventId(43));
    }
}
