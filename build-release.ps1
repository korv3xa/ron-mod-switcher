$ErrorActionPreference = "Stop"

$Root = $PSScriptRoot
Push-Location $Root
try {
    Write-Host "=== [0/4] Stopping Running App & Cleaning Old EXE ===" -ForegroundColor Cyan
    Get-Process -Name "RoNModSwitcher","VosienModManager" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500

    $StandaloneDir = Join-Path $Root "dist\standalone"
    $StandaloneExe = Join-Path $StandaloneDir "RoNModSwitcher.exe"
    $BrandedExe = Join-Path $StandaloneDir "VosienModManager.exe"
    if (Test-Path $StandaloneExe) { Remove-Item -LiteralPath $StandaloneExe -Force }
    if (Test-Path $BrandedExe) { Remove-Item -LiteralPath $BrandedExe -Force }
    Remove-Item (Join-Path $Root "src\RoNModSwitcher.App\obj"), (Join-Path $Root "src\RoNModSwitcher.Core\obj") -Recurse -Force -ErrorAction SilentlyContinue

    Write-Host "=== [1/4] Running Release Tests ===" -ForegroundColor Cyan
    dotnet test -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet test failed with exit code $LASTEXITCODE"
    }

    $PortableDir = Join-Path $Root "dist\portable"
    $ZipPath = Join-Path $Root "dist\VosienModManager_v2.0.2_NexusMods.zip"
    $StageDir = Join-Path $Root "dist\_stage_zip"

    Write-Host "=== [2/4] Publishing Standalone Single-File EXE ===" -ForegroundColor Cyan
    dotnet publish "src\RoNModSwitcher.App\RoNModSwitcher.App.csproj" `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $StandaloneDir
    if ($LASTEXITCODE -ne 0) {
        throw "Standalone publish failed with exit code $LASTEXITCODE"
    }
    Copy-Item -LiteralPath $StandaloneExe -Destination $BrandedExe -Force

    Write-Host "=== [3/4] Publishing Portable Release ===" -ForegroundColor Cyan
    dotnet publish "src\RoNModSwitcher.App\RoNModSwitcher.App.csproj" `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=false `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $PortableDir
    if ($LASTEXITCODE -ne 0) {
        throw "Portable publish failed with exit code $LASTEXITCODE"
    }
    $PortableFlag = Join-Path $PortableDir "portable.txt"
    if (-not (Test-Path $PortableFlag)) {
        Set-Content -Path $PortableFlag -Value "portable" -Encoding UTF8
    }

    Write-Host "=== [4/4] Packaging Nexus Mods Release ZIP ===" -ForegroundColor Cyan
    if (Test-Path $StageDir) { Remove-Item -LiteralPath $StageDir -Recurse -Force }
    if (Test-Path $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
    New-Item -ItemType Directory -Path $StageDir | Out-Null

    Copy-Item -LiteralPath (Join-Path $StandaloneDir "RoNModSwitcher.exe") -Destination $StageDir
    Copy-Item -LiteralPath (Join-Path $Root "docs\README_TR.txt") -Destination $StageDir
    Copy-Item -LiteralPath (Join-Path $Root "docs\README_EN.txt") -Destination $StageDir
    Copy-Item -LiteralPath (Join-Path $Root "LICENSE") -Destination $StageDir

    Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $ZipPath -Force
    Remove-Item -LiteralPath $StageDir -Recurse -Force

    Write-Host "=== Release Build Complete ===" -ForegroundColor Green
    Get-Item (Join-Path $StandaloneDir "RoNModSwitcher.exe"), $ZipPath |
        Select-Object FullName, Length, LastWriteTime |
        Format-Table -AutoSize
}
finally {
    Pop-Location
}

