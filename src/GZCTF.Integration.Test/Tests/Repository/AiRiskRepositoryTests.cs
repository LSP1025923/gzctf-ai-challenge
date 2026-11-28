using GZCTF.Hubs;
using GZCTF.Hubs.Clients;
using GZCTF.Integration.Test.Base;
using GZCTF.Models;
using GZCTF.Models.Data;
using GZCTF.Models.Internal;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories;
using GZCTF.Services;
using GZCTF.Utils;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace GZCTF.Integration.Test.Tests.Repository;

[Collection(nameof(IntegrationTestCollection))]
public class AiRiskRepositoryTests(GZCTFApplicationFactory factory)
{
    [Fact]
    public async Task Ingest_IsIdempotentAndCorrelatesDelayedObservation()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, $"risk{suffix}", "Test1234!");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, $"risk-team-{suffix}");
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"risk-game-{suffix}");
        var challenge = await TestDataSeeder.CreateStaticChallengeAsync(
            factory.Services, game.Id, $"risk-challenge-{suffix}", $"flag{{{suffix}}}");
        var participation = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, user.Id);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repository = CreateRepository(scope.ServiceProvider, context);

        var submittedAt = DateTimeOffset.UtcNow;
        var submission = new Submission
        {
            Answer = challenge.Flag,
            Status = AnswerResult.Accepted,
            SubmitTimeUtc = submittedAt,
            UserId = user.Id,
            TeamId = team.Id,
            ParticipationId = participation.Id,
            GameId = game.Id,
            ChallengeId = challenge.Id
        };
        context.Submissions.Add(submission);
        await context.SaveChangesAsync();
        context.FirstSolves.Add(new FirstSolve
        {
            ParticipationId = participation.Id,
            ChallengeId = challenge.Id,
            SubmissionId = submission.Id
        });
        await context.SaveChangesAsync();

        var eventId = Guid.NewGuid();
        AiTrafficBatchModel batch = new()
        {
            CollectorId = $"collector-{suffix}",
            Events =
            [
                new()
                {
                    EventId = eventId,
                    ParticipationId = participation.Id,
                    UserId = user.Id,
                    ObservedAtUtc = submittedAt.AddMinutes(-1),
                    DestinationHost = "api.openai.com",
                    Protocol = "tls",
                    DestinationPort = 443,
                    BytesSent = 1024,
                    BytesReceived = 4096
                }
            ]
        };

        var accepted = await repository.IngestAsync(game.Id, batch);
        Assert.Equal(1, accepted.Accepted);

        var duplicate = await repository.IngestAsync(game.Id, batch);
        Assert.Equal(1, duplicate.Duplicates);

        batch.Events[0].BytesSent++;
        var conflict = await repository.IngestAsync(game.Id, batch);
        Assert.Equal(1, conflict.Conflicts);

        var risk = await context.AiRiskEvents.AsNoTracking().SingleAsync(e => e.ExternalEventId == eventId);
        Assert.Equal(AiRiskEvidenceType.NetworkDomain, risk.EvidenceType);
        Assert.Equal("openai.com", risk.Indicator);
        Assert.Equal(submission.Id, risk.SubmissionId);
        Assert.Equal(challenge.Id, risk.ChallengeId);
        Assert.Equal(80, risk.Score);
        Assert.Equal(AiRiskLevel.High, risk.Level);
        Assert.Contains("SUBMISSION_CORRELATION", risk.Reasons);
    }

    [Fact]
    public async Task CorrelateAcceptedSubmission_UpdatesEarlierMatchingRisk()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, $"risk{suffix}", "Test1234!");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, $"risk-team-{suffix}");
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"risk-game-{suffix}");
        var challenge = await TestDataSeeder.CreateStaticChallengeAsync(
            factory.Services, game.Id, $"risk-challenge-{suffix}", $"flag{{{suffix}}}");
        var participation = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, user.Id);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repository = CreateRepository(scope.ServiceProvider, context);
        var observedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var eventId = Guid.NewGuid();

        var accepted = await repository.IngestAsync(game.Id, new()
        {
            CollectorId = $"collector-{suffix}",
            Events =
            [
                new()
                {
                    EventId = eventId,
                    ParticipationId = participation.Id,
                    UserId = user.Id,
                    ObservedAtUtc = observedAt,
                    DestinationHost = "api.openai.com",
                    Protocol = "tls",
                    DestinationPort = 443,
                    BytesSent = 1024,
                    BytesReceived = 4096
                }
            ]
        });
        Assert.Equal(1, accepted.Accepted);

        var submission = new Submission
        {
            Answer = challenge.Flag,
            Status = AnswerResult.Accepted,
            SubmitTimeUtc = observedAt.AddMinutes(1),
            UserId = user.Id,
            TeamId = team.Id,
            ParticipationId = participation.Id,
            GameId = game.Id,
            ChallengeId = challenge.Id
        };
        context.Submissions.Add(submission);
        await context.SaveChangesAsync();
        context.FirstSolves.Add(new()
        {
            ParticipationId = participation.Id,
            ChallengeId = challenge.Id,
            SubmissionId = submission.Id
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await repository.CorrelateAcceptedSubmissionAsync(submission.Id);

        var risk = await context.AiRiskEvents.AsNoTracking().SingleAsync(e => e.ExternalEventId == eventId);
        Assert.Equal(submission.Id, risk.SubmissionId);
        Assert.Equal(challenge.Id, risk.ChallengeId);
        Assert.Equal(80, risk.Score);
        Assert.Equal(AiRiskLevel.High, risk.Level);
        Assert.Equal(2, risk.Version);
        Assert.Contains("SUBMISSION_CORRELATION", risk.Reasons);
    }

    [Fact]
    public async Task CorrelateAcceptedSubmission_DoesNotLinkDifferentExplicitUser()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var submitter = await TestDataSeeder.CreateUserAsync(factory.Services, $"submit{suffix}", "Test1234!");
        var observer = await TestDataSeeder.CreateUserAsync(factory.Services, $"observe{suffix}", "Test1234!");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, submitter.Id, $"risk-team-{suffix}");
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"risk-game-{suffix}");
        var challenge = await TestDataSeeder.CreateStaticChallengeAsync(
            factory.Services, game.Id, $"risk-challenge-{suffix}", $"flag{{{suffix}}}");
        var participation = await TestDataSeeder.JoinGameAsync(
            factory.Services, game.Id, team.Id, submitter.Id);
        await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, observer.Id);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repository = CreateRepository(scope.ServiceProvider, context);
        var observedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        var eventId = Guid.NewGuid();

        var accepted = await repository.IngestAsync(game.Id, new()
        {
            CollectorId = $"collector-{suffix}",
            Events =
            [
                new()
                {
                    EventId = eventId,
                    ParticipationId = participation.Id,
                    UserId = observer.Id,
                    ObservedAtUtc = observedAt,
                    DestinationHost = "api.openai.com",
                    Protocol = "tls",
                    DestinationPort = 443,
                    BytesSent = 1024,
                    BytesReceived = 4096
                }
            ]
        });
        Assert.Equal(1, accepted.Accepted);

        var submission = new Submission
        {
            Answer = challenge.Flag,
            Status = AnswerResult.Accepted,
            SubmitTimeUtc = observedAt.AddMinutes(1),
            UserId = submitter.Id,
            TeamId = team.Id,
            ParticipationId = participation.Id,
            GameId = game.Id,
            ChallengeId = challenge.Id
        };
        context.Submissions.Add(submission);
        await context.SaveChangesAsync();
        context.FirstSolves.Add(new()
        {
            ParticipationId = participation.Id,
            ChallengeId = challenge.Id,
            SubmissionId = submission.Id
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await repository.CorrelateAcceptedSubmissionAsync(submission.Id);

        var risk = await context.AiRiskEvents.AsNoTracking().SingleAsync(e => e.ExternalEventId == eventId);
        Assert.Null(risk.SubmissionId);
        Assert.Null(risk.ChallengeId);
        Assert.Equal(45, risk.Score);
        Assert.Equal(AiRiskLevel.Medium, risk.Level);
        Assert.Equal(1, risk.Version);
        Assert.DoesNotContain("SUBMISSION_CORRELATION", risk.Reasons);
    }

    [Fact]
    public async Task Ingest_RejectsNullEventWithoutThrowing()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"risk-game-{suffix}");

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repository = CreateRepository(scope.ServiceProvider, context);

        var result = await repository.IngestAsync(game.Id, new()
        {
            CollectorId = $"collector-{suffix}",
            Events = [null!]
        });

        Assert.Equal(1, result.Rejected);
        Assert.Equal(0, result.Accepted);
        var error = Assert.Single(result.Errors);
        Assert.Equal(0, error.Index);
        Assert.Equal(Guid.Empty, error.EventId);
        Assert.Equal("event_required", error.Code);
    }

    [Fact]
    public async Task ChallengeSignal_IsBoundToContainerAndAttributedToTeam()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, $"trap{suffix}", "Test1234!");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, $"trap-team-{suffix}");
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"trap-game-{suffix}");
        var challenge = await TestDataSeeder.CreateStaticChallengeAsync(
            factory.Services, game.Id, $"trap-challenge-{suffix}", $"flag{{{suffix}}}");
        var participation = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, user.Id);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var instance = await context.GameInstances.SingleAsync(i =>
            i.ParticipationId == participation.Id && i.ChallengeId == challenge.Id);
        var container = new Container
        {
            Id = Guid.NewGuid(),
            Image = "challenge:test",
            ContainerId = $"runtime-{suffix}",
            Status = ContainerStatus.Running,
            IsProxy = true,
            IP = "127.0.0.1",
            Port = 8080,
            StartedAt = DateTimeOffset.UtcNow,
            ExpectStopAt = DateTimeOffset.UtcNow.AddHours(1)
        };
        context.Containers.Add(container);
        await context.SaveChangesAsync();
        instance.ContainerId = container.Id;
        await context.SaveChangesAsync();

        var repository = CreateRepository(scope.ServiceProvider, context);
        var proof = new AiChallengeTrapProof(
            game.Id,
            participation.Id,
            challenge.Id,
            container.Id,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60);
        var observedAt = DateTimeOffset.FromUnixTimeMilliseconds(
            DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds());

        await repository.RecordChallengeSignalAsync(AiRiskEvidenceType.AgentHeader, proof, observedAt);
        await repository.RecordChallengeSignalAsync(AiRiskEvidenceType.AgentHeader,
            proof with { IssuedBucket = proof.IssuedBucket + 1 }, observedAt.AddSeconds(1));

        var risk = await context.AiRiskEvents.AsNoTracking().SingleAsync(e =>
            e.GameId == game.Id && e.EvidenceType == AiRiskEvidenceType.AgentHeader);
        Assert.Equal(participation.Id, risk.ParticipationId);
        Assert.Equal(challenge.Id, risk.ChallengeId);
        Assert.Null(risk.UserId);
        Assert.True(risk.AttributionAmbiguous);
        Assert.Equal("challenge-agent-header", risk.Indicator);
        Assert.Equal(observedAt, risk.ObservedAtUtc);
        Assert.Contains("CHALLENGE_AGENT_SELF_IDENTIFIED", risk.Reasons);
    }

    [Fact]
    public async Task ChallengeSignal_CorrelatesSubmissionThatWonTheAdvisoryLockRace()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, $"race{suffix}", "Test1234!");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, $"race-team-{suffix}");
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"race-game-{suffix}");
        var challenge = await TestDataSeeder.CreateStaticChallengeAsync(
            factory.Services, game.Id, $"race-challenge-{suffix}", $"flag{{{suffix}}}");
        var participation = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, user.Id);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var instance = await context.GameInstances.SingleAsync(i =>
            i.ParticipationId == participation.Id && i.ChallengeId == challenge.Id);
        var container = new Container
        {
            Id = Guid.NewGuid(),
            Image = "challenge:test",
            ContainerId = $"runtime-{suffix}",
            Status = ContainerStatus.Running,
            IsProxy = true,
            IP = "127.0.0.1",
            Port = 8080,
            StartedAt = DateTimeOffset.UtcNow,
            ExpectStopAt = DateTimeOffset.UtcNow.AddHours(1)
        };
        context.Containers.Add(container);
        await context.SaveChangesAsync();
        instance.ContainerId = container.Id;
        await context.SaveChangesAsync();

        var observedAt = DateTimeOffset.FromUnixTimeMilliseconds(
            DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds());
        var submission = new Submission
        {
            Answer = challenge.Flag,
            Status = AnswerResult.Accepted,
            SubmitTimeUtc = observedAt.AddSeconds(30),
            UserId = user.Id,
            TeamId = team.Id,
            ParticipationId = participation.Id,
            GameId = game.Id,
            ChallengeId = challenge.Id
        };
        context.Submissions.Add(submission);
        await context.SaveChangesAsync();
        context.FirstSolves.Add(new FirstSolve
        {
            ParticipationId = participation.Id,
            ChallengeId = challenge.Id,
            SubmissionId = submission.Id
        });
        await context.SaveChangesAsync();

        var proof = new AiChallengeTrapProof(
            game.Id,
            participation.Id,
            challenge.Id,
            container.Id,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60);
        var repository = CreateRepository(scope.ServiceProvider, context);

        await repository.RecordChallengeSignalAsync(
            AiRiskEvidenceType.Honeypot, proof, observedAt);

        var risk = await context.AiRiskEvents.AsNoTracking().SingleAsync(e =>
            e.GameId == game.Id && e.EvidenceType == AiRiskEvidenceType.Honeypot);
        Assert.Equal(observedAt, risk.ObservedAtUtc);
        Assert.Equal(submission.Id, risk.SubmissionId);
        Assert.Equal(challenge.Id, risk.ChallengeId);
        Assert.Equal(100, risk.Score);
        Assert.Contains("SUBMISSION_CORRELATION", risk.Reasons);
    }


    [Fact]
    public async Task RecordCanaryFlagSubmission_CreatesHighConfidenceEventAndIsIdempotent()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, $"risk{suffix}", "Test1234!");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, $"risk-team-{suffix}");
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"risk-game-{suffix}");
        var challenge = await TestDataSeeder.CreateStaticChallengeAsync(
            factory.Services, game.Id, $"risk-challenge-{suffix}", $"flag{{{suffix}}}");
        var participation = await TestDataSeeder.JoinGameAsync(factory.Services, game.Id, team.Id, user.Id);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repository = CreateRepository(scope.ServiceProvider, context);

        var submission = new Submission
        {
            Answer = $"flag{{{suffix}}}",
            Status = AnswerResult.Accepted,
            SubmitTimeUtc = DateTimeOffset.UtcNow,
            UserId = user.Id,
            TeamId = team.Id,
            ParticipationId = participation.Id,
            GameId = game.Id,
            ChallengeId = challenge.Id
        };
        context.Submissions.Add(submission);
        await context.SaveChangesAsync();

        await repository.RecordCanaryFlagSubmissionAsync(submission);
        await repository.RecordCanaryFlagSubmissionAsync(submission);

        var events = await context.AiRiskEvents.AsNoTracking()
            .Where(e => e.SubmissionId == submission.Id).ToListAsync();
        var risk = Assert.Single(events);
        Assert.Equal(AiRiskEvidenceType.CanaryFlag, risk.EvidenceType);
        Assert.Equal(100, risk.Score);
        Assert.Equal(AiRiskLevel.High, risk.Level);
        Assert.Contains("CHALLENGE_CANARY_FLAG_SUBMITTED", risk.Reasons);
        Assert.Equal(user.Id, risk.UserId);
        Assert.False(risk.AttributionAmbiguous);
        Assert.Equal(challenge.Id, risk.ChallengeId);
        Assert.Equal(participation.Id, risk.ParticipationId);
        Assert.DoesNotContain(submission.Answer, risk.Indicator, StringComparison.Ordinal);
    }
    private static AiRiskRepository CreateRepository(IServiceProvider services, AppDbContext context)
    {
        var hub = services.GetRequiredService<IHubContext<MonitorHub, IMonitorClient>>();
        var logger = services.GetRequiredService<ILogger<AiRiskRepository>>();
        var policy = new AiDetectionPolicy
        {
            Enabled = true,
            FingerprintKey = new string('k', 32),
            ProviderDomains = "openai.com",
            BaseScore = 45,
            SubmissionCorrelationScore = 35,
            ChallengeDetectionEnabled = true,
            ChallengeDetectionKey = new string('c', 32)
        };
        var options = Options.Create(policy);
        var evaluator = new AiRiskEvaluator(options);
        var challengeTrap = new AiChallengeTrapService(options);
        var canaryService = new AiChallengeCanaryService(options);
        return new(context, evaluator, challengeTrap, canaryService, hub, logger);
    }
}
