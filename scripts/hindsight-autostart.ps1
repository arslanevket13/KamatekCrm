$ErrorActionPreference = 'Continue'

# Zamanlanmis gorevlerin cagirdigi ince sarmalayici: API + local worker + Web UI'yi
# idempotent baslatir ve ciktiyi tek log dosyasina yazar.
$logDir = Join-Path $env:LOCALAPPDATA 'KamatekCrm\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'hindsight-autostart.log'

# Log 1 MB'i gecince sifirla (watchdog 7/24 calisir)
if ((Test-Path -LiteralPath $log) -and ((Get-Item -LiteralPath $log).Length -gt 1MB)) {
    Set-Content -LiteralPath $log -Value '' -Encoding UTF8
}

$stamp = '[{0}] autostart begin' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
Add-Content -LiteralPath $log -Value $stamp -Encoding UTF8

$start = Join-Path $PSScriptRoot 'start-hindsight.ps1'
if (-not (Test-Path -LiteralPath $start)) {
    Add-Content -LiteralPath $log -Value 'start-hindsight.ps1 bulunamadi' -Encoding UTF8
    exit 1
}

& powershell -NoProfile -ExecutionPolicy Bypass -File $start *>&1 | ForEach-Object {
    Add-Content -LiteralPath $log -Value $_ -Encoding UTF8
}

Add-Content -LiteralPath $log -Value '[{0}] autostart end' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') -Encoding UTF8
exit 0
