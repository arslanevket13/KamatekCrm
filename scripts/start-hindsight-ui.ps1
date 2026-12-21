param(
    [int]$Port = 9999,
    [string]$DataPlane = 'http://127.0.0.1:8888',
    [string]$Package = '@vectorize-io/hindsight-control-plane@1.3.2',
    [int]$ReadyTimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'

$logDir = Join-Path $env:LOCALAPPDATA 'KamatekCrm\logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'hindsight-ui.log'
$url = "http://127.0.0.1:$Port/"

function Test-HindsightUi {
    try {
        $response = Invoke-WebRequest -Uri $url -TimeoutSec 3 -UseBasicParsing
        return ($response.StatusCode -eq 200 -and $response.Content -match 'Hindsight')
    }
    catch {
        return $false
    }
}

function Find-CachedCli {
    $rel = 'node_modules\@vectorize-io\hindsight-control-plane\bin\cli.js'
    $roots = @()
    if ($env:NPM_CONFIG_CACHE) { $roots += $env:NPM_CONFIG_CACHE }
    $roots += (Join-Path $env:LOCALAPPDATA 'npm-cache')
    if ($env:APPDATA) { $roots += (Join-Path $env:APPDATA 'npm-cache') }
    $roots += 'D:\npm-cache'

    $hits = @()
    foreach ($root in ($roots | Select-Object -Unique)) {
        $npxDir = Join-Path $root '_npx'
        if (-not (Test-Path -LiteralPath $npxDir)) { continue }
        Get-ChildItem -LiteralPath $npxDir -Directory -ErrorAction SilentlyContinue | ForEach-Object {
            $candidate = Join-Path $_.FullName $rel
            if (Test-Path -LiteralPath $candidate) {
                $hits += Get-Item -LiteralPath $candidate
            }
        }
    }
    if ($hits.Count -eq 0) { return $null }
    return ($hits | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
}

# Zaten cevap veren bir UI varsa dokunma (watchdog her cagirdiginda yeniden baslatmasin)
if (Test-HindsightUi) {
    Write-Host "[hindsight-ui] hazir ($url)"
    exit 0
}

$listening = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
if (-not $listening) {
    $env:HINDSIGHT_CP_DATAPLANE_API_URL = $DataPlane
    $env:PORT = "$Port"

    $cmdLine = $null
    $cli = Find-CachedCli
    if ($cli) {
        # Onbellekteki kurulumu dogrudan calistir: npx'in kayit defteri kontrolu yok, hizli acilir
        $cmdLine = "node `"$cli`" >> `"$log`" 2>&1"
    }
    else {
        $cmdLine = "npx -y $Package >> `"$log`" 2>&1"
    }

    Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', $cmdLine -WindowStyle Hidden
    Write-Host "[hindsight-ui] baslatildi ($url)"
}
else {
    Write-Host '[hindsight-ui] port dinleniyor, saglik bekleniyor...'
}

$sw = [System.Diagnostics.Stopwatch]::StartNew()
while ($sw.Elapsed.TotalSeconds -lt $ReadyTimeoutSeconds) {
    if (Test-HindsightUi) {
        $sw.Stop()
        Write-Host ("[hindsight-ui] hazir ({0}) | {1:N1} sn" -f $url, $sw.Elapsed.TotalSeconds)
        exit 0
    }
    Start-Sleep -Milliseconds 500
}

Write-Warning "[hindsight-ui] $ReadyTimeoutSeconds sn icinde hazir olmadi; log: $log"
exit 1
