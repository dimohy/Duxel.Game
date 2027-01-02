#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Output,
    [switch] $NativeAot,
    [switch] $WebAssembly,
    [switch] $Graphics,
    [switch] $NoBuild,
    [switch] $PackagesOnly,
    [string] $ArtifactsPath
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
if ($PackagesOnly -and ($NativeAot -or $WebAssembly -or $Graphics)) {
    throw 'Package checks alone do not run NativeAOT, web or graphics tests.'
}
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ((Test-Path -LiteralPath $out) -and (Get-ChildItem -LiteralPath $out -Force)) {
    throw 'Use an empty directory for the Studio test.'
}
$feed = (New-Item -ItemType Directory -Force -Path (Join-Path $out packages)).FullName
$tools = Join-Path $out tools
$version = ([xml](Get-Content (Join-Path $root Directory.Build.props) -Raw)).Project.PropertyGroup.DuxelVersion
$layout = @()
if ($ArtifactsPath) {
    $ArtifactsPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsPath)
    $layout = @('--artifacts-path', $ArtifactsPath)
}
function Get-StudioBinary([string]$Project, [string]$Extension) {
    $name = Split-Path $Project -Leaf
    if ($ArtifactsPath) { return Join-Path $ArtifactsPath "bin/$name/release/$name.$Extension" }
    return Join-Path $root "$Project/bin/Release/net11.0/$name.$Extension"
}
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
    if (!$NoBuild) { dotnet build Duxel.Game.slnx -c Release -m:4 -warnaserror @layout }
    Assert-DesktopExecutable (Get-StudioBinary 'tools/Duxel.GameStudio' 'exe')
    dotnet pack Duxel.Game.slnx -c Release --no-build "-p:PackageOutputPath=$feed" -warnaserror @layout
    $expected = 'Duxel.Game', 'Duxel.Game.Content', 'Duxel.Scenes', 'Duxel.GameStudio', 'Duxel.Game.Server', 'Duxel.GameHost'
    foreach ($id in $expected) {
        $nupkg = Join-Path $feed "$id.$version.nupkg"
        $zip = [IO.Compression.ZipFile]::OpenRead($nupkg)
        try {
            $files = $zip.Entries.FullName
            $unexpected = $files -cmatch '^(lib|ref|tools)/(?!net11\.0/).+\.dll$'
            if ($unexpected) { throw "Unexpected framework in ${id}: $unexpected" }
            foreach ($file in 'LICENSE', 'NOTICE', 'README.md', "$id.nuspec") {
                if ($files -cnotcontains $file) { throw "Missing $file in $id." }
            }
            if ($id -eq 'Duxel.GameHost') {
                foreach ($name in 'Duxel.Game.Server.dll','Duxel.GameHost.dll','DotnetToolSettings.xml') {
                    if (!($files -clike "tools/net11.0/*/$name")) { throw "Missing $name in server tool." }
                }
            }
            elseif ($id -eq 'Duxel.GameStudio') {
                $studioDir = Split-Path (Get-StudioBinary 'tools/Duxel.GameStudio' 'dll') -Parent
                foreach ($file in 'Sdcb.SimdCodecs.Webp.dll','Sdcb.SimdCodecs.Abstractions.dll','ThirdParty/Sdcb.SimdCodecs-LICENSE.txt') {
                    $matchesInPackage = @($zip.Entries | Where-Object { $_.FullName -clike "tools/net11.0/*/$file" })
                    if ($matchesInPackage.Count -ne 1 -or !$matchesInPackage[0].Length) { throw "Missing or ambiguous $file in Studio." }
                    $stream = $matchesInPackage[0].Open()
                    try { $sha = Get-FileHash -InputStream $stream }
                    finally { $stream.Dispose() }
                    $source = if ($file.EndsWith('.txt')) { Join-Path $root "tools/Duxel.GameStudio/$file" } else { Join-Path $studioDir $file }
                    if ($sha.Hash -ne (Get-FileHash -LiteralPath $source).Hash) { throw "Incorrect $file in Studio." }
                }
                foreach ($name in 'ModelContextProtocol.Core.dll','Duxel.Game.dll','Duxel.GameStudio.dll',
                    'Duxel.Game.LICENSE.txt','Duxel.Game.NOTICE.txt','ThirdParty/ModelContextProtocol.Core-LICENSE.txt',
                    'ThirdParty/Microsoft.Extensions.AI.Abstractions-LICENSE.txt','ThirdParty/System.IO.Hashing-NOTICES.txt') {
                    if (!($files -clike "tools/net11.0/*/$name")) { throw "Missing $name in Studio tool." }
                }
            }
            else {
                if ($files -cnotcontains "lib/net11.0/$id.dll") { throw "Missing net11.0 in $id." }
                if ($id -eq 'Duxel.Game.Content') {
                    $reader = [IO.StreamReader]::new($zip.GetEntry("$id.nuspec").Open())
                    try { $spec = [xml]$reader.ReadToEnd() }
                    finally { $reader.Dispose() }
                    $dependency = $spec.package.metadata.dependencies.group.dependency | Where-Object id -eq 'Sdcb.SimdCodecs.Webp'
                    $project = [xml](Get-Content -Raw "$root/src/$id/$id.csproj")
                    $reference = $project.Project.ItemGroup.PackageReference | Where-Object Include -eq 'Sdcb.SimdCodecs.Webp'
                    if (!$reference.Version -or $dependency.version -ne $reference.Version) { throw 'WebP dependency mismatch in Content.' }
                }
            }
        }
        finally { $zip.Dispose() }
    }

    if ($PackagesOnly) {
        "PASS $($expected.Count) packages, including the Content WebP dependency and Studio codec DLLs and license."
        return
    }

    # Only install from the just-built feed, without modifying the user's package cache or PATH.
    $env:NUGET_PACKAGES = Join-Path $out install-cache
    dotnet tool install Duxel.GameStudio --version $version --source $feed --tool-path $tools
    $env:NUGET_PACKAGES = $cache
    $studio = Join-Path $tools $(if ($IsWindows) { 'duxel-studio.exe' } else { 'duxel-studio' })
    # A GUI tool shim returns immediately in PowerShell, losing the result of a command.
    $config = (& $studio --mcp-config --workspace $out) | ConvertFrom-Json
    if ($config.mcpServers.duxel.command -ne 'dotnet') { throw 'The Studio CLI must wait for its result.' }
    $installed = (& $studio --build-info) | ConvertFrom-Json
    if ($installed.studio.version -cne $version) { throw 'The installed Studio version does not match the package.' }
    $client = Get-StudioBinary 'tests/Duxel.GameStudio.Mcp.Tests' 'dll'
    $options = @()
    if ($NativeAot) { $options += '--native' }
    if ($Graphics) { $options += '--graphics' }
    if ($WebAssembly) { $options += '--web' }
    dotnet $client $studio $out @options
    $project = Join-Path $out 'Studio workspace/Tidekeep'
    $managed = (& $studio --project $project --test) | ConvertFrom-Json
    Assert-DesktopExecutable $managed.build.executable
    $release = (& $studio --project $project --build) | ConvertFrom-Json
    if (!$managed.build.verification -or $release.verification -or $release.directoryPath -eq $managed.build.directoryPath) {
        throw 'Managed production and verification output must be separate.'
    }
    foreach ($player in @($release, $managed.build)) {
        foreach ($part in 'studio','game','content','duxel') {
            $entry = $installed.$part
            if (!$entry.sha256 -or $entry.sha256 -cne $player.buildInfo.host.$part.sha256) {
                throw "Installed Studio and player disagree about the host $part."
            }
        }
        foreach ($part in 'game','duxel') {
            $entry = $player.buildInfo.player.$part
            $engine = Join-Path $player.directoryPath "$($entry.name).dll"
            if ((Get-FileHash -LiteralPath $engine).Hash -ne $entry.sha256) {
                throw "Incorrect $part hash in the CLI build result."
            }
        }
        $dll = [IO.Path]::ChangeExtension($player.executable, '.dll')
        $assembly = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($dll))
        foreach ($marker in 'GamePlayTest','RunVerification','TestReport','PlayRequest') {
            if ($assembly.Contains($marker) -ne $player.verification) { throw "Unexpected $marker in $dll" }
        }
    }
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
