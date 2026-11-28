using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace GZCTF.Models.Request.Game;

/// <summary>
/// Privacy-minimized network observation reported by a trusted competition network collector.
/// Request payloads, URLs, DNS answers, and packet contents must not be included.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class AiTrafficObservationModel
{
    public Guid EventId { get; set; }

    public int ParticipationId { get; set; }

    public Guid? UserId { get; set; }

    public DateTimeOffset ObservedAtUtc { get; set; }

    public string DestinationHost { get; set; } = string.Empty;

    public string Protocol { get; set; } = "tls";

    public int DestinationPort { get; set; } = 443;

    public long BytesSent { get; set; }

    public long BytesReceived { get; set; }

    /// <summary>
    /// True when a shared address or other non-unique identity prevents reliable team attribution.
    /// </summary>
    public bool AttributionAmbiguous { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class AiTrafficBatchModel
{
    [Required]
    [MinLength(1)]
    [MaxLength(64)]
    [RegularExpression("^[A-Za-z0-9._-]{1,64}$")]
    public string CollectorId { get; set; } = string.Empty;

    [Required]
    [MinLength(1)]
    [MaxLength(100)]
    public List<AiTrafficObservationModel> Events { get; set; } = [];
}

public record AiTrafficIngestErrorModel(int Index, Guid EventId, string Code);

public class AiTrafficIngestResultModel
{
    public int Accepted { get; set; }
    public int Duplicates { get; set; }
    public int Ignored { get; set; }
    public int Rejected { get; set; }
    public int Conflicts { get; set; }
    public List<AiTrafficIngestErrorModel> Errors { get; set; } = [];
}

public class AiRiskReviewModel
{
    public AiRiskStatus Status { get; set; }

    [Required]
    [MinLength(3)]
    [MaxLength(500)]
    public string Note { get; set; } = string.Empty;

    [Range(1, int.MaxValue)]
    public int Version { get; set; }
}

public record AiRiskChallengeModel(int Id, string Title);

/// <summary>
/// Explainable AI-assisted solving risk signal for manual review.
/// This model never represents an automatic cheating verdict.
/// </summary>
public class AiRiskEventModel
{
    public int Id { get; set; }
    public DateTimeOffset ObservedAtUtc { get; set; }
    public TeamModel Team { get; set; } = null!;
    public string? UserName { get; set; }
    public AiRiskEvidenceType EvidenceType { get; set; }
    public string Indicator { get; set; } = string.Empty;
    public string? Protocol { get; set; }
    public int? DestinationPort { get; set; }
    public long? BytesSent { get; set; }
    public long? BytesReceived { get; set; }
    public bool AttributionAmbiguous { get; set; }
    public int Score { get; set; }
    public AiRiskLevel Level { get; set; }
    public AiRiskStatus Status { get; set; }
    public List<string> Reasons { get; set; } = [];
    public AiRiskChallengeModel? Challenge { get; set; }
    public int? SubmissionId { get; set; }
    public DateTimeOffset? ReviewedAtUtc { get; set; }
    public string? ReviewerName { get; set; }
    public string? ReviewNote { get; set; }
    public int Version { get; set; }

    internal static AiRiskEventModel FromEvent(AiRiskEvent risk) => new()
    {
        Id = risk.Id,
        ObservedAtUtc = risk.ObservedAtUtc,
        Team = TeamModel.FromTeam(risk.Participation.Team),
        UserName = risk.User?.UserName,
        EvidenceType = risk.EvidenceType,
        Indicator = risk.Indicator,
        Protocol = risk.Protocol,
        DestinationPort = risk.DestinationPort,
        BytesSent = risk.BytesSent,
        BytesReceived = risk.BytesReceived,
        AttributionAmbiguous = risk.AttributionAmbiguous,
        Score = risk.Score,
        Level = risk.Level,
        Status = risk.Status,
        Reasons = risk.Reasons,
        Challenge = risk.Challenge is null ? null : new(risk.Challenge.Id, risk.Challenge.Title),
        SubmissionId = risk.SubmissionId,
        ReviewedAtUtc = risk.ReviewedAtUtc,
        ReviewerName = risk.Reviewer?.UserName,
        ReviewNote = risk.ReviewNote,
        Version = risk.Version
    };
}

/// <summary>
/// Per-team client risk profile shown on the monitoring overview.
/// A profile is a review aid only and never a cheating verdict.
/// </summary>
public class AiRiskClientProfileModel
{
    public int ParticipationId { get; set; }
    public TeamModel Team { get; set; } = null!;
    public Dictionary<string, int> EvidenceCounts { get; set; } = [];
    public List<string> Indicators { get; set; } = [];
    public int TotalScore { get; set; }
    public int PendingCount { get; set; }
    public int StrongCount { get; set; }
    public DateTimeOffset? LastObservedUtc { get; set; }
}
