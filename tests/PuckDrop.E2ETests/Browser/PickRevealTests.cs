using Microsoft.Playwright;
using Xunit;

namespace PuckDrop.E2ETests.Browser;

/// <summary>
/// When everyone's picks become visible, as a friend sees it: not while voting is open, then as soon
/// as an admin closes voting, then with scores on the same page.
/// </summary>
/// <remarks>
/// The rule itself has unit tests. What only shows here is the setting surviving DynamoDB's two
/// hand-mapped copies of a poll - History reads one, the results page the other - and the API
/// refusing a friend who goes straight to the address.
/// </remarks>
[Collection(E2ETestCollection.Name)]
public class PickRevealTests(AppHostFixture fixture)
{
    [Fact]
    public async Task FriendSeesEveryonesPicks_OnlyOnceVotingCloses_ThenScoresOnTheSamePage()
    {
        var adminSession = await fixture.LoginAndCaptureSessionAsync(TestData.AdminUsername, TestData.AdminPassword);
        await using var adminContext = await fixture.NewAuthenticatedBrowserContextAsync(adminSession);
        var admin = await adminContext.NewPageAsync();
        await fixture.GotoWithBootstrapRetryAsync(admin, new Uri(fixture.BlazorBaseUri, "admin/polls").ToString());

        // ── An Open poll, left on the default setting ────────────────────────────────────────
        var title = $"E2E Reveal {Guid.NewGuid():N}";
        await AdminPollActions.CreatePollAsync(admin, title);
        await AdminPollActions.AddQuestionAsync(admin, "Will the home team win?", "Yes", "No");
        await Assertions.Expect(admin.GetByLabel("When voting closes")).ToBeCheckedAsync();
        await admin.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Publish poll" }).ClickAsync();
        await AdminPollActions.ConfirmAsync(admin, "Publish");
        await Assertions.Expect(admin.GetByText("is now open for picks")).ToBeVisibleAsync();
        var editUrl = admin.Url;
        var pollId = editUrl.Split('/')[^2];
        var resultsUrl = new Uri(fixture.BlazorBaseUri, $"results/{pollId}").ToString();

        // ── Friend picks, and can't see anyone's yet ─────────────────────────────────────────
        var friendSession = await fixture.LoginAndCaptureSessionAsync(TestData.FriendUsername, TestData.FriendPassword);
        await using var friendContext = await fixture.NewAuthenticatedBrowserContextAsync(friendSession);
        var friend = await friendContext.NewPageAsync();
        await fixture.GotoWithBootstrapRetryAsync(friend, new Uri(fixture.BlazorBaseUri, $"poll/{pollId}").ToString());
        await Assertions.Expect(friend.GetByText("Everyone's picks are shown when voting closes")).ToBeVisibleAsync();
        await friend.GetByLabel("Yes").CheckAsync();
        await friend.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Submit picks" }).ClickAsync();
        await Assertions.Expect(friend.GetByText("Your picks have been submitted!")).ToBeVisibleAsync();

        // Nor can the admin
        foreach (var page in new[] { friend, admin })
        {
            await fixture.GotoWithBootstrapRetryAsync(page, resultsUrl);
            await Assertions.Expect(page.GetByText("Everyone's picks aren't shown for this poll yet.")).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByRole(AriaRole.Main).GetByText(TestData.FriendDisplayName)).ToHaveCountAsync(0);
        }

        await fixture.GotoWithBootstrapRetryAsync(admin, editUrl);

        // ── Admin closes voting: the friend finds the picks from History ─────────────────────
        await admin.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Close voting", Exact = true }).ClickAsync();
        await Assertions.Expect(admin.GetByRole(AriaRole.Dialog)).ToContainTextAsync("everyone's picks will be shown");
        await AdminPollActions.ConfirmAsync(admin, "Close voting");
        await Assertions.Expect(admin.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Voting closed" }))
            .ToBeVisibleAsync();

        await friend.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "History", Exact = true }).ClickAsync();
        await friend.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = $"See everyone's picks for {title}" }).ClickAsync();
        await Assertions.Expect(friend.GetByText("Not scored yet")).ToBeVisibleAsync();
        Assert.EndsWith($"/results/{pollId}", friend.Url);
        var friendRow = friend.Locator("tr", new PageLocatorOptions { HasText = TestData.FriendDisplayName });
        await Assertions.Expect(friendRow).ToContainTextAsync("Yes");
        await Assertions.Expect(friend.GetByRole(AriaRole.Columnheader, new PageGetByRoleOptions { Name = "Points" }))
            .ToHaveCountAsync(0);

        // ── Admin scores it: same page, now with the mark and the point ──────────────────────
        await fixture.GotoWithBootstrapRetryAsync(admin, new Uri(fixture.BlazorBaseUri, $"admin/polls/{pollId}/score").ToString());
        await admin.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Yes" }).ClickAsync();
        await admin.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Submit Scores" }).ClickAsync();
        await AdminPollActions.ConfirmAsync(admin, "Submit scores");
        await admin.WaitForURLAsync(url => url.Contains("/results/"));

        await fixture.GotoWithBootstrapRetryAsync(friend, resultsUrl);
        await Assertions.Expect(friendRow).ToContainTextAsync(", correct");
        await Assertions.Expect(friend.GetByRole(AriaRole.Columnheader, new PageGetByRoleOptions { Name = "Points" }))
            .ToBeVisibleAsync();
        await Assertions.Expect(friend.GetByText("Not scored yet")).ToHaveCountAsync(0);
    }
}
