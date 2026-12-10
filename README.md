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

## Packaging

```powershell
.\tools\Publish-Recyclr.ps1 -ClientId <client-id> -Tenant <tenant-id>
```

This makes `dist\Recyclr-<version>\` and a zip of it, holding two files:

- `Recyclr.exe`, about 60 MB, self-contained. The .NET runtime is inside it, so nothing needs installing.
  It runs from anywhere (a share, `C:\Program Files\Recyclr`, a user's Downloads) and keeps its data in
  `%LOCALAPPDATA%\Recyclr` per Windows user.
- `appsettings.json`, holding the connection. With `-ClientId`/`-Tenant`, people go straight to sign-in.
  Without them, they get the setup screen. Neither value is a secret. Settings saved in the app override
  this file.

The version comes from `<Version>` in `Recyclr.csproj`; bump it for each release. Settings shows it, and
so does every log.

**Deploying.** Copy the folder to a share, or wrap it as an Intune Win32 app (`IntuneWinAppUtil.exe` on
the folder, install command copying it to `%ProgramFiles%\Recyclr`, detection on `Recyclr.exe`'s
version). The exe isn't signed. AppLocker must allow it (path or hash rule). Windows SmartScreen warns
about an unsigned exe only when it was downloaded from the internet, not when it comes from a share or
Intune.

**AppLocker/WDAC DLL rules.** A single-file exe unpacks its native DLLs (WPF, the sign-in broker) to
`%TEMP%\.net` on first run. Where DLL rules would block that, publish with `-Folder` to keep them as
loose files next to the exe.

**The app registration** is the one under *Running*, with `AllSites.FullControl`. Admin consent is
granted once per tenant. Every user still needs their own SharePoint rights: the app does nothing they
couldn't do themselves.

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
