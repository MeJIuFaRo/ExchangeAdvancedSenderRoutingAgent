#Requires -Version 5.1
param([Parameter(Mandatory=$true)][string]$Package)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or ![Environment]::Is64BitProcess) { throw 'Use x64 Windows PowerShell 5.1.' }
& (Join-Path $Package 'Setup.exe') /help
if ($LASTEXITCODE) { throw 'Setup did not start.' }
& (Join-Path $Package 'app\RoutingCLI.exe') --help
if ($LASTEXITCODE) { throw 'CLI did not start.' }
[void][Reflection.Assembly]::LoadFrom((Join-Path $Package 'app\RoutingService.exe'))
$xml = Get-Content -Raw -LiteralPath "$PSScriptRoot\..\routing-config.sample.xml"
$reply = [AdvancedSenderRouting.RoutingEngine]::Simulate($xml, 'real@contoso.com', 'ceo@contoso.com', '',
    [string[]]@('ceo@bigclient.com','peer@contoso.com')) | ConvertFrom-Json
if ($reply.Routes[0].Rule -ne 0 -or !$reply.Routes[1].Local -or $reply.Envelope -ne 'ceo@executive.contoso.com') {
    throw 'Unexpected Windows FFI decision.'
}
Write-Output 'Windows Framework/FFI check passed.'
