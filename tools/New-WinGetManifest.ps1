#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][string]$CliInstallerPath,
    [Parameter(Mandatory)][string]$McpInstallerPath,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$repository = 'https://github.com/galenblakeman/WinMon'
foreach ($package in @(
    @{ Name = 'WinMon'; Id = 'GalenBlakeman.WinMon'; Installer = $InstallerPath; FilePrefix = 'WinMon'; ProductCode = '{D736D24F-6A1E-4FD4-AC66-790F93DC61B4}_is1'; PackageName = 'WinMon'; DisplayName = "WinMon version $Version"; Description = 'A Windows resource monitor for CPU, memory, disk, network and GPU activity.'; Tags = @('monitoring', 'resource-monitor', 'wpf'); Tasks = '' },
    @{ Name = 'WinMon/Cli'; Id = 'GalenBlakeman.WinMon.Cli'; Installer = $CliInstallerPath; FilePrefix = 'WinMon-Cli'; ProductCode = '{8C69DAA2-DA6F-4952-BBE8-8AD1FDC6E2B9}_is1'; PackageName = 'WinMon CLI'; DisplayName = "WinMon CLI version $Version"; Description = 'An interactive Windows resource monitor and command-line reports.'; Tags = @('monitoring', 'resource-monitor', 'cli'); Tasks = ' /TASKS=clipath' },
    @{ Name = 'WinMon/Mcp'; Id = 'GalenBlakeman.WinMon.Mcp'; Installer = $McpInstallerPath; FilePrefix = 'WinMon-Mcp'; ProductCode = '{9A78FCFC-CCEE-4D67-9FFB-CA1DA6E1DDE0}_is1'; PackageName = 'WinMon MCP'; DisplayName = "WinMon MCP version $Version"; Description = 'A local Windows performance monitoring server for MCP clients.'; Tags = @('monitoring', 'mcp', 'server'); Tasks = ' /TASKS=!codex,!claude' }
)) {
$expectedName = "$($package.FilePrefix)-$Version-Setup-x64.exe"
if ((Split-Path $package.Installer -Leaf) -cne $expectedName) { throw "Expected installer named $expectedName" }
$hash = (Get-FileHash -LiteralPath $package.Installer -Algorithm SHA256).Hash
$id = $package.Id
$directory = Join-Path $OutputDirectory "manifests/g/GalenBlakeman/$($package.Name)/$Version"
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$tags = ($package.Tags | ForEach-Object { "- $_" }) -join "`n"
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.12.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.12.0
"@ | Set-Content -LiteralPath (Join-Path $directory "$id.yaml") -Encoding utf8NoBOM
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.12.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: Galen Blakeman
PublisherUrl: https://github.com/galenblakeman
PublisherSupportUrl: $repository/issues
PackageName: $($package.PackageName)
PackageUrl: $repository
License: MIT
LicenseUrl: $repository/blob/v$Version/LICENSE
ShortDescription: $($package.Description)
Tags:
$tags
ReleaseNotesUrl: $repository/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: 1.12.0
"@ | Set-Content -LiteralPath (Join-Path $directory "$id.locale.en-US.yaml") -Encoding utf8NoBOM
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.12.0.schema.json
PackageIdentifier: $id
PackageVersion: $Version
InstallerType: inno
Scope: user
MinimumOSVersion: 10.0.14393.0
UpgradeBehavior: install
UnsupportedOSArchitectures:
- arm64
InstallerSwitches:
  Silent: /VERYSILENT /SUPPRESSMSGBOXES /NORESTART$($package.Tasks)
  SilentWithProgress: /SILENT /SUPPRESSMSGBOXES /NORESTART$($package.Tasks)
Installers:
- Architecture: x64
  InstallerUrl: $repository/releases/download/v$Version/$expectedName
  InstallerSha256: $hash
  ProductCode: '$($package.ProductCode)'
  AppsAndFeaturesEntries:
  - DisplayName: $($package.DisplayName)
    Publisher: Galen Blakeman
    ProductCode: '$($package.ProductCode)'
ManifestType: installer
ManifestVersion: 1.12.0
"@ | Set-Content -LiteralPath (Join-Path $directory "$id.installer.yaml") -Encoding utf8NoBOM
Write-Output $directory
}
