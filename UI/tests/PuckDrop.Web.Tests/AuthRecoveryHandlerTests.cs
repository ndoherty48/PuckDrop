using System.Net;
using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using PuckDrop.Web.Auth;
using Xunit;

namespace PuckDrop.Web.Tests;

public class AuthRecoveryHandlerTests : BunitContext
{
    private const string CurrentPage = "http://localhost/leaderboard";
    private const string LoginPage = AuthRecoveryHandler.LoginPath;

    private readonly BunitNavigationManager navigation;
    private readonly FakeSessionStorage sessionStorage = new();
    private readonly FakeTime time = new();

    public AuthRecoveryHandlerTests()
    {
        navigation = Services.GetRequiredService<BunitNavigationManager>();
        navigation.NavigateTo(CurrentPage);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task OtherResponses_PassThroughWithoutLoggingInAgain(HttpStatusCode status)
    {
        var response = await SendAsync(_ => new HttpResponseMessage(status));

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(0, LoginNavigations);
    }

    [Fact]
    public async Task Unauthorized_StartsAnInteractiveLoginThatReturnsToTheCurrentPage()
    {
        var response = await SendAsync(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        AssertLoginStarted();
    }

    [Fact]
    public async Task AccessTokenNotAvailable_StartsALoginAndStillFailsTheRequest()
    {
        var exception = new AccessTokenNotAvailableException(
            navigation,
            new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, null!, "authentication/login", null),
            null);

        await Assert.ThrowsAsync<AccessTokenNotAvailableException>(() => SendAsync(_ => throw exception));

        AssertLoginStarted();
    }

    [Fact]
    public async Task SecondFailureWithinTheRetryWindow_DoesNotLoopBackToLogin()
    {
        await SendAsync(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        time.Advance(AuthRecoveryHandler.RetryWindow - TimeSpan.FromSeconds(1));
        await SendAsync(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        Assert.Equal(1, LoginNavigations);
    }

    [Fact]
    public async Task FailureAfterTheRetryWindow_LogsInAgain()
    {
        await SendAsync(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        navigation.NavigateTo(CurrentPage); // back from the provider
        time.Advance(AuthRecoveryHandler.RetryWindow + TimeSpan.FromSeconds(1));
        await SendAsync(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        Assert.Equal(2, LoginNavigations);
        AssertLoginStarted();
    }

    [Fact]
    public async Task NoSessionStorage_LeavesTheErrorRatherThanRiskAnUnguardedLoop()
    {
        sessionStorage.Unavailable = true;

        await SendAsync(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        Assert.Equal(0, LoginNavigations);
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new AuthRecoveryHandler(navigation, sessionStorage, time)
        {
            InnerHandler = new DelegateHandler(respond)
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/puckdrop/") };
        return await client.GetAsync("seasons/current");
    }

    private int LoginNavigations => navigation.History.Count(h => h.Uri == LoginPage);

    // History is most recent first.
    private void AssertLoginStarted()
    {
        var entry = navigation.History.First();
        Assert.Equal(LoginPage, entry.Uri);

        using var state = JsonDocument.Parse(entry.Options.HistoryEntryState!);
        Assert.Equal(nameof(InteractionType.SignIn), state.RootElement.GetProperty("interaction").GetString(), ignoreCase: true);
        Assert.Equal(CurrentPage, state.RootElement.GetProperty("returnUrl").GetString());
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    /// <summary>Just enough of window.sessionStorage for the handler's loop guard.</summary>
    private sealed class FakeSessionStorage : IJSRuntime
    {
        private readonly Dictionary<string, string> items = [];

        public bool Unavailable { get; set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (Unavailable)
                throw new JSException("The operation is insecure.");

            var key = (string)args![0]!;
            switch (identifier)
            {
                case "sessionStorage.getItem":
                    return ValueTask.FromResult((TValue)(object?)items.GetValueOrDefault(key)!);
                case "sessionStorage.setItem":
                    items[key] = (string)args[1]!;
                    return ValueTask.FromResult(default(TValue)!);
                default:
                    throw new InvalidOperationException($"Unexpected JS call {identifier}");
            }
        }
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 21, 19, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => now += by;

        public override DateTimeOffset GetUtcNow() => now;
    }
}
