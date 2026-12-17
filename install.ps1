#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Build the Exchange adapter against this Mailbox server and install or update
    the routing package. Existing configuration and roles are always retained.
.PARAMETER CheckOnly
    Verify prerequisites, compile and exercise the staged adapter. Leave Exchange running.
.PARAMETER Repair
    Rebuild and restore the installed binaries and registration, preserving data.
#>
[CmdletBinding(DefaultParameterSetName='Install')]
param(
    [ValidateSet('en','ru')][string]$Language = $(if ($PSUICulture -like 'ru*') {'ru'} else {'en'}),
    [Parameter(ParameterSetName='Check')][switch]$CheckOnly,
    [Parameter(ParameterSetName='Repair')][switch]$Repair,
    # Accepted for compatibility with the earlier installer.
    [switch]$SkipConfig,
    [switch]$KeepConfig
)
$ErrorActionPreference = 'Stop'
if ([Console]::IsOutputRedirected) { [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false) }
. (Join-Path $PSScriptRoot 'setup\Deployment.ps1')
$action = if ($CheckOnly) { 'Check' } elseif ($Repair) { 'Repair' } else { 'Install' }
Invoke-RoutingSetup -Action $action -Package $PSScriptRoot
