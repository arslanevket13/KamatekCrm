param(
    [switch]$WithWebUi,   # Eski bayrak: Web UI artik varsayilan olarak acilir
    [switch]$NoWebUi,
    [switch]$Restart
)

$ErrorActionPreference = 'Stop'

# 1. Yerel llama-server (9931) hazir olsun
$ensureWorker = Join-Path $PSScriptRoot 'ensure-local-worker.ps1'
if (Test-Path -LiteralPath $ensureWorker) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $ensureWorker
}

# 2. Hindsight API + MCP (http://localhost:8888)
if ($Restart) {
    Get-Process -Name 'hindsight-api' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
}

$apiListening = Get-NetTCPConnection -LocalPort 8888 -State Listen -ErrorAction SilentlyContinue
if (-not $apiListening) {
    $extraBody = '{"chat_template_kwargs":{"enable_thinking":false},"n_predict":4096}'
    $env:HINDSIGHT_API_LLM_PROVIDER = 'openai'
    $env:HINDSIGHT_API_LLM_BASE_URL = 'http://127.0.0.1:9931/v1'
    $env:HINDSIGHT_API_LLM_API_KEY  = 'local'
    $env:HINDSIGHT_API_LLM_MODEL    = 'qwen3.5-4b'
    $env:HINDSIGHT_API_LLM_MAX_CONCURRENT = '1'
    $env:HINDSIGHT_API_RETAIN_LLM_MAX_CONCURRENT = '1'
    $env:HINDSIGHT_API_LLM_TIMEOUT = '600'
    $env:HINDSIGHT_API_RETAIN_LLM_TIMEOUT = '600'
    $env:HINDSIGHT_API_REFLECT_LLM_TIMEOUT = '600'
    $env:HINDSIGHT_API_MENTAL_MODEL_REFRESH_LLM_TIMEOUT = '600'
    $env:HINDSIGHT_API_CONSOLIDATION_LLM_TIMEOUT = '600'
    $env:HINDSIGHT_API_RETAIN_WALL_TIMEOUT = '10800'
    $env:HINDSIGHT_API_REFLECT_WALL_TIMEOUT = '5400'
    $env:HINDSIGHT_API_REFLECT_MAX_CONTEXT_TOKENS = '8000'
    $env:HINDSIGHT_API_REFLECT_MAX_COMPLETION_TOKENS = '8192'
    $env:HINDSIGHT_API_REFLECT_LLM_MAX_CONCURRENT = '1'
    $env:HINDSIGHT_API_MENTAL_MODEL_REFRESH_LLM_MAX_CONCURRENT = '1'
    $env:HINDSIGHT_API_RETAIN_CHUNK_SIZE = '3000'
    $env:HINDSIGHT_API_RETAIN_MAX_COMPLETION_TOKENS = '4096'
    $env:HINDSIGHT_API_CONSOLIDATION_BATCH_SIZE = '4'
    $env:HINDSIGHT_API_LLM_EXTRA_BODY = $extraBody
    $env:HINDSIGHT_API_RETAIN_LLM_EXTRA_BODY = $extraBody
    $env:HINDSIGHT_API_REFLECT_LLM_EXTRA_BODY = $extraBody
    $env:HINDSIGHT_API_MENTAL_MODEL_REFRESH_LLM_EXTRA_BODY = $extraBody
    $env:HINDSIGHT_API_CONSOLIDATION_LLM_EXTRA_BODY = $extraBody
    Start-Process hindsight-api -WindowStyle Minimized
    Write-Host '[hindsight] API + MCP baslatildi (http://localhost:8888 | max_tokens=4096, timeout=120s)'
}
else {
    Write-Host '[hindsight] API + MCP zaten calisiyor (http://localhost:8888)'
}

# 3. Web UI (http://localhost:9999) — her zaman acik; kapatmak icin -NoWebUi
if (-not $NoWebUi) {
    $uiScript = Join-Path $PSScriptRoot 'start-hindsight-ui.ps1'
    if (Test-Path -LiteralPath $uiScript) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $uiScript
    }
    else {
        Write-Warning "[hindsight] Web UI betigi bulunamadi: $uiScript"
    }
}
