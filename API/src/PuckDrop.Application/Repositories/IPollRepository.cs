using PuckDrop.Domain.Entities;
using PuckDrop.Application.Models;

namespace PuckDrop.Application.Repositories;

public interface IPollRepository
{
    Task<GameDayPoll?> GetByIdAsync(string pollId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a poll with all its questions and options loaded.
    /// </summary>
    Task<PollWithQuestions?> GetWithQuestionsAsync(string pollId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GameDayPoll>> ListBySeasonAsync(string seasonId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GameDayPoll>> GetActiveAsync(string seasonId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a poll. Pass <paramref name="previousGameDate"/> when the poll's GameDate has just
    /// changed from that value - the season-collection copy is keyed by game date, so a save that
    /// changes it needs the old copy deleted or it's left behind as a stale duplicate.
    /// </summary>
    Task SavePollAsync(GameDayPoll poll, DateOnly? previousGameDate = null, CancellationToken cancellationToken = default);
    Task SaveQuestionAsync(Question question, IReadOnlyList<Option> options, CancellationToken cancellationToken = default);
    Task DeleteQuestionAsync(string pollId, string questionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves each question's correct option, and nothing else about it - so a rewording that
    /// lands at the same time can't be undone by scoring writing back the wording it read.
    /// </summary>
    Task UpdateQuestionsAsync(IReadOnlyList<Question> questions, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the text of a question and its options, and nothing else about them - not the
    /// correct option, which scoring may be setting at the same time. Throws if the question or
    /// any option no longer exists, rather than recreating it.
    /// </summary>
    Task RewordQuestionAsync(Question question, IReadOnlyList<Option> options, CancellationToken cancellationToken = default);
}
