# scripts/build_windows_ui.ps1 -- Pure-Alien AGUL emit + Native Windows WPF ADE build & smoke gate.
param(
  [string]$Workspace = "",
  [string]$HarnessBin = "",
  [string]$SnapshotOut = "",
  [switch]$SkipSmoke
)

$ErrorActionPreference = "Stop"
$RepoRoot = if ($Workspace -ne "") { (Resolve-Path $Workspace).Path } else { (Resolve-Path (Join-Path $PSScriptRoot "..")).Path }
$CliBin = Join-Path $RepoRoot "build\alien-harness-desktop.exe"
$GenDir = Join-Path $RepoRoot "windows\AlienHarnessADE\Generated"
$GenCs = Join-Path $GenDir "AlienHarnessADETouchGenerated.cs"
$WinIr = Join-Path $RepoRoot "src\ade\ade_surface_ir_windows.aln"
$OutExe = Join-Path $RepoRoot "build\AlienHarnessADE.exe"

if (-not (Test-Path $CliBin)) {
  Write-Error "Missing $CliBin. Build Pure-Alien AGUL CLI first."
  exit 1
}

New-Item -ItemType Directory -Force -Path $GenDir | Out-Null
& $CliBin --emit-ir $WinIr --target alien-touch-windows
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $CliBin --emit-win-ui $GenCs --target alien-touch-windows
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$FwDir = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$Csc = Join-Path $FwDir "csc.exe"
if (-not (Test-Path $Csc)) {
  Write-Error "Win64 csc.exe not found at $Csc"
  exit 1
}

$WpfDir = Join-Path $FwDir "WPF"
$SrcDir = Join-Path $RepoRoot "windows\AlienHarnessADE"
$Sources = @(
  (Join-Path $SrcDir "JsonLite.cs"),
  (Join-Path $SrcDir "AgulDesktopKernel.cs"),
  (Join-Path $SrcDir "HarnessRpcClient.cs"),
  (Join-Path $SrcDir "SessionImporter.cs"),
  (Join-Path $SrcDir "DynamicUiEngine.cs"),
  (Join-Path $SrcDir "Stores.cs"),
  (Join-Path $SrcDir "Generated\AlienHarnessADETouchGenerated.cs"),
  (Join-Path $SrcDir "MainWindow.cs"),
  (Join-Path $SrcDir "Program.cs")
)

$CscArgs = @(
  "/nologo",
  "/target:exe",
  "/platform:x64",
  "/optimize+",
  "/out:$OutExe",
  "/r:$(Join-Path $WpfDir 'PresentationFramework.dll')",
  "/r:$(Join-Path $WpfDir 'PresentationCore.dll')",
  "/r:$(Join-Path $WpfDir 'WindowsBase.dll')",
  "/r:$(Join-Path $FwDir 'System.Xaml.dll')",
  "/r:System.dll",
  "/r:System.Core.dll"
) + $Sources

& $Csc @CscArgs
if ($LASTEXITCODE -ne 0) {
  Write-Error "csc.exe failed compiling AlienHarnessADE.exe"
  exit 1
}
$Size = (Get-Item $OutExe).Length
Write-Output "[PASS] windows-wpf-build: $OutExe ($Size bytes)"

if (-not $SkipSmoke) {
  & $OutExe --smoke-kernel --workspace $RepoRoot --kernel $CliBin
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  & $OutExe --smoke-touch
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  & $OutExe --smoke-schedule --workspace $RepoRoot --kernel $CliBin
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  & $OutExe --smoke-history --workspace $RepoRoot --kernel $CliBin
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  & $OutExe --smoke-dynamic-ui --workspace $RepoRoot --kernel $CliBin
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

  $EffHarness = if ($HarnessBin -ne "") { $HarnessBin } elseif ($env:HARNESS_BIN) { $env:HARNESS_BIN } else { "" }
  if ($EffHarness -ne "" -and (Test-Path $EffHarness)) {
    & $OutExe --smoke-rpc --workspace $RepoRoot --kernel $CliBin --harness $EffHarness
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $OutExe --smoke-multisession --workspace $RepoRoot --kernel $CliBin --harness $EffHarness
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  } else {
    Write-Output "[SKIP] win-smoke-rpc & multisession: HARNESS_BIN not configured"
  }

  $WinArgs = @("--verify-window", "--workspace", $RepoRoot, "--kernel", $CliBin)
  if ($SnapshotOut -ne "") {
    $WinArgs += @("--snapshot", $SnapshotOut)
  }
  & $OutExe @WinArgs
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
