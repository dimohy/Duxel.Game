#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Output,
    [switch] $NativeAot,
    [switch] $WebAssembly,
    [switch] $Graphics,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
$out = [IO.Path]::GetFullPath($Output)
if ((Test-Path -LiteralPath $out) -and (Get-ChildItem -LiteralPath $out -Force)) {
    throw 'Use an empty directory for the Studio test.'
}
$feed = (New-Item -ItemType Directory -Force -Path (Join-Path $out packages)).FullName
$tools = Join-Path $out tools
$version = ([xml](Get-Content (Join-Path $root Directory.Build.props) -Raw)).Project.PropertyGroup.DuxelVersion
$cache = $env:NUGET_PACKAGES
$addTools = $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH

# Hidden or redirected test processes can pass even when Explorer would open a console.
function Assert-DesktopExecutable([string] $Path) {
    if (!$IsWindows) { return }
    $reader = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.PEHeaders.PEHeader.Subsystem -ne [System.Reflection.PortableExecutable.Subsystem]::WindowsGui) {
            throw "Expected a Windows GUI executable: $Path"
        }
    }
    finally { $reader.Dispose() }
}

Push-Location -LiteralPath $root
try {
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    if (!$NoBuild) { dotnet build Duxel.Game.slnx -c Release -m:4 -warnaserror }
    Assert-DesktopExecutable (Join-Path $root 'tools/Duxel.GameStudio/bin/Release/net11.0/Duxel.GameStudio.exe')
    dotnet pack Duxel.Game.slnx -c Release --no-build "-p:PackageOutputPath=$feed" -warnaserror
    $expected = 'Duxel.Game', 'Duxel.Game.Content', 'Duxel.Scenes', 'Duxel.GameStudio', 'Duxel.Game.Server', 'Duxel.GameHost'
    foreach ($id in $expected) {
        $nupkg = Join-Path $feed "$id.$version.nupkg"
        $zip = [IO.Compression.ZipFile]::OpenRead($nupkg)
        try {
            $files = $zip.Entries.FullName
            foreach ($file in 'LICENSE', 'NOTICE', 'README.md', "$id.nuspec") {
                if ($files -cnotcontains $file) { throw "Missing $file in $id." }
            }
            if ($id -eq 'Duxel.GameHost') {
                foreach ($name in 'Duxel.Game.Server.dll','Duxel.GameHost.dll','DotnetToolSettings.xml') {
                    if (!($files -clike "tools/net11.0/*/$name")) { throw "Missing $name in server tool." }
                }
            }
            elseif ($id -eq 'Duxel.GameStudio') {
                foreach ($name in 'ModelContextProtocol.Core.dll','Duxel.Game.dll','Duxel.GameStudio.dll',
                    'Duxel.Game.LICENSE.txt','Duxel.Game.NOTICE.txt','ThirdParty/ModelContextProtocol.Core-LICENSE.txt',
                    'ThirdParty/Microsoft.Extensions.AI.Abstractions-LICENSE.txt','ThirdParty/System.IO.Hashing-NOTICES.txt') {
                    if (!($files -clike "tools/net11.0/*/$name")) { throw "Missing $name in Studio tool." }
                }
            }
            else {
                $frameworks = if ($id -eq 'Duxel.Game.Server') { 'net11.0' } else { 'net8.0','net9.0','net10.0','net11.0' }
                foreach ($tfm in $frameworks) {
                    if ($files -cnotcontains "lib/$tfm/$id.dll") { throw "Missing $tfm in $id." }
                }
            }
        }
        finally { $zip.Dispose() }
    }

    # Only install from the just-built feed, without modifying the user's package cache or PATH.
    $env:NUGET_PACKAGES = Join-Path $out install-cache
    dotnet tool install Duxel.GameStudio --version $version --source $feed --tool-path $tools
    $env:NUGET_PACKAGES = $cache
    $studio = Join-Path $tools $(if ($IsWindows) { 'duxel-studio.exe' } else { 'duxel-studio' })
    # A GUI tool shim returns immediately in PowerShell, losing the result of a command.
    $config = (& $studio --mcp-config --workspace $out) | ConvertFrom-Json
    if ($config.mcpServers.duxel.command -ne 'dotnet') { throw 'The Studio CLI must wait for its result.' }
    $client = 'tests/Duxel.GameStudio.Mcp.Tests/bin/Release/net11.0/Duxel.GameStudio.Mcp.Tests.dll'
    $options = @()
    if ($NativeAot) { $options += '--native' }
    if ($Graphics) { $options += '--graphics' }
    if ($WebAssembly) { $options += '--web' }
    dotnet $client $studio $out @options
    $project = Join-Path $out 'Studio workspace/Tidekeep'
    $managed = (& $studio --project $project --test) | ConvertFrom-Json
    Assert-DesktopExecutable $managed.build.executable
    if (!$managed.report.dynamicCode -or !$managed.build.cached -or !$managed.report.result.passed -or
        $managed.report.result.observations.Count -ne 11) { throw 'Installed CLI did not replay the saved MCP test.' }
    foreach ($dll in 'Duxel.Game.Content','Duxel.GameStudio','ModelContextProtocol.Core','YamlDotNet','SharpGLTF.Core') {
        if (Test-Path -LiteralPath (Join-Path $managed.build.directoryPath "$dll.dll")) { throw "Editor dependency in player: $dll" }
    }
    if ($NativeAot) {
        $native = (& $studio --project $project --test --native) | ConvertFrom-Json
        Assert-DesktopExecutable $native.build.executable
        if ($native.report.dynamicCode -or !$native.build.cached -or $native.report.revision -cne $managed.report.revision -or
            ($native.report.result | ConvertTo-Json -Depth 12 -Compress) -cne ($managed.report.result | ConvertTo-Json -Depth 12 -Compress)) {
            throw 'Managed and NativeAOT CLI replays differ.'
        }
    }
    if ($Graphics) {
        & $studio --project (Join-Path $out 'Studio workspace/Tidekeep') --verify (Join-Path $out editor)
        foreach ($file in 'Project.png', 'Code.png') {
            if ((Get-Item -LiteralPath (Join-Path $out "editor/$file")).Length -lt 4096) {
                throw "Missing Studio framebuffer $file."
            }
        }
    }
    $result = Get-Content -LiteralPath (Join-Path $out results.json) -Raw | ConvertFrom-Json
    if ($result.version -ne $version -or !$result.checks.Count -or $result.native -ne $NativeAot.IsPresent -or
        $result.graphics -ne $Graphics.IsPresent -or $result.web -ne $WebAssembly.IsPresent) { throw 'Studio version or test scope mismatch.' }
    "PASS Studio $version, $($result.checks.Count) protocol checks, NativeAOT=$NativeAot, graphics=$Graphics, web=$WebAssembly"
}
finally {
    $env:NUGET_PACKAGES = $cache
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = $addTools
    Pop-Location
}
