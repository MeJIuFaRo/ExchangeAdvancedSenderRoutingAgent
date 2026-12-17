#Requires -Version 5.1
# Compatibility entry point. All edits now pass through the service's permission checks.
[CmdletBinding()]
param(
    [ValidateSet('ru','en')][string]$Language = $(if ($PSUICulture -like 'ru*') { 'ru' } else { 'en' }),
    [switch]$Desktop
)
$ErrorActionPreference = 'Stop'
$root = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\ExchangeServer\v15\Setup' -Name MsiInstallPath).MsiInstallPath
$folder = Join-Path $root 'TransportRoles\agents\AdvancedSenderRouting'
$client = if ($Desktop) { 'RoutingManager.exe' } else { 'RoutingCLI.exe' }
$path = Join-Path $folder $client
if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Install the management client with Setup.exe first: $path" }
& $path --lang $Language
