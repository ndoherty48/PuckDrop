using PuckDrop.Domain.Entities;
using PuckDrop.Domain.Enums;
using PuckDrop.Application.Models;
using PuckDrop.Application.Repositories;

namespace PuckDrop.Application.Services;

public class ResultsService(
    IPollRepository pollRepository,
    IUserAnswerRepository answerRepository,
    ILeaderboardRepository leaderboardRepository)
{
    /// <summary>
    /// Gets everyone's picks for a poll once they're revealed, with correct answers and points once
    /// it's scored. Until then those are left out, and points are null.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown while picks are hidden, for admins too.</exception>
    public async Task<PollResults> GetPollResultsAsync(string pollId, CancellationToken cancellationToken = default)
    {
        var pollData = await pollRepository.GetWithQuestionsAsync(pollId, cancellationToken);
        if (pollData is null)
            throw new KeyNotFoundException($"Poll '{pollId}' not found.");

        if (!pollData.Poll.ArePicksRevealed(DateTime.UtcNow))
            throw new InvalidOperationException("Everyone's picks aren't shown for this poll yet.");

        var isScored = pollData.Poll.Status == PollStatus.Scored;
        var questions = pollData.Questions;
        var allAnswers = await answerRepository.GetAllAnswersForPollAsync(pollId, cancellationToken);

        // Scoring writes correct options and marks before it sets the status, so a pass that failed
        // halfway leaves some behind on a poll that isn't Scored.
        if (!isScored)
        {
            questions = questions.Select(WithoutCorrectOption).ToList();
            allAnswers = allAnswers.Select(WithoutMark).ToList();
        }

        // Voided players are marked here too, so this page and the leaderboard tell the same story.
        var facts = await leaderboardRepository.GetSeasonFactsAsync(pollData.Poll.SeasonId, cancellationToken);
        var voidReasonByUser = facts.Voids
            .Where(v => v.PollId == pollId)
            .ToDictionary(v => v.UserId, v => v.Reason);

        var userResults = allAnswers
            .GroupBy(a => a.UserId)
            .Select(g => new UserPollResult(
                UserId: g.Key,
                DisplayName: g.First().DisplayName,
                Answers: g.ToList(),
                Points: isScored ? g.Count(a => a.IsCorrect == true) : null,
                VoidReason: voidReasonByUser.GetValueOrDefault(g.Key)))
            .OrderByDescending(u => u.Points)
            .ThenBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new PollResults(pollData.Poll, questions, pollData.Options, userResults);
    }

    private static Question WithoutCorrectOption(Question question) => new()
    {
        QuestionId = question.QuestionId,
        PollId = question.PollId,
        Text = question.Text,
        SortOrder = question.SortOrder
    };

    private static UserAnswer WithoutMark(UserAnswer answer) => new()
    {
        UserId = answer.UserId,
        DisplayName = answer.DisplayName,
        PollId = answer.PollId,
        QuestionId = answer.QuestionId,
        SelectedOptionId = answer.SelectedOptionId,
        SubmittedAt = answer.SubmittedAt
    };
}

public record PollResults(
    GameDayPoll Poll,
    IReadOnlyList<Question> Questions,
    IReadOnlyList<Option> Options,
    IReadOnlyList<UserPollResult> UserResults);

/// <param name="Points">Null until the poll is scored.</param>
public record UserPollResult(
    string UserId,
    string DisplayName,
    IReadOnlyList<UserAnswer> Answers,
    int? Points,
    string? VoidReason = null)
{
    /// <summary>
    /// Whether an admin voided this player's picks for this game day. Their points still show on
    /// this page - they just don't count towards the season.
    /// </summary>
    public bool IsVoided => VoidReason is not null;
}
