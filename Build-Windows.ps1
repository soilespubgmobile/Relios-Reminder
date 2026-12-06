[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64',
    [switch]$OfflineBuild,
    [switch]$UpdateLockFiles
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet failed ($LASTEXITCODE): $args"
    }
}

if ($env:OS -ne 'Windows_NT') { throw 'Build-Windows.ps1 must run on Windows.' }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Install the .NET SDK version specified in global.json before building.'
}
if ($OfflineBuild -and $UpdateLockFiles) { throw 'OfflineBuild and UpdateLockFiles cannot be combined.' }

$requiredSdk = (Get-Content -Raw 'global.json' | ConvertFrom-Json).sdk.version
$installedSdk = & dotnet --version
if ($LASTEXITCODE -ne 0 -or $installedSdk.Trim() -ne $requiredSdk) {
    throw "The exact .NET SDK $requiredSdk from global.json is required."
}

$test = 'tests/Relios.Tests/Relios.Tests.csproj'
$app = 'src/Relios.App/Relios.App.csproj'
$output = Join-Path $PSScriptRoot "dist/Relios-$Runtime"
$zip = $output + '.zip'
$reports = Join-Path $PSScriptRoot 'artifacts'
if ((Test-Path $output) -or (Test-Path $zip)) {
    throw "Output already exists. Move the previous release before building: $output"
}
New-Item -ItemType Directory -Path $reports -Force | Out-Null

if (-not $OfflineBuild) {
    $restoreOptions = @('--locked-mode')
    if ($UpdateLockFiles) { $restoreOptions = @('--force-evaluate') }
    Invoke-DotNet restore $test @restoreOptions
}

# Capture native stdout/stderr directly; Start-Transcript can omit native output.
$coreReport = Join-Path $reports 'core-tests.txt'
& dotnet run --project $test -c Release --no-restore 2>&1 | Tee-Object -FilePath $coreReport
$testExitCode = $LASTEXITCODE
if ($testExitCode -ne 0) { throw "Core tests failed (exit $testExitCode). See $coreReport" }
if (-not (Select-String -Path $coreReport -Pattern '^\d+/\d+ passed; 0 failed\.$' -Quiet)) {
    throw 'Core tests produced no successful summary in the saved report.'
}
# Keep each restore next to its build: the application restore also rewrites the
# shared core project's assets with the selected Windows runtime identifier.
if (-not $OfflineBuild) {
    # Quote MSBuild property switches so PowerShell forwards one argument.
    # dotnet restore -r sets RuntimeIdentifiers (plural). Set the singular build
    # property explicitly so restore and publish select the same per-RID lock file.
    Invoke-DotNet restore $app "--property:RuntimeIdentifier=$Runtime" '--property:SelfContained=true' @restoreOptions
}
Invoke-DotNet publish $app -c Release -r $Runtime --self-contained true --no-restore -o $output

$nativeRid = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'win-arm64' } else { 'win-x64' }
if ($Runtime -eq $nativeRid) {
    $smokeReport = Join-Path $reports "wpf-smoke-$Runtime.txt"
    if (Test-Path $smokeReport) { Remove-Item $smokeReport }
    $applicationExe = Join-Path $output 'ReliosReminder.exe'
    $process = Start-Process -FilePath $applicationExe -ArgumentList @('--smoke-test', ('"' + $smokeReport + '"')) -PassThru
    try {
        if (-not $process.WaitForExit(60000)) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            throw 'WPF smoke test exceeded 60 seconds.'
        }
        if ($process.ExitCode -ne 0) { throw "WPF smoke test failed (exit $($process.ExitCode)). See $smokeReport" }
        if (-not (Test-Path $smokeReport)) { throw 'WPF smoke test produced no report.' }
        if ((Get-Item $smokeReport).Length -eq 0) { throw 'WPF smoke report is empty.' }
        Get-Content $smokeReport
    } finally {
        $process.Dispose()
    }
} else {
    $message = "Cross-published $Runtime on $nativeRid. WPF smoke test was not executed; this is not a tested native package."
    Set-Content -Encoding UTF8 -Path (Join-Path $reports "wpf-smoke-$Runtime-NOT-RUN.txt") -Value $message
    Write-Warning $message
}

Copy-Item 'KULLANIM.md' $output
Set-Content -Encoding Ascii -Path (Join-Path $output 'Portable.cmd') -Value '@echo off', 'start "" "%~dp0ReliosReminder.exe" --portable'
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
Set-Content -Encoding Ascii -Path ($zip + '.sha256') -Value ($hash + '  ' + [IO.Path]::GetFileName($zip))
Write-Host "Core tests and package creation succeeded: $zip"
