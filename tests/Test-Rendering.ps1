#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$ArtifactsPath,
    [switch]$NoBuild,
    [string]$Font,
    [string]$Blender = $env:DUXEL_BLENDER,
    [string]$Oidn = $env:DUXEL_OIDN,
    [switch]$SkipGpu,
    [switch]$RequireAll
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot -Parent
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if ((Test-Path -LiteralPath $out) -and (Get-ChildItem -LiteralPath $out -Force)) {
    throw 'Use an empty directory for rendering results.'
}
[void][IO.Directory]::CreateDirectory($out)
if (!$ArtifactsPath -and !$NoBuild) { $ArtifactsPath = Join-Path $out 'build' }
if ($ArtifactsPath) { $ArtifactsPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsPath) }
if (!$Font -and $IsWindows -and (Test-Path "$env:WINDIR/Fonts/malgun.ttf")) { $Font = "$env:WINDIR/Fonts/malgun.ttf" }
if (!$Blender) { $Blender = (Get-Command blender -CommandType Application -ErrorAction Ignore | Select-Object -First 1).Source }
foreach ($path in 'Font','Blender','Oidn') {
    $value = Get-Variable -Name $path -ValueOnly
    if ($value) { Set-Variable -Name $path -Value $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($value) }
}
$runner = if ($ArtifactsPath) { Join-Path $ArtifactsPath 'bin/Duxel.Game.Tests/release/Duxel.Game.Tests.dll' }
          else { Join-Path $PSScriptRoot 'Duxel.Game.Tests/bin/Release/net11.0/Duxel.Game.Tests.dll' }
$results = [Collections.Generic.List[object]]::new()

function Test-RenderCase([string]$Name, [scriptblock]$Run, [string]$Skip) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $status = 'passed'
    $reason = $Skip
    $count = $null
    if ($Skip) { $status = 'skipped' }
    else {
        try {
            $count = & $Run
            if ($count -is [string] -and $count.StartsWith('SKIP ')) {
                $status = 'skipped'; $reason = $count; $count = $null
            }
            elseif ($count -isnot [int] -or $count -lt 1) { throw "Missing results for $Name." }
        }
        catch { $status = 'failed'; $reason = $_.Exception.Message; $count = $null }
    }
    $results.Add([ordered]@{ name=$Name; status=$status; checks=$count; reason=$reason; elapsedMs=$watch.ElapsedMilliseconds })
    Write-Host "$Name $status $count $reason"
}

function Invoke-GameChecks([string]$Log, [string]$Kind, [string[]]$Options) {
    dotnet $runner @Options *> "$out/$Log.log"
    $text = Get-Content "$out/$Log.log" -Raw
    if ($text -match "(?m)^PASS ([1-9][0-9]*) $Kind checks\.\s*$") { return [int]$Matches[1] }
    if ($Kind -eq 'ray' -and $text -match '(?m)^SKIP rays [^\r\n]+') { return $Matches[0] }
    throw "No $Kind result in $Log.log."
}

$oldGpu = $env:DUXEL_GPU
$oldOidn = $env:DUXEL_OIDN
Push-Location -LiteralPath $root
try {
    if (!$NoBuild) {
        dotnet build Duxel.Game.slnx -c Release -m:4 -warnaserror --artifacts-path $ArtifactsPath *> "$out/build.log"
    }
    if (!(Test-Path -LiteralPath $runner -PathType Leaf)) { throw "Missing test binary $runner" }
    $env:DUXEL_GPU = 'off'
    $env:DUXEL_OIDN = $null
    Test-RenderCase 'game' {
        $count = Invoke-GameChecks game game
        $log = Get-Content "$out/game.log" -Raw
        foreach ($part in 'Preserve WebP alpha','same WebP pixels from a GLB buffer view and an external glTF texture',
            'Decode lossy WebP with an alpha plane','Reject truncated WebP','Reject WebP above') {
            if (!$log.Contains($part)) { throw "Missing WebP check: $part" }
        }
        $count
    }
    Test-RenderCase 'webp-packages' {
        & "$PSScriptRoot/Test-StudioMcp.ps1" -NoBuild -PackagesOnly -ArtifactsPath $ArtifactsPath -Output "$out/packages" *> "$out/packages.log"
        $log = Get-Content "$out/packages.log" -Raw
        if ($log -notmatch '(?m)^PASS (\d+) packages,') { throw 'Incomplete package checks.' }
        [int]$Matches[1]
    }
    Test-RenderCase 'film-cpu' {
        Invoke-GameChecks film film @('--film', "$out/film", $Font)
    } $(if (!$Font) { 'Supply a font with -Font.' })
    Test-RenderCase 'oidn' {
        if (!(Test-Path -LiteralPath $Oidn -PathType Leaf)) { throw "No library at $Oidn" }
        $env:DUXEL_OIDN = $Oidn
        Invoke-GameChecks oidn OIDN @('--film-oidn')
    } $(if (!$Oidn) { 'Set DUXEL_OIDN or pass -Oidn.' })
    $env:DUXEL_OIDN = $null
    Test-RenderCase 'gpu' {
        $env:DUXEL_GPU = 'on'
        $rays = Invoke-GameChecks rays ray @('--gpu-rays')
        if ($rays -is [string]) { return $rays }
        $surfaces = Invoke-GameChecks surfaces 'film surface' @('--film-surfaces')
        if (!(Select-String -Quiet -LiteralPath "$out/surfaces.log" -SimpleMatch 'The graphics adapter shaded the camera-only tiles')) {
            throw 'The camera-only surface did not run on the adapter.'
        }
        $rays + $surfaces
    } $(if ($SkipGpu -or $oldGpu -eq 'off') { 'GPU disabled by -SkipGpu or DUXEL_GPU=off.' })
    Test-RenderCase 'blender' {
        $threads = [Math]::Max(1, [Environment]::ProcessorCount - 1)
        & $Blender --background --factory-startup --disable-autoexec --threads $threads --python-exit-code 1 --python "$PSScriptRoot/Duxel.GameStudio.Mcp.Tests/BlenderAtlasTests.py" *> "$out/blender.log"
        $log = Get-Content "$out/blender.log" -Raw
        foreach ($part in 'PASS Movie output','PASS Baked materials','PASS Cycles output') {
            if (!$log.Contains($part)) { throw "Missing Blender result: $part" }
        }
        3
    } $(if (!$Blender) { 'Set DUXEL_BLENDER, pass -Blender or install Blender on PATH.' })
}
finally {
    $env:DUXEL_GPU = $oldGpu
    $env:DUXEL_OIDN = $oldOidn
    Pop-Location
}
$results | ConvertTo-Json -Depth 4 | Set-Content "$out/results.json" -Encoding utf8NoBOM
if ($results.status -contains 'failed' -or ($RequireAll -and $results.status -contains 'skipped')) {
    throw "Rendering checks incomplete. See $out/results.json."
}
