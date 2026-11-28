using GZCTF.Models.Request.Game;
using GZCTF.Services;

namespace GZCTF.Repositories.Interface;

public interface IAiRiskRepository : IRepository
{
    Task<AiTrafficIngestResultModel> IngestAsync(int gameId, AiTrafficBatchModel batch,
        CancellationToken token = default);

    Task<(AiRiskEventModel[] Events, int Total)> GetEventsAsync(int gameId, AiRiskStatus? status,
        int count, int skip, CancellationToken token = default);

    Task<AiRiskClientProfileModel[]> GetClientProfilesAsync(int gameId, CancellationToken token = default);

    Task<AiRiskReviewResult> ReviewAsync(int gameId, int eventId, AiRiskReviewModel review,
        Guid reviewerId, CancellationToken token = default);

    Task CorrelateAcceptedSubmissionAsync(int submissionId, CancellationToken token = default);

    Task RecordChallengeSignalAsync(AiRiskEvidenceType evidenceType, AiChallengeTrapProof proof,
        DateTimeOffset observedAtUtc, CancellationToken token = default);

    Task RecordCanaryFlagSubmissionAsync(Submission submission, CancellationToken token = default);
}

public enum AiRiskReviewResultType
{
    Updated,
    NotFound,
    Conflict
}

public record AiRiskReviewResult(AiRiskReviewResultType Type, AiRiskEventModel? Event = null);
