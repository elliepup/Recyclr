<p align="center">
  <img src="docs/images/logo.png" width="96" alt="Recyclr logo">
</p>

<h1 align="center">Recyclr</h1>

<p align="center">Bulk restore for SharePoint Online recycle bins.</p>

<p align="center">
  <img src="docs/images/recycle-bin.png" alt="The recycle bin of a site, with a mass deletion detected">
</p>

When someone deletes thousands of files from a SharePoint site, the browser's recycle bin is painful to
use: it pages 50 at a time, it's slow to filter, and restoring everything one person deleted takes a
long time. Recyclr loads a site's whole recycle bin, finds the mass deletion for you, and restores it
in one go.

It signs in as you (delegated permissions), so it sees and restores only what you could in the browser.

## What it does

- **Loads the whole bin**, past SharePoint's 5,000-item pages, first and second stage. It was tested on
  bins of 12,000+ items.
- **Finds mass deletions:** bursts of many items deleted by one person in a short time. Then you can
  review a burst and restore it in one click.
- **Filters and sorts** by name, location, person, date and stage, and exports any view to CSV.
- **Restores in bulk** with progress and cancel. When a file with the same name is already
  back in its folder, you choose **Skip** or **Keep both**.
- **Keeps a restore history** on your computer, because SharePoint doesn't record restores. Each run
  can be exported to CSV.
- **Remembers recent sites,** so you don't have to wait for a big bin to load before you pick the site
  you want.

| Deletion events | Name conflicts |
|---|---|
| ![Deletion events](docs/images/deletion-events.png) | ![Keep both or skip](docs/images/name-conflicts.png) |
| **Choosing a site** | **Restore history** |
| ![Site chooser](docs/images/site-chooser.png) | ![Restore history](docs/images/restore-history.png) |

## Getting started

1. Download `Recyclr-<version>-win-x64.zip` from [Releases](../../releases), unzip it, and run
   `Recyclr.exe`. It's self-contained, so there's nothing else to install. It needs 64-bit Windows 10
   or 11.
2. On first run, Recyclr asks for your organisation's app registration. An Entra admin creates this
   once (see below), and then everyone just signs in.
3. To look around first, click **Explore with sample data**.

<p align="center">
  <img src="docs/images/setup.png" width="720" alt="The first-run setup screen">
</p>

### The app registration (once per organisation)

In the [Entra admin center](https://entra.microsoft.com), go to **App registrations → New registration**:

1. **Name** it Recyclr. Choose **Single tenant**.
2. **Authentication → Add a platform → Mobile and desktop applications.** Add both redirect URIs:
   - `ms-appx-web://microsoft.aad.brokerplugin/<client-id>`
   - `http://localhost`
3. **API permissions.** Add these, all *Delegated*, then click **Grant admin consent**:
   - Microsoft Graph: `User.Read`, `Sites.Read.All`
   - SharePoint: `AllSites.FullControl`
4. Copy the **Application (client) ID** and **Directory (tenant) ID** from the Overview page into
   Recyclr's setup screen.

The registration has no client secret, because Recyclr is a public client. Both IDs are safe to share.

**Why FullControl.** SharePoint limits an app to the lower of its own permission and the user's rights.
With `AllSites.Write` or `AllSites.Manage`, even a site collection admin gets only the site's own bin
(first stage). The site collection bin and the second stage need `AllSites.FullControl`. Recyclr still
can't do anything the signed-in user couldn't do. You can pick a lower permission in **Settings** if
first stage is enough.

| Signed-in user | Sees |
|---|---|
| Site collection admin | Both stages, every subsite |
| Anyone else | The first stage of the site they opened, as far as their permissions allow |

## Handing it out in your organisation

To pre-configure Recyclr so people skip the setup screen, fill in the `appsettings.json` next to
`Recyclr.exe`:

```json
{
  "ClientId": "<client-id>",
  "Tenant": "<tenant-id>",
  "SharePointScopes": [ "AllSites.FullControl" ]
}
```

You can also build a package with these filled in (see *Building*). Then copy the folder to a share,
or wrap it as an Intune Win32 app.

- **Code signing.** The exe isn't signed. AppLocker needs a path or hash rule for it. SmartScreen
  warns only when the exe was downloaded from the internet, not when it comes from a share or Intune.
- **AppLocker or WDAC DLL rules.** On first run, the single exe unpacks its native DLLs to
  `%TEMP%\.net`. If DLL rules block that, build with `-Folder` to keep the DLLs next to the exe.
- **Where data is kept.** Everything (settings, sign-in cache, recent sites, restore history and logs)
  lives in `%LOCALAPPDATA%\Recyclr`, per Windows user.
- **Getting help with a problem.** Use **Settings → Copy diagnostics**. It copies the version, the
  connection settings and the recent log, with tokens scrubbed out.

## Building

You need the .NET 10 SDK on Windows.

```powershell
dotnet run                                   # run from source
dotnet test tests/Recyclr.Tests              # unit tests; none talk to a tenant
.\tools\Publish-Recyclr.ps1                  # dist\Recyclr-<version>\Recyclr.exe and a zip
.\tools\Publish-Recyclr.ps1 -ClientId <id> -Tenant <id>   # the same, pre-configured
```

For development, put your IDs in `appsettings.Local.json` next to `appsettings.json`. Git ignores it,
and it's never included in a package. To start on sample data even when an ID is set, use
`RECYCLR_DEMO=1`.

`tools/Seed-RecycleBin.ps1` fills a test site's recycle bin with thousands of items, for testing at
scale.

### Releasing

1. Bump `<Version>` in `Recyclr.csproj`.
2. Commit, then tag and push:

   ```powershell
   git tag -a v1.1.0 -m "Recyclr 1.1.0"
   git push origin main v1.1.0
   ```

The [Release workflow](.github/workflows/release.yml) runs the tests, builds the zip and publishes a
GitHub release. The tag has to match `<Version>`.

## Layout

- `Services/`: sign-in (MSAL with the Windows broker), SharePoint REST, the sample-data service,
  mass-deletion detection, restore history, logging
- `ViewModels/`: all UI state (`MainViewModel`, settings, sorting)
- `Models/`: recycle bin items, file kinds, sample data
- `MainWindow.xaml`, `Themes/Theme.xaml`: the UI
