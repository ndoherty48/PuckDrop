using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.JSInterop;

namespace PuckDrop.Web.Auth;

/// <summary>
/// Sends the user back through login when their saved login no longer works for API calls,
/// instead of leaving them looking signed in while every page fails to load.
/// </summary>
/// <remarks>
/// Two signals: <see cref="AccessTokenNotAvailableException"/> (the token couldn't be renewed) and
/// a 401 from the API (it rejected a token the browser still thinks is good). Either way the
/// request still fails as before, so the page shows its error until the navigation lands. Goes
/// outside <see cref="AuthorizationMessageHandler"/>, which throws the exception.
/// <para>
/// A fresh login normally fixes it at once: the provider's own session logs them straight back in.
/// If the API keeps rejecting tokens anyway (a misconfiguration), retrying would bounce between
/// the app and the provider forever, so it re-logs in at most once per <see cref="RetryWindow"/>
/// per tab, remembered in sessionStorage because the login redirect reloads the app.
/// </para>
/// </remarks>
public sealed class AuthRecoveryHandler(NavigationManager navigation, IJSRuntime js, TimeProvider time)
    : DelegatingHandler
{
    public const string LoginPath = "authentication/login";
    public const string LastAttemptStorageKey = "puckdrop.auth.reloginAttemptedAt";
    public static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(2);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
        }
        catch (AccessTokenNotAvailableException)
        {
            await TryLogInAgainAsync();
            throw;
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            await TryLogInAgainAsync();

        return response;
    }

    private async Task TryLogInAgainAsync()
    {
        var now = time.GetUtcNow().ToUnixTimeMilliseconds();

        try
        {
            var lastAttempt = await js.InvokeAsync<string?>("sessionStorage.getItem", LastAttemptStorageKey);
            if (long.TryParse(lastAttempt, NumberStyles.Integer, CultureInfo.InvariantCulture, out var last) &&
                now - last < RetryWindow.TotalMilliseconds)
                return;

            await js.InvokeVoidAsync("sessionStorage.setItem", LastAttemptStorageKey,
                now.ToString(CultureInfo.InvariantCulture));
        }
        catch (JSException)
        {
            // No sessionStorage (e.g. blocked by privacy settings): without the loop guard, leave
            // the error on screen rather than risk a redirect loop.
            return;
        }

        // Interactive, so it goes to the provider rather than retrying the same dead refresh token.
        navigation.NavigateToLogin(LoginPath, new InteractiveRequestOptions
        {
            Interaction = InteractionType.SignIn,
            ReturnUrl = navigation.Uri
        });
    }
}
