# Exercise the compiled service against the same serialized collection shape used by
# PowerShell remoting. No PSSession is opened and no Exchange command is invoked.
param(
    [string]$ServicePath = "$PSScriptRoot/../../packaging/bin/Release/RoutingService/RoutingService.exe"
)
$ErrorActionPreference = 'Stop'
$file = (Resolve-Path -LiteralPath $ServicePath).ProviderPath
$assembly = [Reflection.Assembly]::LoadFile($file)
$type = $assembly.GetType('AdvancedSenderRouting.ConnectorSettings', $true)
$constructor = $type.GetConstructors([Reflection.BindingFlags]'NonPublic,Instance')[0]
$operations = $assembly.GetType('AdvancedSenderRouting.ExchangeOperations', $true)
$check = $operations.GetMethod('CheckExisting', [Reflection.BindingFlags]'NonPublic,Static')
$connector = [PSCustomObject]@{
    Name = 'SRA-Route-relay-example-test'
    AddressSpaces = [Collections.ArrayList]@('SMTP:other.example.test;5', 'SMTP:example.test;1')
}
$serialized = [Management.Automation.PSSerializer]::Serialize($connector)
$existing = [Management.Automation.PSSerializer]::Deserialize($serialized)

function Test-ConnectorConflict([string]$Relay, [string]$Address, [string]$Expected) {
    $settings = $constructor.Invoke(@($Relay,'25',$Address))
    try { $check.Invoke($null, @($existing, $settings)) }
    catch {
        $cause = $_.Exception.GetBaseException()
        if (!$Expected -or $cause.GetType().Name -ne 'OperationError' -or
            $cause.Message -notlike "*$Expected*") { throw }
        return
    }
    if ($Expected) { throw "Conflict not detected: $Expected" }
}

Test-ConnectorConflict 'relay2.example.test' 'route.local'
Test-ConnectorConflict 'relay.example.test' 'route.local' 'name'
Test-ConnectorConflict 'relay2.example.test' 'EXAMPLE.TEST' 'address space'
Write-Output 'Passed 3 connector preflight checks.'
