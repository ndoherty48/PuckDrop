using PuckDrop.Domain.Entities;
using PuckDrop.Domain.Enums;
using Xunit;

namespace PuckDrop.Domain.Tests;

public class GameDayPollTests
{
    private static GameDayPoll CreatePoll(DateTime deadline) => new()
    {
        PollId = "poll-1",
        SeasonId = "2025-26",
        GameDate = DateOnly.FromDateTime(deadline),
        Title = "Belfast Giants vs Sheffield Steelers",
        Deadline = deadline,
        CreatedBy = "admin-user"
    };

    private static readonly DateTime FutureDeadline = DateTime.UtcNow.AddDays(1);
    private static readonly DateTime PastDeadline = DateTime.UtcNow.AddDays(-1);

    // ─── Publish ────────────────────────────────────────────────────────────

    [Fact]
    public void Publish_FromDraft_TransitionsToOpen()
    {
        var poll = CreatePoll(FutureDeadline);

        poll.Publish();

        Assert.Equal(PollStatus.Open, poll.Status);
    }

    [Fact]
    public void Publish_FromOpen_Throws()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        Assert.Throws<InvalidOperationException>(poll.Publish);
    }

    [Fact]
    public void Publish_FromClosed_Throws()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();
        poll.Close();

        Assert.Throws<InvalidOperationException>(poll.Publish);
    }

    [Fact]
    public void Publish_FromScored_Throws()
    {
        var poll = CreatePoll(PastDeadline);
        poll.Publish();
        poll.MarkScored(DateTime.UtcNow);

        Assert.Throws<InvalidOperationException>(poll.Publish);
    }

    // ─── Close ──────────────────────────────────────────────────────────────

    [Fact]
    public void Close_FromOpen_TransitionsToClosed()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        poll.Close();

        Assert.Equal(PollStatus.Closed, poll.Status);
    }

    [Fact]
    public void Close_FromDraft_Throws()
    {
        var poll = CreatePoll(FutureDeadline);

        Assert.Throws<InvalidOperationException>(poll.Close);
    }

    [Fact]
    public void Close_FromClosed_Throws()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();
        poll.Close();

        Assert.Throws<InvalidOperationException>(poll.Close);
    }

    [Fact]
    public void Close_FromScored_Throws()
    {
        var poll = CreatePoll(PastDeadline);
        poll.Publish();
        poll.MarkScored(DateTime.UtcNow);

        Assert.Throws<InvalidOperationException>(poll.Close);
    }

    // ─── MarkScored ─────────────────────────────────────────────────────────

    [Fact]
    public void MarkScored_FromClosed_TransitionsToScored()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();
        poll.Close();

        poll.MarkScored(DateTime.UtcNow);

        Assert.Equal(PollStatus.Scored, poll.Status);
    }

    [Fact]
    public void MarkScored_FromOpenWithDeadlinePassed_TransitionsToScored()
    {
        var poll = CreatePoll(PastDeadline);
        poll.Publish();

        poll.MarkScored(DateTime.UtcNow);

        Assert.Equal(PollStatus.Scored, poll.Status);
    }

    [Fact]
    public void MarkScored_FromOpenWithDeadlineExactlyNow_TransitionsToScored()
    {
        // MarkScored's guard is `utcNow >= Deadline` (inclusive), unlike IsAcceptingAnswers'
        // strict `<` - exercise the boundary explicitly so a future refactor can't silently
        // flip one without the other.
        var deadline = DateTime.UtcNow;
        var poll = CreatePoll(deadline);
        poll.Publish();

        poll.MarkScored(deadline);

        Assert.Equal(PollStatus.Scored, poll.Status);
    }

    [Fact]
    public void MarkScored_FromOpenWithDeadlineNotPassed_Throws()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        Assert.Throws<InvalidOperationException>(() => poll.MarkScored(DateTime.UtcNow));
    }

    [Fact]
    public void MarkScored_FromDraft_Throws()
    {
        var poll = CreatePoll(PastDeadline);

        Assert.Throws<InvalidOperationException>(() => poll.MarkScored(DateTime.UtcNow));
    }

    [Fact]
    public void MarkScored_FromScored_StaysScored_BecauseThatIsARescore()
    {
        // This used to throw, purely to stop the old running-sum leaderboard double-counting.
        // Totals are folded from facts now, so re-scoring overwrites and the guard is gone -
        // which is what lets an admin fix a wrong correct option after the fact.
        var poll = CreatePoll(PastDeadline);
        poll.Publish();
        poll.MarkScored(DateTime.UtcNow);

        poll.MarkScored(DateTime.UtcNow);

        Assert.Equal(PollStatus.Scored, poll.Status);
    }

    [Fact]
    public void EnsureCanBeScored_FromScored_DoesNotThrow()
    {
        var poll = CreatePoll(PastDeadline);
        poll.Publish();
        poll.MarkScored(DateTime.UtcNow);

        poll.EnsureCanBeScored(DateTime.UtcNow);

        Assert.Equal(PollStatus.Scored, poll.Status);
    }

    // ─── EnsureCanBeScored ──────────────────────────────────────────────────

    [Fact]
    public void EnsureCanBeScored_FromClosed_LeavesStatusUnchanged()
    {
        // The whole point of splitting this out of MarkScored: validating must not transition the
        // poll, so scoring can check up front and apply the status only once every write has landed.
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();
        poll.Close();

        poll.EnsureCanBeScored(DateTime.UtcNow);

        Assert.Equal(PollStatus.Closed, poll.Status);
    }

    [Fact]
    public void EnsureCanBeScored_FromOpenWithDeadlinePassed_LeavesStatusUnchanged()
    {
        var poll = CreatePoll(PastDeadline);
        poll.Publish();

        poll.EnsureCanBeScored(DateTime.UtcNow);

        Assert.Equal(PollStatus.Open, poll.Status);
    }

    [Fact]
    public void EnsureCanBeScored_FromDraft_Throws()
    {
        var poll = CreatePoll(PastDeadline);

        Assert.Throws<InvalidOperationException>(() => poll.EnsureCanBeScored(DateTime.UtcNow));
    }

    [Fact]
    public void EnsureCanBeScored_FromOpenWithDeadlineNotPassed_Throws()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        Assert.Throws<InvalidOperationException>(() => poll.EnsureCanBeScored(DateTime.UtcNow));
    }

    // ─── IsAcceptingAnswers ─────────────────────────────────────────────────

    [Fact]
    public void IsAcceptingAnswers_OpenBeforeDeadline_ReturnsTrue()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        Assert.True(poll.IsAcceptingAnswers(DateTime.UtcNow));
    }

    [Fact]
    public void IsAcceptingAnswers_OpenExactlyAtDeadline_ReturnsFalse()
    {
        // Strict `<` - the exact-equality boundary is the opposite of MarkScored's `>=`.
        var deadline = DateTime.UtcNow;
        var poll = CreatePoll(deadline);
        poll.Publish();

        Assert.False(poll.IsAcceptingAnswers(deadline));
    }

    [Fact]
    public void IsAcceptingAnswers_OpenAfterDeadline_ReturnsFalse()
    {
        var poll = CreatePoll(PastDeadline);
        poll.Publish();

        Assert.False(poll.IsAcceptingAnswers(DateTime.UtcNow));
    }

    [Fact]
    public void IsAcceptingAnswers_DraftBeforeDeadline_ReturnsFalse()
    {
        var poll = CreatePoll(FutureDeadline);

        Assert.False(poll.IsAcceptingAnswers(DateTime.UtcNow));
    }

    // ─── Cancel ─────────────────────────────────────────────────────────────

    private const string CancelReason = "Postponed: Steelers' travel cancelled by the storm.";
    private static readonly DateTime CancelledAt = new(2026, 10, 16, 9, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void Cancel_FromOpen_TransitionsToCancelledAndRecordsWhoWhenWhyAndWhatFrom()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        poll.Cancel(CancelReason, "admin-2", "Ciara D.", CancelledAt);

        Assert.Equal(PollStatus.Cancelled, poll.Status);
        Assert.Equal(PollStatus.Open, poll.CancelledFromStatus);
        Assert.Equal(CancelReason, poll.CancellationReason);
        Assert.Equal("admin-2", poll.CancelledBy);
        Assert.Equal("Ciara D.", poll.CancelledByName);
        Assert.Equal(CancelledAt, poll.CancelledAt);
    }

    [Fact]
    public void Cancel_FromScored_Throws_SoCancellingNeverChangesTheLeaderboard()
    {
        var poll = CreatePoll(PastDeadline);
        poll.Publish();
        poll.MarkScored(DateTime.UtcNow);

        Assert.Throws<InvalidOperationException>(() => poll.Cancel(CancelReason, "admin-2", "Ciara D.", CancelledAt));
        Assert.Equal(PollStatus.Scored, poll.Status);
    }

    [Fact]
    public void Cancel_WhenAlreadyCancelled_Throws_AndKeepsWhatItWasCancelledFrom()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();
        poll.Cancel(CancelReason, "admin-2", "Ciara D.", CancelledAt);

        Assert.Throws<InvalidOperationException>(() => poll.Cancel("Another reason", "admin-3", "Ciara D.", CancelledAt));
        Assert.Equal(PollStatus.Open, poll.CancelledFromStatus);
        Assert.Equal(CancelReason, poll.CancellationReason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Cancel_WithBlankReason_Throws_BecausePlayersWouldSeeAnUnexplainedCancellation(string reason)
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        Assert.Throws<ArgumentException>(() => poll.Cancel(reason, "admin-2", "Ciara D.", CancelledAt));
        Assert.Equal(PollStatus.Open, poll.Status);
    }

    [Fact]
    public void Cancel_TrimsTheReason()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        poll.Cancel("  Ice plant failure  ", "admin-2", "Ciara D.", CancelledAt);

        Assert.Equal("Ice plant failure", poll.CancellationReason);
    }

    // ─── Restore ────────────────────────────────────────────────────────────

    [Fact]
    public void Restore_ReturnsToTheStatusItWasCancelledFrom_AndClearsTheCancellation()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();
        poll.Close();
        poll.Cancel(CancelReason, "admin-2", "Ciara D.", CancelledAt);

        poll.Restore();

        Assert.Equal(PollStatus.Closed, poll.Status);
        Assert.Null(poll.CancelledFromStatus);
        Assert.Null(poll.CancellationReason);
        Assert.Null(poll.CancelledBy);
        Assert.Null(poll.CancelledByName);
        Assert.Null(poll.CancelledAt);
    }

    [Fact]
    public void Restore_WhenNotCancelled_Throws()
    {
        var poll = CreatePoll(FutureDeadline);
        poll.Publish();

        Assert.Throws<InvalidOperationException>(() => poll.Restore());
        Assert.Equal(PollStatus.Open, poll.Status);
    }

    // ─── A cancelled poll refuses everything but Restore ────────────────────

    private static GameDayPoll CreateCancelledPoll(DateTime deadline)
    {
        var poll = CreatePoll(deadline);
        poll.Publish();
        poll.Cancel(CancelReason, "admin-2", "Ciara D.", CancelledAt);
        return poll;
    }

    [Fact]
    public void IsAcceptingAnswers_CancelledBeforeDeadline_ReturnsFalse()
    {
        var poll = CreateCancelledPoll(FutureDeadline);

        Assert.False(poll.IsAcceptingAnswers(DateTime.UtcNow));
    }

    [Fact]
    public void EnsureCanBeScored_WhenCancelled_Throws_EvenWithTheDeadlinePassed()
    {
        var poll = CreateCancelledPoll(PastDeadline);

        Assert.Throws<InvalidOperationException>(() => poll.EnsureCanBeScored(DateTime.UtcNow));
    }

    [Fact]
    public void PublishCloseAndReschedule_WhenCancelled_AllThrow()
    {
        var poll = CreateCancelledPoll(FutureDeadline);

        Assert.Throws<InvalidOperationException>(() => poll.Publish());
        Assert.Throws<InvalidOperationException>(() => poll.Close());
        Assert.Throws<InvalidOperationException>(() => poll.Reschedule(DateOnly.FromDateTime(FutureDeadline), FutureDeadline));
        Assert.Equal(PollStatus.Cancelled, poll.Status);
    }

    // ─── Showing everyone's picks ───────────────────────────────────────────

    private static GameDayPoll CreatePoll(PollStatus status, PickReveal pickReveal, DateTime deadline)
    {
        var poll = CreatePoll(deadline);
        poll.PickReveal = pickReveal;
        if (status == PollStatus.Draft) return poll;
        poll.Publish();
        if (status is PollStatus.Closed or PollStatus.Scored) poll.Close();
        if (status == PollStatus.Scored) poll.MarkScored(DateTime.UtcNow);
        if (status == PollStatus.Cancelled) poll.Cancel(CancelReason, "admin-2", "Ciara D.", CancelledAt);
        return poll;
    }

    [Theory]
    [InlineData(PollStatus.Draft, PickReveal.WhenVotingCloses, false, false)]
    [InlineData(PollStatus.Draft, PickReveal.AfterScoring, false, false)]
    [InlineData(PollStatus.Open, PickReveal.WhenVotingCloses, false, true)]
    [InlineData(PollStatus.Open, PickReveal.AfterScoring, false, false)]
    [InlineData(PollStatus.Closed, PickReveal.WhenVotingCloses, true, true)]
    [InlineData(PollStatus.Closed, PickReveal.AfterScoring, false, false)]
    [InlineData(PollStatus.Scored, PickReveal.WhenVotingCloses, true, true)]
    [InlineData(PollStatus.Scored, PickReveal.AfterScoring, true, true)]
    [InlineData(PollStatus.Cancelled, PickReveal.WhenVotingCloses, false, false)]
    [InlineData(PollStatus.Cancelled, PickReveal.AfterScoring, false, false)]
    public void ArePicksRevealed_ByStatusAndSetting(
        PollStatus status, PickReveal pickReveal, bool beforeDeadline, bool atDeadlineAndAfter)
    {
        var poll = CreatePoll(status, pickReveal, FutureDeadline);

        Assert.Equal(beforeDeadline, poll.ArePicksRevealed(FutureDeadline.AddTicks(-1)));
        Assert.Equal(atDeadlineAndAfter, poll.ArePicksRevealed(FutureDeadline));
        Assert.Equal(atDeadlineAndAfter, poll.ArePicksRevealed(FutureDeadline.AddHours(1)));
    }

    [Fact]
    public void ArePicksRevealed_IsNeverTrueWhilePicksCanChange()
    {
        var poll = CreatePoll(PollStatus.Open, PickReveal.WhenVotingCloses, FutureDeadline);

        foreach (var now in new[] { FutureDeadline.AddTicks(-1), FutureDeadline, FutureDeadline.AddTicks(1) })
            Assert.NotEqual(poll.IsAcceptingAnswers(now), poll.ArePicksRevealed(now));
    }

    [Fact]
    public void Restore_KeepsWhenPicksAreShown()
    {
        var poll = CreatePoll(PollStatus.Cancelled, PickReveal.WhenVotingCloses, PastDeadline);

        poll.Restore();

        Assert.Equal(PickReveal.WhenVotingCloses, poll.PickReveal);
        Assert.True(poll.ArePicksRevealed(DateTime.UtcNow));
    }

    [Theory]
    [InlineData(PollStatus.Draft, 1, true)]
    [InlineData(PollStatus.Draft, -1, true)]
    [InlineData(PollStatus.Open, 1, true)]
    [InlineData(PollStatus.Open, -1, false)]
    [InlineData(PollStatus.Closed, 1, false)]
    [InlineData(PollStatus.Scored, 1, false)]
    [InlineData(PollStatus.Cancelled, 1, false)]
    public void ChangePickReveal_LocksOnceVotingHasClosed(PollStatus status, int deadlineInDays, bool allowed)
    {
        var poll = CreatePoll(status, PickReveal.AfterScoring, DateTime.UtcNow.AddDays(deadlineInDays));

        var change = () => poll.ChangePickReveal(PickReveal.WhenVotingCloses, DateTime.UtcNow);

        if (allowed) change(); else Assert.Throws<InvalidOperationException>(change);
        Assert.Equal(allowed ? PickReveal.WhenVotingCloses : PickReveal.AfterScoring, poll.PickReveal);
    }

    [Fact]
    public void ChangeDeadline_OncePicksAreRevealed_Throws_UnlessItIsTheSameDeadline()
    {
        var poll = CreatePoll(PollStatus.Open, PickReveal.WhenVotingCloses, PastDeadline);

        Assert.Throws<InvalidOperationException>(() => poll.ChangeDeadline(FutureDeadline, DateTime.UtcNow));
        poll.ChangeDeadline(PastDeadline, DateTime.UtcNow);

        Assert.Equal(PastDeadline, poll.Deadline);
    }

    [Theory]
    [InlineData(PickReveal.WhenVotingCloses, 1)]
    [InlineData(PickReveal.AfterScoring, -1)]
    public void ChangeDeadline_WhilePicksAreHidden_MovesIt(PickReveal pickReveal, int deadlineInDays)
    {
        var poll = CreatePoll(PollStatus.Open, pickReveal, DateTime.UtcNow.AddDays(deadlineInDays));
        var newDeadline = DateTime.UtcNow.AddDays(3);

        poll.ChangeDeadline(newDeadline, DateTime.UtcNow);

        Assert.Equal(newDeadline, poll.Deadline);
    }
}
