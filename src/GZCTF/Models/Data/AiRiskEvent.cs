using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Models.Data;

/// <summary>
/// Explainable risk evidence produced from privacy-minimized network metadata.
/// A risk event is not, by itself, proof of cheating.
/// </summary>
[Index(nameof(CollectorId), nameof(ExternalEventId), IsUnique = true)]
[Index(nameof(GameId), nameof(Status), nameof(ObservedAtUtc))]
[Index(nameof(ParticipationId), nameof(ObservedAtUtc))]
public class AiRiskEvent
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(64)]
    public string CollectorId { get; set; } = string.Empty;

    [Required]
    public Guid ExternalEventId { get; set; }

    [Required]
    [MaxLength(64)]
    public string Fingerprint { get; set; } = string.Empty;

    [Required]
    public AiRiskEvidenceType EvidenceType { get; set; } = AiRiskEvidenceType.NetworkDomain;

    [Required]
    [MaxLength(253)]
    public string Indicator { get; set; } = string.Empty;

    [MaxLength(16)]
    public string? Protocol { get; set; }

    [Range(1, 65535)]
    public int? DestinationPort { get; set; }

    [Range(0, long.MaxValue)]
    public long? BytesSent { get; set; }

    [Range(0, long.MaxValue)]
    public long? BytesReceived { get; set; }

    [Required]
    public DateTimeOffset ObservedAtUtc { get; set; }

    [Required]
    public DateTimeOffset ReceivedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool AttributionAmbiguous { get; set; }

    [Range(0, 100)]
    public int Score { get; set; }

    public AiRiskLevel Level { get; set; }

    public AiRiskStatus Status { get; set; } = AiRiskStatus.Pending;

    public List<string> Reasons { get; set; } = [];

    [MaxLength(500)]
    public string? ReviewNote { get; set; }

    public DateTimeOffset? ReviewedAtUtc { get; set; }

    [ConcurrencyCheck]
    public int Version { get; set; } = 1;

    public int GameId { get; set; }
    public Game Game { get; set; } = null!;

    public int ParticipationId { get; set; }
    public Participation Participation { get; set; } = null!;

    public Guid? UserId { get; set; }
    public UserInfo? User { get; set; }

    public int? ChallengeId { get; set; }
    public GameChallenge? Challenge { get; set; }

    public int? SubmissionId { get; set; }
    public Submission? Submission { get; set; }

    public Guid? ReviewerId { get; set; }
    public UserInfo? Reviewer { get; set; }
}
