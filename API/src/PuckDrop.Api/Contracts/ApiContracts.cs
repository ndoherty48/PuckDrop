namespace PuckDrop.Api.Contracts;

// ─── Error ────────────────────────────────────────────────────────────────────

public record ErrorResponse(string Error, string Message);

// ─── Auth ─────────────────────────────────────────────────────────────────────

/// <summary>
/// OIDC config the Blazor app fetches at boot - see PuckDrop.Api.Auth.AuthDiscoveryOptions.
/// </summary>
public record AuthConfigResponse(string Authority, string ClientId, string ResponseType, bool UseCognitoLogout = false);

// ─── Seasons ──────────────────────────────────────────────────────────────────

public record SeasonResponse(string SeasonId, string Name, string StartDate, string EndDate);

// ─── Polls ────────────────────────────────────────────────────────────────────

/// <param name="PickReveal">"WhenVotingCloses" (the default if left out) or "AfterScoring".</param>
public record CreatePollRequest(string Title, string GameDate, string Deadline, string? PickReveal = null);

public record UpdatePollRequest(string? Title, string? Deadline, string? PickReveal = null);

/// <summary>Draft-only: see PollService.RescheduleAsync.</summary>
public record RescheduleRequest(string GameDate, string Deadline);

public record CancelPollRequest(string Reason);

/// <param name="PicksRevealed">
/// Whether everyone's picks can be seen now, by the server's clock.
/// </param>
public record PollResponse(
    string PollId,
    string SeasonId,
    string GameDate,
    string Title,
    string Deadline,
    string Status,
    string CreatedBy,
    string CreatedAt,
    string PickReveal,
    bool PicksRevealed,
    PollCancellationResponse? Cancellation = null);

/// <inheritdoc cref="PollResponse"/>
public record PollDetailResponse(
    string PollId,
    string SeasonId,
    string GameDate,
    string Title,
    string Deadline,
    string Status,
    string CreatedBy,
    string CreatedAt,
    string PickReveal,
    bool PicksRevealed,
    IReadOnlyList<QuestionResponse> Questions,
    PollCancellationResponse? Cancellation = null);

/// <summary>
/// Why a cancelled poll's game day didn't count, and what Restore puts it back to.
/// CancelledByName and CancelledAt are only filled in for admins; players see just the reason.
/// </summary>
public record PollCancellationResponse(
    string Reason,
    string CancelledFromStatus,
    string? CancelledByName,
    string? CancelledAt);

// ─── Fixture import ───────────────────────────────────────────────────────────

public record FixtureImportPreviewRequest(string IcsUrl, string StartDate, string? EndDate);

public record FixtureImportPreviewResponse(IReadOnlyList<FixtureImportItem> Fixtures);

public record FixtureImportItem(string Title, string Category, string GameDate, string Deadline, bool AlreadyImported);

/// <summary>
/// Admin-only: who has picked in each published poll, out of everyone who's picked this season.
/// </summary>
public record SeasonParticipationResponse(int PlayerCount, IReadOnlyList<PollParticipationResponse> Polls);

public record PollParticipationResponse(string PollId, int PickedCount);

/// <summary>
/// Admin-only: one poll's pick count against the season's players, and who hasn't picked yet.
/// </summary>
public record PollParticipationDetailResponse(
    string PollId, int PickedCount, int PlayerCount, IReadOnlyList<PlayerResponse> StillToPick);

public record PlayerResponse(string UserId, string DisplayName);

// ─── Questions ────────────────────────────────────────────────────────────────

public record CreateQuestionRequest(string Text, int SortOrder, IReadOnlyList<CreateOptionRequest> Options);

public record CreateOptionRequest(string Text, int SortOrder);

/// <summary>
/// New wording for a question and every one of its existing options, named by id. Only the text
/// changes - see PollService.RewordQuestionAsync.
/// </summary>
public record RewordQuestionRequest(string Text, IReadOnlyList<RewordOptionRequest> Options);

public record RewordOptionRequest(string OptionId, string Text);

public record QuestionResponse(
    string QuestionId,
    string Text,
    int SortOrder,
    string? CorrectOptionId,
    IReadOnlyList<OptionResponse> Options);

public record OptionResponse(string OptionId, string Text, int SortOrder);

// ─── Answers ──────────────────────────────────────────────────────────────────

public record SubmitAnswersRequest(IReadOnlyList<AnswerItem> Answers);

public record AnswerItem(string QuestionId, string SelectedOptionId);

public record UserAnswerResponse(string QuestionId, string SelectedOptionId, string SubmittedAt, bool? IsCorrect);

// ─── Scoring ──────────────────────────────────────────────────────────────────

public record ScorePollRequest(IReadOnlyList<ScoreItem> Answers);

/// <summary>
/// Voids one player's picks for one game day. The reason is shown publicly on the leaderboard.
/// </summary>
public record VoidPicksRequest(string UserId, string Reason);

public record ScoreItem(string QuestionId, string CorrectOptionId);

// ─── Results ──────────────────────────────────────────────────────────────────

public record PollResultsResponse(
    string PollId,
    string Status,
    IReadOnlyList<QuestionResponse> Questions,
    IReadOnlyList<UserResultResponse> UserResults);

/// <param name="Points">Null until the poll is scored.</param>
public record UserResultResponse(
    string UserId,
    string DisplayName,
    IReadOnlyList<UserAnswerResponse> Answers,
    int? Points,
    bool IsVoided,
    string? VoidReason);

// ─── Leaderboard ──────────────────────────────────────────────────────────────

public record LeaderboardResponse(string SeasonId, IReadOnlyList<LeaderboardEntryResponse> Entries);

public record LeaderboardEntryResponse(
    string UserId,
    string DisplayName,
    int TotalPoints,
    int TotalAnswered,
    int Rank,
    int EarnedPoints,
    int AdjustmentPoints,
    IReadOnlyList<LeaderboardAdjustmentResponse> Adjustments,
    IReadOnlyList<LeaderboardVoidResponse> Voids,
    int GameDaysPlayed,
    bool IsRankShared);

/// <summary>
/// Applies a signed points adjustment. Negative deducts, positive awards; the reason is public.
/// </summary>
public record CreateAdjustmentRequest(string UserId, int Points, string Reason, string? SeasonId = null);

/// <summary>
/// A point adjustment shown publicly beside a player's total, so a penalty is always explained.
/// </summary>
public record LeaderboardAdjustmentResponse(string AdjustmentId, int Points, string Reason);

/// <summary>
/// A game day whose picks were voided for this player, shown publicly with its reason.
/// </summary>
public record LeaderboardVoidResponse(string PollId, string PollTitle, string Reason);
