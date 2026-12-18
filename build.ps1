param(
    [switch]$RunTests,
    [string]$OutPath
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$fxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpfDir = Join-Path $fxDir "WPF"
$csc = Join-Path $fxDir "csc.exe"

if (-not (Test-Path $csc)) {
    throw "Could not find .NET Framework C# compiler at $csc"
}

$outExe = if ($OutPath) { $OutPath } else { Join-Path $root "OptiToggle.exe" }
$manifestPath = Join-Path $root "app.manifest"
$icoPath = Join-Path $root "assets\OptiToggle.ico"
$logoPngPath = Join-Path $root "assets\logo.png"
$xamlPath = Join-Path $root "src\MainWindow.xaml"

$sources = @(
    (Join-Path $root "src\Models.cs"),
    (Join-Path $root "src\NativeWin32.cs"),
    (Join-Path $root "src\PowerMode.cs"),
    (Join-Path $root "src\BaselineService.cs"),
    (Join-Path $root "src\SystemProbe.cs"),
    (Join-Path $root "src\SystemAudit.cs"),
    (Join-Path $root "src\MotionFX.cs"),
    (Join-Path $root "src\OptimizationCatalog.cs"),
    (Join-Path $root "src\OptimizationEngine.cs"),
    (Join-Path $root "src\MainWindow.cs"),
    (Join-Path $root "src\Program.cs")
)

$refs = @(
    "/r:$fxDir\System.dll",
    "/r:$fxDir\System.Core.dll",
    "/r:$fxDir\System.Drawing.dll",
    "/r:$fxDir\System.Management.dll",
    "/r:$fxDir\System.ServiceProcess.dll",
    "/r:$fxDir\System.Web.Extensions.dll",
    "/r:$fxDir\System.Windows.Forms.dll",
    "/r:$fxDir\System.Xaml.dll",
    "/r:$wpfDir\PresentationFramework.dll",
    "/r:$wpfDir\PresentationCore.dll",
    "/r:$wpfDir\WindowsBase.dll"
)

$extraArgs = @("/resource:$xamlPath,OptiToggle.MainWindow.xaml")
if (Test-Path $icoPath) { $extraArgs += "/win32icon:$icoPath" }
if (Test-Path $logoPngPath) { $extraArgs += "/resource:$logoPngPath,OptiToggle.logo.png" }

Write-Host "Building OptiToggle.exe..."
& $csc /nologo /optimize+ /target:winexe /platform:x64 "/win32manifest:$manifestPath" @extraArgs /out:$outExe @refs @sources
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Built $outExe"

if ($RunTests) {
    $buildDir = Join-Path $root "build"
    if (-not (Test-Path $buildDir)) {
        New-Item -ItemType Directory -Path $buildDir | Out-Null
    }
    $testExe = Join-Path $buildDir "OptiToggleTests.exe"
    $testSources = @(
        (Join-Path $root "src\Models.cs"),
        (Join-Path $root "src\NativeWin32.cs"),
        (Join-Path $root "src\PowerMode.cs"),
        (Join-Path $root "src\BaselineService.cs"),
        (Join-Path $root "src\SystemProbe.cs"),
        (Join-Path $root "src\SystemAudit.cs"),
        (Join-Path $root "src\MotionFX.cs"),
        (Join-Path $root "src\OptimizationCatalog.cs"),
        (Join-Path $root "src\OptimizationEngine.cs"),
        (Join-Path $root "src\MainWindow.cs"),
        (Join-Path $root "tests\OptiToggleTests.cs")
    )
    $testRefs = @(
        "/r:$fxDir\System.dll",
        "/r:$fxDir\System.Core.dll",
        "/r:$fxDir\System.Drawing.dll",
        "/r:$fxDir\System.Management.dll",
        "/r:$fxDir\System.ServiceProcess.dll",
        "/r:$fxDir\System.Web.Extensions.dll",
        "/r:$fxDir\System.Xaml.dll",
        "/r:$wpfDir\PresentationFramework.dll",
        "/r:$wpfDir\PresentationCore.dll",
        "/r:$wpfDir\WindowsBase.dll"
    )
    Write-Host "Building unit tests..."
    & $csc /nologo /target:exe /platform:x64 "/resource:$xamlPath,OptiToggle.MainWindow.xaml" /out:$testExe @testRefs @testSources
    if ($LASTEXITCODE -ne 0) {
        throw "Test compilation failed with exit code $LASTEXITCODE"
    }
    Write-Host "Running unit tests..."
    & $testExe
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE"
    }
}
