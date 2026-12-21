// Keeps users signed in after they close the site.
//
// Blazor keeps the OIDC user, refresh token included, in sessionStorage, which is cleared when the
// site closes. This wraps Blazor's internal createUserManagerCore to store it in localStorage
// instead, and to revoke the refresh token (best-effort) before the logout redirect.
//
// It also recovers from two states Blazor leaves the app stuck in (see below):
// - a login callback with nothing left to complete, which shows "Completing login..." forever;
// - a saved login whose refresh token the identity provider no longer accepts, which keeps the
//   user looking signed in while every API call fails.
//
// Relies on Blazor internals: if the hooks disappear this does nothing, and the E2E
// PersistentLoginTests, LogoutTests and AuthRecoveryTests fail. Load it between
// AuthenticationService.js and blazor.webassembly.js.
(() => {
    const authenticationService = window.AuthenticationService;
    if (!authenticationService || typeof authenticationService.createUserManagerCore !== 'function') {
        return;
    }

    // A separate prefix from oidc-client's own "oidc." login-state entries, which also live in
    // localStorage and are swept by its stale-state cleanup.
    const prefix = 'puckdrop.oidc.';

    // oidc-client's store contract: every method returns a Promise.
    const userStore = {
        set(key, value) {
            localStorage.setItem(prefix + key, value);
            return Promise.resolve();
        },
        get(key) {
            return Promise.resolve(localStorage.getItem(prefix + key));
        },
        remove(key) {
            const value = localStorage.getItem(prefix + key);
            localStorage.removeItem(prefix + key);
            return Promise.resolve(value);
        },
        getAllKeys() {
            const keys = [];
            for (let i = 0; i < localStorage.length; i++) {
                const key = localStorage.key(i);
                if (key && key.startsWith(prefix)) {
                    keys.push(key.substring(prefix.length));
                }
            }
            return Promise.resolve(keys);
        }
    };

    const createUserManagerCore = authenticationService.createUserManagerCore.bind(authenticationService);

    authenticationService.createUserManagerCore = settings => {
        const userManager = createUserManagerCore({ ...settings, userStore });

        const signoutRedirect = userManager.signoutRedirect.bind(userManager);
        userManager.signoutRedirect = async args => {
            try {
                await userManager.revokeAccessToken();
            } catch (error) {
                console.warn('PuckDrop: refresh token revocation failed; continuing with logout.', error);
            }

            return signoutRedirect(args);
        };

        // A refresh token the provider rejects ("invalid_grant": expired, revoked, or the user was
        // signed out everywhere) can never work again, but Blazor keeps the saved user, so the app
        // shows them signed in while every token request fails. Forget it instead, so the app
        // treats them as signed out and sends them through login. Network errors are left alone:
        // the token may still be fine once they're back online.
        const signinSilent = userManager.signinSilent.bind(userManager);
        userManager.signinSilent = async args => {
            const before = await userManager.getUser();
            try {
                return await signinSilent(args);
            } catch (error) {
                if (error && error.message === 'invalid_grant' && before && before.refresh_token) {
                    // Another tab may have rotated the token meanwhile; only forget the one that failed.
                    const current = await userManager.getUser();
                    if (current && current.refresh_token === before.refresh_token) {
                        console.warn('PuckDrop: the saved login can no longer be renewed; signing in again.');
                        await userManager.removeUser();
                    }
                }
                throw error;
            }
        };

        return userManager;
    };

    // Blazor answers a login callback it can't complete - its one-time state is gone, as when the
    // browser reopens or restores the callback URL, or the code was already used - with
    // "OperationCompleted", which RemoteAuthenticatorView treats as "nothing to do" and so sits on
    // "Completing login..." forever. Outside a silent-renew iframe (where that status is genuinely
    // right), report success instead: Blazor then goes to the home page, which shows a user who is
    // still signed in and sends one who isn't through a fresh login.
    const completeSignIn = authenticationService.completeSignIn.bind(authenticationService);
    authenticationService.completeSignIn = async url => {
        const result = await completeSignIn(url);
        if (result && result.status === 'OperationCompleted' && window.self === window.top) {
            console.warn('PuckDrop: login callback had nothing to complete; continuing to the app.');
            return { status: 'Success' };
        }

        return result;
    };
})();
