using System.IdentityModel.Tokens.Jwt;
using ChilliCream.Nitro.CommandLine.Helpers;
using ChilliCream.Nitro.CommandLine.Services.Configuration;
using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Browser;
using Duende.IdentityModel.OidcClient.Results;
using static ChilliCream.Nitro.CommandLine.Configuration.WellKnownClaims;

namespace ChilliCream.Nitro.CommandLine.Services.Sessions;

internal class SessionService : ISessionService
{
    private readonly IConfigurationService _configurationService;
    private readonly IBrowserLauncher _browserLauncher;

    public SessionService(
        IConfigurationService configurationService,
        IBrowserLauncher browserLauncher)
    {
        _configurationService = configurationService;
        _browserLauncher = browserLauncher;
    }

    public Session? Session { get; private set; }

    public async Task LogoutAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Session is { Tokens.IdToken: { } idToken, IdentityServer: { } authority })
            {
                await CreateClient(o =>
                    {
                        o.Browser = new CliBrowser();
                        o.Authority = authority;
                    })
                    .LogoutAsync(
                        new LogoutRequest
                        {
                            BrowserDisplayMode = DisplayMode.Hidden,
                            IdTokenHint = idToken
                        },
                        cancellationToken: cancellationToken);
            }
        }
        catch
        {
            // The stored session reset is attempted even when remote logout fails.
        }

        await _configurationService.ResetAsync<Session>(cancellationToken);
    }

    public async Task<Session> SelectWorkspaceAsync(
        Workspace workspace,
        CancellationToken cancellationToken)
    {
        await EnsureSessionAsync(cancellationToken);

        Session!.Workspace = workspace;

        await _configurationService.SaveAsync(Session, cancellationToken);

        return Session;
    }

    public async Task<Session?> LoadSessionAsync(CancellationToken cancellationToken)
    {
        Session = await _configurationService.GetAsync<Session>(cancellationToken);

        if (Session?.Tokens is { RefreshToken: { } refreshToken, ExpiresAt: var expiresAt }
            && expiresAt < DateTimeOffset.Now.AddMinutes(-1))
        {
            await RefreshTokenAsync(
                Session.IdentityServer,
                refreshToken,
                cancellationToken);
        }

        return Session;
    }

    public async Task<Session> LoginAsync(
        string? authority,
        Action<string, bool> onAuthorizationUrl,
        CancellationToken cancellationToken)
    {
        var client = CreateClient(x =>
            {
                if (string.IsNullOrWhiteSpace(authority))
                {
                    x.Authority = OidcConfiguration.IdentityUrl;
                }
                else if (authority.StartsWith("https://") || authority.StartsWith("http://"))
                {
                    x.Authority = authority;
                }
                else
                {
                    x.Authority = $"https://{authority}";
                }
            })
            .SetupBrowser(_browserLauncher, onAuthorizationUrl);

        var result = await client.LoginAsync(new LoginRequest(), cancellationToken);

        result.EnsureNoError();

        Session = result.ToSession();

        await _configurationService.SaveAsync(Session, cancellationToken);

        return Session;
    }

    private async Task RefreshTokenAsync(
        string authority,
        string refreshToken,
        CancellationToken cancellationToken)
    {
        if (Session is not { })
        {
            return;
        }

        RefreshTokenResult? result = null;
        try
        {
            result = await CreateClient(x => x.Authority = authority)
                .RefreshTokenAsync(refreshToken, cancellationToken: cancellationToken);
        }
        catch
        {
            // A refresh exception leaves result null; the check below clears the session tokens.
        }

        if (result is not { IsError: false })
        {
            Session.Tokens = null;
        }
        else
        {
            Session.Tokens = new Tokens(
                result.AccessToken,
                result.IdentityToken,
                result.RefreshToken,
                result.AccessTokenExpiration);
        }

        await _configurationService.SaveAsync(Session, cancellationToken);
    }

    private async Task EnsureSessionAsync(CancellationToken cancellationToken)
    {
        Session ??= await _configurationService.GetAsync<Session>(cancellationToken)
            ?? throw new ExitException("User session could not be loaded, run `nitro login` first.");
    }

    private OidcClient CreateClient(Action<OidcClientOptions>? configure = null)
    {
        var options = new OidcClientOptions
        {
            Authority = OidcConfiguration.IdentityUrl,
            ClientId = OidcConfiguration.ClientId,
            Scope = OidcConfiguration.Scopes,
            FilterClaims = false,
            LoadProfile = false,
            DisablePushedAuthorization = true
        };

        configure?.Invoke(options);

        return new DynamicAuthorityOidcClient(options);
    }
}

/// <summary>
/// Processes the authorization response using its issuer as the authority.
/// </summary>
file sealed class DynamicAuthorityOidcClient : OidcClient
{
    public DynamicAuthorityOidcClient(OidcClientOptions options) : base(options)
    {
    }

    public override Task<LoginResult> ProcessResponseAsync(
        string data,
        AuthorizeState state,
        Parameters? backChannelParameters = null,
        CancellationToken cancellationToken = default)
    {
        Options.ProviderInformation = null;
        Options.Authority = new AuthorizeResponse(data).Issuer;
        Options.Policy = new Policy();

        return base.ProcessResponseAsync(data, state, backChannelParameters, cancellationToken);
    }
}

file static class LocalExtensions
{
    public static OidcClient SetupBrowser(
        this OidcClient client,
        IBrowserLauncher browserLauncher,
        Action<string, bool> onAuthorizationUrl)
    {
        var browser = new SystemBrowser(client.Options.Authority, browserLauncher, onAuthorizationUrl);
        client.Options.RedirectUri = $"{browser.Host}/signin-redirect";
        client.Options.Browser = browser;
        return client;
    }

    public static void EnsureNoError(this LoginResult result)
    {
        if (result.IsError)
        {
            throw new ExitException($"{result.Error}\n{result.ErrorDescription}");
        }
    }

    public static Session ToSession(this LoginResult result)
    {
        var handler = new JwtSecurityTokenHandler();
        var token = handler.ReadJwtToken(result.AccessToken);

        string? userId = null;
        string? sessionId = null;
        string? email = null;
        string? tenant = null;
        string? issuer = null;
        string? apiUrl = null;

        foreach (var claim in result.User.Claims.Concat(token.Claims))
        {
            switch (claim.Type)
            {
                case Issuer:
                    issuer = claim.Value;
                    break;

                case UserId:
                    userId = claim.Value;
                    break;

                case SessionId:
                    sessionId = claim.Value;
                    break;

                case Email:
                    email = claim.Value;
                    break;

                case Tenant:
                    tenant = claim.Value;
                    break;

                case ApiUrl:
                    apiUrl = claim.Value;
                    break;
            }
        }

        if (userId is null || sessionId is null || email is null || tenant is null || issuer is null || apiUrl is null)
        {
            throw new ExitException("The user session could not be constructed.");
        }

        return new Session(
            sessionId,
            userId,
            tenant,
            issuer,
            apiUrl,
            email,
            new Tokens(
                result.AccessToken,
                result.IdentityToken,
                result.RefreshToken,
                result.AccessTokenExpiration),
            null);
    }
}
