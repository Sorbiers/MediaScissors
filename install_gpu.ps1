param([string] $Directory = $PSScriptRoot, [string] $Archive = '')
$ErrorActionPreference = 'Stop'
$directory = [IO.Path]::GetFullPath($Directory)
$cuda = Join-Path $directory 'cuda'
$stage = Join-Path $directory ('.cuda-install-' + [guid]::NewGuid().ToString('N'))
$archivePath = if ($Archive) { [IO.Path]::GetFullPath($Archive) } else { Join-Path $stage 'cuda-runtime.7z' }
$url = 'https://github.com/Purfview/whisper-standalone-win/releases/download/libs/cuBLAS.and.cuDNN_CUDA12_win_v2.7z'
$sha256 = '89D396373E2781E01FDD58D35A73AADF9B2DBA83D3DCD05A838B9115D50427C3'
try {
    if (-not (Test-Path -LiteralPath (Join-Path $directory 'MediaScissors.exe') -PathType Leaf) -and -not (Test-Path -LiteralPath (Join-Path $directory 'AudioCutter.exe') -PathType Leaf)) { throw 'Run this installer from the MediaScissors distribution folder.' }
    if (Test-Path -LiteralPath $cuda) { throw "The cuda folder already exists: $cuda. Remove it yourself before reinstalling." }
    New-Item -ItemType Directory -Path $stage | Out-Null
    if (-not $Archive) {
        Write-Host 'Downloading the optional NVIDIA CUDA 12 and cuDNN 9 runtime (about 550 MB)...'
        Invoke-WebRequest -Uri $url -OutFile $archivePath -UseBasicParsing
    }
    if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ne $sha256) { throw 'The CUDA runtime archive checksum did not match.' }
    Write-Host 'Extracting GPU runtime...'
    & tar.exe -xf $archivePath -C $stage
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract the runtime archive.' }
    foreach ($name in @('cublas64_12.dll', 'cublasLt64_12.dll', 'cudnn64_9.dll', 'cudnn_ops64_9.dll', 'cudnn_cnn64_9.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $stage $name) -PathType Leaf)) { throw "Runtime file missing: $name" }
    }
    if (-not $Archive) { Remove-Item -LiteralPath $archivePath -Force }
    Move-Item -LiteralPath $stage -Destination $cuda
    Write-Host "GPU runtime installed at $cuda"
    exit 0
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if (Test-Path -LiteralPath $stage) { Write-Host "Temporary files were retained at $stage" }
    exit 1
}
