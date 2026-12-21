using Microsoft.Playwright;
using Xunit;

namespace PuckDrop.E2ETests.Browser;

/// <summary>
/// States a saved login can get stuck in, and the way back out - see wwwroot/js/persist-login.js
/// and Auth/AuthRecoveryHandler.cs.
/// </summary>
/// <remarks>
/// Keycloak's SSO cookie stays valid throughout, so each recovery is a round trip through its
/// authorize endpoint that lands straight back in the app; the tests assert that round trip
/// happened, and that the app works afterwards.
/// </remarks>
[Collection(E2ETestCollection.Name)]
public class AuthRecoveryTests(AppHostFixture fixture)
{
    // A callback whose state was never stored here, as when the browser reopens a callback URL
    // whose code has already been used.
    private const string StaleCallbackPath = "authentication/login-callback?code=stale-code&state=0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task StaleLoginCallback_WhenSignedIn_GoesHomeInsteadOfStickingOnCompletingLogin()
    {
        await using var context = await fixture.NewBrowserContextAsync();
        var page = await LogInAsync(context);

        await fixture.GotoWithBootstrapRetryAsync(page, fixture.BlazorBaseUri + StaleCallbackPath);

        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Game day" }))
            .ToBeVisibleAsync();
        await Assertions.Expect(SignedInName(page)).ToBeVisibleAsync();
        Assert.DoesNotContain("login-callback", page.Url);
    }

    [Fact]
    public async Task StaleLoginCallback_WhenSignedOut_StartsAFreshLogin()
    {
        await using var context = await fixture.NewBrowserContextAsync();
        var page = await context.NewPageAsync();

        await fixture.GotoWithBootstrapRetryAsync(page, fixture.BlazorBaseUri + StaleCallbackPath);

        await page.WaitForURLAsync(url => url.Contains("realms/PuckDrop"));
    }

    [Fact]
    public async Task RejectedRefreshToken_OnReopen_SignsInAgainRatherThanLookingSignedInWithNothingWorking()
    {
        await using var context = await fixture.NewBrowserContextAsync();
        var page = await LogInAsync(context);

        // Expired access token, and a refresh token Keycloak answers with invalid_grant: as if it
        // had expired or been revoked while the site was closed.
        await page.EvaluateAsync(
            """
            () => {
                for (const key of Object.keys(localStorage).filter(k => k.startsWith('puckdrop.oidc.user'))) {
                    const user = JSON.parse(localStorage.getItem(key));
                    user.refresh_token = 'revoked-refresh-token';
                    user.expires_at = Math.floor(Date.now() / 1000) - 60;
                    localStorage.setItem(key, JSON.stringify(user));
                }
            }
            """);
        await page.CloseAsync();

        var reopened = await context.NewPageAsync();
        var authorizeRequests = RecordAuthorizeRequests(reopened);

        await fixture.GotoWithBootstrapRetryAsync(reopened, fixture.BlazorBaseUri.ToString());

        await Assertions.Expect(reopened.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Game day" }))
            .ToBeVisibleAsync();
        await Assertions.Expect(SignedInName(reopened)).ToBeVisibleAsync();
        await Assertions.Expect(reopened.GetByText("Unable to load dashboard data")).Not.ToBeVisibleAsync();
        Assert.NotEmpty(authorizeRequests);
        Assert.DoesNotContain("revoked-refresh-token", await StoredUserJsonAsync(reopened));
    }

    [Fact]
    public async Task ApiRejectsTheAccessToken_SignsInAgainAndReturnsToThePage()
    {
        await using var context = await fixture.NewBrowserContextAsync();
        var page = await LogInAsync(context);

        // Still unexpired as far as the browser knows, but the API can't validate it - so the
        // next API call gets a 401. Done after boot, since startup renews the token anyway.
        await page.EvaluateAsync(
            """
            () => {
                for (const key of Object.keys(localStorage).filter(k => k.startsWith('puckdrop.oidc.user'))) {
                    const user = JSON.parse(localStorage.getItem(key));
                    user.access_token = 'rejected.access.token';
                    localStorage.setItem(key, JSON.stringify(user));
                }
            }
            """);

        var authorizeRequest = page.WaitForRequestAsync(request => request.Url.Contains("/protocol/openid-connect/auth"));
        await page.GetByRole(AriaRole.Banner)
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Leaderboard" })
            .ClickAsync();
        await authorizeRequest;

        await page.WaitForURLAsync(url => url.EndsWith("/leaderboard"));
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Leaderboard" }))
            .ToBeVisibleAsync();
        await Assertions.Expect(SignedInName(page)).ToBeVisibleAsync();
        Assert.DoesNotContain("rejected.access.token", await StoredUserJsonAsync(page));
    }

    private async Task<IPage> LogInAsync(IBrowserContext context)
    {
        var page = await context.NewPageAsync();
        await fixture.GotoWithBootstrapRetryAsync(page, fixture.BlazorBaseUri.ToString());
        await page.WaitForURLAsync(url => url.Contains("realms/PuckDrop"));

        await page.FillAsync("#username", TestData.FriendUsername);
        await page.FillAsync("#password", TestData.FriendPassword);
        await page.ClickAsync("#kc-login");

        await Assertions.Expect(SignedInName(page)).ToBeVisibleAsync();
        return page;
    }

    private static List<string> RecordAuthorizeRequests(IPage page)
    {
        var requests = new List<string>();
        page.Request += (_, request) =>
        {
            if (request.Url.Contains("/protocol/openid-connect/auth"))
                requests.Add(request.Url);
        };
        return requests;
    }

    private static Task<string> StoredUserJsonAsync(IPage page) =>
        page.EvaluateAsync<string>(
            "() => Object.keys(localStorage).filter(k => k.startsWith('puckdrop.oidc.user')).map(k => localStorage.getItem(k)).join()");

    private static ILocator SignedInName(IPage page) =>
        page.GetByRole(AriaRole.Banner)
            .GetByText(TestData.FriendDisplayName, new LocatorGetByTextOptions { Exact = true });
}
