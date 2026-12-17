param(
    [string]$SPTPath,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$InstallMod,

    [switch]$InstallClientMod,

    [switch]$InstallServerMod,

    [switch]$PackageRelease,

    [switch]$Test
)

$ErrorActionPreference = 'Stop'

if (-not $PSBoundParameters.ContainsKey('SPTPath')) {
    $SPTPath = dotnet msbuild "$PSScriptRoot\Directory.Build.props" -getProperty:SPTPath
    if ($LASTEXITCODE -ne 0) { throw "Could not read SPTPath from MSBuild. $SPTPath" }
}
if (-not $SPTPath) { throw 'Pass -SPTPath or define SPTPath in SPT.5.0.local.props above the repository.' }

if (-not (Test-Path -LiteralPath "$SPTPath\BepInEx\interop\Assembly-CSharp.dll")) {
    throw "SPT 5.0 IL2CPP interop assemblies not found at '$SPTPath'"
}

$SPTPath = (Resolve-Path -LiteralPath $SPTPath).Path
$buildArgs = @(
    "$PSScriptRoot\HideLockedFlea.slnx"
    "-c", $Configuration
    "-p:SPTPath=$SPTPath"
    "-p:InstallClientMod=$($InstallMod -or $InstallClientMod)"
    "-p:InstallServerMod=$($InstallMod -or $InstallServerMod)"
    "-p:PackageRelease=$($PackageRelease.IsPresent)"
    "-tlp:verbosity=detailed"
)
dotnet build @buildArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

if ($Test) {
    $env:HIDELOCKEDFLEA_TEST_SPT_PATH = $SPTPath
    dotnet test "$PSScriptRoot\Tests\HideLockedFlea.Tests.csproj" -c $Configuration "-p:SPTPath=$SPTPath"
    if ($LASTEXITCODE -ne 0) { throw "Mod tests failed ($LASTEXITCODE)" }
}
