param(
    [switch]$Unregister,
    [int]$WatchdogMinutes = 10
)

$ErrorActionPreference = 'Stop'

# Hindsight'i (API :8888 + lokal LLM :9931 + Web UI :9999) her zaman ayakta tutar:
#  - Baslangic klasorundeki kisayol: oturum acilir acilmaz calisir (admin gerektirmez)
#  - Watchdog gorevi: her $WatchdogMinutes dakikada bir eksikleri tamamlar (admin gerektirmez)
$watchdogTask = 'HindsightAlwaysOn-Watchdog'
$wrapper = Join-Path $PSScriptRoot 'hindsight-autostart.ps1'
$startupDir = [Environment]::GetFolderPath('Startup')
$shortcut = Join-Path $startupDir 'Hindsight Always-On.lnk'
$action = 'powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}"' -f $wrapper

if ($Unregister) {
    & schtasks.exe /delete /tn $watchdogTask /f 2>$null | Out-Null
    Write-Host "[hindsight-autostart] gorev kaldirildi: $watchdogTask"
    if (Test-Path -LiteralPath $shortcut) {
        Remove-Item -LiteralPath $shortcut -Force
        Write-Host "[hindsight-autostart] kisayol kaldirildi: $shortcut"
    }
    exit 0
}

if (-not (Test-Path -LiteralPath $wrapper)) {
    throw "Sarmalayici bulunamadi: $wrapper"
}

# 1. Oturum acilis kisayolu
$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut($shortcut)
$link.TargetPath = 'powershell.exe'
$link.Arguments = '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}"' -f $wrapper
$link.WorkingDirectory = (Split-Path -Parent $PSScriptRoot)
$link.WindowStyle = 7
$link.Description = 'Hindsight API + Web UI always-on'
$link.Save()
Write-Host "[hindsight-autostart] kisayol yazildi: $shortcut"

# 2. Watchdog (dakikalik gorev; onlogon gorevi admin istedigi icin kisayol + dakikalik kullanilir)
& schtasks.exe /create /tn $watchdogTask /tr $action /sc minute /mo $WatchdogMinutes /rl limited /f | Out-Host
if ($LASTEXITCODE -ne 0) { throw "schtasks minute basarisiz (exit $LASTEXITCODE)" }

Write-Host "[hindsight-autostart] kayitli: kisayol (oturum acilis), $watchdogTask (her $WatchdogMinutes dk)"
