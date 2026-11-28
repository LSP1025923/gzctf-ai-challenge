using System.Collections.Concurrent;
using System.Threading.Channels;
using GZCTF.Repositories.Interface;

namespace GZCTF.Services;

/// <summary>
/// Non-blocking handoff from challenge traffic inspection to risk persistence.
/// </summary>
public sealed class AiChallengeSignalQueue
{
    private const int DefaultCapacity = 1024;
    private const int DefaultRecentCapacity = 4096;

    private readonly Channel<AiChallengeSignal> _channel;
    private readonly ConcurrentDictionary<AiChallengeSignalKey, byte> _tracked = new();
    private readonly ConcurrentQueue<AiChallengeSignalKey> _recent = new();
    private readonly int _recentCapacity;
    private long _droppedCount;

    public AiChallengeSignalQueue() : this(DefaultCapacity, DefaultRecentCapacity) { }

    internal AiChallengeSignalQueue(int capacity, int recentCapacity = DefaultRecentCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(recentCapacity);
        _recentCapacity = recentCapacity;
        _channel = Channel.CreateBounded<AiChallengeSignal>(new BoundedChannelOptions(capacity)
        {
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }

    /// <summary>
    /// Attempts to enqueue a signal without waiting for storage or queue capacity.
    /// </summary>
    public bool TryEnqueue(AiRiskEvidenceType evidenceType, AiChallengeTrapProof proof)
        => TryEnqueue(evidenceType, proof, DateTimeOffset.UtcNow);

    internal bool TryEnqueue(AiRiskEvidenceType evidenceType, AiChallengeTrapProof proof,
        DateTimeOffset observedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(proof);
        var key = new AiChallengeSignalKey(proof.ContainerId, evidenceType);

        // Returning success for an already tracked key makes this operation idempotent for callers.
        if (!_tracked.TryAdd(key, 0))
            return true;

        if (_channel.Writer.TryWrite(new(evidenceType, proof, observedAtUtc.ToUniversalTime())))
            return true;

        _tracked.TryRemove(key, out _);
        Interlocked.Increment(ref _droppedCount);
        return false;
    }

    internal ChannelReader<AiChallengeSignal> Reader => _channel.Reader;

    internal long TakeDroppedCount() => Interlocked.Exchange(ref _droppedCount, 0);

    internal void Complete(AiChallengeSignal signal, bool persisted)
    {
        var key = signal.Key;
        if (!persisted || _recentCapacity == 0)
        {
            _tracked.TryRemove(key, out _);
            return;
        }

        _recent.Enqueue(key);
        while (_recent.Count > _recentCapacity && _recent.TryDequeue(out var expired))
            _tracked.TryRemove(expired, out _);
    }
}

internal readonly record struct AiChallengeSignalKey(Guid ContainerId, AiRiskEvidenceType EvidenceType);

internal sealed record AiChallengeSignal(
    AiRiskEvidenceType EvidenceType,
    AiChallengeTrapProof Proof,
    DateTimeOffset ObservedAtUtc)
{
    public AiChallengeSignalKey Key => new(Proof.ContainerId, EvidenceType);
}

internal sealed class AiChallengeSignalWorker(
    AiChallengeSignalQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<AiChallengeSignalWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var signal in queue.Reader.ReadAllAsync(stoppingToken))
            {
                ReportDroppedSignals();
                var persisted = false;
                try
                {
                    persisted = await PersistAsync(signal, stoppingToken);
                }
                finally
                {
                    queue.Complete(signal, persisted);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal hosted-service shutdown.
        }
        finally
        {
            ReportDroppedSignals();
        }
    }

    private async Task<bool> PersistAsync(AiChallengeSignal signal, CancellationToken token)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IAiRiskRepository>();
                await repository.RecordChallengeSignalAsync(
                    signal.EvidenceType, signal.Proof, signal.ObservedAtUtc, token);
                await TryArmCanaryAsync(scope.ServiceProvider, signal.Proof, token);
                return true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < MaxAttempts)
            {
                logger.LogWarning(ex,
                    "Failed to persist challenge AI signal for container {ContainerId}; retry {Attempt}/{MaxAttempts}",
                    signal.Proof.ContainerId, attempt + 1, MaxAttempts);
                await Task.Delay(RetryDelays[attempt - 1], token);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to persist challenge AI signal for container {ContainerId} after {MaxAttempts} attempts",
                    signal.Proof.ContainerId, MaxAttempts);
                return false;
            }
        }

        return false;
    }

    private async Task TryArmCanaryAsync(IServiceProvider serviceProvider,
        AiChallengeTrapProof proof, CancellationToken token)
    {
        try
        {
            var canary = serviceProvider.GetService<AiChallengeCanaryService>();
            var executor = serviceProvider.GetService<AiChallengeFlagSwapExecutor>();
            if (canary is not { Enabled: true } || executor is null)
                return;

            var containerRepository = serviceProvider.GetRequiredService<IContainerRepository>();
            var container = await containerRepository.GetContainerWithInstanceById(proof.ContainerId, token);
            if (container is not { ContainerId.Length: > 0 } ||
                container.GameInstance?.FlagContext?.Flag is not { Length: > 0 } flag)
                return;

            var marked = AiChallengeCanaryService.MarkFlag(flag, container.ContainerId);
            await executor.TrySwapFlagAsync(container.ContainerId, marked, token);
        }
        catch (Exception ex)
        {
            // Arming must never disturb signal persistence or challenge traffic.
            logger.LogWarning(ex, "Failed to arm canary flag for container {ContainerId}",
                proof.ContainerId);
        }
    }


    private void ReportDroppedSignals()
    {
        var count = queue.TakeDroppedCount();
        if (count > 0)
            logger.LogWarning("Dropped {Count} challenge AI signals because the persistence queue was full", count);
    }
}
