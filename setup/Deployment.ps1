# Windows PowerShell 5.1. Invoked in a disposable process for the preflight probe,
# then dot-sourced by the two public entry points for the actual deployment.
param([string]$ProbeDirectory, [string]$ExchangeReferences)

if ($MyInvocation.InvocationName -ne '.') {
    $ErrorActionPreference = 'Stop'
    if (!$ProbeDirectory -or !$ExchangeReferences) { throw 'Use Setup.exe.' }
    foreach ($dll in 'Microsoft.Exchange.Data.Common.dll', 'Microsoft.Exchange.Data.Transport.dll') {
        [void][Reflection.Assembly]::LoadFrom((Join-Path $ExchangeReferences $dll))
    }
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $ProbeDirectory 'AdvancedSenderRouting.dll'))
    $factory = $assembly.GetType('AdvancedSenderRouting.AdvancedSenderRoutingAgentFactory', $true)
    if ($factory.BaseType.FullName -ne 'Microsoft.Exchange.Data.Transport.Routing.RoutingAgentFactory') {
        throw 'Invalid Exchange transport agent factory.'
    }
    $xml = [IO.File]::ReadAllText((Join-Path $ProbeDirectory 'probe.xml'))
    $json = [AdvancedSenderRouting.RoutingEngine]::Simulate(
        $xml, 'setup@example.invalid', 'setup@example.invalid', '', [string[]]@('recipient@example.invalid'))
    $decision = ConvertFrom-Json -InputObject $json
    if ($null -eq $decision.Routes -or @($decision.Routes).Count -ne 1) { throw 'RoutingCore self-test failed.' }
    exit 0
}

$agentName = 'Advanced Sender Based Routing Agent'
$factoryName = 'AdvancedSenderRouting.AdvancedSenderRoutingAgentFactory'
$serviceName = 'RoutingService'
$serviceAccount = 'NT SERVICE\RoutingService'
$transportName = 'MSExchangeTransport'
$utf8 = [Text.UTF8Encoding]::new($false)

function Get-SetupText([string]$English, [string]$Russian) {
    if ($Language -eq 'ru') { return $Russian }
    return $English
}

function Assert-PlainPath([string]$Path) {
    if (Test-Path -LiteralPath $Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Unexpected reparse point: $Path"
        }
    }
}

function Get-ServiceSid([string]$Name) {
    if ($Name.StartsWith('S-1-')) { return [Security.Principal.SecurityIdentifier]::new($Name) }
    if ($Name -in 'LocalSystem', 'NT AUTHORITY\SYSTEM') { return $systemSid }
    if ($Name -in 'NT AUTHORITY\NetworkService', 'NT AUTHORITY\NETWORK SERVICE') {
        return [Security.Principal.SecurityIdentifier]::new('S-1-5-20')
    }
    return [Security.Principal.NTAccount]::new($Name).Translate([Security.Principal.SecurityIdentifier])
}

function Add-FolderRule($Acl, $Sid, $Rights, [string]$Inherit = 'ContainerInherit, ObjectInherit') {
    $Acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $Sid, $Rights, $Inherit, 'None', 'Allow'))
}

function New-PrivateAcl {
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $acl.SetOwner($adminsSid)
    Add-FolderRule $acl $adminsSid 'FullControl'
    Add-FolderRule $acl $systemSid 'FullControl'
    return $acl
}

function Set-ProtectedDirectory([string]$Path, $Acl) {
    Assert-PlainPath $Path
    if (Test-Path -LiteralPath $Path -PathType Container) {
        Set-Acl -LiteralPath $Path -AclObject $Acl
    } else {
        [void][IO.Directory]::CreateDirectory($Path, $Acl)
    }
}

function Get-FirstAdmin {
    # Never bootstrap a local account, SYSTEM, or the machine account.
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $parts = $identity.Name.Split('\')
    if ($parts.Length -ne 2 -or $parts[0] -eq $env:COMPUTERNAME -or
        !$identity.User.IsAccountSid() -or $parts[1].EndsWith('$')) {
        throw (Get-SetupText 'Sign in as a domain user.' 'Войдите под доменной учётной записью.')
    }
    Add-Type -AssemblyName System.DirectoryServices.AccountManagement
    $context = [DirectoryServices.AccountManagement.PrincipalContext]::new('Domain', $parts[0])
    try {
        $user = [DirectoryServices.AccountManagement.UserPrincipal]::FindByIdentity(
            $context, 'Sid', $identity.User.Value)
        if (!$user -or !$user.Enabled -or $user.Sid.Value -ne $identity.User.Value) {
            throw (Get-SetupText 'Active Directory user verification failed.' 'Не удалось проверить пользователя в Active Directory.')
        }
        return $identity.User.Value
    } finally {
        if ($user) { $user.Dispose() }
        $context.Dispose()
    }
}

function Get-LocalExchange {
    if ($PSVersionTable.PSEdition -ne 'Desktop' -or ![Environment]::Is64BitProcess) {
        throw (Get-SetupText 'Use x64 Windows PowerShell 5.1.' 'Запустите 64-разрядный Windows PowerShell 5.1.')
    }
    $os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $dotnet = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full'
    if ([int]$os.CurrentBuildNumber -lt 14393 -or [int]$dotnet.Release -lt 528040) {
        throw (Get-SetupText 'Windows Server 2016+ and .NET Framework 4.8+ are required.' 'Нужны Windows Server 2016 или новее и .NET Framework 4.8 или новее.')
    }
    $root = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\ExchangeServer\v15\Setup' -Name MsiInstallPath).MsiInstallPath
    if (!$root -or $root -notmatch '^[A-Za-z]:\\') { throw 'Local Exchange V15 installation not found.' }
    $version = (Get-Item -LiteralPath (Join-Path $root 'Bin\ExSetup.exe')).VersionInfo
    if ($version.FileMajorPart -ne 15 -or $version.FileMinorPart -notin 1,2) {
        throw "Unsupported Exchange version $($version.FileVersion)"
    }
    # The transport cmdlets act on their execution host. Prefer local cmdlets
    # even when an existing EMS session has imported remote proxy functions.
    $snapin = 'Microsoft.Exchange.Management.PowerShell.SnapIn'
    if (!(Get-PSSnapin -Name $snapin -ErrorAction SilentlyContinue)) { Add-PSSnapin -Name $snapin }
    $server = Microsoft.Exchange.Management.PowerShell.SnapIn\Get-ExchangeServer -Identity $env:COMPUTERNAME
    if ($server.Name -ne $env:COMPUTERNAME -or !$server.IsMailboxServer) {
        throw (Get-SetupText 'A local Exchange Mailbox server is required.' 'Нужен локальный сервер Exchange с ролью Mailbox.')
    }
    $transport = Get-CimInstance Win32_Service -Filter "Name='$transportName'"
    if (!$transport -or $transport.State -notin 'Stopped','Running') { throw "$transportName is unavailable." }
    Write-Host "Exchange $($version.FileVersion)  $root"
    return @{ Root = $root; Transport = $transport; Minor = $version.FileMinorPart }
}

function Find-ExchangeReferences($Exchange) {
    foreach ($subdir in 'Public','Bin') {
        $path = Join-Path $Exchange.Root $subdir
        $files = @('Microsoft.Exchange.Data.Common.dll', 'Microsoft.Exchange.Data.Transport.dll')
        if (@($files | Where-Object { !(Test-Path -LiteralPath (Join-Path $path $_) -PathType Leaf) }).Count) { continue }
        foreach ($file in $files) {
            $dll = Join-Path $path $file
            Assert-PlainPath $dll
            $info = [Reflection.AssemblyName]::GetAssemblyName($dll)
            if ($info.Name -ne [IO.Path]::GetFileNameWithoutExtension($dll) -or
                $info.FullName -notlike '*, PublicKeyToken=31bf3856ad364e35' -or
                $info.Version.Major -ne 15 -or $info.Version.Minor -ne $Exchange.Minor) {
                throw "Incompatible Exchange reference: $dll"
            }
            Write-Host "$dll  $((Get-Item -LiteralPath $dll).VersionInfo.FileVersion)"
        }
        return $path
    }
    throw (Get-SetupText 'Local Exchange Data.Common and Data.Transport DLLs are required.' 'Не найдены локальные DLL Exchange Data.Common и Data.Transport.')
}

function New-StagedApplication([string]$Directory, [string]$Package, [string]$References) {
    $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $app = Join-Path $Package 'app'
    $src = Join-Path $Package 'src'
    foreach ($file in 'RoutingCore.dll','RoutingService.exe','RoutingManager.exe','RoutingCLI.exe') {
        $source = Join-Path $app $file
        Assert-PlainPath $source
        Copy-Item -LiteralPath $source -Destination $Directory
    }
    $web = Join-Path $app 'web'
    Assert-PlainPath $web
    $assets = [IO.Directory]::CreateDirectory((Join-Path $Directory 'web'))
    foreach ($asset in 'index.html', 'style.css', 'app.js') {
        $path = Join-Path $web $asset
        Assert-PlainPath $path
        Copy-Item -LiteralPath $path -Destination $assets.FullName
    }
    $options = @('/nologo','/noconfig','/target:library','/platform:x64','/optimize+',
        "/out:$(Join-Path $Directory 'AdvancedSenderRouting.dll')",
        '/reference:System.dll','/reference:System.Core.dll','/reference:System.Xml.dll',
        '/reference:System.Xml.Linq.dll','/reference:System.Web.Extensions.dll','/reference:System.Runtime.Serialization.dll',
        "/reference:$(Join-Path $References 'Microsoft.Exchange.Data.Common.dll')",
        "/reference:$(Join-Path $References 'Microsoft.Exchange.Data.Transport.dll')")
    foreach ($source in 'SenderRoutingAgent.cs','SenderRoutingAgentFactory.cs','Configuration\RoutingConfig.cs','RoutingEngine.cs') {
        $options += Join-Path $src $source
    }
    $schema = Join-Path $src 'Configuration\ConfigurationXml.cs'
    if (!(Test-Path -LiteralPath $schema)) { $schema = Join-Path $Package 'management\Store\ConfigurationXml.cs' }
    $options += $schema
    & $compiler @options | Out-Host
    if ($LASTEXITCODE -ne 0) { throw (Get-SetupText 'Local adapter compilation failed.' 'Ошибка локальной компиляции адаптера.') }
}

function Get-MigrationXml([string]$Source) {
    if (!$Source) {
        return @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <settings>
    <enableSendAsAlias>false</enableSendAsAlias>
    <enableSenderBasedRouting>true</enableSenderBasedRouting>
    <bypassLocalRecipients>true</bypassLocalRecipients>
    <routeByHeaderFrom>false</routeByHeaderFrom>
    <validateProxyAddresses>true</validateProxyAddresses>
    <blockIfNoAlias>false</blockIfNoAlias>
  </settings>
  <logging>
    <enableFileLogging>false</enableFileLogging>
    <logLevel>Info</logLevel>
    <logPath />
    <maxLogFileSizeMB>10</maxLogFileSizeMB>
    <maxLogFiles>5</maxLogFiles>
  </logging>
  <localDomains />
  <routingRules />
</configuration>
'@
    }
    $document = [Xml.XmlDocument]::new()
    $document.XmlResolver = $null
    $document.PreserveWhitespace = $true
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = 'Prohibit'
    $settings.MaxCharactersInDocument = 512 * 1024
    $reader = [Xml.XmlReader]::Create($Source, $settings)
    try { $document.Load($reader) } finally { $reader.Dispose() }
    if ($document.DocumentElement.Name -ne 'configuration') { throw 'Invalid routing-config.xml root.' }
    $logPath = $document.SelectSingleNode('/configuration/logging/logPath')
    if ($logPath -and $logPath.InnerText.Length) {
        Write-Warning (Get-SetupText 'The original XML will be archived. Custom logPath will be replaced by the managed Logs directory.' 'Исходный XML будет сохранён. Новые журналы будут записываться в папку Logs.')
        $logPath.InnerText = ''
    }
    if ($document.FirstChild -is [Xml.XmlDeclaration]) { $document.FirstChild.Encoding = 'utf-8' }
    return $document.OuterXml
}

function Wait-ServiceState([string]$Name, [string]$Status) {
    $svc = Get-Service -Name $Name
    $svc.WaitForStatus($Status, [TimeSpan]::FromSeconds(90))
    $svc.Refresh()
    if ($svc.Status -ne $Status) { throw "$Name failed to enter $Status" }
}

function Set-ServiceState([string]$Name, [bool]$Running) {
    $service = Get-Service -Name $Name
    if ($Running) {
        if ($service.Status -ne 'Running') { Start-Service -Name $Name }
        Wait-ServiceState $Name 'Running'
    } else {
        if ($service.Status -ne 'Stopped') { Stop-Service -Name $Name }
        Wait-ServiceState $Name 'Stopped'
    }
}

function New-ManagementService([string]$Exe) {
    $result = Invoke-CimMethod -ClassName Win32_Service -MethodName Create -Arguments @{
        Name = $serviceName; DisplayName = 'Advanced Sender Routing'; PathName = ('"' + $Exe + '"')
        ServiceType = [uint32]16; ErrorControl = [uint32]1; StartMode = 'Automatic'; StartName = $serviceAccount
    }
    if ($result.ReturnValue -ne 0) { throw "Cannot create $serviceName (Win32_Service $($result.ReturnValue))" }
}

function Remove-ManagementService {
    $svc = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
    if ($svc) {
        $result = Invoke-CimMethod -InputObject $svc -MethodName Delete
        if ($result.ReturnValue -ne 0) { throw "Cannot delete $serviceName (Win32_Service $($result.ReturnValue))" }
    }
}

function Get-RoutingAgent {
    Microsoft.Exchange.Management.PowerShell.SnapIn\Get-TransportAgent -TransportService Hub |
        Where-Object { $_.Identity.ToString() -eq $agentName }
}

function Remove-RoutingAgent {
    $agent = Get-RoutingAgent
    if ($agent) {
        if ($agent.Enabled) {
            Microsoft.Exchange.Management.PowerShell.SnapIn\Disable-TransportAgent -TransportService Hub -Identity $agentName -Confirm:$false
        }
        Microsoft.Exchange.Management.PowerShell.SnapIn\Uninstall-TransportAgent -TransportService Hub -Identity $agentName -Confirm:$false
    }
}

function Register-RoutingAgent([string]$Dll, [int]$Priority, [bool]$Enabled) {
    Microsoft.Exchange.Management.PowerShell.SnapIn\Install-TransportAgent -TransportService Hub -Name $agentName -TransportAgentFactory $factoryName -AssemblyPath $Dll
    Microsoft.Exchange.Management.PowerShell.SnapIn\Set-TransportAgent -TransportService Hub -Identity $agentName -Priority $Priority
    if ($Enabled) {
        Microsoft.Exchange.Management.PowerShell.SnapIn\Enable-TransportAgent -TransportService Hub -Identity $agentName
    }
}

function Set-ManagedFileAcl([string]$Path, $ManagementSid, $ReaderSid) {
    $acl = [Security.AccessControl.FileSecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $acl.SetOwner($adminsSid)
    foreach ($sid in $systemSid, $adminsSid) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid, 'FullControl', 'Allow'))
    }
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($ManagementSid, 'Modify', 'Allow'))
    if ($ReaderSid) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($ReaderSid, 'Read', 'Allow'))
    }
    Set-Acl -LiteralPath $Path -AclObject $acl
}

function Initialize-RoutingData($TransportSid, [string]$Xml, [string]$FirstAdmin) {
    $managementSid = Get-ServiceSid $serviceAccount
    $dataAcl = New-PrivateAcl
    Add-FolderRule $dataAcl $managementSid 'Modify'
    Add-FolderRule $dataAcl $TransportSid 'ReadAndExecute' 'None'
    Set-ProtectedDirectory $data $dataAcl
    $logsAcl = New-PrivateAcl
    Add-FolderRule $logsAcl $managementSid 'Modify'
    Add-FolderRule $logsAcl $TransportSid 'Modify'
    Set-ProtectedDirectory $logs $logsAcl
    if (!(Test-Path -LiteralPath $active)) {
        if (Test-Path -LiteralPath $legacy) {
            [IO.File]::WriteAllBytes((Join-Path $data "legacy-$id.xml"), [IO.File]::ReadAllBytes($legacy))
        }
        [IO.File]::WriteAllText($active, $Xml, $utf8)
    }
    # The management service publishes with File.Replace (preserving the
    # destination ACL). Grant Transport read access only to the active XML.
    Set-ManagedFileAcl $active $managementSid $TransportSid
    if ($FirstAdmin) {
        $map = @{}
        $map[$FirstAdmin] = 'Administrator'
        [IO.File]::WriteAllText($roles, (ConvertTo-Json -InputObject $map -Compress), $utf8)
        Write-Host "$(Get-SetupText 'First administrator' 'Первый администратор') $([Security.Principal.WindowsIdentity]::GetCurrent().Name)"
    }
    Set-ManagedFileAcl $roles $managementSid $null
}

function Remove-OldApplication([string]$Directory) {
    # Never recursively delete an entire legacy installation. Preserve any
    # operator files and custom logs for review outside the active directory.
    foreach ($file in 'AdvancedSenderRouting.dll','AdvancedSenderRouting.pdb','RoutingCore.dll',
        'RoutingService.exe','RoutingManager.exe','RoutingCLI.exe','web\index.html','web\app.js','web\style.css') {
        $path = Join-Path $Directory $file
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
    }
    $web = Join-Path $Directory 'web'
    if ((Test-Path -LiteralPath $web -PathType Container) -and !(Get-ChildItem -LiteralPath $web -Force)) {
        [IO.Directory]::Delete($web)
    }
    $oldXml = Join-Path $Directory 'routing-config.xml'
    if ((Test-Path -LiteralPath $oldXml) -and (Test-Path -LiteralPath (Join-Path $data "legacy-$id.xml"))) {
        Remove-Item -LiteralPath $oldXml
    }
    if (Get-ChildItem -LiteralPath $Directory -Force) {
        Write-Warning "$(Get-SetupText 'Additional files retained in' 'Дополнительные файлы оставлены в') $Directory"
    } else {
        [IO.Directory]::Delete($Directory)
    }
}

function Get-RoutingDataDirectory {
    $data = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'AdvancedSenderRouting'
    Assert-PlainPath $data
    if (Test-Path -LiteralPath $data) {
        $owner = (Get-Acl -LiteralPath $data).GetOwner([Security.Principal.SecurityIdentifier])
        if ($owner.Value -notin $adminsSid.Value,$systemSid.Value,[Security.Principal.WindowsIdentity]::GetCurrent().User.Value) {
            throw "Unexpected data directory owner: $owner"
        }
    }
    return $data
}

function Test-StagedAdapter($stage, $xml, $references) {
    $probe = Join-Path $stage 'probe.xml'
    [IO.File]::WriteAllText($probe, $xml, $utf8)
    # Use a fresh process to avoid binding to the loaded EMS assemblies
    # or locking the staged binaries during deployment and rollback.
    & "$PSHOME\powershell.exe" -NoLogo -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'Deployment.ps1') -ProbeDirectory $stage -ExchangeReferences $references
    if ($LASTEXITCODE -ne 0) { throw (Get-SetupText 'Adapter self-test failed.' 'Самопроверка адаптера не пройдена.') }
    Remove-Item -LiteralPath $probe
}

function Test-RoutingEventSource {
    $oldEvent = [Diagnostics.EventLog]::SourceExists($serviceName)
    if ($oldEvent -and [Diagnostics.EventLog]::LogNameFromSourceName($serviceName, '.') -ne 'Application') {
        throw "Unexpected event source: $serviceName"
    }
    return $oldEvent
}

function Invoke-RoutingSetup([ValidateSet('Check','Install','Repair','Uninstall')][string]$Action, [string]$Package) {
    $mutex = [Threading.Mutex]::new($false, 'Global\AdvancedSenderRoutingSetup')
    $locked = $false
    $stage = $null
    try {
        try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
        if (!$locked) { throw (Get-SetupText 'Another setup is running.' 'Установка уже выполняется.') }
        $exchange = Get-LocalExchange
        $systemSid = Get-ServiceSid 'S-1-5-18'
        $adminsSid = Get-ServiceSid 'S-1-5-32-544'
        $target = Join-Path $exchange.Root 'TransportRoles\agents\AdvancedSenderRouting'
        $id = [Guid]::NewGuid().ToString('N')
        $stage = "$target.staging-$id"
        $backup = "$target.previous-$id"
        $data = Get-RoutingDataDirectory
        $active = Join-Path $data 'routing-config.xml'
        $roles = Join-Path $data 'roles.json'
        $logs = Join-Path $data 'Logs'
        $legacy = Join-Path $target 'routing-config.xml'
        $assembly = Join-Path $target 'AdvancedSenderRouting.dll'
        $exe = Join-Path $target 'RoutingService.exe'
        foreach ($path in $target,$data,$active,$roles,$logs,$legacy,$exe,(Join-Path $target 'web')) { Assert-PlainPath $path }
        $agent = Get-RoutingAgent
        $oldDll = $assembly
        if ($agent) {
            if ($agent.TransportAgentFactory -and $agent.TransportAgentFactory -ne $factoryName) {
                throw "Unexpected transport agent factory: $($agent.TransportAgentFactory)"
            }
            if ($agent.AssemblyPath) {
                $oldDll = [IO.Path]::GetFullPath($agent.AssemblyPath.ToString())
                if ([IO.Path]::GetDirectoryName($oldDll) -ne $target) { throw "Unexpected transport agent path: $oldDll" }
            }
        }
        $service = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
        if ($service -and ($service.PathName.Trim('"') -ne $exe -or $service.StartName -ne $serviceAccount -or
                $service.State -notin 'Running','Stopped')) {
            throw "Unexpected service path, account or state for $serviceName"
        }
        $existingApp = Test-Path -LiteralPath $target -PathType Container
        $uninstall = $Action -eq 'Uninstall'
        if (!$agent -and !$service -and !$existingApp) {
            if ($uninstall) { Write-Host (Get-SetupText 'Already removed.' 'Уже удалено.'); return }
            if ($Action -eq 'Repair') { throw (Get-SetupText 'No installation found.' 'Установка не найдена.') }
        }
        $existingData = Test-Path -LiteralPath $data -PathType Container
        $existingXml = Test-Path -LiteralPath $active -PathType Leaf
        $existingRoles = Test-Path -LiteralPath $roles -PathType Leaf
        $source = if ($existingXml) { $active } elseif (Test-Path -LiteralPath $legacy -PathType Leaf) { $legacy }
        if ($source) { $sourceHash = (Get-FileHash -LiteralPath $source).Hash }
        $firstAdmin = $null
        if (!$uninstall) {
            if (!$existingRoles) { $firstAdmin = Get-FirstAdmin }
            else {
                $saved = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($roles))
                if (!($saved.PSObject.Properties | Where-Object { $_.Name -like 'S-1-*' -and $_.Value -ceq 'Administrator' })) {
                    throw (Get-SetupText 'No administrator in roles.json.' 'В roles.json нет администратора.')
                }
            }
            $references = Find-ExchangeReferences $exchange
            Write-Host (Get-SetupText 'Building and checking the local adapter…' 'Сборка и проверка локального адаптера…')
            Set-ProtectedDirectory $stage (New-PrivateAcl)
            New-StagedApplication $stage $Package $references
            $xml = if ($existingXml) { [IO.File]::ReadAllText($active) } else { Get-MigrationXml $source }
            Test-StagedAdapter $stage $xml $references
            $appAcl = New-PrivateAcl
            Add-FolderRule $appAcl (Get-ServiceSid 'S-1-5-11') 'ReadAndExecute'
            Set-ProtectedDirectory $stage $appAcl
            if ($Action -eq 'Check') {
                Write-Host (Get-SetupText 'Checks passed. No services were restarted.' 'Проверка пройдена. Службы не перезапускались.')
                return
            }
        }
        $transportRunning = $exchange.Transport.State -eq 'Running'
        $manageTransport = !$uninstall -or $agent
        $serviceRunning = $service -and $service.State -eq 'Running'
        $oldEvent = Test-RoutingEventSource
        $previousAcls = @{}
        foreach ($path in $data, $logs, $active, $roles) {
            if (Test-Path -LiteralPath $path) { $previousAcls[$path] = Get-Acl -LiteralPath $path }
        }
        $moved = $deployed = $registered = $createdService = $createdSource = $transportTouched = $false
        $serviceTouched = $false
        try {
            if ($serviceRunning) { $serviceTouched = $true; Set-ServiceState $serviceName $false }
            if ($source -and $sourceHash -ne (Get-FileHash -LiteralPath $source).Hash) {
                throw (Get-SetupText 'Configuration changed. Run setup again.' 'Конфигурация изменилась. Повторите установку.')
            }
            if (!$uninstall) {
                if (!$service) { New-ManagementService $exe; $createdService = $true }
                if (!$oldEvent) { New-EventLog -LogName Application -Source $serviceName; $createdSource = $true }
                Initialize-RoutingData (Get-ServiceSid $exchange.Transport.StartName) $xml $firstAdmin
            } elseif ($source -eq $legacy) {
                if (!$existingData) { Set-ProtectedDirectory $data (New-PrivateAcl) }
                [IO.File]::WriteAllBytes((Join-Path $data "legacy-$id.xml"), [IO.File]::ReadAllBytes($legacy))
            }
            if ($manageTransport -and $transportRunning) {
                Write-Host (Get-SetupText 'Stopping Exchange Transport gracefully…' 'Штатная остановка транспорта Exchange…')
                $transportTouched = $true
                Set-ServiceState $transportName $false
            }
            if ($agent -and ($uninstall -or $oldDll -ne $assembly)) {
                $registered = $true
                Remove-RoutingAgent
            }
            if ($existingApp) { [IO.Directory]::Move($target, $backup); $moved = $true }
            if (!$uninstall) {
                [IO.Directory]::Move($stage, $target)
                $deployed = $true
                if (!$agent -or $oldDll -ne $assembly) {
                    $registered = $true
                    if ($agent) { Register-RoutingAgent $assembly $agent.Priority $agent.Enabled }
                    else { Register-RoutingAgent $assembly 1 $true }
                }
                $current = Get-RoutingAgent
                if (!$current -or ($agent -and ($current.Enabled -ne $agent.Enabled -or $current.Priority -ne $agent.Priority)) -or
                    (!$agent -and !$current.Enabled)) { throw 'Exchange agent registration check failed.' }
                if (!$service -or $serviceRunning) { $serviceTouched = $true; Set-ServiceState $serviceName $true }
            }
            if ($transportTouched) { Set-ServiceState $transportName $true }
            if ($uninstall -and $service) {
                $cleanup = Join-Path $backup 'RoutingService.exe'
                if (Test-Path -LiteralPath $cleanup) {
                    & $cleanup --web-off --uninstall
                    if ($LASTEXITCODE -ne 0) { throw 'HTTPS cleanup failed.' }
                } elseif (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\AdvancedSenderRouting' -Name WebBinding -ErrorAction SilentlyContinue) {
                    throw 'Run repair before removing the HTTPS binding.'
                }
                Remove-ManagementService
            }
        } catch {
            $failure = $_
            Write-Warning (Get-SetupText 'Deployment failed. Restoring the previous installation.' 'Ошибка. Восстанавливается предыдущая установка.')
            $rollback = @(
                { if ($serviceTouched -and $deployed) { Set-ServiceState $serviceName $false } },
                { if ($transportTouched -and ($deployed -or $registered)) { Set-ServiceState $transportName $false } },
                { if ($registered) { Remove-RoutingAgent } },
                { if ($deployed) { [IO.Directory]::Move($target, $stage) } },
                { if ($moved) { [IO.Directory]::Move($backup, $target) } },
                { if ($registered -and $agent) { Register-RoutingAgent $oldDll $agent.Priority $agent.Enabled } },
                { if ($createdService) { Remove-ManagementService } },
                { if ($createdSource) { Remove-EventLog -Source $serviceName } },
                { if (!$existingXml -and !$uninstall -and (Test-Path -LiteralPath $active)) { Remove-Item -LiteralPath $active } },
                { if (!$existingRoles -and !$uninstall -and (Test-Path -LiteralPath $roles)) { Remove-Item -LiteralPath $roles } },
                { foreach ($path in $data, $logs, $active, $roles) {
                    if ($previousAcls[$path]) { Set-Acl -LiteralPath $path -AclObject $previousAcls[$path] }
                } },
                { if ($transportTouched) { Set-ServiceState $transportName $true } },
                { if ($serviceTouched -and $serviceRunning) { Set-ServiceState $serviceName $true } }
            )
            foreach ($step in $rollback) {
                try { & $step } catch { Write-Warning "Rollback: $_" }
            }
            throw $failure
        }
        if ($uninstall -and $oldEvent -and $service) { Remove-EventLog -Source $serviceName -ErrorAction Continue }
        if ($moved) {
            try { Remove-OldApplication $backup } catch { Write-Warning "$backup  $_" }
        }
        if ($uninstall) { Write-Host "$(Get-SetupText 'Removed. Retained data in' 'Удалено. Данные сохранены в') $data" }
        else { Write-Host "$(Get-SetupText 'Installed in' 'Установлено в') $target" }
    } finally {
        if ($stage -and (Test-Path -LiteralPath $stage)) {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Continue
        }
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}
