<#
.SYNOPSIS
    Builds Recyclr as one self-contained Recyclr.exe, ready to hand out.

.DESCRIPTION
    Publishes a single Recyclr.exe for 64-bit Windows with the .NET runtime inside, so the PCs it runs
    on need nothing installed. Next to it goes appsettings.json. Give -ClientId and -Tenant to write your
    organization's app registration into that file: people who run this copy go straight to sign-in and
    never see the setup screen. Neither value is a secret.

    The result is in dist\Recyclr-<version>\, plus a .zip of that folder to copy to a share or upload
    to Intune as a Win32 app. A developer's appsettings.Local.json is never included.

.PARAMETER ClientId
    Application (client) ID of the Recyclr app registration in Entra.

.PARAMETER Tenant
    Directory (tenant) ID or domain. Defaults to "organizations" (any work account; multitenant apps).

.PARAMETER Scope
    SharePoint delegated permission granted to the app registration. Default AllSites.FullControl,
    which site collection admins need for the site collection bin and second-stage items.

.PARAMETER Folder
    Keep the native DLLs as loose files next to Recyclr.exe instead of inside it. A single exe unpacks
    them to %TEMP% when it starts; use this if AppLocker or WDAC DLL rules block DLLs there.

.EXAMPLE
    .\tools\Publish-Recyclr.ps1 -ClientId 00000000-0000-0000-0000-000000000000 -Tenant contoso.onmicrosoft.com
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}$')]
    [string]$ClientId,
    [string]$Tenant = 'organizations',
    [ValidateSet('AllSites.FullControl', 'AllSites.Manage', 'AllSites.Write')]
    [string]$Scope = 'AllSites.FullControl',
    [switch]$Folder
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'Recyclr.csproj'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path $root "dist\Recyclr-$version"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

Write-Host "Publishing Recyclr $version to $out"
$publishArgs = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $out,
    '-p:PublishSingleFile=true',
    "-p:IncludeNativeLibrariesForSelfExtract=$(if ($Folder) { 'false' } else { 'true' })",
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugType=embedded',
    '-p:SatelliteResourceLanguages=en'
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

# The connection people will use. Without -ClientId the setup screen asks for it on first run.
$settings = [ordered]@{
    ClientId         = $(if ($ClientId) { $ClientId.ToLowerInvariant() } else { '' })
    Tenant           = $Tenant
    SharePointScopes = @($Scope)
}
$settings | ConvertTo-Json | Set-Content (Join-Path $out 'appsettings.json') -Encoding utf8

if (Test-Path (Join-Path $out 'appsettings.Local.json')) { throw 'appsettings.Local.json ended up in the package.' }

$zip = "$out-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip

Write-Host ''
Get-ChildItem $out | Format-Table Name, @{ n = 'Size (MB)'; e = { '{0:N1}' -f ($_.Length / 1MB) } } -AutoSize | Out-Host
Write-Host "Zip: $zip ($('{0:N1}' -f ((Get-Item $zip).Length / 1MB)) MB)"
if (-not $ClientId) { Write-Host 'No -ClientId given: people will see the setup screen on first run.' -ForegroundColor Yellow }
