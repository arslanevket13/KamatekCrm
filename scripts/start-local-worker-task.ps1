param(
    [int]$EnsureTimeoutSeconds = 25,
    [int]$HealthTimeoutSeconds = 90
)

$ErrorActionPreference = 'Continue'
$ensure = Join-Path $PSScriptRoot 'ensure-local-worker.ps1'
$logDir = Join-Path $env:LOCALAPPDATA 'KamatekCrm\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'worker-autostart.log'

function Write-Log([string]$Message) {
    $line = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8
}

function Test-Health {
    try {
        $response = Invoke-RestMethod -Uri 'http://127.0.0.1:9931/health' -TimeoutSec 2
        return ($response.status -eq 'ok')
    }
    catch {
        return $false
    }
}

Write-Log 'autostart begin'
if (-not (Test-Health)) {
    Write-Log 'ensure start'
    & $ensure -TimeoutSeconds $EnsureTimeoutSeconds *>&1 | ForEach-Object { Write-Log $_ }
}

$deadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
while ((Get-Date) -lt $deadline -and -not (Test-Health)) {
    Start-Sleep -Seconds 1
}

if (-not (Test-Health)) {
    Write-Log 'health timeout'
    exit 1
}
Write-Log 'health ok'

$server = Get-Process llama-server -ErrorAction SilentlyContinue |
    Sort-Object StartTime -Descending |
    Select-Object -First 1
if (-not $server) {
    Write-Log 'llama-server process not found'
    exit 1
}

Write-Log "waiting pid $($server.Id)"
Wait-Process -Id $server.Id -ErrorAction SilentlyContinue
Write-Log 'llama-server exited; autostart end'
exit 0
