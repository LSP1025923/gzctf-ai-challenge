using System.Security.Cryptography;
using GZCTF.Hubs;
using GZCTF.Hubs.Clients;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories.Interface;
using GZCTF.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GZCTF.Repositories;

public class AiRiskRepository(
    AppDbContext context,
    AiRiskEvaluator evaluator,
    AiChallengeTrapService challengeTrap,
    AiChallengeCanaryService canaryService,
    IHubContext<MonitorHub, IMonitorClient> hub,
    ILogger<AiRiskRepository> logger) : RepositoryBase(context), IAiRiskRepository
{
    public async Task<AiTrafficIngestResultModel> IngestAsync(int gameId, AiTrafficBatchModel batch,
        CancellationToken token = default)
    {
        AiTrafficIngestResultModel result = new();
        if (!evaluator.Enabled)
        {
            for (var i = 0; i < batch.Events.Count; i++)
                Reject(result, i, batch.Events[i]?.EventId ?? Guid.Empty, "detection_disabled");
            return result;
        }

        var game = await Context.Games.AsNoTracking().SingleOrDefaultAsync(g => g.Id == gameId, token);

        if (game is null)
        {
            for (var i = 0; i < batch.Events.Count; i++)
                Reject(result, i, batch.Events[i]?.EventId ?? Guid.Empty, "game_not_found");
            return result;
        }

        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < batch.Events.Count; index++)
        {
            var observation = batch.Events[index];
            if (observation is null)
            {
                Reject(result, index, Guid.Empty, "event_required");
                continue;
            }

            if (observation.EventId == Guid.Empty)
            {
                Reject(result, index, observation.EventId, "event_id_required");
                continue;
            }

            if (observation.ParticipationId <= 0 || observation.DestinationPort is < 1 or > 65535 ||
                observation.BytesSent < 0 || observation.BytesReceived < 0 ||
                string.IsNullOrWhiteSpace(observation.Protocol) || observation.Protocol.Length > 16 ||
                observation.Protocol.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
            {
                Reject(result, index, observation.EventId, "invalid_network_metadata");
                continue;
            }

            if (observation.AttributionAmbiguous && observation.UserId is not null)
            {
                Reject(result, index, observation.EventId, "ambiguous_user_not_allowed");
                continue;
            }

            if (!evaluator.IsTimestampAllowed(observation.ObservedAtUtc, now) ||
                observation.ObservedAtUtc < game.StartTimeUtc || observation.ObservedAtUtc >= game.EndTimeUtc)
            {
                Reject(result, index, observation.EventId, "timestamp_out_of_range");
                continue;
            }

            var participation = await Context.Participations
                .Include(p => p.Team)
                .SingleOrDefaultAsync(p => p.Id == observation.ParticipationId && p.GameId == gameId, token);
            if (participation is null)
            {
                Reject(result, index, observation.EventId, "participation_not_found");
                continue;
            }

            if (participation.Status != ParticipationStatus.Accepted)
            {
                Reject(result, index, observation.EventId, "participation_not_active");
                continue;
            }

            if (observation.UserId is { } userId &&
                !await Context.UserParticipations.AnyAsync(p =>
                    p.GameId == gameId && p.ParticipationId == participation.Id && p.UserId == userId, token))
            {
                Reject(result, index, observation.EventId, "user_not_in_participation");
                continue;
            }

            if (!evaluator.TryEvaluate(observation, out var evaluation, out var evaluationCode))
            {
                if (evaluationCode == "not_ai_provider")
                    result.Ignored++;
                else
                    Reject(result, index, observation.EventId, evaluationCode);
                continue;
            }

            var existing = await Context.AiRiskEvents.AsNoTracking()
                .SingleOrDefaultAsync(e =>
                    e.CollectorId == batch.CollectorId && e.ExternalEventId == observation.EventId, token);
            if (existing is not null)
            {
                AddDuplicateOrConflict(result, index, observation.EventId, existing.Fingerprint,
                    evaluation.Fingerprint, existing.GameId == gameId);
                continue;
            }

            await using var transaction = await Context.Database.BeginTransactionAsync(token);
            await Context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0}, {1})",
                [gameId, participation.Id], cancellationToken: token);

            // Recheck after taking the lock. The first check is only a fast path for ordinary retries.
            existing = await Context.AiRiskEvents.AsNoTracking()
                .SingleOrDefaultAsync(e =>
                    e.CollectorId == batch.CollectorId && e.ExternalEventId == observation.EventId, token);
            if (existing is not null)
            {
                await transaction.RollbackAsync(token);
                AddDuplicateOrConflict(result, index, observation.EventId, existing.Fingerprint,
                    evaluation.Fingerprint, existing.GameId == gameId);
                continue;
            }

            var risk = new AiRiskEvent
            {
                CollectorId = batch.CollectorId,
                ExternalEventId = observation.EventId,
                Fingerprint = evaluation.Fingerprint,
                EvidenceType = AiRiskEvidenceType.NetworkDomain,
                Indicator = evaluation.MatchedDomain,
                Protocol = observation.Protocol.ToLowerInvariant(),
                DestinationPort = observation.DestinationPort,
                BytesSent = observation.BytesSent,
                BytesReceived = observation.BytesReceived,
                ObservedAtUtc = observation.ObservedAtUtc.ToUniversalTime(),
                ReceivedAtUtc = now,
                AttributionAmbiguous = observation.AttributionAmbiguous || observation.UserId is null,
                Score = evaluation.Score,
                Level = evaluation.Level,
                Reasons = evaluation.Reasons,
                GameId = gameId,
                ParticipationId = participation.Id,
                UserId = observation.UserId
            };

            var correlatedSubmission = await FindCorrelatedSubmissionAsync(risk, token);
            if (correlatedSubmission is not null)
                ApplySubmissionCorrelation(risk, correlatedSubmission, false);

            Context.AiRiskEvents.Add(risk);
            try
            {
                await Context.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                               { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await transaction.RollbackAsync(token);
                Context.Entry(risk).State = EntityState.Detached;
                existing = await Context.AiRiskEvents.AsNoTracking()
                    .SingleAsync(e =>
                        e.CollectorId == batch.CollectorId && e.ExternalEventId == observation.EventId, token);
                AddDuplicateOrConflict(result, index, observation.EventId, existing.Fingerprint,
                    evaluation.Fingerprint, existing.GameId == gameId);
                continue;
            }

            result.Accepted++;
            var model = await GetEventModelAsync(risk.Id, token);
            if (model is not null)
                await BroadcastAsync(gameId, model);
        }

        return result;
    }

    public async Task<(AiRiskEventModel[] Events, int Total)> GetEventsAsync(int gameId, AiRiskStatus? status,
        int count, int skip, CancellationToken token = default)
    {
        var query = EventQuery().Where(e => e.GameId == gameId);
        if (status is not null)
            query = query.Where(e => e.Status == status.Value);

        var total = await query.CountAsync(token);
        var events = await query.OrderByDescending(e => e.ObservedAtUtc).ThenByDescending(e => e.Id)
            .Skip(skip).Take(count).ToArrayAsync(token);
        return (events.Select(AiRiskEventModel.FromEvent).ToArray(), total);
    }

    public async Task<AiRiskClientProfileModel[]> GetClientProfilesAsync(int gameId,
        CancellationToken token = default)
    {
        var events = await EventQuery()
            .Where(e => e.GameId == gameId)
            .OrderBy(e => e.ObservedAtUtc)
            .ToArrayAsync(token);

        return events
            .GroupBy(e => e.ParticipationId)
            .Select(group =>
            {
                var eventsInGroup = group.ToArray();
                var first = eventsInGroup[0];
                return new AiRiskClientProfileModel
                {
                    ParticipationId = first.ParticipationId,
                    Team = TeamModel.FromTeam(first.Participation.Team),
                    EvidenceCounts = eventsInGroup
                        .GroupBy(e => e.EvidenceType.ToString())
                        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
                    Indicators = eventsInGroup.Select(e => e.Indicator).Distinct(StringComparer.Ordinal).ToList(),
                    TotalScore = eventsInGroup.Sum(e => e.Score),
                    PendingCount = eventsInGroup.Count(e => e.Status == AiRiskStatus.Pending),
                    StrongCount = eventsInGroup.Count(e => (byte)e.EvidenceType <= (byte)AiRiskEvidenceType.CanaryFlag),
                    LastObservedUtc = eventsInGroup.Max(e => e.ObservedAtUtc)
                };
            })
            .OrderByDescending(p => p.TotalScore)
            .ThenBy(p => p.ParticipationId)
            .ToArray();
    }

    public async Task<AiRiskReviewResult> ReviewAsync(int gameId, int eventId, AiRiskReviewModel review,
        Guid reviewerId, CancellationToken token = default)
    {
        var participationId = await Context.AiRiskEvents.AsNoTracking()
            .Where(e => e.Id == eventId && e.GameId == gameId)
            .Select(e => (int?)e.ParticipationId)
            .SingleOrDefaultAsync(token);
        if (participationId is null)
            return new(AiRiskReviewResultType.NotFound);

        await using var transaction = await Context.Database.BeginTransactionAsync(token);
        await Context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0}, {1})",
            [gameId, participationId.Value], cancellationToken: token);

        var risk = await EventQuery(false)
            .SingleOrDefaultAsync(e => e.Id == eventId && e.GameId == gameId, token);
        if (risk is null)
            return new(AiRiskReviewResultType.NotFound);
        if (risk.Version != review.Version)
            return new(AiRiskReviewResultType.Conflict);

        Context.Entry(risk).Property(e => e.Version).OriginalValue = review.Version;
        risk.Status = review.Status;
        risk.ReviewNote = review.Note.Trim();
        risk.ReviewerId = reviewerId;
        risk.ReviewedAtUtc = DateTimeOffset.UtcNow;
        risk.Version++;

        try
        {
            await Context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(AiRiskReviewResultType.Conflict);
        }

        var model = await GetEventModelAsync(risk.Id, token);
        if (model is not null)
            await BroadcastAsync(gameId, model);
        return new(AiRiskReviewResultType.Updated, model);
    }

    public async Task CorrelateAcceptedSubmissionAsync(int submissionId, CancellationToken token = default)
    {
        if (!evaluator.Enabled && !challengeTrap.Enabled)
            return;

        await using var transaction = await Context.Database.BeginTransactionAsync(token);
        var submission = await Context.Submissions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == submissionId && s.Status == AnswerResult.Accepted &&
                                       Context.FirstSolves.Any(fs => fs.SubmissionId == s.Id), token);
        if (submission is null)
            return;

        await Context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0}, {1})",
            [submission.GameId, submission.ParticipationId], cancellationToken: token);

        var windowStart = submission.SubmitTimeUtc.AddMinutes(-evaluator.CorrelationWindowMinutes);
        var risks = await Context.AiRiskEvents.Where(e =>
                e.GameId == submission.GameId && e.ParticipationId == submission.ParticipationId &&
                e.SubmissionId == null &&
                (e.ChallengeId == null || e.ChallengeId == submission.ChallengeId) &&
                (e.UserId == null || e.UserId == submission.UserId) &&
                e.ObservedAtUtc >= windowStart && e.ObservedAtUtc <= submission.SubmitTimeUtc)
            .ToArrayAsync(token);

        if (risks.Length == 0)
        {
            await transaction.CommitAsync(token);
            return;
        }

        foreach (var risk in risks)
            ApplySubmissionCorrelation(risk, submission);

        await Context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        foreach (var risk in risks)
        {
            var model = await GetEventModelAsync(risk.Id, token);
            if (model is not null)
                await BroadcastAsync(submission.GameId, model);
        }
    }

    public async Task RecordChallengeSignalAsync(AiRiskEvidenceType evidenceType,
        AiChallengeTrapProof proof, DateTimeOffset observedAtUtc, CancellationToken token = default)
    {
        if (!challengeTrap.Enabled ||
            evidenceType is not (AiRiskEvidenceType.AgentHeader or AiRiskEvidenceType.Honeypot))
            return;

        var instance = await Context.Containers.AsNoTracking()
            .Where(c => c.Id == proof.ContainerId && c.GameInstance != null &&
                        c.GameInstance.Participation.Status == ParticipationStatus.Accepted)
            .Select(c => new
            {
                GameId = c.GameInstance!.Challenge.GameId,
                c.GameInstance.ParticipationId,
                c.GameInstance.ChallengeId
            })
            .SingleOrDefaultAsync(token);
        if (instance is null || !AiChallengeTrapService.MatchesContext(
                proof, instance.GameId, instance.ParticipationId, instance.ChallengeId, proof.ContainerId))
            return;

        var eventId = challengeTrap.CreateEventId(evidenceType, proof);
        var collectorId = AiChallengeTrapService.CollectorId;

        if (await Context.AiRiskEvents.AsNoTracking().AnyAsync(e =>
                e.CollectorId == collectorId && e.ExternalEventId == eventId, token))
            return;

        await using var transaction = await Context.Database.BeginTransactionAsync(token);
        await Context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0}, {1})",
            [instance.GameId, instance.ParticipationId], cancellationToken: token);

        if (await Context.AiRiskEvents.AsNoTracking().AnyAsync(e =>
                e.CollectorId == collectorId && e.ExternalEventId == eventId, token))
        {
            await transaction.RollbackAsync(token);
            return;
        }

        var (indicator, reason, score) = evidenceType switch
        {
            AiRiskEvidenceType.AgentHeader =>
                ("challenge-agent-header", "CHALLENGE_AGENT_SELF_IDENTIFIED",
                    challengeTrap.GetScore(AiRiskEvidenceType.AgentHeader)),
            AiRiskEvidenceType.Honeypot =>
                ("challenge-honeypot", "CHALLENGE_HONEYPOT_ACCESSED",
                    challengeTrap.GetScore(AiRiskEvidenceType.Honeypot)),
            _ => throw new ArgumentOutOfRangeException(nameof(evidenceType))
        };

        var receivedAtUtc = DateTimeOffset.UtcNow;
        var risk = new AiRiskEvent
        {
            CollectorId = collectorId,
            ExternalEventId = eventId,
            Fingerprint = challengeTrap.CreateFingerprint(evidenceType, proof),
            EvidenceType = evidenceType,
            Indicator = indicator,
            ObservedAtUtc = observedAtUtc.ToUniversalTime(),
            ReceivedAtUtc = receivedAtUtc,
            AttributionAmbiguous = true,
            Score = score,
            Level = evaluator.GetLevel(score),
            Reasons = [reason],
            GameId = instance.GameId,
            ParticipationId = instance.ParticipationId,
            UserId = null,
            ChallengeId = instance.ChallengeId,
            SubmissionId = null
        };

        var correlatedSubmission = await FindCorrelatedSubmissionAsync(risk, token);
        if (correlatedSubmission is not null)
            ApplySubmissionCorrelation(risk, correlatedSubmission, false);

        Context.AiRiskEvents.Add(risk);
        try
        {
            await Context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(token);
            Context.Entry(risk).State = EntityState.Detached;
            return;
        }

        var model = await GetEventModelAsync(risk.Id, token);
        if (model is not null)
            await BroadcastAsync(instance.GameId, model);
    }

    /// <summary>
    /// Records a high-confidence canary event when a team submits the marked flag variant that
    /// only exists after an agent self-identified on that container. The submitted answer itself
    /// is never stored.
    /// </summary>
    public async Task RecordCanaryFlagSubmissionAsync(Submission submission, CancellationToken token = default)
    {
        if (!challengeTrap.Enabled)
            return;

        var eventId = canaryService.CreateSubmissionEventId(submission.Id);

        if (await Context.AiRiskEvents.AsNoTracking()
                .AnyAsync(e => e.CollectorId == AiChallengeTrapService.CollectorId &&
                    e.ExternalEventId == eventId, token))
            return;

        var risk = new AiRiskEvent
        {
            CollectorId = AiChallengeTrapService.CollectorId,
            ExternalEventId = eventId,
            Fingerprint = eventId.ToString("N").ToLowerInvariant(),
            EvidenceType = AiRiskEvidenceType.CanaryFlag,
            Indicator = "canary-flag-submission",
            ObservedAtUtc = submission.SubmitTimeUtc.ToUniversalTime(),
            ReceivedAtUtc = DateTimeOffset.UtcNow,
            AttributionAmbiguous = submission.UserId is null,
            Score = 100,
            Level = evaluator.GetLevel(100),
            Reasons = ["CHALLENGE_CANARY_FLAG_SUBMITTED"],
            GameId = submission.GameId,
            ParticipationId = submission.ParticipationId,
            UserId = submission.UserId,
            ChallengeId = submission.ChallengeId,
            SubmissionId = submission.Id
        };

        Context.AiRiskEvents.Add(risk);
        try
        {
            await Context.SaveChangesAsync(token);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            Context.Entry(risk).State = EntityState.Detached;
            return;
        }

        var model = await GetEventModelAsync(risk.Id, token);
        if (model is not null)
            await BroadcastAsync(submission.GameId, model);
    }

    private Task<Submission?> FindCorrelatedSubmissionAsync(AiRiskEvent risk, CancellationToken token)
    {
        var windowEnd = risk.ObservedAtUtc.AddMinutes(evaluator.CorrelationWindowMinutes);
        return Context.Submissions.AsNoTracking()
            .Where(s => s.GameId == risk.GameId && s.ParticipationId == risk.ParticipationId &&
                        s.Status == AnswerResult.Accepted && s.SubmitTimeUtc >= risk.ObservedAtUtc &&
                        s.SubmitTimeUtc <= windowEnd && (risk.UserId == null || s.UserId == risk.UserId) &&
                        Context.FirstSolves.Any(fs => fs.SubmissionId == s.Id))
            .OrderBy(s => s.SubmitTimeUtc)
            .FirstOrDefaultAsync(token);
    }

    private void ApplySubmissionCorrelation(AiRiskEvent risk, Submission submission, bool incrementVersion = true)
    {
        risk.SubmissionId = submission.Id;
        risk.ChallengeId = submission.ChallengeId;
        risk.Score = evaluator.CorrelateSubmissionScore(risk.Score);
        risk.Level = evaluator.GetLevel(risk.Score);
        if (!risk.Reasons.Contains("SUBMISSION_CORRELATION", StringComparer.Ordinal))
            risk.Reasons = [..risk.Reasons, "SUBMISSION_CORRELATION"];
        if (incrementVersion)
            risk.Version++;
    }

    private IQueryable<AiRiskEvent> EventQuery(bool noTracking = true)
    {
        var query = Context.AiRiskEvents
            .Include(e => e.Participation).ThenInclude(p => p.Team)
            .Include(e => e.User)
            .Include(e => e.Challenge)
            .Include(e => e.Reviewer)
            .AsSplitQuery();
        return noTracking ? query.AsNoTracking() : query;
    }

    private async Task<AiRiskEventModel?> GetEventModelAsync(int id, CancellationToken token)
    {
        var risk = await EventQuery().SingleOrDefaultAsync(e => e.Id == id, token);
        return risk is null ? null : AiRiskEventModel.FromEvent(risk);
    }

    private async Task BroadcastAsync(int gameId, AiRiskEventModel model)
    {
        try
        {
            await hub.Clients.Group($"Game_{gameId}_Monitor").ReceivedAiRiskEvent(model);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to broadcast AI risk event {RiskEventId}", model.Id);
        }
    }

    private static void Reject(AiTrafficIngestResultModel result, int index, Guid eventId, string code)
    {
        result.Rejected++;
        result.Errors.Add(new(index, eventId, code));
    }

    private static void AddDuplicateOrConflict(AiTrafficIngestResultModel result, int index, Guid eventId,
        string existingFingerprint, string fingerprint, bool sameGame)
    {
        if (sameGame && CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(existingFingerprint), Convert.FromHexString(fingerprint)))
        {
            result.Duplicates++;
            return;
        }

        result.Conflicts++;
        result.Errors.Add(new(index, eventId, "event_id_conflict"));
    }
}
