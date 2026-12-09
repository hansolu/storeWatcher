# StoreWatcher.exe 빌드 (Windows, .NET 8 SDK 필요)
#   .\scripts\build_windows.ps1            → dist\win-x64\StoreWatcher.exe
#   .\scripts\build_windows.ps1 -Install   → %LOCALAPPDATA%\StoreWatcher 에 설치 후 실행
param(
    [switch]$Install,
    [string]$Rid = "win-x64"
)
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

$out = "dist\$Rid"
Write-Host "▶ publish ($Rid)"
dotnet publish src\StoreWatcher\StoreWatcher.csproj -c Release -r $Rid --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "빌드 실패" }
Write-Host "✅ 완료: $out\StoreWatcher.exe"

if ($Install) {
    $dest = Join-Path $env:LOCALAPPDATA "StoreWatcher"
    Get-Process StoreWatcher -ErrorAction SilentlyContinue | Stop-Process -Force
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item "$out\StoreWatcher.exe" $dest -Force

    # 시작 메뉴 바로가기
    $lnk = Join-Path ([Environment]::GetFolderPath("Programs")) "StoreWatcher.lnk"
    $ws = New-Object -ComObject WScript.Shell
    $s = $ws.CreateShortcut($lnk)
    $s.TargetPath = Join-Path $dest "StoreWatcher.exe"
    $s.Save()

    Start-Process (Join-Path $dest "StoreWatcher.exe")
    Write-Host "✅ 설치 및 실행: $dest (작업 표시줄 트레이 아이콘 확인)"
}
