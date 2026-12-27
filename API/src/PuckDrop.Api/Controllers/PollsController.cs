using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PuckDrop.Api.Auth;
using PuckDrop.Api.Contracts;
using PuckDrop.Api.Mappings;
using PuckDrop.Application.Services;
using PuckDrop.Application.Services.Abstractions;
using PuckDrop.Domain.Enums;

namespace PuckDrop.Api.Controllers;

[Authorize]
[ApiController]
[Route("polls")]
public class PollsController(
    PollService pollService,
    ParticipationService participationService,
    IUserProfileService userProfileService,
    IAuthorizationService authorizationService) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PollResponse>>> ListPolls(
        [FromQuery] string seasonId, CancellationToken ct)
    {
        var polls = await pollService.ListPollsAsync(seasonId, ct);
        var isAdmin = await IsAdminAsync();
        return Ok(polls.Select(p => p.ToResponse(isAdmin)).ToList());
    }

    [HttpGet("active")]
    public async Task<ActionResult<IReadOnlyList<PollResponse>>> GetActivePolls(
        [FromQuery] string seasonId, CancellationToken ct)
    {
        var polls = await pollService.GetActivePollsAsync(seasonId, ct);
        return Ok(polls.Select(p => p.ToResponse()).ToList());
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpGet("participation")]
    public async Task<ActionResult<SeasonParticipationResponse>> GetParticipation(
        [FromQuery] string seasonId, CancellationToken ct)
    {
        var participation = await participationService.GetSeasonParticipationAsync(seasonId, ct);
        return Ok(participation.ToResponse());
    }

    [HttpGet("{pollId}")]
    public async Task<ActionResult<PollDetailResponse>> GetPoll(string pollId, CancellationToken ct)
    {
        var result = await pollService.GetPollWithQuestionsAsync(pollId, ct);
        if (result is null)
            return NotFound(new ErrorResponse("POLL_NOT_FOUND", $"Poll '{pollId}' not found."));

        return Ok(result.Poll.ToDetailResponse(result.Questions, result.Options, await IsAdminAsync()));
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpGet("{pollId}/participation")]
    public async Task<ActionResult<PollParticipationDetailResponse>> GetPollParticipation(
        string pollId, CancellationToken ct)
    {
        var participation = await participationService.GetPollParticipationAsync(pollId, ct);
        return Ok(participation.ToResponse());
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpPost]
    public async Task<ActionResult<PollResponse>> CreatePoll(
        [FromBody] CreatePollRequest request, CancellationToken ct)
    {
        var poll = await pollService.CreatePollAsync(
            request.Title,
            DateOnly.ParseExact(request.GameDate, "yyyy-MM-dd"),
            DateTime.Parse(request.Deadline).ToUniversalTime(),
            User.GetUserId(),
            request.PickReveal.ToPickReveal() ?? PickReveal.WhenVotingCloses,
            ct);

        return CreatedAtAction(nameof(GetPoll), new { pollId = poll.PollId }, poll.ToResponse());
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpPut("{pollId}")]
    public async Task<ActionResult<PollResponse>> UpdatePoll(
        string pollId, [FromBody] UpdatePollRequest request, CancellationToken ct)
    {
        var deadline = request.Deadline is not null
            ? DateTime.Parse(request.Deadline).ToUniversalTime()
            : (DateTime?)null;

        var poll = await pollService.UpdatePollAsync(pollId, request.Title, deadline, request.PickReveal.ToPickReveal(), ct);
        return Ok(poll.ToResponse());
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpPost("{pollId}/reschedule")]
    public async Task<ActionResult<PollResponse>> ReschedulePoll(
        string pollId, [FromBody] RescheduleRequest request, CancellationToken ct)
    {
        var poll = await pollService.RescheduleAsync(
            pollId,
            DateOnly.ParseExact(request.GameDate, "yyyy-MM-dd"),
            DateTime.Parse(request.Deadline).ToUniversalTime(),
            ct);

        return Ok(poll.ToResponse());
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpPost("{pollId}/publish")]
    public async Task<ActionResult<PollResponse>> PublishPoll(string pollId, CancellationToken ct)
    {
        var poll = await pollService.PublishPollAsync(pollId, ct);
        return Ok(poll.ToResponse());
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpPost("{pollId}/close")]
    public async Task<ActionResult<PollResponse>> ClosePoll(string pollId, CancellationToken ct)
    {
        var poll = await pollService.ClosePollAsync(pollId, ct);
        return Ok(poll.ToResponse());
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpPost("{pollId}/cancel")]
    public async Task<ActionResult<PollResponse>> CancelPoll(
        string pollId, [FromBody] CancelPollRequest request, CancellationToken ct)
    {
        // The name is captured now, as answers capture the picker's, since there's no user
        // directory to look the canceller up in later.
        var displayName = await userProfileService.GetDisplayNameAsync(ct);
        var poll = await pollService.CancelPollAsync(pollId, request.Reason, User.GetUserId(), displayName, ct);
        return Ok(poll.ToResponse(includeAdminDetail: true));
    }

    [Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
    [HttpPost("{pollId}/restore")]
    public async Task<ActionResult<PollResponse>> RestorePoll(string pollId, CancellationToken ct)
    {
        var poll = await pollService.RestorePollAsync(pollId, ct);
        return Ok(poll.ToResponse(includeAdminDetail: true));
    }

    /// <summary>
    /// Whether the caller meets the same <see cref="ApiServiceCollectionExtensions.AdminPolicy"/>
    /// the admin endpoints require - so who cancelled a poll is shown to exactly those callers.
    /// </summary>
    private async Task<bool> IsAdminAsync() =>
        (await authorizationService.AuthorizeAsync(User, ApiServiceCollectionExtensions.AdminPolicy)).Succeeded;

}
