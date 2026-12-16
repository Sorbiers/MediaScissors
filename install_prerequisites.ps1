param([string] $Directory = $PSScriptRoot, [switch] $Gpu, [switch] $SkipSpeechModel)
# Installs the external components MediaScissors needs beside MediaScissors.exe.
# Every download is pinned to an exact version and verified before it is used.
# Components that are already installed are skipped, so the script can be run again.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$dotnetUrl = 'https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe'
$dotnetSha512 = '1E4789B5CAE57483BF4F2F1E8FE7580E0FEC466FB440EEFD39230765B2EED77F32BCBE661CA3BC68450446FFB082798C3E628A0388F53096A738A464BF13D58D'
$vcRedistUrl = 'https://aka.ms/vs/17/release/vc_redist.x64.exe'
$ffmpegUrl = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/autobuild-2026-12-11-12-45/ffmpeg-n9.1-34-g0cad0744d7-win64-gpl-9.1.zip'
$ffmpegSha256 = '0DFD56539A5745785A7B8977AEB4DA3785BBC07DE9BDDFDD16A5D405F00F4202'
$pythonUrl = 'https://www.nuget.org/api/v2/package/python/3.11.9'
$pythonSha256 = '9283876D58C017E0E846F95B490DA3BCA0FC0A6EE1134B2870677CFB7EEC3C67'
$llamaUrl = 'https://github.com/ggml-org/llama.cpp/releases/download/b12898/llama-b12898-bin-win-vulkan-x64.zip'
$llamaSha256 = '0AD82B72A0A45F3985CDC5F8E6B33E11C05625378B6C911596C659B11EE14B5A'

$directory = [IO.Path]::GetFullPath($Directory)
$downloads = Join-Path $directory ('.prerequisites-' + [guid]::NewGuid().ToString('N'))

function Get-Verified([string] $url, [string] $name, [string] $hash, [string] $algorithm = 'SHA256') {
    $path = Join-Path $downloads $name
    Write-Host "  Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $path -UseBasicParsing
    if ((Get-FileHash -LiteralPath $path -Algorithm $algorithm).Hash -ne $hash) { throw "Checksum mismatch for $name. The download was discarded." }
    return $path
}

# Extract selected entries of a ZIP archive, refusing paths that would escape the destination.
function Expand-Entries([string] $archive, [string] $destination, [scriptblock] $map) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $root = [IO.Path]::GetFullPath($destination).TrimEnd('\') + '\'
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name) { continue }
            $relative = & $map ($entry.FullName.Replace('\', '/'))
            if (-not $relative) { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $destination $relative))
            if (-not $target.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw "Unsafe archive path: $($entry.FullName)" }
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally { $zip.Dispose() }
}

function Test-DesktopRuntime {
    $shared = Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App'
    return [bool](Get-ChildItem -LiteralPath $shared -Directory -Filter '10.*' -ErrorAction SilentlyContinue)
}

try {
    if (-not (Test-Path -LiteralPath (Join-Path $directory 'MediaScissors.exe') -PathType Leaf)) { throw 'Run this installer from the MediaScissors folder.' }
    New-Item -ItemType Directory -Path $downloads | Out-Null

    Write-Host '[1/6] .NET 10 Desktop Runtime'
    if (Test-DesktopRuntime) { Write-Host '  Already installed.' }
    else {
        $installer = Get-Verified $dotnetUrl 'windowsdesktop-runtime.exe' $dotnetSha512 'SHA512'
        Write-Host '  Installing (Windows will ask for permission)...'
        $process = Start-Process -FilePath $installer -ArgumentList '/install', '/passive', '/norestart' -Wait -PassThru
        if ($process.ExitCode -notin 0, 3010) { throw ".NET Desktop Runtime setup failed with exit code $($process.ExitCode)." }
        if (-not (Test-DesktopRuntime)) { throw '.NET Desktop Runtime was not found after setup.' }
    }

    Write-Host '[2/6] Microsoft Visual C++ runtime'
    if (Test-Path -LiteralPath (Join-Path $env:SystemRoot 'System32\msvcp140.dll') -PathType Leaf) { Write-Host '  Already installed.' }
    else {
        # Microsoft publishes this installer only at a rolling URL, so verify its Microsoft signature instead of a fixed hash.
        $installer = Join-Path $downloads 'vc_redist.x64.exe'
        Write-Host "  Downloading $vcRedistUrl"
        Invoke-WebRequest -Uri $vcRedistUrl -OutFile $installer -UseBasicParsing
        $signature = Get-AuthenticodeSignature -LiteralPath $installer
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'The Visual C++ runtime installer is not validly signed by Microsoft.' }
        Write-Host '  Installing (Windows will ask for permission)...'
        $process = Start-Process -FilePath $installer -ArgumentList '/install', '/passive', '/norestart' -Wait -PassThru
        if ($process.ExitCode -notin 0, 1638, 3010) { throw "Visual C++ runtime setup failed with exit code $($process.ExitCode)." }
    }

    Write-Host '[3/6] FFmpeg 9.1'
    if ((Test-Path -LiteralPath (Join-Path $directory 'ffmpeg.exe')) -and (Test-Path -LiteralPath (Join-Path $directory 'ffprobe.exe'))) { Write-Host '  Already installed.' }
    else {
        $archive = Get-Verified $ffmpegUrl 'ffmpeg.zip' $ffmpegSha256
        Expand-Entries $archive $directory {
            param($name)
            if ($name -match '^[^/]+/bin/(ffmpeg|ffprobe)\.exe$') { return Split-Path -Leaf $name }
            if ($name -match '^[^/]+/LICENSE\.txt$') { return 'FFMPEG-LICENSE.txt' }
        }
    }

    Write-Host '[4/6] Python 3.11 and speech recognition packages'
    $runtime = Join-Path $directory 'runtime'
    $python = Join-Path $runtime 'python.exe'
    $sitePackages = Join-Path $runtime 'Lib\site-packages'
    if (Test-Path -LiteralPath (Join-Path $sitePackages 'faster_whisper') -PathType Container) { Write-Host '  Already installed.' }
    else {
        if (Test-Path -LiteralPath $runtime) { throw "An incomplete runtime folder exists: $runtime. Remove it yourself, then run this installer again." }
        $package = Get-Verified $pythonUrl 'python.zip' $pythonSha256
        $stagedRuntime = Join-Path $downloads 'runtime'
        Expand-Entries $package $stagedRuntime {
            param($name)
            if ($name -match '^tools/(include|libs|Lib/test|Lib/idlelib|Lib/tkinter|Lib/turtledemo)/') { return $null }
            if ($name -match '^tools/(.+)$') { return $Matches[1] }
        }
        # The pinned lock lists hashed Windows wheels; PyAV is skipped because recognition passes decoded PCM.
        $lock = Join-Path $directory 'requirements-recognition-win64.lock'
        if (-not (Test-Path -LiteralPath $lock -PathType Leaf)) { throw "Missing $lock. Extract the complete MediaScissors package." }
        $filteredLock = Join-Path $downloads 'requirements.lock'
        Get-Content -LiteralPath $lock | Where-Object { $_ -notmatch '^av==' } | Set-Content -LiteralPath $filteredLock -Encoding ASCII
        $pip = Get-ChildItem -LiteralPath (Join-Path $stagedRuntime 'Lib\ensurepip\_bundled') -Filter 'pip-*.whl' | Select-Object -First 1
        $env:PYTHONHOME = $stagedRuntime
        $env:PYTHONNOUSERSITE = '1'
        Remove-Item Env:PYTHONPATH -ErrorAction SilentlyContinue
        Write-Host '  Installing hash-locked packages from PyPI...'
        & (Join-Path $stagedRuntime 'python.exe') (Join-Path $pip.FullName 'pip') install --disable-pip-version-check --no-warn-script-location --no-deps --only-binary=:all: --require-hashes --target (Join-Path $stagedRuntime 'Lib\site-packages') -r $filteredLock
        if ($LASTEXITCODE -ne 0) { throw 'Installing the recognition packages failed.' }
        Move-Item -LiteralPath $stagedRuntime -Destination $runtime
    }

    Write-Host '[5/6] llama.cpp translation engine'
    $llama = Join-Path $directory 'llama'
    if (Test-Path -LiteralPath (Join-Path $llama 'llama-server.exe') -PathType Leaf) { Write-Host '  Already installed.' }
    else {
        $archive = Get-Verified $llamaUrl 'llama.zip' $llamaSha256
        Expand-Entries $archive $llama { param($name) return $name }
        if (-not (Test-Path -LiteralPath (Join-Path $llama 'llama-server.exe') -PathType Leaf)) { throw 'The llama.cpp archive did not contain llama-server.exe.' }
    }

    Write-Host '[6/6] Whisper small speech model'
    $modelTarget = Join-Path $directory 'models\faster-whisper-small'
    if ($SkipSpeechModel) { Write-Host '  Skipped; it will be downloaded on first recognition.' }
    elseif (Test-Path -LiteralPath (Join-Path $modelTarget 'model.bin') -PathType Leaf) { Write-Host '  Already installed.' }
    else {
        $env:PYTHONHOME = $runtime
        $env:PYTHONNOUSERSITE = '1'
        $env:HF_HUB_OFFLINE = '0'
        $env:HF_HUB_VERBOSITY = 'error'
        $env:HF_HUB_DISABLE_TELEMETRY = '1'
        $env:HF_HUB_DISABLE_PROGRESS_BARS = '1'
        Remove-Item Env:PYTHONPATH -ErrorAction SilentlyContinue
        Write-Host '  Downloading and verifying (about 480 MB)...'
        & $python -c 'import sys; sys.path.insert(0, sys.argv[1]); import recognize_voice; recognize_voice.download_model(sys.argv[2], lambda event: None)' $directory $modelTarget
        if ($LASTEXITCODE -ne 0) { throw 'Downloading the speech model failed.' }
    }

    if ($Gpu) {
        Write-Host 'Optional NVIDIA GPU runtime'
        if (Test-Path -LiteralPath (Join-Path $directory 'cuda\cublas64_12.dll') -PathType Leaf) { Write-Host '  Already installed.' }
        else {
            & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $directory 'install_gpu.ps1') -Directory $directory
            if ($LASTEXITCODE -ne 0) { throw 'Installing the NVIDIA GPU runtime failed.' }
        }
    }
    Write-Host 'All prerequisites are installed.' -ForegroundColor Green
    $exitCode = 0
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    $exitCode = 1
} finally {
    if (Test-Path -LiteralPath $downloads) { Remove-Item -LiteralPath $downloads -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $exitCode
