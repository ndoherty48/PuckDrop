namespace PuckDrop.Web.Services;

// ─── Seasons ──────────────────────────────────────────────────────────────────

public record SeasonModel(string SeasonId, string Name, DateOnly StartDate, DateOnly EndDate);

// ─── Polls ────────────────────────────────────────────────────────────────────

public record PollModel(
    string PollId, string SeasonId, DateOnly GameDate, string Title,
    DateTime Deadline, string Status, string CreatedBy, DateTime CreatedAt,
    PollCancellationModel? Cancellation = null,
    string PickReveal = PickReveal.AfterScoring, bool PicksRevealed = false);

/// <summary>
/// When a poll shows everyone's picks - the values of the API's pickReveal. Whether they're shown
/// right now is PicksRevealed on the poll, which the server works out so the device's clock can't.
/// </summary>
public static class PickReveal
{
    public const string AfterScoring = "AfterScoring";
    public const string WhenVotingCloses = "WhenVotingCloses";
}

/// <summary>
/// Why a cancelled poll's game day didn't count. CancelledByName and CancelledAt only come back
/// for admins; CancelledFromStatus is what Restore returns the poll to.
/// </summary>
public record PollCancellationModel(
    string Reason, string CancelledFromStatus, string? CancelledByName, DateTime? CancelledAt);

/// <summary>
/// Admin-only: players who've picked per published poll, out of everyone who's picked this season.
/// </summary>
public record SeasonParticipationModel(int PlayerCount, List<PollParticipationModel> Polls);

public record PollParticipationModel(string PollId, int PickedCount);

/// <summary>
/// Admin-only: one poll's pick count against the season's players, and who hasn't picked yet.
/// </summary>
public record PollParticipationDetailModel(
    string PollId, int PickedCount, int PlayerCount, List<PlayerModel> StillToPick);

public record PlayerModel(string UserId, string DisplayName);

public record PollDetailModel(
    string PollId, string SeasonId, DateOnly GameDate, string Title,
    DateTime Deadline, string Status, string CreatedBy, DateTime CreatedAt,
    List<QuestionModel> Questions, PollCancellationModel? Cancellation = null,
    string PickReveal = PickReveal.AfterScoring, bool PicksRevealed = false);

public record QuestionModel(
    string QuestionId, string Text, int SortOrder,
    string? CorrectOptionId, List<OptionModel> Options);

public record OptionModel(string OptionId, string Text, int SortOrder);

// ─── Answers ──────────────────────────────────────────────────────────────────

public record UserAnswerModel(string QuestionId, string SelectedOptionId, DateTime SubmittedAt, bool? IsCorrect);

// ─── Results ──────────────────────────────────────────────────────────────────

public record PollResultsModel(
    string PollId, string Status, List<QuestionModel> Questions, List<UserResultModel> UserResults);

/// <param name="Points">Null until the poll is scored.</param>
public record UserResultModel(
    string UserId, string DisplayName, List<UserAnswerModel> Answers, int? Points,
    bool IsVoided = false, string? VoidReason = null);

// ─── Leaderboard ──────────────────────────────────────────────────────────────

public record LeaderboardModel(string SeasonId, List<LeaderboardEntryModel> Entries);

public record LeaderboardEntryModel(
    string UserId, string DisplayName, int TotalPoints, int TotalAnswered, int Rank,
    int EarnedPoints, int AdjustmentPoints,
    List<LeaderboardAdjustmentModel> Adjustments, List<LeaderboardVoidModel> Voids,
    int GameDaysPlayed = 0, bool IsRankShared = false);

/// <summary>A point adjustment, shown publicly so a penalty is always explained.</summary>
public record LeaderboardAdjustmentModel(string AdjustmentId, int Points, string Reason);

/// <summary>A game day whose picks were voided for this player, with its reason.</summary>
public record LeaderboardVoidModel(string PollId, string PollTitle, string Reason);

// ─── Fixture import ───────────────────────────────────────────────────────────

public record FixtureImportItemModel(string Title, string Category, DateOnly GameDate, DateTime Deadline, bool AlreadyImported);

/// <summary>Wraps the preview response's fixture list - matches the API's response shape.</summary>
public record FixtureImportPreviewResponseModel(List<FixtureImportItemModel> Fixtures);

// ─── Auth ─────────────────────────────────────────────────────────────────────

/// <summary>
/// OIDC config fetched at boot in Program.cs; matches the API's AuthConfigResponse.
/// </summary>
public record AuthConfigModel(string Authority, string ClientId, string ResponseType, bool UseCognitoLogout = false);

// ─── Requests ─────────────────────────────────────────────────────────────────

public record CreatePollRequest(string Title, DateOnly GameDate, DateTime Deadline, string? PickReveal = null);

/// <summary>Anything left null is unchanged.</summary>
public record UpdatePollRequest(string? Title = null, DateTime? Deadline = null, string? PickReveal = null);

public record RescheduleRequest(DateOnly GameDate, DateTime Deadline);

public record CancelPollRequest(string Reason);

public record CreateQuestionRequest(string Text, int SortOrder, List<CreateOptionRequest> Options);

public record CreateOptionRequest(string Text, int SortOrder);

public record RewordQuestionRequest(string Text, List<RewordOptionRequest> Options);

public record RewordOptionRequest(string OptionId, string Text);

public record SubmitAnswersRequest(List<AnswerItem> Answers);

public record AnswerItem(string QuestionId, string SelectedOptionId);

public record ScorePollRequest(List<ScoreItem> Answers);

public record ScoreItem(string QuestionId, string CorrectOptionId);

public record VoidPicksRequest(string UserId, string Reason);

public record CreateAdjustmentRequest(string UserId, int Points, string Reason, string? SeasonId = null);

public record FixtureImportPreviewRequest(string IcsUrl, DateOnly StartDate, DateOnly? EndDate);
