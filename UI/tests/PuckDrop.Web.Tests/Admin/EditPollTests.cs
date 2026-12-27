using System.Net;
using System.Net.Http.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using PuckDrop.Web.Pages.Admin;
using PuckDrop.Web.Services;
using PuckDrop.Web.Tests.TestSupport;
using Xunit;

namespace PuckDrop.Web.Tests.Admin;

public class EditPollTests : BunitContext
{
    private const string PollId = "poll-1";

    private static QuestionModel Question(string questionId, string text, int sortOrder, params string[] options) =>
        new(questionId, text, sortOrder, null, options.Select((o, i) => new OptionModel($"{questionId}-o{i}", o, i)).ToList());

    private static PollDetailModel BuildPoll(params QuestionModel[] questions) => BuildPoll("Draft", questions);

    private static PollDetailModel BuildPoll(string status, params QuestionModel[] questions) => new(
        PollId, "2026-27", new DateOnly(2026, 9, 23), "Belfast Giants vs Guildford Flames",
        new DateTime(2026, 9, 23, 19, 15, 0), status, "admin", DateTime.UtcNow, questions.ToList());

    // What the fake API currently returns for the poll - tests replace it to simulate the reload
    // that follows an add or delete.
    private PollDetailModel _currentPoll = BuildPoll(Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));

    private ConfirmDialogStub Confirm { get; set; } = null!;

    private IRenderedComponent<EditPoll> RenderEditPoll(RoutingHttpMessageHandler? handler = null, bool confirmResult = true)
    {
        handler ??= new RoutingHttpMessageHandler();
        handler.Map(HttpMethod.Get, $"polls/{PollId}", _ =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_currentPoll) });
        Services.AddSingleton(handler.BuildClient());
        Services.AddSingleton(TimeZoneInfo.FindSystemTimeZoneById("Europe/London"));
        Confirm = ConfirmDialogStub.Register(this, confirmResult);

        return Render<EditPoll>(parameters => parameters.Add(p => p.PollId, PollId));
    }

    private static IElement Button(IRenderedComponent<EditPoll> cut, string visibleTextStart) =>
        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(visibleTextStart));

    [Fact]
    public void ShowsThePollAndItsQuestions_WithDeleteNamingTheQuestion()
    {
        var cut = RenderEditPoll();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Belfast Giants vs Guildford Flames", cut.Find("h1").TextContent.Trim());
            Assert.Contains("Questions (1)", cut.Find("#questions-title").TextContent);
            Assert.Equal("Question 1: Who wins?", cut.Find(".edit-question h3").TextContent.Trim());
            Assert.Equal(new[] { "Belfast Giants", "Guildford Flames" }, cut.FindAll(".edit-option").Select(o => o.TextContent.Trim()));
            Assert.Equal("Delete question 1", Button(cut, "Delete").TextContent.Trim());
        });
    }

    [Fact]
    public void AddQuestion_WithBlankFields_ShowsErrors_WithoutCallingTheApi()
    {
        // No POST route is registered, so an API call would show "Failed to add question".
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Add question"));

        Button(cut, "Add question").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Enter the question", cut.Markup);
            Assert.Contains("Enter at least 2 options", cut.Markup);
            Assert.Equal("true", cut.Find("#new-question").GetAttribute("aria-invalid"));
            Assert.DoesNotContain("Failed to add question", cut.Markup);
        });
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void AddQuestion_Valid_PostsTrimmedText_ReloadsAndAnnouncesIt()
    {
        string? submittedBody = null;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/questions", request =>
            {
                submittedBody = request.Content!.ReadAsStringAsync().Result;
                _currentPoll = BuildPoll(
                    Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"),
                    Question("q2", "Will it go to overtime?", 2, "Yes", "No"));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_currentPoll.Questions[1]) };
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => cut.Find("#new-question"));

        cut.Find("#new-question").Change("Will it go to overtime?");
        cut.Find("#new-option-0").Change("Yes");
        cut.Find("#new-option-1").Change(" No ");
        Button(cut, "Add question").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Added “Will it go to overtime?”.", cut.Find("[role=status]").TextContent);
            Assert.Equal(2, cut.FindAll(".edit-question").Count);
            Assert.Equal("", cut.Find("#new-question").GetAttribute("value") ?? "");
        });
        Assert.NotNull(submittedBody);
        Assert.Contains("\"text\":\"No\"", submittedBody);
        Assert.Contains("\"sortOrder\":2", submittedBody);
    }

    [Fact]
    public void AddOption_AddsALabelledInputWithARemoveButton()
    {
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Add option"));
        Assert.Equal(2, cut.FindAll(".edit-option-row input").Count);
        Assert.Empty(cut.FindAll("button[aria-label^='Remove option']"));

        Button(cut, "Add option").Click();

        Assert.Equal(3, cut.FindAll(".edit-option-row input").Count);
        Assert.Contains("Option 3", cut.Find("label[for='new-option-2']").TextContent);

        cut.Find("button[aria-label='Remove option 3']").Click();

        Assert.Equal(2, cut.FindAll(".edit-option-row input").Count);
    }

    [Fact]
    public void DeleteQuestion_CallsTheApi_AnnouncesIt_AndMovesFocus()
    {
        var deleteCalled = false;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Delete, $"polls/{PollId}/questions/q1", _ =>
            {
                deleteCalled = true;
                _currentPoll = BuildPoll();
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Delete"));

        Button(cut, "Delete").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.True(deleteCalled);
            Assert.Contains("Deleted “Who wins?”.", cut.Find("[role=status]").TextContent);
            Assert.Contains("No questions yet", cut.Markup);
        });
        JSInterop.VerifyFocusAsyncInvoke();
    }

    // ─── The next-step panel ────────────────────────────────────────────────

    [Fact]
    public void Publish_UserConfirms_OpensThePoll_WithoutLeavingThePage()
    {
        var publishCalled = false;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/publish", _ =>
            {
                publishCalled = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(_currentPoll with { Status = "Open" })
                };
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Publish"));

        Button(cut, "Publish").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.True(publishCalled);
            Assert.Contains("“Belfast Giants vs Guildford Flames” is now open for picks.", cut.Find("[role=status]").TextContent);
            // Still on the edit page, now showing what comes next for an Open poll
            Assert.Equal("Belfast Giants vs Guildford Flames", cut.Find("h1").TextContent.Trim());
            Assert.Equal("Open for picks", cut.Find("#next-step-title").TextContent.Trim());
            Assert.Equal("Close voting", Button(cut, "Close voting").TextContent.Trim());
            Assert.NotNull(cut.Find($"a[href='poll/{PollId}']"));
        });
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void Publish_UserCancelsConfirm_DoesNotCallTheApi()
    {
        var publishCalled = false;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/publish", _ => { publishCalled = true; return new HttpResponseMessage(HttpStatusCode.OK); });
        var cut = RenderEditPoll(handler, confirmResult: false);
        cut.WaitForAssertion(() => Button(cut, "Publish"));

        Button(cut, "Publish").Click();

        cut.WaitForAssertion(() => Assert.NotNull(Confirm.LastRequest));
        Assert.False(publishCalled);
        Assert.Equal("Ready to publish?", cut.Find("#next-step-title").TextContent.Trim());
    }

    [Fact]
    public void Publish_WithNoQuestions_SaysWhatsMissing_WithoutCallingTheApi()
    {
        // Publish stays enabled with nothing to answer; it points at the empty form instead.
        _currentPoll = BuildPoll();
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Publish"));

        Button(cut, "Publish").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Add a question before publishing.", cut.Find("[role=alert]").TextContent);
            Assert.DoesNotContain("Failed to publish poll", cut.Markup);
        });
        Assert.Null(Confirm.LastRequest);
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void Publish_RejectedByTheApiAsEmpty_ShowsThatReason_NotTheGenericError()
    {
        // The poll has a question here but not on the server - another admin deleted the last one.
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/publish", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { error = "INVALID_OPERATION", message = "Cannot publish a poll with no questions. Add at least one question first." })
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Publish"));

        Button(cut, "Publish").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Add a question before publishing.", cut.Find("[role=alert]").TextContent);
            Assert.DoesNotContain("Failed to publish poll", cut.Markup);
            Assert.Equal("Ready to publish?", cut.Find("#next-step-title").TextContent.Trim());
        });
    }

    [Fact]
    public void Publish_Fails_ShowsAnError_AndLeavesItInDraft()
    {
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/publish", _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Publish"));

        Button(cut, "Publish").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Failed to publish poll. Please try again.", cut.Find("[role=alert]").TextContent);
            Assert.Equal("Ready to publish?", cut.Find("#next-step-title").TextContent.Trim());
        });
    }

    [Fact]
    public void CloseVoting_OnAnOpenPoll_AnnouncesIt_AndOffersScoring()
    {
        _currentPoll = BuildPoll("Open", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/close", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(_currentPoll with { Status = "Closed" })
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Close voting"));

        Button(cut, "Close voting").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Voting is closed for “Belfast Giants vs Guildford Flames”.", cut.Find("[role=status]").TextContent);
            Assert.Equal("Voting closed", cut.Find("#next-step-title").TextContent.Trim());
            Assert.NotNull(cut.Find($"a[href='admin/polls/{PollId}/score']"));
        });
    }

    // ─── Reschedule (Draft only) ────────────────────────────────────────────

    [Fact]
    public void Reschedule_Draft_ShowsTheEditButton()
    {
        var cut = RenderEditPoll();

        cut.WaitForAssertion(() => Assert.NotNull(Button(cut, "Edit date and time")));
    }

    [Theory]
    [InlineData("Open", "Open for picks")]
    [InlineData("Closed", "Voting closed")]
    [InlineData("Scored", "Poll scored")]
    public void Reschedule_NotDraft_HidesTheEditButton(string status, string expectedNextStepTitle)
    {
        _currentPoll = BuildPoll(status, Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));

        var cut = RenderEditPoll();

        cut.WaitForAssertion(() => Assert.Equal(expectedNextStepTitle, cut.Find("#next-step-title").TextContent.Trim()));
        // The modal's own (always-rendered, natively-hidden) title text also reads "Edit date and
        // time", so check for the trigger button specifically rather than the string anywhere.
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Trim() == "Edit date and time");
    }

    [Fact]
    public void Reschedule_Save_UpdatesTheDisplayedDateAndTime()
    {
        JSInterop.SetupVoid("puckDropDialog.show", _ => true).SetVoidResult();
        JSInterop.SetupVoid("puckDropDialog.close", _ => true).SetVoidResult();

        var newDate = new DateOnly(2026, 9, 30);
        // Admin types 18:00 in their own timezone (BST, UTC+1 in late September); the server is
        // sent and returns the UTC equivalent, and the page converts it back to 18:00 for display.
        var newDeadlineLocal = new DateTime(2026, 9, 30, 18, 0, 0);
        var newDeadlineUtc = new DateTime(2026, 9, 30, 17, 0, 0, DateTimeKind.Utc);
        string? submittedBody = null;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/reschedule", request =>
            {
                submittedBody = request.Content!.ReadAsStringAsync().Result;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PollModel(
                        PollId, "2026-27", newDate, _currentPoll.Title, newDeadlineUtc, "Draft", "admin", DateTime.UtcNow))
                };
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Edit date and time"));

        Button(cut, "Edit date and time").Click();
        cut.Find("#rescheduleDate").Change(newDate.ToString("yyyy-MM-dd"));
        cut.Find("#rescheduleDeadline").Change(newDeadlineLocal.ToString("yyyy-MM-ddTHH:mm:ss"));
        Button(cut, "Save").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Date and time updated.", cut.Find("[role=status]").TextContent);
            Assert.Contains("Wed 30 Sep 2026", cut.Markup);
            Assert.Contains("Wed 30 Sep, 18:00", cut.Markup);
        });
        Assert.NotNull(submittedBody);
        Assert.Contains("\"gameDate\":\"2026-09-30\"", submittedBody);
        Assert.Contains("\"deadline\":\"2026-09-30T17:00:00", submittedBody);
    }

    [Fact]
    public void Reschedule_RejectedByTheApi_ShowsTheErrorInsideTheModal_NotAsThePageError()
    {
        JSInterop.SetupVoid("puckDropDialog.show", _ => true).SetVoidResult();
        JSInterop.SetupVoid("puckDropDialog.close", _ => true).SetVoidResult();

        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/reschedule", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { error = "INVALID_OPERATION", message = "The new game date must stay within the current season." })
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Edit date and time"));

        Button(cut, "Edit date and time").Click();
        Button(cut, "Save").Click();

        cut.WaitForAssertion(() =>
            Assert.Contains("The new game date must stay within the current season.", cut.Find(".pd-dialog").TextContent));
        // Not surfaced as the page-level error banner (.edit-message) - the admin is still mid-edit.
        Assert.Empty(cut.FindAll(".edit-message"));
    }

    [Fact]
    public void Reschedule_Cancel_DiscardsChanges_WithoutCallingTheApi()
    {
        JSInterop.SetupVoid("puckDropDialog.show", _ => true).SetVoidResult();
        JSInterop.SetupVoid("puckDropDialog.close", _ => true).SetVoidResult();

        var rescheduleCalled = false;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/reschedule", _ => { rescheduleCalled = true; return new HttpResponseMessage(HttpStatusCode.OK); });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Edit date and time"));

        Button(cut, "Edit date and time").Click();
        cut.Find("#rescheduleDate").Change("2026-10-15");
        Button(cut, "Cancel").Click();

        Assert.False(rescheduleCalled);
        Assert.Contains("Wed 23 Sep 2026", cut.Markup);
    }

    // ─── Cancel / restore ───────────────────────────────────────────────────

    // A Modal's markup stays in the page while it's closed, so the page's own Cancel game button
    // has to be told apart from the confirm button inside the dialog that carries the same label.
    private static IEnumerable<IElement> PageButtons(IRenderedComponent<EditPoll> cut) =>
        cut.FindAll("button").Where(b => b.Closest(".pd-dialog") is null);

    private static IElement CancelGameTrigger(IRenderedComponent<EditPoll> cut) =>
        PageButtons(cut).First(b => b.TextContent.Trim() == "Cancel game");

    private static PollDetailModel BuildCancelledPoll(string cancelledFrom = "Open") =>
        BuildPoll("Cancelled", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames")) with
        {
            Cancellation = new PollCancellationModel(
                "Postponed: storm.", cancelledFrom, "Ciara D.", new DateTime(2026, 9, 16, 9, 30, 0, DateTimeKind.Utc))
        };

    [Fact]
    public void CancelledPoll_ShowsTheReasonAndWhoCancelledIt_OffersRestore_AndLocksTheQuestions()
    {
        _currentPoll = BuildCancelledPoll();

        var cut = RenderEditPoll();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Cancelled", cut.Find(".edit-head .pd-badge").TextContent);
            Assert.Equal("Cancelled", cut.Find("#next-step-title").TextContent.Trim());
            Assert.Contains("Postponed: storm.", cut.Find(".edit-next blockquote").TextContent);
            Assert.Contains("Cancelled by Ciara D. · Wed 16 Sep 2026", cut.Find(".edit-next").TextContent);
            Assert.NotNull(Button(cut, "Restore poll"));
            Assert.Empty(cut.FindAll("#add-question-title"));
            Assert.Empty(cut.FindAll("button").Where(b => b.TextContent.Trim().StartsWith("Delete")));
            Assert.Empty(PageButtons(cut).Where(b => b.TextContent.Trim() == "Cancel game"));
        });
    }

    [Theory]
    [InlineData("Draft", true)]
    [InlineData("Open", true)]
    [InlineData("Closed", true)]
    [InlineData("Scored", false)]
    public void CancelGame_IsOfferedUntilThePollIsScored(string status, bool offered)
    {
        _currentPoll = BuildPoll(status, Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));

        var cut = RenderEditPoll();

        cut.WaitForAssertion(() =>
        {
            Assert.NotNull(cut.Find("#next-step-title"));
            Assert.Equal(offered, PageButtons(cut).Any(b => b.TextContent.Trim() == "Cancel game"));
        });
    }

    [Fact]
    public void CancelGame_WithNoReason_SaysSoInsideTheModal_WithoutCallingTheApi()
    {
        JSInterop.SetupVoid("puckDropDialog.show", _ => true).SetVoidResult();
        JSInterop.SetupVoid("puckDropDialog.close", _ => true).SetVoidResult();
        _currentPoll = BuildPoll("Open", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        var cancelCalled = false;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/cancel", _ => { cancelCalled = true; return new HttpResponseMessage(HttpStatusCode.OK); });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => CancelGameTrigger(cut));

        CancelGameTrigger(cut).Click();
        cut.Find("#cancelReason").Input("   ");
        cut.FindAll(".pd-dialog button").Single(b => b.TextContent.Trim() == "Cancel game").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Enter a reason", cut.Find("#cancelReason").Closest(".pd-dialog")!.TextContent);
            Assert.Equal("true", cut.Find("#cancelReason").GetAttribute("aria-invalid"));
        });
        Assert.False(cancelCalled);
    }

    [Fact]
    public void CancelGame_WithAReason_SendsItTrimmed_AnnouncesIt_AndShowsTheCancelledPoll()
    {
        JSInterop.SetupVoid("puckDropDialog.show", _ => true).SetVoidResult();
        JSInterop.SetupVoid("puckDropDialog.close", _ => true).SetVoidResult();
        _currentPoll = BuildPoll("Open", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        string? submittedBody = null;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/cancel", request =>
            {
                submittedBody = request.Content!.ReadAsStringAsync().Result;
                var cancelled = BuildCancelledPoll();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PollModel(
                        PollId, cancelled.SeasonId, cancelled.GameDate, cancelled.Title, cancelled.Deadline,
                        "Cancelled", "admin", DateTime.UtcNow, cancelled.Cancellation))
                };
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => CancelGameTrigger(cut));

        CancelGameTrigger(cut).Click();
        cut.Find("#cancelReason").Input("  Postponed: storm.  ");
        cut.FindAll(".pd-dialog button").Single(b => b.TextContent.Trim() == "Cancel game").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Game cancelled.", cut.Find("[role=status]").TextContent);
            Assert.Equal("Cancelled", cut.Find("#next-step-title").TextContent.Trim());
            Assert.Contains("Postponed: storm.", cut.Find(".edit-next blockquote").TextContent);
            Assert.Empty(cut.FindAll("#add-question-title"));
        });
        Assert.Contains("\"reason\":\"Postponed: storm.\"", submittedBody);
    }

    [Fact]
    public void Restore_UserConfirms_PutsThePollBackToWhatItWasCancelledFrom_AndAnnouncesIt()
    {
        _currentPoll = BuildCancelledPoll(cancelledFrom: "Open");
        var restoreCalled = false;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/restore", _ =>
            {
                restoreCalled = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PollModel(
                        PollId, _currentPoll.SeasonId, _currentPoll.GameDate, _currentPoll.Title, _currentPoll.Deadline,
                        "Open", "admin", DateTime.UtcNow))
                };
            });
        var cut = RenderEditPoll(handler, confirmResult: true);
        cut.WaitForAssertion(() => Button(cut, "Restore poll"));

        Button(cut, "Restore poll").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("“Belfast Giants vs Guildford Flames” is back to Open.", cut.Find("[role=status]").TextContent);
            Assert.Equal("Open for picks", cut.Find("#next-step-title").TextContent.Trim());
            Assert.Empty(cut.FindAll(".edit-next blockquote"));
            Assert.NotNull(CancelGameTrigger(cut));
        });
        Assert.True(restoreCalled);
        Assert.Equal("Restore this poll?", Confirm.LastRequest?.Title);
        Assert.Contains("goes back to Open", Confirm.LastRequest?.Message);
    }

    [Fact]
    public void Restore_UserDeclinesConfirm_DoesNotCallTheApi()
    {
        _currentPoll = BuildCancelledPoll();
        var restoreCalled = false;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Post, $"polls/{PollId}/restore", _ => { restoreCalled = true; return new HttpResponseMessage(HttpStatusCode.OK); });
        var cut = RenderEditPoll(handler, confirmResult: false);
        cut.WaitForAssertion(() => Button(cut, "Restore poll"));

        Button(cut, "Restore poll").Click();

        Assert.False(restoreCalled);
        Assert.Equal("Cancelled", cut.Find("#next-step-title").TextContent.Trim());
    }

    [Fact]
    public void ClosedPoll_OffersScoring_AndDropsTheQuestionEditor()
    {
        // The API rejects question edits once voting has closed, so the controls go too.
        _currentPoll = BuildPoll("Closed", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));

        var cut = RenderEditPoll();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Voting closed", cut.Find("#next-step-title").TextContent.Trim());
            Assert.NotNull(cut.Find($"a[href='admin/polls/{PollId}/score']"));
            Assert.Empty(cut.FindAll("#add-question-title"));
            Assert.Empty(cut.FindAll("button").Where(b => b.TextContent.Trim().StartsWith("Delete")));
        });
    }

    [Fact]
    public void ScoredPoll_PointsAtTheResults()
    {
        _currentPoll = BuildPoll("Scored", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));

        var cut = RenderEditPoll();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Poll scored", cut.Find("#next-step-title").TextContent.Trim());
            Assert.NotNull(cut.Find($"a[href='results/{PollId}']"));
        });
    }

    [Fact]
    public void PollNotFound_SaysSo()
    {
        // Registered first, so it wins over RenderEditPoll's own GET route.
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Get, $"polls/{PollId}", _ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var cut = RenderEditPoll(handler);

        cut.WaitForAssertion(() => Assert.Equal("Poll not found", cut.Find("h1").TextContent.Trim()));
    }

    private RoutingHttpMessageHandler WithParticipation(int picked, int players, params string[] stillToPick) =>
        new RoutingHttpMessageHandler().MapJson(HttpMethod.Get, $"polls/{PollId}/participation",
            new PollParticipationDetailModel(PollId, picked, players,
                stillToPick.Select(name => new PlayerModel($"u-{name}", name)).ToList()));

    [Fact]
    public void Open_ShowsPickCountAndWhoIsStillToPick()
    {
        _currentPoll = BuildPoll("Open", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        var cut = RenderEditPoll(WithParticipation(5, 9, "Ciaran", "Dee", "Mark", "Sinead"));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("5 of 9 players picked", cut.Find(".pd-meta-row .pd-badge .pd-sr-only").TextContent);
            Assert.Equal("Still to pick (4)", cut.Find("#still-to-pick-title").TextContent.Trim());
            Assert.Equal(new[] { "Ciaran", "Dee", "Mark", "Sinead" }, cut.FindAll(".edit-picker").Select(p => p.TextContent.Trim()));
        });
    }

    [Fact]
    public void Open_EveryonesPicked_SaysSo()
    {
        _currentPoll = BuildPoll("Open", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        var cut = RenderEditPoll(WithParticipation(9, 9));

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Still to pick", cut.Find("#still-to-pick-title").TextContent.Trim());
            Assert.Contains("Everyone's picked.", cut.Find(".edit-pickers").TextContent);
            Assert.Contains("pd-badge-open", cut.Find(".pd-meta-row .pd-badge:not(:first-child)").ClassList);
        });
    }

    [Fact]
    public void Draft_ShowsNoPickCountOrStillToPick_AndDoesntAskForIt()
    {
        var participationRequested = false;
        var cut = RenderEditPoll(new RoutingHttpMessageHandler().Map(HttpMethod.Get, $"polls/{PollId}/participation", _ =>
        {
            participationRequested = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        cut.WaitForAssertion(() => Assert.Equal("Belfast Giants vs Guildford Flames", cut.Find("h1").TextContent.Trim()));
        Assert.Single(cut.FindAll(".pd-meta-row .pd-badge"));
        Assert.Empty(cut.FindAll(".edit-pickers"));
        Assert.False(participationRequested);
    }

    [Fact]
    public void PublishingHere_LoadsWhoIsStillToPick()
    {
        var handler = WithParticipation(0, 3, "Ciaran", "Dee", "Mark")
            .Map(HttpMethod.Post, $"polls/{PollId}/publish", _ =>
            {
                _currentPoll = _currentPoll with { Status = "Open" };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_currentPoll) };
            });
        var cut = RenderEditPoll(handler);

        cut.WaitForAssertion(() => Button(cut, "Publish poll"));
        Button(cut, "Publish poll").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Still to pick (3)", cut.Find("#still-to-pick-title").TextContent.Trim());
            Assert.Equal("0 of 3 players picked", cut.Find(".pd-meta-row .pd-badge .pd-sr-only").TextContent);
        });
    }

    [Fact]
    public void Open_ParticipationFailsToLoad_SaysSoWithoutBreakingThePage()
    {
        // No participation route is registered, so that call throws.
        _currentPoll = BuildPoll("Open", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        var cut = RenderEditPoll();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Couldn't load who's picked.", cut.Find(".edit-pickers").TextContent);
            Assert.Single(cut.FindAll(".pd-meta-row .pd-badge"));
            Assert.Equal("Question 1: Who wins?", cut.Find(".edit-question h3").TextContent.Trim());
        });
    }

    // ─── Rewording ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Draft")]
    [InlineData("Open")]
    [InlineData("Closed")]
    [InlineData("Scored")]
    [InlineData("Cancelled")]
    public void EditWording_IsOfferedInEveryStatus(string status)
    {
        // Picks follow the option, not its wording, so rewording is safe whatever the status -
        // unlike adding or deleting, which stop once voting has closed.
        _currentPoll = BuildPoll(status, Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));

        var cut = RenderEditPoll();

        cut.WaitForAssertion(() =>
            Assert.Equal("Edit wording of question 1", Button(cut, "Edit wording").TextContent.Trim()));
    }

    [Fact]
    public void EditWording_ShowsTheCurrentWording_AndFocusesTheQuestion()
    {
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();

        Assert.Equal("Who wins?", cut.Find("#reword-question").GetAttribute("value"));
        Assert.Equal("Belfast Giants", cut.Find("#reword-option-0").GetAttribute("value"));
        Assert.Equal("Guildford Flames", cut.Find("#reword-option-1").GetAttribute("value"));
        Assert.Contains("Option 2", cut.Find("label[for='reword-option-1']").TextContent);
        // The form takes the place of the question's own buttons
        Assert.Empty(cut.FindAll("button").Where(b => b.TextContent.Trim().StartsWith("Edit wording")));
        Assert.Empty(cut.FindAll("button").Where(b => b.TextContent.Trim().StartsWith("Delete")));
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void EditWording_LocksTheOtherQuestionsWhileOneIsOpen()
    {
        _currentPoll = BuildPoll(
            Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"),
            Question("q2", "Will it go to overtime?", 2, "Yes", "No"));
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();

        var others = cut.FindAll("button").Where(b => b.TextContent.Trim().StartsWith("Edit wording") || b.TextContent.Trim().StartsWith("Delete")).ToList();
        Assert.Equal(2, others.Count);
        Assert.All(others, b => Assert.True(b.HasAttribute("disabled")));
    }

    [Fact]
    public void Reword_Draft_PutsTrimmedTextByOptionId_WithoutConfirming_ShowsItAndAnnouncesIt()
    {
        // The GET keeps returning the old wording, as a lagging index read could: the page must
        // show what the PUT returned rather than reload.
        string? submittedBody = null;
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Put, $"polls/{PollId}/questions/q1", request =>
            {
                submittedBody = request.Content!.ReadAsStringAsync().Result;
                var reworded = Question("q1", "Who will win?", 1, "Belfast Giants", "Guildford Flames");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reworded) };
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-question").Change(" Who will win? ");
        cut.Find("#reword-option-1").Change("Guildford Flames ");
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Reworded “Who will win?”.", cut.Find("[role=status]").TextContent);
            Assert.Equal("Question 1: Who will win?", cut.Find(".edit-question h3").TextContent.Trim());
            Assert.Empty(cut.FindAll("#reword-question"));
        });
        Assert.Null(Confirm.LastRequest);
        Assert.NotNull(submittedBody);
        Assert.Contains("\"text\":\"Who will win?\"", submittedBody);
        Assert.Contains("\"optionId\":\"q1-o1\",\"text\":\"Guildford Flames\"", submittedBody);
    }

    [Fact]
    public void Reword_AfterPlayersHavePicked_AsksToConfirm_SayingHowManyAndThatPicksStand()
    {
        var putCalled = false;
        _currentPoll = BuildPoll("Scored", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        var handler = WithParticipation(3, 9)
            .Map(HttpMethod.Put, $"polls/{PollId}/questions/q1", _ =>
            {
                putCalled = true;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_currentPoll.Questions[0]) };
            });
        var cut = RenderEditPoll(handler, confirmResult: false);
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-option-0").Change("Belfast Giants (home)");
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() => Assert.NotNull(Confirm.LastRequest));
        Assert.Equal("Change the wording?", Confirm.LastRequest!.Title);
        Assert.StartsWith("3 players have already picked.", Confirm.LastRequest.Message);
        Assert.Contains("every pick stays with its option", Confirm.LastRequest.Message);
        // Declined: nothing saved, and the admin is still mid-edit
        Assert.False(putCalled);
        Assert.Equal("Belfast Giants (home)", cut.Find("#reword-option-0").GetAttribute("value"));
    }

    [Fact]
    public void Reword_OpenWithNoPicksYet_DoesntAskToConfirm()
    {
        var putCalled = false;
        _currentPoll = BuildPoll("Open", Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames"));
        var handler = WithParticipation(0, 9)
            .Map(HttpMethod.Put, $"polls/{PollId}/questions/q1", _ =>
            {
                putCalled = true;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(_currentPoll.Questions[0]) };
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-question").Change("Who takes it?");
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() => Assert.True(putCalled));
        Assert.Null(Confirm.LastRequest);
    }

    [Theory]
    [InlineData(" ", "Guildford Flames", "Enter the question.")]
    [InlineData("Who wins?", " ", "Every option needs some text.")]
    [InlineData("Who wins?", "belfast giants", "Two options can't say the same thing.")]
    public void Reword_BreakingAWordingRule_SaysWhy_WithoutCallingTheApi(string question, string secondOption, string expectedError)
    {
        // No PUT route is registered, so an API call would show "Failed to save the wording".
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-question").Change(question);
        cut.Find("#reword-option-1").Change(secondOption);
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() => Assert.Contains(expectedError, cut.Find("#reword-error").TextContent));
        Assert.DoesNotContain("Failed to save the wording", cut.Markup);
    }

    [Fact]
    public void Reword_BlankOption_MarksThatOptionInvalid_PointingAtTheError()
    {
        _currentPoll = BuildPoll(Question("q1", "Who wins?", 1, "Belfast Giants", "Guildford Flames", "Draw"));
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-option-1").Change(" ");
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("#reword-option-1").GetAttribute("aria-invalid")));
        Assert.Equal("reword-error", cut.Find("#reword-option-1").GetAttribute("aria-describedby"));
        Assert.Null(cut.Find("#reword-option-0").GetAttribute("aria-invalid"));
        Assert.Null(cut.Find("#reword-question").GetAttribute("aria-invalid"));
    }

    [Fact]
    public void Reword_DuplicateOptions_MarksBothInvalid()
    {
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-option-1").Change("BELFAST GIANTS");
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("#reword-option-0").GetAttribute("aria-invalid")));
        Assert.Equal("true", cut.Find("#reword-option-1").GetAttribute("aria-invalid"));
        Assert.Null(cut.Find("#reword-question").GetAttribute("aria-invalid"));
    }

    [Fact]
    public void Reword_NothingChanged_ClosesTheForm_WithoutCallingTheApi()
    {
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("#reword-question")));
        Assert.DoesNotContain("Failed to save the wording", cut.Markup);
    }

    [Fact]
    public void Reword_RejectedByTheApi_ShowsItsReasonInTheForm()
    {
        var handler = new RoutingHttpMessageHandler()
            .Map(HttpMethod.Put, $"polls/{PollId}/questions/q1", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { error = "VALIDATION_ERROR", message = "Two options both say “Belfast Giants”." })
            });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-question").Change("Who will win?");
        Button(cut, "Save wording").Click();

        cut.WaitForAssertion(() =>
            Assert.Contains("Two options both say “Belfast Giants”.", cut.Find("#reword-error").TextContent));
        Assert.Equal("Who will win?", cut.Find("#reword-question").GetAttribute("value"));
    }

    [Fact]
    public void Reword_Cancel_PutsTheOriginalWordingBack_WithoutCallingTheApi()
    {
        var cut = RenderEditPoll();
        cut.WaitForAssertion(() => Button(cut, "Edit wording"));

        Button(cut, "Edit wording").Click();
        cut.Find("#reword-question").Change("Something else entirely");
        Assert.Equal("Cancel editing question 1", Button(cut, "Cancel editing").TextContent.Trim());
        Button(cut, "Cancel editing").Click();

        Assert.Empty(cut.FindAll("#reword-question"));
        Assert.Equal("Question 1: Who wins?", cut.Find(".edit-question h3").TextContent.Trim());
    }

    // ─── When picks are shown ───────────────────────────────────────────────

    private static PollDetailModel BuildOpenPoll(DateTime deadline, string pickReveal) =>
        BuildPoll("Open", Question("q1", "Who wins?", 1, "Yes", "No")) with { Deadline = deadline, PickReveal = pickReveal };

    private static RoutingHttpMessageHandler WithParticipation() => new RoutingHttpMessageHandler()
        .MapJson(HttpMethod.Get, $"polls/{PollId}/participation", new PollParticipationDetailModel(PollId, 0, 0, []));

    [Fact]
    public void PickReveal_CanBeChangedWhileVotingIsOpen()
    {
        _currentPoll = BuildOpenPoll(DateTime.UtcNow.AddDays(1), PickReveal.AfterScoring);
        string? body = null;
        var handler = WithParticipation().Map(HttpMethod.Put, $"polls/{PollId}", request =>
        {
            body = request.Content!.ReadAsStringAsync().Result;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new PollModel(PollId, "2026-27", _currentPoll.GameDate, _currentPoll.Title,
                    _currentPoll.Deadline, "Open", "admin", DateTime.UtcNow, PickReveal: PickReveal.WhenVotingCloses))
            };
        });
        var cut = RenderEditPoll(handler);
        cut.WaitForAssertion(() => Assert.True(cut.Find("input[value=AfterScoring]").HasAttribute("checked")));
        Assert.DoesNotContain("shows everyone's picks straight away", cut.Markup);

        cut.Find("input[value=WhenVotingCloses]").Change("WhenVotingCloses");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Save when picks are shown").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Everyone's picks will be shown when voting closes.", cut.Find("[role=status]").TextContent);
            Assert.Contains("shows everyone's picks straight away", cut.Find(".edit-next-hint").TextContent);
        });
        Assert.Contains("\"pickReveal\":\"WhenVotingCloses\"", body);
        Assert.Contains("\"title\":null", body);
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("Closed")]
    public void PickReveal_IsLockedOnceVotingHasClosed(string status)
    {
        _currentPoll = BuildOpenPoll(DateTime.UtcNow.AddHours(-1), PickReveal.WhenVotingCloses) with { Status = status };

        var cut = RenderEditPoll(WithParticipation());

        cut.WaitForAssertion(() =>
        {
            Assert.All(cut.FindAll("input[name=pickReveal]"), radio => Assert.True(radio.HasAttribute("disabled")));
            Assert.Contains("Voting has closed, so this can't be changed.", cut.Markup);
            Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("when picks are shown"));
        });
    }
}
