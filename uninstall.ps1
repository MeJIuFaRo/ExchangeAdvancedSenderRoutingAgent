#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Remove the routing agent, management service, HTTPS binding and
    application files. Keep configurations, roles, history and logs.
#>
[CmdletBinding()]
param(
    [ValidateSet('en','ru')][string]$Language = $(if ($PSUICulture -like 'ru*') {'ru'} else {'en'}),
    [switch]$KeepConfig,
    [switch]$RemoveFiles,
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
if ([Console]::IsOutputRedirected) { [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false) }
. (Join-Path $PSScriptRoot 'setup\Deployment.ps1')
Invoke-RoutingSetup -Action Uninstall -Package $PSScriptRoot
