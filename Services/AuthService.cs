using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using Microsoft.Identity.Client.Extensions.Msal;

namespace Recyclr.Services;

/// <summary>
/// MSAL public client using the Windows broker (WAM), so users sign in with the
/// work account already on the machine. Tokens are delegated: the app can only do
/// what the signed-in user can do.
/// </summary>
public sealed class AuthService(AppConfig config, Func<IntPtr> owner)
{
    public static readonly string[] GraphScopes = ["User.Read", "Sites.Read.All"];

    private IPublicClientApplication? _app;
    private IAccount? _account;

    private async Task<IPublicClientApplication> AppAsync()
    {
        if (_app is not null) return _app;

        var app = PublicClientApplicationBuilder.Create(config.ClientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, config.Tenant)
            .WithDefaultRedirectUri()
            .WithParentActivityOrWindow(owner)
            .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { Title = "Recyclr" })
            .Build();

        var storage = new StorageCreationPropertiesBuilder("msal.cache", AppPaths.Data).Build();
        (await MsalCacheHelper.CreateAsync(storage)).RegisterCache(app.UserTokenCache);
        return _app = app;
    }

    /// <param name="selectAccount">Force the account picker, e.g. after an explicit sign-out.</param>
    public async Task<AuthenticationResult?> AcquireAsync(
        string[] scopes, bool interactive, CancellationToken ct, bool selectAccount = false)
    {
        var app = await AppAsync();

        if (!selectAccount)
        {
            var account = _account
                ?? (await app.GetAccountsAsync()).FirstOrDefault()
                ?? PublicClientApplication.OperatingSystemAccount;
            try
            {
                var silent = await app.AcquireTokenSilent(scopes, account).ExecuteAsync(ct);
                _account = silent.Account;
                return silent;
            }
            catch (MsalUiRequiredException)
            {
                if (!interactive) return null;
            }
        }

        try
        {
            var builder = app.AcquireTokenInteractive(scopes).WithParentActivityOrWindow(owner());
            if (selectAccount || _account is null) builder = builder.WithPrompt(Prompt.SelectAccount);
            else builder = builder.WithAccount(_account);
            var result = await builder.ExecuteAsync(ct);
            _account = result.Account;
            return result;
        }
        catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            return null;
        }
    }

    public async Task<string> GetTokenAsync(string[] scopes, CancellationToken ct)
    {
        var result = await AcquireAsync(scopes, interactive: true, ct)
            ?? throw new ServiceException("Sign-in was cancelled.");
        return result.AccessToken;
    }

    public async Task SignOutAsync()
    {
        var app = await AppAsync();
        foreach (var account in await app.GetAccountsAsync())
            await app.RemoveAsync(account);
        _account = null;
    }
}
