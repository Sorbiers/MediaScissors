$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($PSScriptRoot)
$venv = Join-Path $root 'build\recognition-venv'
if (Test-Path -LiteralPath $venv) { throw "The environment already exists: $venv. Remove or rename it yourself before creating a new one." }
Write-Host 'Creating a dedicated, hash-verified Python 3.11 recognition environment...'
& py -3.11 -m venv $venv
if ($LASTEXITCODE -ne 0) { throw 'Could not create the Python 3.11 environment.' }
$python = Join-Path $venv 'Scripts\python.exe'
& $python -m pip install --require-hashes -r (Join-Path $root 'requirements-recognition-win64.lock')
if ($LASTEXITCODE -ne 0) { throw 'Installing the locked recognition dependencies failed.' }
Write-Host "Ready. The build scripts will automatically use $python."
