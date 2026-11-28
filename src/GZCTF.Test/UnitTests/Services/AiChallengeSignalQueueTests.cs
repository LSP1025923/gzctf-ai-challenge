using System;
using System.Threading.Tasks;
using GZCTF.Services;
using GZCTF.Utils;
using Xunit;

namespace GZCTF.Test.UnitTests.Services;

public class AiChallengeSignalQueueTests
{
    private static readonly AiChallengeTrapProof Proof = new(1, 2, 3, Guid.NewGuid(), 4);

    [Fact]
    public async Task TryEnqueue_WhenCapacityIsAvailable_PreservesSignal()
    {
        var queue = new AiChallengeSignalQueue(1);
        var observedAt = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof, observedAt));

        var signal = await queue.Reader.ReadAsync();
        Assert.Equal(AiRiskEvidenceType.AgentHeader, signal.EvidenceType);
        Assert.Equal(Proof, signal.Proof);
        Assert.Equal(observedAt, signal.ObservedAtUtc);
        Assert.Equal(0, queue.TakeDroppedCount());
    }

    [Fact]
    public void TryEnqueue_WhenQueueIsFull_DoesNotBlockAndCountsDrop()
    {
        var queue = new AiChallengeSignalQueue(1);

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.False(queue.TryEnqueue(AiRiskEvidenceType.Honeypot, Proof));
        Assert.Equal(1, queue.TakeDroppedCount());
        Assert.Equal(0, queue.TakeDroppedCount());
    }

    [Fact]
    public void TryEnqueue_DuplicatePendingSignalIsAcceptedWithoutUsingCapacity()
    {
        var queue = new AiChallengeSignalQueue(1);

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.True(queue.Reader.TryRead(out _));
        Assert.False(queue.Reader.TryRead(out _));
        Assert.Equal(0, queue.TakeDroppedCount());
    }

    [Fact]
    public void Complete_WhenPersistenceFails_AllowsSignalToBeRetried()
    {
        var queue = new AiChallengeSignalQueue(1);
        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.True(queue.Reader.TryRead(out var failed));

        queue.Complete(failed!, persisted: false);

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.True(queue.Reader.TryRead(out _));
    }

    [Fact]
    public void Complete_RecentDeduplicationIsBounded()
    {
        var queue = new AiChallengeSignalQueue(2, recentCapacity: 1);
        var otherProof = Proof with { ContainerId = Guid.NewGuid() };

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.True(queue.Reader.TryRead(out var first));
        queue.Complete(first!, persisted: true);

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.False(queue.Reader.TryRead(out _));

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, otherProof));
        Assert.True(queue.Reader.TryRead(out var second));
        queue.Complete(second!, persisted: true);

        Assert.True(queue.TryEnqueue(AiRiskEvidenceType.AgentHeader, Proof));
        Assert.True(queue.Reader.TryRead(out _));
    }
}
