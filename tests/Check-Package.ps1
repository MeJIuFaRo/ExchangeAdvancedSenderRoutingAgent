#Requires -Version 7.2
# Check the actual ZIP rather than the development output directories.
[CmdletBinding()]
param([string]$Archive = "$PSScriptRoot/../dist/AdvancedSenderRouting-win-x64.zip")
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('asr-test-' + [Guid]::NewGuid().ToString('N'))
$required = @('Setup.exe','install.ps1','uninstall.ps1','setup/Deployment.ps1','app/RoutingCore.dll',
    'app/RoutingManager.exe','app/RoutingCLI.exe','app/RoutingService.exe','app/web/app.js','app/web/index.html',
    'app/web/style.css','src/RoutingEngine.cs','src/SenderRoutingAgent.cs','src/SenderRoutingAgentFactory.cs',
    'src/Configuration/ConfigurationXml.cs','src/Configuration/RoutingConfig.cs','docs/INSTALL.md',
    'docs/INSTALL.ru.md','LICENSE')
try {
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $Archive).Path, $root)
    $inventory = Get-ChildItem -LiteralPath $root -Recurse -File | ForEach-Object {
        [IO.Path]::GetRelativePath($root, $_.FullName).Replace('\','/')
    }
    if (Compare-Object ($required + 'SHA256SUMS') $inventory -CaseSensitive) { throw 'Unexpected release contents.' }
    $checksums = Get-Content -LiteralPath "$root/SHA256SUMS"
    if ($checksums.Count -ne $required.Count) { throw 'Incomplete release manifest.' }
    foreach ($item in $required) {
        $path = Join-Path $root $item
        $expected = "$((Get-FileHash -LiteralPath $path).Hash)  $item"
        if ($checksums -cnotcontains $expected) { throw "Hash mismatch: $item" }
        if ($item -match '\.(exe|dll)$') {
            $bytes = [IO.File]::ReadAllBytes($path)
            $pe = [BitConverter]::ToInt32($bytes, 60)
            if ([BitConverter]::ToUInt32($bytes,$pe) -ne 0x4550 -or
                [BitConverter]::ToUInt16($bytes,$pe+4) -ne 0x8664) { throw "Not x64: $item" }
            if ($item.EndsWith('.exe')) {
                $name = [Reflection.AssemblyName]::GetAssemblyName($path).Name
                if ($name -ne [IO.Path]::GetFileNameWithoutExtension($path)) { throw "Wrong assembly: $item" }
            }
        } elseif ($item.EndsWith('.ps1')) {
            $tokens = $errors = $null
            $null = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
            if ($errors.Count) { throw "$item $errors" }
        }
    }
    if ($IsWindows) {
        # The Framework process exercises the application's packaged C ABI, without Exchange or AD.
        & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File "$PSScriptRoot/WindowsSmoke.ps1" -Package $root
        if ($LASTEXITCODE -ne 0) { throw 'Windows smoke test failed.' }
    }
    Write-Output 'Release inventory, SHA256, x64 headers, assembly identities and scripts passed.'
} finally {
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root,$true) }
}
