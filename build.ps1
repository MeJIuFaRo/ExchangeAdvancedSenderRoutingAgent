#Requires -Version 7.2
<#
.SYNOPSIS
  Build the offline Windows x64 distribution on a development machine.
.DESCRIPTION
  The managed transport adapter is compiled by Setup on the destination
  Exchange server. Supplying -ExchangeDllPath also compiles a local test copy,
  never added to the package. Requires .NET SDK, Rust and a Windows linker.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [string]$ExchangeDllPath,
    [ValidateSet('x86_64-pc-windows-gnu','x86_64-pc-windows-msvc')]
    [string]$Target = $(if ($IsWindows) { 'x86_64-pc-windows-msvc' } else { 'x86_64-pc-windows-gnu' }),
    [switch]$Clean
)
$ErrorActionPreference = 'Stop'
function Invoke-BuildTool([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)." }
}
if ($ExchangeDllPath) { $ExchangeDllPath = (Resolve-Path -LiteralPath $ExchangeDllPath).Path }
Push-Location $PSScriptRoot
try {
    $cargo = 'rust/routing-core/Cargo.toml'
    $project = 'packaging/Windows.csproj'
    if ($Clean) {
        Invoke-BuildTool cargo @('clean','--manifest-path',$cargo)
        Invoke-BuildTool dotnet @('clean',$project,'-c',$Configuration)
    }
    $nativeArgs = @('build','--locked','--manifest-path',$cargo,'--target',$Target)
    if ($Configuration -eq 'Release') { $nativeArgs += '--release' }
    Invoke-BuildTool cargo $nativeArgs
    $cargoTarget = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { 'rust/routing-core/target' }
    $dll = Join-Path $cargoTarget "$Target/$($Configuration.ToLowerInvariant())/routing_core.dll"
    if (!(Test-Path -LiteralPath $dll)) { throw "Missing $dll" }
    $out = Join-Path $PSScriptRoot 'dist'
    # Package an explicit file list in a fresh directory, never a previous build or a server DLL.
    $package = Join-Path $out ("stage-" + [Guid]::NewGuid().ToString('N'))
    foreach ($sub in 'app/web','src/Configuration','setup','docs') {
        [void][IO.Directory]::CreateDirectory((Join-Path $package $sub))
    }
    Copy-Item -LiteralPath $dll -Destination "$package/app/RoutingCore.dll"
    foreach ($component in 'Setup','RoutingManager','RoutingCLI','RoutingService') {
        $compiled = Join-Path $PSScriptRoot "packaging/bin/$Configuration/$component"
        Invoke-BuildTool dotnet @('build',$project,"-p:Component=$component",'-c',$Configuration,'-o',$compiled)
        $folder = if ($component -eq 'Setup') { $package } else { "$package/app" }
        Copy-Item -LiteralPath "$compiled/$component.exe" -Destination $folder
    }
    foreach ($file in 'LICENSE','install.ps1','uninstall.ps1','setup/Deployment.ps1',
            'src/RoutingEngine.cs','src/SenderRoutingAgentFactory.cs','src/SenderRoutingAgent.cs',
            'src/Configuration/RoutingConfig.cs','docs/INSTALL.md','docs/INSTALL.ru.md') {
        Copy-Item -LiteralPath $file -Destination "$package/$file"
    }
    Copy-Item management/Store/ConfigurationXml.cs -Destination "$package/src/Configuration"
    foreach ($file in 'app.js','style.css','index.html') {
        Copy-Item -LiteralPath "web/$file" -Destination "$package/app/web"
    }
    if ($ExchangeDllPath) {
        foreach ($part in 'Common','Transport') {
            if (!(Test-Path -LiteralPath (Join-Path $ExchangeDllPath "Microsoft.Exchange.Data.$part.dll"))) {
                throw "Missing $part DLL in $ExchangeDllPath"
            }
        }
        Invoke-BuildTool dotnet @('msbuild','src/AdvancedSenderRouting.csproj','-t:Rebuild','-p:LangVersion=5',
            "-p:Configuration=$Configuration","-p:ExchangeDllPath=$ExchangeDllPath")
    }
    $files = Get-ChildItem -LiteralPath $package -File -Recurse | Sort-Object FullName
    $files | ForEach-Object {
        $name = [IO.Path]::GetRelativePath($package,$_.FullName).Replace('\','/')
        "$((Get-FileHash -LiteralPath $_.FullName).Hash)  $name"
    } | Set-Content -LiteralPath "$package/SHA256SUMS" -Encoding ascii
    $archive = Join-Path $out 'AdvancedSenderRouting-win-x64.zip'
    $temp = "$package.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($package,$temp)
    [IO.File]::Move($temp,$archive,$true)
    [IO.Directory]::Delete($package,$true)
    Get-FileHash -LiteralPath $archive | Format-List
} finally {
    Pop-Location
}
