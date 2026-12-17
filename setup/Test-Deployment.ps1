# Portable installer checks. Real temporary files and directory swaps, mocked
# Exchange cmdlets, Windows identity/ACL and SCM. Never touches an actual service.
# Run with: pwsh -NoProfile -File setup/Test-Deployment.ps1
$ErrorActionPreference = 'Stop'
$Language = 'en'
. (Join-Path $PSScriptRoot 'Deployment.ps1')
function Assert-Setup([bool]$Value, [string]$Message) {
    if (!$Value) { throw $Message }
}

$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('RoutingSetup-' + [Guid]::NewGuid().ToString('N'))
$testData = Join-Path $testRoot 'data'
$appPath = Join-Path $testRoot 'TransportRoles/agents/AdvancedSenderRouting'
$testState = @{ Agent = $null; Service = $null; Restarts = 0; Transport = $true; Fail = ''; Event = $false }
function Get-LocalExchange { return @{ Root = $testRoot; Transport = @{ State = 'Running'; StartName = 'Transport' } } }
function Get-RoutingDataDirectory { return $testData }
function Get-RoutingAgent { return $testState.Agent }
function Get-CimInstance { return $testState.Service }
function Get-FirstAdmin { return 'S-1-5-21-1' }
function Get-ServiceSid($Name) { return $Name }
function Find-ExchangeReferences { return 'Public' }
function Get-Acl { return @{} }
function Set-Acl {}
function New-PrivateAcl { return @{} }
function Add-FolderRule {}
function Set-ProtectedDirectory($Path) { [void][IO.Directory]::CreateDirectory($Path) }
function Test-RoutingEventSource { return $testState.Event }
function New-EventLog { $testState.Event = $true }
function Remove-EventLog { $testState.Event = $false }
function New-StagedApplication($Directory) { [IO.File]::WriteAllText((Join-Path $Directory 'AdvancedSenderRouting.dll'), 'new') }
function Test-StagedAdapter($Dir, $Configuration) {
    [void]([xml]$Configuration)
    if ($testState.Fail -eq 'probe') { throw 'probe failed' }
}
function New-ManagementService($Path) {
    $testState.Service = @{ PathName = $Path; StartName = $serviceAccount; State = 'Stopped' }
}
function Remove-ManagementService { $testState.Service = $null }
function Register-RoutingAgent($Path, $Priority, $Enabled) {
    $testState.Agent = @{ AssemblyPath = $Path; TransportAgentFactory = $factoryName; Priority = $Priority; Enabled = $Enabled }
}
function Remove-RoutingAgent { $testState.Agent = $null }
function Get-ItemProperty { return $null }
function Set-ServiceState($Name, $Running) {
    if ($Name -eq $transportName) {
        $testState.Transport = $Running
        if ($Running) { $testState.Restarts++ }
    } elseif ($Name -eq $serviceName) {
        if ($Running -and $testState.Fail -eq 'startup') { throw 'service failed' }
        $testState.Service.State = if ($Running) { 'Running' } else { 'Stopped' }
    } else { throw "Unexpected service $Name" }
}
function Initialize-RoutingData($TransportSid, $Xml, $FirstAdmin) {
    [void][IO.Directory]::CreateDirectory($testData)
    if (!(Test-Path -LiteralPath $active)) {
        [IO.File]::WriteAllText($active, $Xml)
        if (Test-Path -LiteralPath $legacy) { Copy-Item -LiteralPath $legacy -Destination (Join-Path $data "legacy-$id.xml") }
    }
    if ($FirstAdmin) { [IO.File]::WriteAllText($roles, '{"S-1-5-21-1":"Administrator"}') }
}
try {
    [void][IO.Directory]::CreateDirectory($testRoot)
    $empty = ([xml](Get-MigrationXml $null)).configuration
    Assert-Setup ($empty.settings.enableSendAsAlias -eq 'false' -and !$empty.routingRules.rule) 'Unsafe defaults'
    $legacyFile = Join-Path $appPath 'routing-config.xml'
    $dll = Join-Path $appPath 'AdvancedSenderRouting.dll'
    $config = Join-Path $testData 'routing-config.xml'
    $testRoles = Join-Path $testData 'roles.json'
    Invoke-RoutingSetup Check $testRoot
    Assert-Setup (!(Test-Path -LiteralPath $appPath) -and $testState.Restarts -eq 0) 'Check-only touched installation'
    $testState.Fail = 'probe'
    try { Invoke-RoutingSetup Install $testRoot; throw 'Missing probe failure' } catch {
        if ($_.Exception.Message -ne 'probe failed') { throw }
    }
    Assert-Setup ($testState.Restarts -eq 0 -and !$testState.Service -and !$testState.Agent) 'Probe failure interrupted transport'

    [void][IO.Directory]::CreateDirectory($appPath)
    [IO.File]::WriteAllText($dll, 'old')
    $oldXml = '<configuration><logging><logPath>C:\legacy</logPath></logging><routingRules /></configuration>'
    [IO.File]::WriteAllText($legacyFile, $oldXml)
    Register-RoutingAgent $dll 7 $false
    $testState.Fail = 'startup'
    try { Invoke-RoutingSetup Install $testRoot; throw 'Missing service failure' } catch {
        if ($_.Exception.Message -ne 'service failed') { throw }
    }
    Assert-Setup ([IO.File]::ReadAllText($dll) -eq 'old' -and [IO.File]::ReadAllText($legacyFile) -eq $oldXml) 'Rollback failed'
    Assert-Setup ($testState.Transport -and !$testState.Service -and !$testState.Event -and !(Test-Path -LiteralPath $config)) 'Incomplete rollback'

    $testState.Fail = ''
    Invoke-RoutingSetup Install $testRoot
    Assert-Setup ([IO.File]::ReadAllText($dll) -eq 'new' -and $testState.Service.State -eq 'Running') 'Upgrade failed'
    Assert-Setup ($testState.Agent.Priority -eq 7 -and !$testState.Agent.Enabled) 'Lost agent settings'
    Assert-Setup (!([xml][IO.File]::ReadAllText($config)).configuration.logging.logPath) 'Unmanaged log path'
    $files = @(Get-ChildItem -LiteralPath $testData -Filter 'legacy-*.xml')
    Assert-Setup ($files.Count -gt 0 -and [IO.File]::ReadAllText($files[0].FullName) -eq $oldXml) 'Legacy backup missing'
    $saved = [IO.File]::ReadAllText($config)
    $savedRoles = [IO.File]::ReadAllText($testRoles)
    Invoke-RoutingSetup Repair $testRoot
    Invoke-RoutingSetup Uninstall $testRoot
    Assert-Setup ($testState.Transport -and !$testState.Agent -and !$testState.Service -and !$testState.Event) 'Removal failed'
    Assert-Setup (!(Test-Path -LiteralPath $appPath) -and [IO.File]::ReadAllText($config) -eq $saved -and
        [IO.File]::ReadAllText($testRoles) -eq $savedRoles) 'Removal modified the saved data'
    Invoke-RoutingSetup Uninstall $testRoot
    Invoke-RoutingSetup Install $testRoot
    Assert-Setup ($testState.Agent.Enabled -and $testState.Agent.Priority -eq 1) 'New registration failed'
    Write-Output 'Deployment checks passed.'
} finally {
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
