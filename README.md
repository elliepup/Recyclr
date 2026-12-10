# Recyclr

Bulk restore for SharePoint Online recycle bins. Runs as the signed-in user
(delegated permissions), so it can only see and restore what that user can.

## Running

With no `ClientId` configured, the app opens on a setup screen that walks through
the app registration below and asks for the client and tenant IDs. It also offers
*Explore with sample data* for the current session; a banner marks sample data
so it can't pass for a real tenant. Set `RECYCLR_DEMO=1` to start on sample data
even when a ClientId is set.

Sign-in errors caused by setup (unknown client ID, missing redirect URI, consent
not granted, single-tenant app with `organizations`) are explained in plain terms
with a link to Settings, rather than a bare retry.

To run against a real tenant:

1. **Register an app** in the Entra admin center: *App registrations → New registration*.
   - Supported account types: single tenant while testing; multitenant later.
2. **Authentication → Add a platform → Mobile and desktop applications**, with both redirect URIs:
   - `ms-appx-web://microsoft.aad.brokerplugin/<client-id>` (Windows account broker)
   - `http://localhost` (fallback when the broker is unavailable)
3. **API permissions** (all *Delegated*), then *Grant admin consent*:
   - Microsoft Graph: `User.Read`, `Sites.Read.All`
   - SharePoint: `AllSites.FullControl`. SharePoint caps the app at this permission as well as the user's
     own rights; with `AllSites.Write` or `.Manage`, site collection admins get only the site's own bin
     (first stage), not the site collection bin or second stage. *Settings* can switch to Write or Manage.
4. Enter the client and tenant IDs on the setup screen (or later in *Settings*;
   they're saved in `%LOCALAPPDATA%\Recyclr\settings.json` and changes reconnect
   without a restart). For development you can instead create
   `appsettings.Local.json` next to `appsettings.json` (it is git-ignored):

   ```json
   { "ClientId": "<client-id>", "Tenant": "<tenant-id>" }
   ```

   `Tenant` defaults to `organizations` (any work account).

Local state (last site, settings, token cache, restore history) lives in `%LOCALAPPDATA%\Recyclr`.

## Tests

```
dotnet test tests/Recyclr.Tests
```

Covers the mass-deletion detector, mapping SharePoint items, paging, the restore fallback and
conflict detection (against a fake HTTP handler), CSV export, restore history, and the restore
flow in the view model (conflicts, keep both, cancel, stop on error). Nothing talks to a tenant.

`tools/Seed-RecycleBin.ps1` (on the `seed-script` branch) fills a test site's bin with 12,000+
items for testing at scale.

## What sees what

| Signed-in user | Bin used | Sees |
|---|---|---|
| Site collection admin | `_api/site` | Both stages, every subsite |
| Anyone else | `_api/web` | First stage of the site they opened, as their permissions allow |

## Verified against a live tenant

- Sign-in, loading a site's bin and restoring with `AllSites.Write`. With Write, the site collection bin
  (`_api/site/...`) is refused (403) even for an admin who can read it in a browser.
- Name conflicts: `RestoreByIds` fails with "already exists"; with `bRenameExistingItems: true` it restores
  the item under its own name and renames the one already there to `Name (1).ext`.
- Paging past 5,000 items: `GetRecycleBinItems` over REST with an `@p` alias for `pagingInfo`, empty on the
  first page, then `id=…&title=…` (the format PnP PowerShell uses over CSOM). 6,093 items loaded in about 21 s.

## Not yet verified against a live tenant

- Second-stage items and the site collection bin with `AllSites.FullControl`. The app tries the site
  collection bin and falls back to the site's bin on a 403.
- Restoring as an ordinary site member (IT, the main users, are always admins).

## Layout

- `Services/` – auth (MSAL + WAM), the SharePoint and sample-data services, mass-deletion detection
- `ViewModels/MainViewModel.cs` – all UI state
- `Models/` – recycle bin items, file kinds, avatars, sample data
