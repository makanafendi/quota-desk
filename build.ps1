param(
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = Join-Path $fw "WPF"

if (-not (Test-Path $csc)) {
    throw ".NET Framework 4.8 csc.exe not found at $csc"
}

$releaseDir = Join-Path $root "release"
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null

$coreSources = @(
    (Join-Path $root "src\Models.cs"),
    (Join-Path $root "src\Scoring.cs"),
    (Join-Path $root "src\ActiveAuth.cs"),
    (Join-Path $root "src\Vault.cs"),
    (Join-Path $root "src\CodexBridge.cs"),
    (Join-Path $root "src\GrokBridge.cs"),
    (Join-Path $root "src\AntigravityBridge.cs"),
    (Join-Path $root "src\ClaudeBridge.cs"),
    (Join-Path $root "src\CliInstaller.cs"),
    (Join-Path $root "src\AppUpdater.cs"),
    (Join-Path $root "src\AccountService.cs")
)

$uiSources = @(
    (Join-Path $root "src\ThemePalette.cs"),
    (Join-Path $root "src\Icons.cs"),
    (Join-Path $root "src\Controls.cs"),
    (Join-Path $root "src\Dialogs.cs"),
    (Join-Path $root "src\MainWindow.cs"),
    (Join-Path $root "src\Program.cs")
)

$iconPath = Join-Path $root "build\icon.ico"
$manifestPath = Join-Path $root "build\app.manifest"
$exePath = Join-Path $releaseDir "Quota Desk.exe"
$setupExePath = Join-Path $releaseDir "Quota Desk Setup.exe"

foreach ($legacyName in @("Codex-Usage.exe", "Usage-Checker.exe", "Usage Checker.exe", "Usage Checker Setup.exe")) {
    $oldExe = Join-Path $releaseDir $legacyName
    if (Test-Path $oldExe) { Remove-Item -Force $oldExe -ErrorAction SilentlyContinue }
}

Write-Host "Compiling native Windows WPF executable: $exePath"
$appArgs = @(
    "/nologo",
    "/optimize+",
    "/target:winexe",
    "/platform:x64",
    "/out:$exePath",
    "/win32icon:$iconPath",
    "/win32manifest:$manifestPath",
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\WindowsBase.dll",
    "/r:$fw\System.Xaml.dll",
    "/r:$fw\System.Security.dll",
    "/r:$fw\System.Web.Extensions.dll",
    "/r:$fw\System.Net.Http.dll",
    "/r:$fw\System.Management.dll",
    "/r:$fw\System.Core.dll",
    "/r:$fw\System.dll"
) + $coreSources + $uiSources

& $csc @appArgs
if ($LASTEXITCODE -ne 0) { throw "Compilation of Quota Desk.exe failed." }

$sizeKb = [math]::Round((Get-Item $exePath).Length / 1KB, 1)
Write-Host "Built $exePath ($sizeKb KB)"

Write-Host "Building Inno Setup 6 installer: $setupExePath"
$modelsText = Get-Content -Path (Join-Path $root "src\Models.cs") -Raw
$appVersion = "1.0.0"
if ($modelsText -match 'public const string Version = "([^"]+)";') {
    $appVersion = $Matches[1]
}
$issPath = Join-Path $root "installer\QuotaDesk.iss"
if (-not (Test-Path $issPath)) { throw "Inno Setup script not found: $issPath" }

$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    throw "Inno Setup 6 compiler (ISCC.exe) was not found. Install it with: winget install --id JRSoftware.InnoSetup --exact"
}

& $iscc "/Q" "/DAppVersion=$appVersion" $issPath
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation of Quota Desk Setup.exe failed." }

$setupSizeKb = [math]::Round((Get-Item $setupExePath).Length / 1KB, 1)
Write-Host "Built $setupExePath ($setupSizeKb KB)"

if (-not $SkipTests) {
    $testExe = Join-Path $env:TEMP "codex-usage-UnitTests.exe"
    Write-Host "Compiling and running C# test suite..."
    $testArgs = @(
        "/nologo",
        "/target:exe",
        "/platform:x64",
        "/out:$testExe",
        "/r:$fw\System.Security.dll",
        "/r:$fw\System.Web.Extensions.dll",
        "/r:$fw\System.Net.Http.dll",
        "/r:$fw\System.Management.dll",
        "/r:$fw\System.Core.dll",
        "/r:$fw\System.dll"
    ) + $coreSources + @(
        (Join-Path $root "installer\InstallerCore.cs"),
        (Join-Path $root "tests\UnitTests.cs")
    )

    & $csc @testArgs
    if ($LASTEXITCODE -ne 0) { throw "Compilation of UnitTests.exe failed." }

    try {
        & $testExe
        if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }
    } finally {
        Remove-Item -Force $testExe -ErrorAction SilentlyContinue
    }
}
