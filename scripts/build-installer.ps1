<#
.SYNOPSIS
    KamatekCRM Self-Contained (win-x64, net9.0-windows7.0) + Resmi PostgreSQL 17 (EDB x64) + Inno Setup Tek-EXE Paketleme Betiği.
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Version "1.0.0"
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Version "1.0.0" -OnlineDownloadMode
#>
param(
    [string]$Version = "1.0.0",
    [string]$PgInstallerPath = "",
    [string]$IsccPath = "",
    [switch]$OnlineDownloadMode,
    [switch]$SkipIscc
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
$OutputEncoding = [System.Text.UTF8Encoding]::new()

$repoRoot = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $repoRoot "KamatekCRM\KamatekCrm.csproj"
$stageDir = Join-Path $repoRoot "dist\stage\app"
$distDir = Join-Path $repoRoot "dist"
$issPath = Join-Path $repoRoot "installer\KamatekCrm.iss"
$prereqsDir = Join-Path $repoRoot "installer\prereqs"
$cachedPgInstaller = Join-Path $prereqsDir "postgresql-17-windows-x64.exe"
$pgDownloadUrl = "https://get.enterprisedb.com/postgresql/postgresql-17.12-4-windows-x64.exe"
$pgExpectedSha256 = "26f260324a9e78330f8d7b2d5cac2e2aab32c6662cf38a9f11bb78f1e20315e2"

Write-Host "=== [1/4] Self-Contained win-x64 Publish (net9.0-windows7.0) ===" -ForegroundColor Cyan
if (Test-Path $stageDir) { Remove-Item -Path $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path $distDir -Force | Out-Null
New-Item -ItemType Directory -Path $prereqsDir -Force | Out-Null

& dotnet publish $csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishReadyToRun=true `
    -p:PublishSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:Version=$Version `
    -o $stageDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish başarısız oldu (exit=$LASTEXITCODE)."
}

Write-Host "=== [2/4] Resmi EDB PostgreSQL 17 (x64) Kurulum Paketi ===" -ForegroundColor Cyan
if ($OnlineDownloadMode) {
    Write-Host "Çevrimiçi İnce Paket Modu (-OnlineDownloadMode): PostgreSQL 17 kurulum anında Inno Setup tarafından indirilecek." -ForegroundColor Yellow
} else {
    if (-not [string]::IsNullOrWhiteSpace($PgInstallerPath)) {
        if (-not (Test-Path $PgInstallerPath)) {
            throw "Belirtilen -PgInstallerPath bulunamadı: $PgInstallerPath"
        }
        Write-Host "Çevrimdışı PostgreSQL 17 kurulum dosyası kopyalanıyor: $PgInstallerPath"
        Copy-Item -Path $PgInstallerPath -Destination $cachedPgInstaller -Force
    }

    if (-not (Test-Path $cachedPgInstaller)) {
        Write-Host "Resmi EDB PostgreSQL 17.12-4 (x64) indiriliyor..." -ForegroundColor Yellow
        Write-Host "Kaynak: $pgDownloadUrl"
        $prevProgress = $ProgressPreference
        $ProgressPreference = 'SilentlyContinue'
        try {
            Invoke-WebRequest -Uri $pgDownloadUrl -OutFile $cachedPgInstaller -UseBasicParsing
        } finally {
            $ProgressPreference = $prevProgress
        }
    } else {
        Write-Host "Önbellekteki PostgreSQL 17 kurulum dosyası bulundu: $cachedPgInstaller" -ForegroundColor Green
    }

    Write-Host "SHA-256 bütünlük doğrulaması yapılıyor..."
    $actualSha256 = (Get-FileHash -Path $cachedPgInstaller -Algorithm SHA256).Hash.ToLowerInvariant()
    if ([string]::IsNullOrWhiteSpace($PgInstallerPath) -and $actualSha256 -ne $pgExpectedSha256) {
        Remove-Item -Path $cachedPgInstaller -Force -ErrorAction SilentlyContinue
        throw "PostgreSQL 17 SHA-256 uyuşmazlığı! Beklenen: $pgExpectedSha256 | Alınan: $actualSha256"
    }
    Write-Host "PostgreSQL 17 SHA-256 doğrulandı: $actualSha256" -ForegroundColor Green
}

Write-Host "=== [3/4] Opsiyonel VC++ Redistributable (x64) Kontrolü ===" -ForegroundColor Cyan
$prereqVcRedist = Join-Path $prereqsDir "vc_redist.x64.exe"
if (Test-Path $prereqVcRedist) {
    Write-Host "VC++ x64 paketi bulundu: $prereqVcRedist" -ForegroundColor Green
} else {
    Write-Host "Not: PostgreSQL 17 kurulumu (--install_runtimes 1) VC++ çalışma zamanını otomatik kurar." -ForegroundColor DarkGray
}

if ($SkipIscc) {
    Write-Host "-SkipIscc seçili; stage klasörü hazır: $stageDir" -ForegroundColor Yellow
    exit 0
}

Write-Host "=== [4/4] Inno Setup (ISCC.exe) Tek-EXE Derleme & SHA-256 ===" -ForegroundColor Cyan
if (-not (Test-Path $issPath)) {
    throw "Inno Setup betiği bulunamadı: $issPath"
}

$isccCandidates = @()
if (-not [string]::IsNullOrWhiteSpace($IsccPath)) { $isccCandidates += $IsccPath }
$isccCandidates += @(
    "${env:ProgramFiles}\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles}\Inno Setup 6\ISCC.exe"
)
$iscc = ($isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1)
if (-not $iscc) {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    throw "ISCC.exe (Inno Setup 6/7) bulunamadı. https://jrsoftware.org/isinfo.php adresinden kurun veya -IsccPath parametresi verin."
}
Write-Host "ISCC bulundu: $iscc" -ForegroundColor Green

$isccArgs = @(
    "/DMyAppVersion=$Version",
    "/DStageDir=$stageDir",
    "/DOutputDir=$distDir"
)
if ($OnlineDownloadMode) {
    $isccArgs += "/DOnlinePgDownload"
}
$isccArgs += $issPath

& $iscc @isccArgs
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe derlemesi başarısız oldu (exit=$LASTEXITCODE)."
}

$setupExe = Join-Path $distDir "KamatekCRM-Setup-v$Version-x64.exe"
if (Test-Path $setupExe) {
    $hash = (Get-FileHash -Path $setupExe -Algorithm SHA256).Hash
    $shaFile = "$setupExe.sha256"
    "$hash  $(Split-Path -Leaf $setupExe)" | Out-File -FilePath $shaFile -Encoding ascii
    Write-Host "HAZIR: $setupExe" -ForegroundColor Green
    Write-Host "SHA-256: $hash ($shaFile)" -ForegroundColor Green
}
