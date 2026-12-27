using NSubstitute;
using PuckDrop.Application.Models;
using PuckDrop.Application.Repositories;
using PuckDrop.Application.Services;
using PuckDrop.Domain.Entities;
using PuckDrop.Domain.Enums;
using Xunit;

namespace PuckDrop.Application.Tests;

public class ResultsServiceTests
{
    private const string PollId = "poll-1";

    private static GameDayPoll BuildPoll(bool scored)
    {
        var poll = new GameDayPoll
        {
            PollId = PollId,
            SeasonId = "2025-26",
            GameDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Title = "Belfast Giants vs Sheffield Steelers",
            Deadline = DateTime.UtcNow.AddDays(-1),
            CreatedBy = "admin-user"
        };
        if (scored)
        {
            poll.Publish();
            poll.MarkScored(DateTime.UtcNow);
        }
        return poll;
    }

    private static (ResultsService Service, IPollRepository PollRepository, IUserAnswerRepository AnswerRepository) CreateService(
        GameDayPoll poll, IReadOnlyList<UserAnswer> answers, IReadOnlyList<PollVoid>? voids = null,
        IReadOnlyList<Question>? questions = null)
    {
        var pollRepository = Substitute.For<IPollRepository>();
        pollRepository.GetWithQuestionsAsync(PollId, Arg.Any<CancellationToken>())
            .Returns(new PollWithQuestions(poll, questions ?? [], []));

        var answerRepository = Substitute.For<IUserAnswerRepository>();
        answerRepository.GetAllAnswersForPollAsync(PollId, Arg.Any<CancellationToken>()).Returns(answers);

        var leaderboardRepository = Substitute.For<ILeaderboardRepository>();
        leaderboardRepository.GetSeasonFactsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new SeasonFacts([], voids ?? [], []));

        return (new ResultsService(pollRepository, answerRepository, leaderboardRepository), pollRepository, answerRepository);
    }

    [Fact]
    public async Task GetPollResultsAsync_PollNotFound_ThrowsKeyNotFoundException()
    {
        var pollRepository = Substitute.For<IPollRepository>();
        pollRepository.GetWithQuestionsAsync(PollId, Arg.Any<CancellationToken>()).Returns((PollWithQuestions?)null);
        var service = new ResultsService(
            pollRepository, Substitute.For<IUserAnswerRepository>(), Substitute.For<ILeaderboardRepository>());

        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.GetPollResultsAsync(PollId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetPollResultsAsync_PollNotScored_ThrowsInvalidOperationException()
    {
        var (service, _, _) = CreateService(BuildPoll(scored: false), []);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetPollResultsAsync(PollId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetPollResultsAsync_GroupsAnswersByUser_AndOrdersByPointsDescending()
    {
        var answers = new List<UserAnswer>
        {
            Answer("user-1", "Nathan", "q1", isCorrect: true),
            Answer("user-1", "Nathan", "q2", isCorrect: false),
            Answer("user-2", "Friend", "q1", isCorrect: true),
            Answer("user-2", "Friend", "q2", isCorrect: true)
        };
        var (service, _, _) = CreateService(BuildPoll(scored: true), answers);

        var results = await service.GetPollResultsAsync(PollId, TestContext.Current.CancellationToken);

        Assert.Equal(2, results.UserResults.Count);
        Assert.Equal("user-2", results.UserResults[0].UserId); // 2 points, ranks above user-1's 1
        Assert.Equal(2, results.UserResults[0].Points);
        Assert.Equal("user-1", results.UserResults[1].UserId);
        Assert.Equal(1, results.UserResults[1].Points);
    }

    [Fact]
    public async Task GetPollResultsAsync_UserWithZeroCorrectAnswers_StillAppearsInResults()
    {
        var answers = new List<UserAnswer> { Answer("user-1", "Nathan", "q1", isCorrect: false) };
        var (service, _, _) = CreateService(BuildPoll(scored: true), answers);

        var results = await service.GetPollResultsAsync(PollId, TestContext.Current.CancellationToken);

        Assert.Single(results.UserResults);
        Assert.Equal(0, results.UserResults[0].Points);
    }

    private static UserAnswer Answer(string userId, string displayName, string questionId, bool isCorrect)
    {
        var answer = new UserAnswer
        {
            UserId = userId,
            DisplayName = displayName,
            PollId = PollId,
            QuestionId = questionId,
            SelectedOptionId = "some-option"
        };
        answer.Evaluate(isCorrect ? "some-option" : "different-option");
        return answer;
    }

    // ─── Before scoring ─────────────────────────────────────────────────────

    private static GameDayPoll BuildUnscoredPoll(PollStatus status, PickReveal pickReveal, DateTime deadline)
    {
        var poll = BuildPoll(scored: false);
        poll.PickReveal = pickReveal;
        poll.Deadline = deadline;
        poll.Publish();
        if (status == PollStatus.Closed) poll.Close();
        return poll;
    }

    public static TheoryData<PollStatus, PickReveal, int> HiddenPolls => new()
    {
        { PollStatus.Open, PickReveal.WhenVotingCloses, 1 },
        { PollStatus.Open, PickReveal.AfterScoring, 1 },
        { PollStatus.Open, PickReveal.AfterScoring, -1 },
        { PollStatus.Closed, PickReveal.AfterScoring, -1 }
    };

    [Theory]
    [MemberData(nameof(HiddenPolls))]
    public async Task GetPollResultsAsync_WhilePicksAreHidden_Throws_WithoutReadingAnyPicks(
        PollStatus status, PickReveal pickReveal, int deadlineInDays)
    {
        var poll = BuildUnscoredPoll(status, pickReveal, DateTime.UtcNow.AddDays(deadlineInDays));
        var (service, _, answerRepository) = CreateService(poll, []);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GetPollResultsAsync(PollId, TestContext.Current.CancellationToken));

        await answerRepository.DidNotReceiveWithAnyArgs().GetAllAnswersForPollAsync(default!, default);
    }

    [Theory]
    [InlineData(PollStatus.Open)]
    [InlineData(PollStatus.Closed)]
    public async Task GetPollResultsAsync_RevealedButNotScored_HasPicksInNameOrder_AndNothingFromAHalfFinishedScoring(PollStatus status)
    {
        var question = new Question { QuestionId = "q1", PollId = PollId, Text = "Who wins?", SortOrder = 1 };
        question.SetCorrectOption("some-option");
        var poll = BuildUnscoredPoll(status, PickReveal.WhenVotingCloses, DateTime.UtcNow.AddHours(-1));
        var (service, _, _) = CreateService(
            poll,
            [Answer("user-1", "Sam", "q1", isCorrect: true), Answer("user-2", "Aoife", "q1", isCorrect: false)],
            questions: [question]);

        var results = await service.GetPollResultsAsync(PollId, TestContext.Current.CancellationToken);

        Assert.Equal(["Aoife", "Sam"], results.UserResults.Select(u => u.DisplayName));
        Assert.All(results.UserResults, u => Assert.Null(u.Points));
        var answers = results.UserResults.SelectMany(u => u.Answers).ToList();
        Assert.All(answers, a => Assert.Equal("some-option", a.SelectedOptionId));
        Assert.All(answers, a => Assert.Null(a.IsCorrect));
        var shown = Assert.Single(results.Questions);
        Assert.Equal("Who wins?", shown.Text);
        Assert.Null(shown.CorrectOptionId);
    }
}
