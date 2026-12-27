using PuckDrop.Domain.Entities;
using PuckDrop.Domain.Enums;
using PuckDrop.Application.Models;
using PuckDrop.Application.Repositories;

namespace PuckDrop.Application.Services;

public class PollService(IPollRepository pollRepository, SeasonService seasonService)
{
    /// <summary>
    /// Creates a new poll in Draft status. Auto-creates the season if needed.
    /// </summary>
    public async Task<GameDayPoll> CreatePollAsync(
        string title,
        DateOnly gameDate,
        DateTime deadline,
        string createdBy,
        PickReveal? pickReveal = null,
        CancellationToken cancellationToken = default)
    {
        var season = await seasonService.EnsureSeasonExistsAsync(gameDate, cancellationToken);

        var poll = new GameDayPoll
        {
            PollId = Guid.CreateVersion7().ToString("N"),
            SeasonId = season.SeasonId,
            GameDate = gameDate,
            Title = title,
            Deadline = deadline.ToUniversalTime(),
            // Not the entity's own default, which is what polls stored without a setting mean
            PickReveal = pickReveal ?? PickReveal.WhenVotingCloses,
            CreatedBy = createdBy,
            CreatedAt = DateTime.UtcNow
        };

        await pollRepository.SavePollAsync(poll, cancellationToken: cancellationToken);
        return poll;
    }

    /// <summary>
    /// Updates a poll's title, deadline and/or when everyone's picks are shown. Only allowed while
    /// Draft or Open.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the poll isn't Draft or Open, if the deadline would move once picks are revealed,
    /// or if the setting would change once voting has closed.
    /// </exception>
    public async Task<GameDayPoll> UpdatePollAsync(
        string pollId,
        string? title,
        DateTime? deadline,
        PickReveal? pickReveal = null,
        CancellationToken cancellationToken = default)
    {
        var poll = await GetPollOrThrowAsync(pollId, cancellationToken);

        if (poll.Status is not (PollStatus.Draft or PollStatus.Open))
            throw new InvalidOperationException($"Cannot update a poll with status '{poll.Status}'.");

        if (title is not null)
            poll.Title = title;

        // The setting first, so it's checked against the deadline as it stands: a request moving
        // both can't use its own new deadline to unlock the setting.
        var utcNow = DateTime.UtcNow;
        if (pickReveal is { } reveal)
            poll.ChangePickReveal(reveal, utcNow);

        if (deadline.HasValue)
            poll.ChangeDeadline(deadline.Value.ToUniversalTime(), utcNow);

        await pollRepository.SavePollAsync(poll, expectedStatus: poll.Status, cancellationToken: cancellationToken);
        return poll;
    }

    /// <summary>
    /// Changes a poll's game date and/or deadline. Draft only - see GameDayPoll.Reschedule. The
    /// new game date must stay within the poll's current season: the season-collection copy of a
    /// poll is keyed by (season, game date), so moving into a different season would mean moving
    /// it to a different partition entirely, not just a different key within this one - handled
    /// today by deleting and recreating the poll instead, if that's ever actually needed.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the poll isn't Draft, or the new date falls in a different season.
    /// </exception>
    public async Task<GameDayPoll> RescheduleAsync(
        string pollId,
        DateOnly gameDate,
        DateTime deadline,
        CancellationToken cancellationToken = default)
    {
        var poll = await GetPollOrThrowAsync(pollId, cancellationToken);
        var previousGameDate = poll.GameDate;

        if (gameDate != previousGameDate && Season.DeriveSeasonId(gameDate) != poll.SeasonId)
            throw new InvalidOperationException("The new game date must stay within the current season.");

        poll.Reschedule(gameDate, deadline.ToUniversalTime());

        await pollRepository.SavePollAsync(
            poll,
            previousGameDate: previousGameDate == gameDate ? null : previousGameDate,
            cancellationToken: cancellationToken);
        return poll;
    }

    /// <summary>
    /// Publishes a poll (Draft → Open).
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if the poll has no questions to answer.</exception>
    public async Task<GameDayPoll> PublishPollAsync(string pollId, CancellationToken cancellationToken = default)
    {
        // Loaded with its questions, because a poll with nothing to answer isn't publishable.
        // GameDayPoll doesn't hold its own questions, so the rule lives here with the other
        // cross-entity rules rather than in Publish() - which DynamoDbMapper replays on every read.
        var pollData = await pollRepository.GetWithQuestionsAsync(pollId, cancellationToken)
            ?? throw new KeyNotFoundException($"Poll '{pollId}' not found.");

        if (pollData.Questions.Count == 0)
            throw new InvalidOperationException(
                "Cannot publish a poll with no questions. Add at least one question first.");

        pollData.Poll.Publish();
        await pollRepository.SavePollAsync(pollData.Poll, cancellationToken: cancellationToken);
        return pollData.Poll;
    }

    /// <summary>
    /// Manually closes a poll (Open → Closed).
    /// </summary>
    public async Task<GameDayPoll> ClosePollAsync(string pollId, CancellationToken cancellationToken = default)
    {
        var poll = await GetPollOrThrowAsync(pollId, cancellationToken);
        poll.Close();
        await pollRepository.SavePollAsync(poll, cancellationToken: cancellationToken);
        return poll;
    }

    /// <summary>
    /// Cancels a poll whose game didn't go ahead (Draft, Open or Closed → Cancelled). Picks are
    /// left where they are, so a restore needs to put nothing back.
    /// </summary>
    public async Task<GameDayPoll> CancelPollAsync(
        string pollId, string reason, string cancelledBy, string cancelledByName,
        CancellationToken cancellationToken = default)
    {
        var poll = await GetPollOrThrowAsync(pollId, cancellationToken);

        // Also what Restore returns it to, so a stale one would reopen a poll closed in the meantime
        var statusAsRead = poll.Status;
        poll.Cancel(reason, cancelledBy, cancelledByName, DateTime.UtcNow);

        await pollRepository.SavePollAsync(poll, expectedStatus: statusAsRead, cancellationToken: cancellationToken);
        return poll;
    }

    /// <summary>
    /// Restores a cancelled poll to the status it was cancelled from.
    /// </summary>
    public async Task<GameDayPoll> RestorePollAsync(string pollId, CancellationToken cancellationToken = default)
    {
        var poll = await GetPollOrThrowAsync(pollId, cancellationToken);

        poll.Restore();

        await pollRepository.SavePollAsync(poll, cancellationToken: cancellationToken);
        return poll;
    }

    /// <summary>
    /// Gets a poll by ID.
    /// </summary>
    public async Task<GameDayPoll?> GetPollAsync(string pollId, CancellationToken cancellationToken = default)
    {
        return await pollRepository.GetByIdAsync(pollId, cancellationToken);
    }

    /// <summary>
    /// Gets a poll with all questions and options.
    /// </summary>
    public async Task<PollWithQuestions?> GetPollWithQuestionsAsync(
        string pollId, CancellationToken cancellationToken = default)
    {
        return await pollRepository.GetWithQuestionsAsync(pollId, cancellationToken);
    }

    /// <summary>
    /// Lists polls for a season, optionally filtered by status.
    /// </summary>
    public async Task<IReadOnlyList<GameDayPoll>> ListPollsAsync(string seasonId, CancellationToken cancellationToken = default)
    {
        return await pollRepository.ListBySeasonAsync(seasonId, cancellationToken);
    }

    /// <summary>
    /// Gets currently open polls for a season.
    /// </summary>
    public async Task<IReadOnlyList<GameDayPoll>> GetActivePollsAsync(string seasonId, CancellationToken cancellationToken = default)
    {
        return await pollRepository.GetActiveAsync(seasonId, cancellationToken);
    }

    /// <summary>
    /// Adds a question with options to a poll.
    /// </summary>
    public async Task<Question> AddQuestionAsync(
        string pollId,
        string text,
        int sortOrder,
        IReadOnlyList<OptionDefinition> options,
        CancellationToken cancellationToken = default)
    {
        var poll = await GetPollOrThrowAsync(pollId, cancellationToken);

        if (poll.Status is not (PollStatus.Draft or PollStatus.Open))
            throw new InvalidOperationException($"Cannot add questions to a poll with status '{poll.Status}'.");

        var (normalisedText, normalisedOptions) = QuestionWording.NormaliseNew(text, options.Select(o => o.Text).ToList());

        var question = new Question
        {
            QuestionId = Guid.CreateVersion7().ToString("N"),
            PollId = pollId,
            Text = normalisedText,
            SortOrder = sortOrder
        };

        var optionEntities = options.Select((o, i) => new Option
        {
            OptionId = Guid.CreateVersion7().ToString("N"),
            QuestionId = question.QuestionId,
            Text = normalisedOptions[i],
            SortOrder = o.SortOrder
        }).ToList();

        await pollRepository.SaveQuestionAsync(question, optionEntities, cancellationToken);
        return question;
    }

    /// <summary>
    /// Removes a question and its options from a poll.
    /// </summary>
    public async Task DeleteQuestionAsync(string pollId, string questionId, CancellationToken cancellationToken = default)
    {
        var poll = await GetPollOrThrowAsync(pollId, cancellationToken);

        if (poll.Status is not (PollStatus.Draft or PollStatus.Open))
            throw new InvalidOperationException($"Cannot delete questions from a poll with status '{poll.Status}'.");

        await pollRepository.DeleteQuestionAsync(pollId, questionId, cancellationToken);
    }

    /// <summary>
    /// Rewords a question and its options: changes their text and nothing else, so every pick
    /// already made stands as made. Allowed in any status, even once Scored - the wording plays no
    /// part in scoring.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Thrown if the poll or question doesn't exist.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown if the options given aren't exactly the question's existing options, or the wording
    /// breaks a rule (see <see cref="QuestionWording"/>).
    /// </exception>
    /// <returns>The question and its options with their new wording.</returns>
    public async Task<QuestionWithOptions> RewordQuestionAsync(
        string pollId,
        string questionId,
        string text,
        IReadOnlyList<OptionRewording> options,
        CancellationToken cancellationToken = default)
    {
        var pollData = await pollRepository.GetWithQuestionsAsync(pollId, cancellationToken)
            ?? throw new KeyNotFoundException($"Poll '{pollId}' not found.");

        var question = pollData.Questions.FirstOrDefault(q => q.QuestionId == questionId)
            ?? throw new KeyNotFoundException($"Question '{questionId}' not found in poll '{pollId}'.");

        if (options.Select(o => o.OptionId).Distinct().Count() != options.Count)
            throw new ArgumentException("Each option can only be reworded once.", nameof(options));

        var questionOptions = pollData.Options.Where(o => o.QuestionId == questionId).ToList();
        QuestionWording.Reword(question, questionOptions, text, options.ToDictionary(o => o.OptionId, o => o.Text));

        await pollRepository.RewordQuestionAsync(question, questionOptions, cancellationToken);
        return new QuestionWithOptions(question, questionOptions.OrderBy(o => o.SortOrder).ToList());
    }

    private async Task<GameDayPoll> GetPollOrThrowAsync(string pollId, CancellationToken cancellationToken)
    {
        var poll = await pollRepository.GetByIdAsync(pollId, cancellationToken);
        if (poll is null)
            throw new KeyNotFoundException($"Poll '{pollId}' not found.");
        return poll;
    }
}
