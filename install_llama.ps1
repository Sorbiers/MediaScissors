$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot 'tools\llama'
$zip = Join-Path $PSScriptRoot 'build\llama-b12898-win-vulkan-x64.zip'
$url = 'https://github.com/ggml-org/llama.cpp/releases/download/b12898/llama-b12898-bin-win-vulkan-x64.zip'
$sha256 = '0AD82B72A0A45F3985CDC5F8E6B33E11C05625378B6C911596C659B11EE14B5A'
if (Test-Path -LiteralPath $target) { throw "The runtime folder already exists: $target" }
New-Item -ItemType Directory -Path (Split-Path -Parent $zip) -Force | Out-Null
if (-not (Test-Path -LiteralPath $zip)) { Invoke-WebRequest -Uri $url -OutFile $zip }
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $sha256) { throw 'The llama.cpp archive checksum did not match.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entry in $archive.Entries) {
        if ($entry.FullName -match '(^/|^[A-Za-z]:|(^|/)\.\.(/|$))') { throw 'Unsafe archive path.' }
    }
} finally { $archive.Dispose() }
Expand-Archive -LiteralPath $zip -DestinationPath $target
if (-not (Test-Path -LiteralPath (Join-Path $target 'llama-server.exe') -PathType Leaf)) { throw 'The llama.cpp archive did not contain llama-server.exe.' }
Write-Host "Offline translation engine installed: $target"
