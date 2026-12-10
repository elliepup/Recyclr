using System.Text.RegularExpressions;

namespace Recyclr.Services;

/// <summary>
/// Turns sign-in failures caused by setup (the app registration or the connection settings)
/// into something an IT admin can act on. Entra reports these as "AADSTS" codes inside the
/// MSAL exception's message.
/// </summary>
public static partial class SetupErrors
{
    /// <summary>A plain explanation, or null when the error isn't a setup problem.</summary>
    public static string? Explain(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is ServiceException { Status: 401 })
                return "Microsoft 365 didn't accept Recyclr's sign-in. An admin may still need to grant consent " +
                       "for the app registration's permissions (API permissions → Grant admin consent).";

            var match = AadstsCode().Match(e.Message);
            if (match.Success && Explain(match.Groups[1].Value) is { } text) return text;
        }
        return null;
    }

    private static string? Explain(string code) => code switch
    {
        "700016" => "No app registration with this client ID exists in the tenant. Check the client ID, and that " +
                    "the tenant is the one the app was registered in.",
        "90002" or "90023" => "The tenant wasn't found. Check the tenant ID or domain.",
        "50194" => "The app registration is single-tenant, so Tenant must be your tenant's ID or domain rather " +
                   "than \"organizations\".",
        "50011" => "The app registration is missing a redirect URI. Under Authentication → Mobile and desktop " +
                   "applications, add both redirect URIs shown on the setup screen.",
        "65001" or "90094" or "90095" => "The app's permissions haven't been approved. An admin needs to open the " +
                   "app registration's API permissions and click Grant admin consent.",
        "7000218" => "The app registration doesn't allow public client sign-in. Under Authentication, turn on " +
                     "\"Allow public client flows\".",
        "500011" => "SharePoint isn't available to this app in the tenant. Check that the tenant has SharePoint " +
                    "Online and that the SharePoint permission was added.",
        _ => null,
    };

    [GeneratedRegex(@"AADSTS(\d+)")]
    private static partial Regex AadstsCode();
}
