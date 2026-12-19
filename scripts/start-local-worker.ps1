param(
    [int]$Port = 9931,
    [string]$HostAddress = '127.0.0.1',
    [int]$Context = 16384,
    [int]$GpuLayers = 99,
    [int]$DraftMax = 3,
    [string]$LlamaServer = 'D:\Antigravity\llama.cpp\llama-server.exe',
    [string]$ModelPath = 'D:\models\Qwen3.5-4B-MTP-GGUF\Qwen3.5-4B-UD-Q4_K_XL.gguf'
)

$ErrorActionPreference = 'Stop'

function Test-PortListening {
    param([int]$PortNumber)
    try {
        return [bool](Get-NetTCPConnection -LocalPort $PortNumber -State Listen -ErrorAction SilentlyContinue)
    }
    catch {
        $client = New-Object System.Net.Sockets.TcpClient
        try {
            $client.Connect('127.0.0.1', $PortNumber)
            return $true
        }
        catch {
            return $false
        }
        finally {
            $client.Dispose()
        }
    }
}

if (Test-PortListening -PortNumber $Port) {
    Write-Host "[local-worker] port $Port zaten dinleniyor; yeni sunucu baslatilmadi."
    exit 0
}

if ([string]::IsNullOrWhiteSpace($LlamaServer) -or -not (Test-Path -LiteralPath $LlamaServer)) {
    $command = Get-Command 'llama-server' -ErrorAction SilentlyContinue
    if ($command) {
        $LlamaServer = $command.Source
    }
}

if ([string]::IsNullOrWhiteSpace($LlamaServer) -or -not (Test-Path -LiteralPath $LlamaServer)) {
    Write-Error "[local-worker] llama-server bulunamadi. PATH'e ekleyin veya -LlamaServer ile yol verin."
    exit 1
}

if ([string]::IsNullOrWhiteSpace($ModelPath) -or -not (Test-Path -LiteralPath $ModelPath)) {
    Write-Host "[local-worker] yerel model bulunamadi; Hugging Face üzerinden indirilecek."
    $modelArgs = @('-hf', 'unsloth/Qwen3.5-4B-MTP-GGUF:UD-Q4_K_XL')
}
else {
    $modelArgs = @('-m', $ModelPath)
}

$llamaArgs = $modelArgs + @(
    '-ngl', "$GpuLayers",
    '-c', "$Context",
    '-fa', 'on',
    '-np', '1',
    '--spec-type', 'draft-mtp',
    '--spec-draft-n-max', "$DraftMax",
    '--alias', 'kamatek-local-worker',
    '--host', $HostAddress,
    '--port', "$Port",
    '--no-webui'
)

Write-Host "[local-worker] baslatiliyor: $LlamaServer $($llamaArgs -join ' ')"
& $LlamaServer @llamaArgs
exit $LASTEXITCODE
