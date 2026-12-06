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
$reports = Join-Path $PSScriptRoot 'artifacts'
if (Test-Path $output) {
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
# Pass DebugType as a global property so project references also embed their
# symbols; otherwise a referenced project's loose PDB can accompany the EXE.
Invoke-DotNet publish $app -c Release -r $Runtime --self-contained true --no-restore '--property:DebugType=embedded' -o $output

$applicationExe = Join-Path $output 'ReliosReminder.exe'
$publishedEntries = @(Get-ChildItem -LiteralPath $output -Force)
if ($publishedEntries.Count -ne 1 -or $publishedEntries[0].Name -ne 'ReliosReminder.exe' -or $publishedEntries[0].PSIsContainer) {
    throw "Single-file publish produced unexpected sidecars: $($publishedEntries.Name -join ', ')"
}
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $applicationExe).Hash.ToLowerInvariant()

$nativeRid = if ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'win-arm64' } else { 'win-x64' }
if ($Runtime -eq $nativeRid) {
    $smokeReport = Join-Path $reports "wpf-smoke-$Runtime.txt"
    $bundleReport = Join-Path $reports "single-file-$Runtime.txt"
    if (Test-Path $smokeReport) { Remove-Item -LiteralPath $smokeReport }
    # This fresh directory has no relationship to the publish tree. Test with
    # only the deliverable EXE and a fresh native-runtime extraction cache, so
    # neither loose assets nor a previously extracted bundle can hide a defect.
    $proofRoot = Join-Path ([IO.Path]::GetTempPath()) ('ReliosSingleFileProof-' + [Guid]::NewGuid().ToString('N'))
    $proofApp = Join-Path $proofRoot 'application'
    $proofNative = Join-Path $proofRoot 'native-cache'
    $proofExe = Join-Path $proofApp 'ReliosReminder.exe'
    $process = $null
    try {
        New-Item -ItemType Directory -Path $proofApp | Out-Null
        Copy-Item -LiteralPath $applicationExe -Destination $proofExe
        $before = @(Get-ChildItem -LiteralPath $proofApp -Force)
        if ($before.Count -ne 1 -or $before[0].Name -ne 'ReliosReminder.exe') {
            throw 'Isolated single-file proof directory was not empty before the EXE was copied.'
        }
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $proofExe).Hash.ToLowerInvariant() -ne $hash) {
            throw 'Isolated single-file EXE does not match the deliverable.'
        }
        Set-Content -Encoding UTF8 -Path $bundleReport -Value @(
            "Target runtime: $Runtime"
            "SDK: $requiredSdk"
            'Deployment: self-contained single EXE; embedded managed assemblies and native libraries.'
            "SHA256: $hash"
            'Pre-launch directory: exactly one file, ReliosReminder.exe.'
            'Working directory: the same isolated application directory.'
            'Native extraction directory: a fresh, separate temporary directory.'
        )
        $start = [Diagnostics.ProcessStartInfo]::new()
        $start.FileName = $proofExe
        $start.WorkingDirectory = $proofApp
        $start.UseShellExecute = $false
        # Arguments/EnvironmentVariables also work with Windows PowerShell 5.1,
        # which is used by Build-Windows.cmd. Quotes are invalid in file names.
        $start.Arguments = '--smoke-test "' + $smokeReport + '"'
        $start.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = $proofNative
        $process = [Diagnostics.Process]::Start($start)
        if ($null -eq $process) { throw 'Could not launch the isolated single-file EXE.' }
        if (-not $process.WaitForExit(60000)) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            throw 'WPF smoke test exceeded 60 seconds.'
        }
        if ($process.ExitCode -ne 0) { throw "WPF smoke test failed (exit $($process.ExitCode)). See $smokeReport" }
        if (-not (Test-Path $smokeReport)) { throw 'WPF smoke test produced no report.' }
        if ((Get-Item $smokeReport).Length -eq 0) { throw 'WPF smoke report is empty.' }
        if (-not (Select-String -Path $smokeReport -Pattern '^RESULT: \d+/\d+ PASS$' -Quiet)) {
            throw 'WPF smoke report contains no successful summary.'
        }
        $after = @(Get-ChildItem -LiteralPath $proofApp -Force)
        if ($after.Count -ne 1 -or $after[0].Name -ne 'ReliosReminder.exe') {
            throw 'The single-file EXE left unexpected application sidecars in its directory.'
        }
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $proofExe).Hash.ToLowerInvariant() -ne $hash) {
            throw 'The verified EXE changed during the isolated smoke test.'
        }
        $nativeFiles = @(Get-ChildItem -LiteralPath $proofNative -File -Recurse)
        if ($nativeFiles.Count -eq 0) { throw 'No bundled native runtime was extracted during the isolated launch.' }
        Add-Content -Encoding UTF8 -Path $bundleReport -Value @(
            'PASS: the actual deliverable EXE completed the WPF and SQLite smoke scenarios.'
            'PASS: application directory still contains only the same, unchanged EXE.'
            "PASS: $($nativeFiles.Count) native files were extracted from the bundle to the separate cache."
            'No .NET runtime installation, sidecar WAV, DLL or JSON is distributed with the application.'
            'The application still creates its own persistent data, backup, log and sound-cache files.'
        )
        Get-Content $smokeReport
        Get-Content $bundleReport
    } finally {
        if ($null -ne $process) { $process.Dispose() }
        if (Test-Path $proofRoot) {
            try { Remove-Item -LiteralPath $proofRoot -Recurse -Force }
            catch { Write-Warning "Could not remove the temporary single-file verification directory: $proofRoot" }
        }
    }
} else {
    $message = "Cross-published $Runtime on $nativeRid. WPF smoke test was not executed; this is not a tested native package."
    Set-Content -Encoding UTF8 -Path (Join-Path $reports "wpf-smoke-$Runtime-NOT-RUN.txt") -Value $message
    Write-Warning $message
}

Set-Content -Encoding Ascii -Path ($applicationExe + '.sha256') -Value ($hash + '  ReliosReminder.exe')
Write-Host "Core tests and single-EXE creation succeeded: $applicationExe"
