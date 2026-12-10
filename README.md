# Recyclr

Bulk restore for SharePoint Online recycle bins. Runs as the signed-in user
(delegated permissions), so it can only see and restore what that user can.

## Running

With no `ClientId` configured, the app runs on sample data. Set `RECYCLR_DEMO=1`
to force sample data even when a ClientId is set.

To run against a real tenant:

1. **Register an app** in the Entra admin center: *App registrations → New registration*.
   - Supported account types: single tenant while testing; multitenant later.
2. **Authentication → Add a platform → Mobile and desktop applications**, with both redirect URIs:
   - `ms-appx-web://microsoft.aad.brokerplugin/<client-id>` (Windows account broker)
   - `http://localhost` (fallback when the broker is unavailable)
3. **API permissions** (all *Delegated*), then *Grant admin consent*:
   - Microsoft Graph: `User.Read`, `Sites.Read.All`
   - SharePoint: `AllSites.Write`
4. Create `appsettings.Local.json` next to `appsettings.json` (it is git-ignored):

   ```json
   { "ClientId": "<client-id>", "Tenant": "<tenant-id>" }
   ```

   `Tenant` defaults to `organizations` (any work account).

Local state (last site, token cache) lives in `%LOCALAPPDATA%\Recyclr`.

## What sees what

| Signed-in user | Bin used | Sees |
|---|---|---|
| Site collection admin | `_api/site` | Both stages, every subsite |
| Anyone else | `_api/web` | First stage of the site they opened, as their permissions allow |

## Not yet verified against a live tenant

- `GetRecycleBinItems` called over REST with an `@p` alias for `pagingInfo`, and an empty string on the first page.
  The paging format (`id=…&title=…`) comes from PnP PowerShell, which calls the same method over CSOM.
- Whether `AllSites.Write` is enough to restore, or `AllSites.Manage` is needed.
- The `RestoreByIds` failure behaviour. On failure the app retries one item at a time and checks whether each one is still in the bin.

## Layout

- `Services/` – auth (MSAL + WAM), the SharePoint and sample-data services, mass-deletion detection
- `ViewModels/MainViewModel.cs` – all UI state
- `Models/` – recycle bin items, file kinds, avatars, sample data
