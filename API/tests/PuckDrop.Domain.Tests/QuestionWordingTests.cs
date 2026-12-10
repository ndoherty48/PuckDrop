using PuckDrop.Domain.Entities;
using Xunit;

namespace PuckDrop.Domain.Tests;

public class QuestionWordingTests
{
    private static Question CreateQuestion() => new()
    {
        QuestionId = "q1",
        PollId = "poll-1",
        Text = "Who wins?",
        SortOrder = 1
    };

    private static List<Option> CreateOptions() =>
    [
        new() { OptionId = "o1", QuestionId = "q1", Text = "Belfast Giants", SortOrder = 1 },
        new() { OptionId = "o2", QuestionId = "q1", Text = "Guildford Flames", SortOrder = 2 }
    ];

    // ─── NormaliseNew ───────────────────────────────────────────────────────

    [Fact]
    public void NormaliseNew_TrimsTheQuestionAndEveryOption_KeepingTheirOrder()
    {
        var (text, options) = QuestionWording.NormaliseNew(" Who wins? ", [" Belfast Giants", "Guildford Flames "]);

        Assert.Equal("Who wins?", text);
        Assert.Equal(["Belfast Giants", "Guildford Flames"], options);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NormaliseNew_BlankQuestion_Throws(string text)
    {
        Assert.Throws<ArgumentException>(() => QuestionWording.NormaliseNew(text, ["Yes", "No"]));
    }

    [Fact]
    public void NormaliseNew_BlankOption_Throws()
    {
        Assert.Throws<ArgumentException>(() => QuestionWording.NormaliseNew("Overtime?", ["Yes", "  "]));
    }

    [Fact]
    public void NormaliseNew_FewerThanTwoOptions_Throws()
    {
        Assert.Throws<ArgumentException>(() => QuestionWording.NormaliseNew("Overtime?", ["Yes"]));
    }

    [Fact]
    public void NormaliseNew_TwoOptionsTheSameIgnoringCaseAndSpacing_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            QuestionWording.NormaliseNew("Who wins?", ["Belfast Giants", " belfast giants"]));

        Assert.Contains("Belfast Giants", ex.Message);
    }

    // ─── Reword ─────────────────────────────────────────────────────────────

    [Fact]
    public void Reword_ChangesOnlyTheText_KeepingIdsOrderAndTheCorrectOption()
    {
        var question = CreateQuestion();
        question.SetCorrectOption("o1");
        var options = CreateOptions();

        QuestionWording.Reword(question, options, " Who will win? ", new Dictionary<string, string>
        {
            ["o2"] = "Guildford Flames ",
            ["o1"] = "Belfast Giants (home)"
        });

        Assert.Equal("Who will win?", question.Text);
        Assert.Equal("q1", question.QuestionId);
        Assert.Equal(1, question.SortOrder);
        Assert.Equal("o1", question.CorrectOptionId);
        Assert.Equal(["o1", "o2"], options.Select(o => o.OptionId));
        Assert.Equal(["Belfast Giants (home)", "Guildford Flames"], options.Select(o => o.Text));
        Assert.Equal([1, 2], options.Select(o => o.SortOrder));
    }

    [Fact]
    public void Reword_MissingAnOption_Throws_AndChangesNothing()
    {
        var question = CreateQuestion();
        var options = CreateOptions();

        Assert.Throws<ArgumentException>(() =>
            QuestionWording.Reword(question, options, "Who will win?", new Dictionary<string, string> { ["o1"] = "Belfast" }));

        Assert.Equal("Who wins?", question.Text);
        Assert.Equal("Belfast Giants", options[0].Text);
    }

    [Fact]
    public void Reword_AnUnknownOption_Throws()
    {
        // Adding or replacing an option isn't a rewording - the picks on the replaced one would be orphaned.
        Assert.Throws<ArgumentException>(() =>
            QuestionWording.Reword(CreateQuestion(), CreateOptions(), "Who wins?", new Dictionary<string, string>
            {
                ["o1"] = "Belfast Giants",
                ["o2"] = "Guildford Flames",
                ["o3"] = "Draw"
            }));
    }

    [Fact]
    public void Reword_ToTwoOptionsTheSame_Throws_AndChangesNothing()
    {
        var question = CreateQuestion();
        var options = CreateOptions();

        Assert.Throws<ArgumentException>(() =>
            QuestionWording.Reword(question, options, "Who will win?", new Dictionary<string, string>
            {
                ["o1"] = "Giants",
                ["o2"] = "giants"
            }));

        Assert.Equal("Who wins?", question.Text);
        Assert.Equal(["Belfast Giants", "Guildford Flames"], options.Select(o => o.Text));
    }

    [Fact]
    public void Reword_ToABlankQuestion_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            QuestionWording.Reword(CreateQuestion(), CreateOptions(), " ", new Dictionary<string, string>
            {
                ["o1"] = "Belfast Giants",
                ["o2"] = "Guildford Flames"
            }));
    }

    [Fact]
    public void Reword_AnOptionFromAnotherQuestion_Throws()
    {
        var options = CreateOptions();
        options[1].QuestionId = "q2";

        Assert.Throws<ArgumentException>(() =>
            QuestionWording.Reword(CreateQuestion(), options, "Who wins?", new Dictionary<string, string>
            {
                ["o1"] = "Belfast Giants",
                ["o2"] = "Guildford Flames"
            }));
    }
}
