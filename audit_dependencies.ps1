param([string] $Python = $env:MEDIASCISSORS_PYTHON)
$ErrorActionPreference = 'Stop'
if (-not $Python) { $Python = 'D:\phraseSplitter\.venv\Scripts\python.exe' }
if (-not (Test-Path -LiteralPath $Python -PathType Leaf)) { throw 'Set MEDIASCISSORS_PYTHON to a Python environment with pip-audit installed.' }
Write-Host 'Checking .NET dependencies (requires network access)...'
$dotnetOutput = & dotnet list (Join-Path $PSScriptRoot 'MediaScissors.csproj') package --vulnerable --include-transitive 2>&1
$dotnetExit = $LASTEXITCODE
$dotnetOutput | ForEach-Object { Write-Host $_ }
if ($dotnetExit -ne 0 -or ($dotnetOutput -join "`n") -match 'NU1900|NU1301|error\s+NU\d+') { throw '.NET dependency audit could not be completed.' }
if (($dotnetOutput -join "`n") -match 'has the following vulnerable packages|Severity\s+Advisory') { throw '.NET dependency audit reported vulnerable packages.' }
& $Python -m pip_audit --version
if ($LASTEXITCODE -ne 0) { throw 'Install pip-audit in the audit environment before running this check.' }
Write-Host 'Checking pinned Python dependencies (requires network access)...'
& $Python -m pip_audit --disable-pip --no-deps -r (Join-Path $PSScriptRoot 'requirements-recognition-win64.lock')
if ($LASTEXITCODE -ne 0) { throw 'Python dependency audit found vulnerabilities or could not be completed.' }
Write-Host 'Dependency audit completed. Also review the bundled FFmpeg and llama.cpp advisories.'
