param(
    [int]$TimeoutSeconds = 25
)

$ErrorActionPreference = 'Stop'
$healthUrl = 'http://127.0.0.1:9931/health'
$startScript = Join-Path $PSScriptRoot 'start-local-worker.ps1'

function Test-LocalWorkerHealth {
    try {
        $response = Invoke-RestMethod -Uri $healthUrl -TimeoutSec 1
        return ($response.status -eq 'ok')
    }
    catch {
        return $false
    }
}

function Write-VramUsage {
    $smi = Get-Command 'nvidia-smi' -ErrorAction SilentlyContinue
    if ($smi) {
        $vram = & $smi.Source --query-gpu=memory.used,memory.total --format=csv,noheader 2>$null
        if ($vram) { Write-Host "[local-worker] VRAM: $vram" }
    }
}

if (Test-LocalWorkerHealth) {
    Write-Host '[local-worker] hazir (9931)'
    Write-VramUsage
    exit 0
}

$listening = Get-NetTCPConnection -LocalPort 9931 -State Listen -ErrorAction SilentlyContinue
if (-not $listening) {
    if (-not (Test-Path -LiteralPath $startScript)) {
        Write-Error "[local-worker] baslatici bulunamadi: $startScript"
        exit 1
    }
    Start-Process pwsh -ArgumentList '-NoProfile', '-File', $startScript -WindowStyle Minimized
    Write-Host '[local-worker] baslatildi; saglik bekleniyor...'
}
else {
    Write-Host '[local-worker] port 9931 dinleniyor; yuklenme bekleniyor...'
}

$sw = [System.Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
    if (Test-LocalWorkerHealth) {
        $sw.Stop()
        Write-Host "[local-worker] hazir (9931) | $([math]::Round($sw.Elapsed.TotalSeconds,1)) sn"
        Write-VramUsage
        exit 0
    }
    Start-Sleep -Milliseconds 500
}

Write-Warning "[local-worker] $TimeoutSeconds sn icinde hazir olmadi; arka planda yukleniyor olabilir."
Write-VramUsage
exit 1
