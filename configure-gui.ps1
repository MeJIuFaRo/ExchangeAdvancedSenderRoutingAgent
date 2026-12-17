#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('ru','en')][string]$Language = $(if ($PSUICulture -like 'ru*') { 'ru' } else { 'en' })
)
& (Join-Path $PSScriptRoot 'configure.ps1') -Desktop -Language $Language
