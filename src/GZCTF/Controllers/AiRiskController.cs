using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using GZCTF.Extensions;
using GZCTF.Middlewares;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories.Interface;
using GZCTF.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace GZCTF.Controllers;

/// <summary>
/// Ingestion and manual review APIs for AI-assisted solving risk signals.
/// </summary>
[ApiController]
[Route("api/games/{gameId:int}/ai-risk")]
[Produces(MediaTypeNames.Application.Json)]
[ProducesResponseType(typeof(RequestResponse), StatusCodes.Status400BadRequest)]
[ProducesResponseType(typeof(RequestResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(RequestResponse), StatusCodes.Status403Forbidden)]
public class AiRiskController(
    IAiRiskRepository aiRiskRepository,
    IGameRepository gameRepository,
    AiRiskEvaluator evaluator,
    UserManager<UserInfo> userManager,
    IStringLocalizer<Program> localizer,
    ILogger<AiRiskController> logger) : ControllerBase
{
    /// <summary>
    /// Ingest privacy-minimized network metadata from a trusted competition network collector.
    /// </summary>
    /// <remarks>
    /// Requires an administrator session or API token. No packet contents, URLs, or prompts are accepted.
    /// A successful match creates a reviewable risk signal, never an automatic cheating verdict.
    /// </remarks>
    [RequireAdminOrToken]
    [HttpPost("observations")]
    [RequestSizeLimit(256 * 1024)]
    [ProducesResponseType(typeof(AiTrafficIngestResultModel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Ingest([FromRoute] int gameId, [FromBody] AiTrafficBatchModel batch,
        CancellationToken token)
    {
        if (!evaluator.Enabled)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new RequestResponse(localizer[nameof(Resources.Program.AiRisk_Disabled)],
                    StatusCodes.Status503ServiceUnavailable));

        return Ok(await aiRiskRepository.IngestAsync(gameId, batch, token));
    }

    /// <summary>
    /// Get AI-assisted solving risk signals for manual review.
    /// </summary>
    [RequireMonitor]
    [HttpGet("events")]
    [ProducesResponseType(typeof(ArrayResponse<AiRiskEventModel>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEvents([FromRoute] int gameId, [FromQuery] AiRiskStatus? status = null,
        [FromQuery][Range(1, 100)] int count = 50, [FromQuery][Range(0, int.MaxValue)] int skip = 0,
        CancellationToken token = default)
    {
        if (!await gameRepository.HasGameAsync(gameId, token))
            return NotFound(new RequestResponse(localizer[nameof(Resources.Program.Game_NotFound)],
                StatusCodes.Status404NotFound));

        var (events, total) = await aiRiskRepository.GetEventsAsync(gameId, status, count, skip, token);
        return Ok(events.ToResponse(total));
    }

    /// <summary>
    /// Get per-team client risk profiles for the monitoring overview.
    /// This is a review aid only and never a cheating verdict.
    /// </summary>
    [RequireMonitor]
    [HttpGet("profiles")]
    [ProducesResponseType(typeof(AiRiskClientProfileModel[]), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProfiles([FromRoute] int gameId, CancellationToken token = default)
    {
        if (!await gameRepository.HasGameAsync(gameId, token))
            return NotFound(new RequestResponse(localizer[nameof(Resources.Program.Game_NotFound)],
                StatusCodes.Status404NotFound));

        return Ok(await aiRiskRepository.GetClientProfilesAsync(gameId, token));
    }

    /// <summary>
    /// Record a human review disposition. This does not suspend a team or change its score.
    /// </summary>
    [RequireMonitor]
    [HttpPut("events/{eventId:int}/review")]
    [ProducesResponseType(typeof(AiRiskEventModel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(RequestResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Review([FromRoute] int gameId, [FromRoute] int eventId,
        [FromBody] AiRiskReviewModel review, CancellationToken token)
    {
        if (!Enum.IsDefined(review.Status) || review.Status == AiRiskStatus.Pending || review.Note.Trim().Length < 3)
            return BadRequest(new RequestResponse(
                localizer[nameof(Resources.Program.AiRisk_FinalReviewStatusRequired)]));

        var reviewer = await userManager.GetUserAsync(User);
        if (reviewer is null)
            return Unauthorized(new RequestResponse(localizer[nameof(Resources.Program.Auth_LoginRequired)],
                StatusCodes.Status401Unauthorized));

        var result = await aiRiskRepository.ReviewAsync(gameId, eventId, review, reviewer.Id, token);
        switch (result.Type)
        {
            case AiRiskReviewResultType.NotFound:
                return NotFound(new RequestResponse(localizer[nameof(Resources.Program.AiRisk_EventNotFound)],
                    StatusCodes.Status404NotFound));
            case AiRiskReviewResultType.Conflict:
                return Conflict(new RequestResponse(
                    localizer[nameof(Resources.Program.AiRisk_ReviewConflict)],
                    StatusCodes.Status409Conflict));
            case AiRiskReviewResultType.Updated:
                logger.LogInformation(
                    "AI risk event {RiskEventId} in game {GameId} reviewed as {Status} by {ReviewerId}",
                    eventId, gameId, review.Status, reviewer.Id);
                return Ok(result.Event);
            default:
                throw new InvalidOperationException();
        }
    }
}
