using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PuckDrop.Api.Contracts;
using PuckDrop.Api.Mappings;
using PuckDrop.Application.Services;
using PuckDrop.Application.Models;

namespace PuckDrop.Api.Controllers;

[Authorize(Policy = ApiServiceCollectionExtensions.AdminPolicy)]
[ApiController]
[Route("polls/{pollId}/questions")]
public class QuestionsController(PollService pollService) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<QuestionResponse>> AddQuestion(
        string pollId, [FromBody] CreateQuestionRequest request, CancellationToken ct)
    {
        var options = (request.Options ?? []).Select(o => new OptionDefinition(o.Text, o.SortOrder)).ToList();
        var question = await pollService.AddQuestionAsync(pollId, request.Text ?? "", request.SortOrder, options, ct);

        var response = await GetQuestionResponse(pollId, question.QuestionId, ct);
        return Created($"polls/{pollId}/questions/{question.QuestionId}", response);
    }

    /// <summary>
    /// Rewords a question in place, in any poll status. Its id and its options' ids are kept, so
    /// every pick stands - unlike deleting and re-adding it, which would orphan them all.
    /// </summary>
    [HttpPut("{questionId}")]
    public async Task<ActionResult<QuestionResponse>> RewordQuestion(
        string pollId, string questionId, [FromBody] RewordQuestionRequest request, CancellationToken ct)
    {
        var options = (request.Options ?? []).Select(o => new OptionRewording(o.OptionId, o.Text)).ToList();
        var reworded = await pollService.RewordQuestionAsync(pollId, questionId, request.Text ?? "", options, ct);

        // Built from what was just written, not re-read: GetQuestionResponse goes through GSI1,
        // which is eventually consistent and could return the wording this replaced.
        return Ok(reworded.Question.ToResponse(reworded.Options));
    }

    [HttpDelete("{questionId}")]
    public async Task<IActionResult> DeleteQuestion(string pollId, string questionId, CancellationToken ct)
    {
        await pollService.DeleteQuestionAsync(pollId, questionId, ct);
        return NoContent();
    }

    private async Task<QuestionResponse> GetQuestionResponse(string pollId, string questionId, CancellationToken ct)
    {
        var pollData = await pollService.GetPollWithQuestionsAsync(pollId, ct)
            ?? throw new KeyNotFoundException($"Poll '{pollId}' not found.");

        var question = pollData.Questions.First(q => q.QuestionId == questionId);
        var questionOptions = pollData.Options.Where(o => o.QuestionId == questionId).ToList();

        return question.ToResponse(questionOptions);
    }
}
