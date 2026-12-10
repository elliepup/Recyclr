<#
.SYNOPSIS
Fills a test site's recycle bin with thousands of items, for testing Recyclr at scale.

.DESCRIPTION
Creates a folder tree in a document library, uploads small text files into it, then recycles
the files and the folders one at a time, so each lands in the recycle bin as its own item.
Finally it recreates one deleted folder and some of its files, so restoring them hits name
conflicts.

What a load and restore of the result exercises:
  - Paging past 5,000 items (12,000 files by default, plus about 40 folders).
  - pagingInfo built from awkward titles: names with &, ', #, %, accents and CJK characters.
  - Throttling, folders-first restore, name conflicts on files and folders.
  - The mass-deletion card: every item is deleted by you within a few minutes.

Use a test site only. Everything is created inside one new folder, "Recyclr seed <timestamp>".
Runtime is roughly 20-40 minutes for 12,000 files at the default 3 at a time; most of it is the
upload. Throttling here is per user and per app: it slows this script (PnP waits and retries)
and anything else you run with Recyclr's registration, not the rest of the organization.

.PARAMETER ExistingFolder
Carry on with a seed folder from an earlier run that was stopped, e.g. "Recyclr seed 20261210-1030".
Files already there are kept, only the missing ones are uploaded (up to -FileCount), and then
everything in the folder is recycled as usual.

.PARAMETER ThrottleLimit
Files uploaded or recycled at the same time. 8 got throttled on a real tenant; 2-3 stays clear.

.PARAMETER ClientId
Defaults to ClientId (and Tenant) in appsettings.Local.json, so it signs in through Recyclr's own
app registration. That registration already has AllSites.Write and the http://localhost redirect
URI that PnP's interactive sign-in uses.

.EXAMPLE
./tools/Seed-RecycleBin.ps1 -SiteUrl https://contoso.sharepoint.com/sites/recyclr-test

.EXAMPLE
./tools/Seed-RecycleBin.ps1 -SiteUrl https://contoso.sharepoint.com/sites/recyclr-test -FileCount 500
A quick run to check the script works before the full one.

.EXAMPLE
./tools/Seed-RecycleBin.ps1 -SiteUrl https://contoso.sharepoint.com/sites/recyclr-test -ExistingFolder "Recyclr seed 20261210-1030"
Finishes a run that was stopped partway through the upload.
#>
#Requires -Version 7.2
#Requires -Modules PnP.PowerShell
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SiteUrl,
    [string] $ClientId,
    [string] $Tenant,
    # Site-relative URL of the document library. "Shared Documents" is the default Documents library.
    [string] $LibraryUrl = 'Shared Documents',
    [ValidateRange(1, 100000)] [int] $FileCount = 12000,
    [ValidateRange(0, 1000)] [int] $ConflictCount = 25,
    [string] $ExistingFolder,
    [ValidateRange(1, 16)] [int] $ThrottleLimit = 3
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# ------------------------------------------------------------------ sign in

$settingsPath = Join-Path $PSScriptRoot '..' 'appsettings.Local.json'
if ((-not $ClientId -or -not $Tenant) -and (Test-Path $settingsPath)) {
    $settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
    if (-not $ClientId -and $settings.PSObject.Properties['ClientId']) { $ClientId = $settings.ClientId }
    if (-not $Tenant -and $settings.PSObject.Properties['Tenant']) { $Tenant = $settings.Tenant }
}
if (-not $ClientId) { throw 'Pass -ClientId, or set ClientId in appsettings.Local.json.' }

$connectArgs = @{ Url = $SiteUrl; ClientId = $ClientId; Interactive = $true; ReturnConnection = $true }
if ($Tenant -and $Tenant -notin 'organizations', 'common') { $connectArgs.Tenant = $Tenant }
Write-Host "Signing in to $SiteUrl…"
$conn = Connect-PnPOnline @connectArgs

# ------------------------------------------------------------------ plan

if ($ExistingFolder) {
    # Accept a bare folder name or a path that already starts with the library.
    $ExistingFolder = $ExistingFolder.Trim('/')
    $root = if ($ExistingFolder.StartsWith("$LibraryUrl/", 'OrdinalIgnoreCase')) { $ExistingFolder } else { "$LibraryUrl/$ExistingFolder" }
}
else {
    $root = "$LibraryUrl/Recyclr seed $(Get-Date -Format 'yyyyMMdd-HHmm')"
}
$rootName = $root.Substring($root.LastIndexOf('/') + 1)

# 10 areas x 3 subfolders, plus one folder with an awkward name.
$folders = [System.Collections.Generic.List[string]]::new()
foreach ($a in 1..10) {
    $folders.Add("$root/Area $a")
    foreach ($b in 1..3) { $folders.Add("$root/Area $a/Sub $b") }
}
$folders.Add("$root/R&D - O'Brien (draft)")

# Every 40th file gets a name that needs escaping in pagingInfo; the rest are plain.
$awkward = @("R&D budget", "O'Brien notes", "Plan #2", "100% done", "Café menu", "Résumé", "日本語 メモ", "a+b=c")
$files = @(foreach ($i in 1..$FileCount) {
    $name = if ($i % 40 -eq 0) { "$($awkward[[int]($i / 40) % $awkward.Count]) $i.txt" } else { 'File {0:D5}.txt' -f $i }
    [pscustomobject]@{ Folder = $folders[$i % $folders.Count]; Name = $name }
})

# Files already in an existing seed folder: kept, and recycled along with the new ones.
$existing = @()
if ($ExistingFolder) {
    Write-Host "Listing files already in $root…"
    $webPath = (Get-PnPWeb -Connection $conn).ServerRelativeUrl.TrimEnd('/')
    try { $found = @(Get-PnPFolderItem -FolderSiteRelativeUrl $root -ItemType File -Recursive -Connection $conn) }
    catch { throw "Couldn't read $root. Check the folder name (it should look like 'Recyclr seed 20261210-1030'). $($_.Exception.Message)" }
    $existing = @(foreach ($file in $found) {
        $path = $file.ServerRelativeUrl.Substring($webPath.Length + 1)
        $slash = $path.LastIndexOf('/')
        [pscustomobject]@{ Folder = $path.Substring(0, $slash); Name = $path.Substring($slash + 1) }
    })
    $existingSet = [System.Collections.Generic.HashSet[string]]::new([string[]]@($existing | ForEach-Object { "$($_.Folder)/$($_.Name)" }), [System.StringComparer]::OrdinalIgnoreCase)
    $files = @($files | Where-Object { -not $existingSet.Contains("$($_.Folder)/$($_.Name)") })
    Write-Host "$($existing.Count) files are already there; $($files.Count) more to upload."
}

Write-Host "Creating $($folders.Count) folders under $root…"
foreach ($f in $folders) { $null = Resolve-PnPFolder -SiteRelativePath $f -Connection $conn }

# ------------------------------------------------------------------ helpers

# Runs $Action over $Items in parallel, in chunks so progress can be shown.
# $Action gets one item as $_ and returns an error message, or nothing on success.
function Invoke-Chunked {
    param([object[]] $Items, [string] $Activity, [scriptblock] $Action)
    $failed = [System.Collections.Generic.List[object]]::new()
    $chunk = 500
    $actionText = $Action.ToString()
    for ($start = 0; $start -lt $Items.Count; $start += $chunk) {
        Write-Progress -Activity $Activity -Status "$start of $($Items.Count)" -PercentComplete (100 * $start / $Items.Count)
        $results = $Items[$start..([Math]::Min($start + $chunk, $Items.Count) - 1)] | ForEach-Object -ThrottleLimit $ThrottleLimit -Parallel {
            $conn = $using:conn
            $item = $_
            try {
                $null = & ([scriptblock]::Create($using:actionText))
            }
            catch { [pscustomobject]@{ Item = $item; Error = $_.Exception.Message } }
        }
        foreach ($r in $results) { if ($r) { $failed.Add($r) } }
    }
    Write-Progress -Activity $Activity -Completed
    if ($failed.Count -gt 0) {
        Write-Warning "$($failed.Count) of $($Items.Count) failed during '$Activity'. First: $($failed[0].Error)"
    }
    return , $failed
}

# ------------------------------------------------------------------ upload

$uploadFailed = Invoke-Chunked -Items $files -Activity 'Uploading files' -Action {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes("Recyclr seed file: $($item.Name)")
    $stream = [System.IO.MemoryStream]::new($bytes)
    try { Add-PnPFile -Folder $item.Folder -FileName $item.Name -Stream $stream -Connection $conn }
    finally { $stream.Dispose() }
}
$failedSet = [System.Collections.Generic.HashSet[string]]::new([string[]]@($uploadFailed | ForEach-Object { "$($_.Item.Folder)/$($_.Item.Name)" }))
$uploaded = @($existing) + @($files | Where-Object { -not $failedSet.Contains("$($_.Folder)/$($_.Name)") })

# ------------------------------------------------------------------ recycle

# Files one by one, so each is its own recycle bin item...
$deleteFailed = Invoke-Chunked -Items $uploaded -Activity 'Recycling files' -Action {
    Remove-PnPFile -SiteRelativeUrl "$($item.Folder)/$($item.Name)" -Recycle -Force -Connection $conn
}

# ...then the now-empty folders, deepest first, and the root last.
Write-Host 'Recycling folders…'
$allFolders = @($folders) + $root | Sort-Object { ($_ -split '/').Count } -Descending
foreach ($f in $allFolders) {
    $slash = $f.LastIndexOf('/')
    try { Remove-PnPFolder -Folder $f.Substring(0, $slash) -Name $f.Substring($slash + 1) -Recycle -Force -Connection $conn }
    catch { Write-Warning "Couldn't recycle folder ${f}: $($_.Exception.Message)" }
}

# ------------------------------------------------------------------ conflicts

# Recreate Area 1/Sub 1 (which also recreates the seed root and Area 1) and put back some of
# its files under the same names. Restoring the originals then collides with these.
$conflictFolder = "$root/Area 1/Sub 1"
$conflicts = @($uploaded | Where-Object Folder -EQ $conflictFolder | Select-Object -First $ConflictCount)
if ($conflicts.Count -gt 0) {
    Write-Host "Recreating $conflictFolder with $($conflicts.Count) same-name files…"
    $null = Resolve-PnPFolder -SiteRelativePath $conflictFolder -Connection $conn
    foreach ($c in $conflicts) {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes("Recreated after the seed deletion: $($c.Name)")
        $stream = [System.IO.MemoryStream]::new($bytes)
        try { $null = Add-PnPFile -Folder $c.Folder -FileName $c.Name -Stream $stream -Connection $conn }
        finally { $stream.Dispose() }
    }
}

# ------------------------------------------------------------------ summary

$inBin = $uploaded.Count - $deleteFailed.Count + $allFolders.Count
Write-Host ''
Write-Host "Done. About $inBin items from this run are now in the recycle bin." -ForegroundColor Green
Write-Host "  Files: $($uploaded.Count - $deleteFailed.Count) (upload failures: $($uploadFailed.Count), recycle failures: $($deleteFailed.Count))"
Write-Host "  Folders: $($allFolders.Count), under $root"
Write-Host "  Name conflicts: $($conflicts.Count) files in $conflictFolder, plus the folders"
Write-Host "  '$rootName', 'Area 1' and 'Sub 1', which now exist again."
Write-Host ''
Write-Host 'In Recyclr:'
Write-Host "  1. Load the site. The count should pass 5,000 and settle on the bin's true total"
Write-Host '     (this run plus whatever was there before). Exactly 5,000 means paging stalled.'
Write-Host "  2. Search 'R&D', 'O''Brien', 'Café' and '日本語'; those items sit across page boundaries."
Write-Host '  3. Review the mass-deletion card, restore everything, and expect the conflict prompt.'
