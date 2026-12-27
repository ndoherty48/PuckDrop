using PuckDrop.Api.Contracts;
using PuckDrop.Domain.Entities;
using PuckDrop.Domain.Enums;

namespace PuckDrop.Api.Mappings;

public static class PollMappingExtensions
{
    /// <param name="includeAdminDetail">
    /// Whether to say who cancelled a cancelled poll and when - admins only.
    /// </param>
    public static PollResponse ToResponse(this GameDayPoll poll, bool includeAdminDetail = false) => new(
        poll.PollId, poll.SeasonId, poll.GameDate.ToString("yyyy-MM-dd"),
        poll.Title, poll.Deadline.ToString("O"), poll.Status.ToString(),
        poll.CreatedBy, poll.CreatedAt.ToString("O"),
        poll.PickReveal.ToString(), poll.ArePicksRevealed(DateTime.UtcNow), poll.ToCancellationResponse(includeAdminDetail));

    /// <param name="includeAdminDetail">
    /// Whether to say who cancelled a cancelled poll and when - admins only.
    /// </param>
    public static PollDetailResponse ToDetailResponse(
        this GameDayPoll poll,
        IReadOnlyList<Question> questions,
        IReadOnlyList<Option> options,
        bool includeAdminDetail = false)
    {
        var optionsByQuestion = options.GroupBy(o => o.QuestionId).ToDictionary(g => g.Key, g => g.ToList());

        var questionResponses = questions.Select(q => q.ToResponse(
            optionsByQuestion.GetValueOrDefault(q.QuestionId, [])
        )).ToList();

        return new PollDetailResponse(
            poll.PollId, poll.SeasonId, poll.GameDate.ToString("yyyy-MM-dd"),
            poll.Title, poll.Deadline.ToString("O"), poll.Status.ToString(),
            poll.CreatedBy, poll.CreatedAt.ToString("O"),
            poll.PickReveal.ToString(), poll.ArePicksRevealed(DateTime.UtcNow), questionResponses,
            poll.ToCancellationResponse(includeAdminDetail));
    }

    /// <summary>
    /// Reads a request's pickReveal, or null if it was left out.
    /// </summary>
    /// <exception cref="ArgumentException">Thrown if it isn't exactly one of the setting's names.</exception>
    public static PickReveal? ToPickReveal(this string? value)
    {
        if (value is null)
            return null;

        // Checked by name first: Enum.TryParse alone also takes numbers, even undefined ones.
        if (Enum.GetNames<PickReveal>().Contains(value))
            return Enum.Parse<PickReveal>(value);

        throw new ArgumentException(
            $"Unknown pickReveal '{value}'. Use {string.Join(" or ", Enum.GetNames<PickReveal>())}.");
    }

    private static PollCancellationResponse? ToCancellationResponse(this GameDayPoll poll, bool includeAdminDetail)
    {
        if (poll.Status != PollStatus.Cancelled)
            return null;

        return new PollCancellationResponse(
            poll.CancellationReason!,
            poll.CancelledFromStatus!.Value.ToString(),
            includeAdminDetail ? poll.CancelledByName : null,
            includeAdminDetail ? poll.CancelledAt!.Value.ToString("O") : null);
    }
}
