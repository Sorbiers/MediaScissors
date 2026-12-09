param([switch] $Full, [switch] $StageOnly)

$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$distPath = [IO.Path]::GetFullPath((Join-Path $projectRoot 'DIST'))
$buildPath = [IO.Path]::GetFullPath((Join-Path $projectRoot 'build'))
$stagePath = [IO.Path]::GetFullPath((Join-Path $buildPath ('dist-stage-' + [guid]::NewGuid().ToString('N'))))

function Remove-ContentsSafely([string] $directory, [string] $allowedRoot) {
    $prefix = [IO.Path]::GetFullPath($allowedRoot).TrimEnd('\') + '\'
    foreach ($item in Get-ChildItem -LiteralPath $directory -Force) {
        $target = [IO.Path]::GetFullPath($item.FullName)
        if (-not $target.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to remove a path outside $allowedRoot : $target"
        }
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            if ($item.PSIsContainer) { [IO.Directory]::Delete($target, $false) }
            else { [IO.File]::Delete($target) }
        }
        elseif ($item.PSIsContainer) {
            Remove-ContentsSafely $target $allowedRoot
            Remove-Item -LiteralPath $target -Force
        }
        else { Remove-Item -LiteralPath $target -Force }
    }
}

function Copy-FullRecognitionRuntime([string] $destination) {
    $python = if ($env:MEDIASCISSORS_PYTHON) { $env:MEDIASCISSORS_PYTHON } elseif ($env:AUDIOCUTTER_PYTHON) { $env:AUDIOCUTTER_PYTHON } else { 'D:\phraseSplitter\.venv\Scripts\python.exe' }
    if (-not (Test-Path -LiteralPath $python -PathType Leaf)) { throw "Python environment not found: $python. Set MEDIASCISSORS_PYTHON to the phrase splitter virtual environment." }
    $pythonInfoJson = & $python -c 'import json,sys; print(json.dumps(dict(base=sys.base_prefix,prefix=sys.prefix,version=sys.winver)))'
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the Python environment.' }
    $pythonInfo = $pythonInfoJson | ConvertFrom-Json
    $pythonBase = [IO.Path]::GetFullPath($pythonInfo.base)
    $sitePackages = Join-Path $pythonInfo.prefix 'Lib\site-packages'
    foreach ($path in @((Join-Path $pythonBase 'python.exe'), (Join-Path $pythonBase 'Lib'), (Join-Path $pythonBase 'DLLs'), (Join-Path $sitePackages 'faster_whisper'))) {
        if (-not (Test-Path -LiteralPath $path)) { throw "Required Python component is missing: $path" }
    }
    $pythonDll = 'python' + $pythonInfo.version.Replace('.', '') + '.dll'
    if (-not (Test-Path -LiteralPath (Join-Path $pythonBase $pythonDll))) { throw "Missing Python runtime DLL: $pythonDll" }

    $runtime = Join-Path $destination 'runtime'
    $runtimeLib = Join-Path $runtime 'Lib'
    New-Item -ItemType Directory -Path $runtimeLib -Force | Out-Null
    foreach ($name in @('python.exe', 'python3.dll', $pythonDll, 'vcruntime140.dll', 'vcruntime140_1.dll', 'LICENSE.txt')) {
        $path = Join-Path $pythonBase $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Copy-Item -LiteralPath $path -Destination $runtime }
    }
    Copy-Item -LiteralPath (Join-Path $pythonBase 'DLLs') -Destination $runtime -Recurse
    Get-ChildItem -LiteralPath (Join-Path $pythonBase 'Lib') -Force |
        Where-Object { $_.Name -notin @('site-packages', '__pycache__') } |
        Copy-Item -Destination $runtimeLib -Recurse
    Copy-Item -LiteralPath $sitePackages -Destination (Join-Path $runtimeLib 'site-packages') -Recurse

    if ($env:MEDIASCISSORS_MODEL) { $modelSource = $env:MEDIASCISSORS_MODEL }
    elseif ($env:AUDIOCUTTER_MODEL) { $modelSource = $env:AUDIOCUTTER_MODEL }
    else {
        $hub = if ($env:HF_HUB_CACHE) { $env:HF_HUB_CACHE } elseif ($env:HF_HOME) { Join-Path $env:HF_HOME 'hub' } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.cache\huggingface\hub' }
        $repository = Join-Path $hub 'models--Systran--faster-whisper-small'
        $ref = Join-Path $repository 'refs\main'
        if (-not (Test-Path -LiteralPath $ref -PathType Leaf)) { throw 'The faster-whisper small model is not cached. Set MEDIASCISSORS_MODEL to a downloaded model folder.' }
        $revision = (Get-Content -LiteralPath $ref -Raw).Trim()
        if ($revision -notmatch '^[a-fA-F0-9]{40}$') { throw 'The cached model revision is invalid.' }
        $modelSource = Join-Path (Join-Path $repository 'snapshots') $revision
    }
    $modelDestination = Join-Path $destination 'models\faster-whisper-small'
    New-Item -ItemType Directory -Path $modelDestination -Force | Out-Null
    foreach ($name in @('config.json', 'model.bin', 'tokenizer.json', 'vocabulary.txt')) {
        $sourceFile = Join-Path $modelSource $name
        if (-not (Test-Path -LiteralPath $sourceFile -PathType Leaf)) { throw "Speech model file is missing: $sourceFile" }
        # Copy file contents, rather than retaining cache symlinks pointing outside the package.
        [IO.File]::Copy($sourceFile, (Join-Path $modelDestination $name), $false)
    }
    if ((Get-Item -LiteralPath (Join-Path $modelDestination 'model.bin')).Length -lt 1000000) { throw 'The copied speech model is incomplete.' }
    $env:PYTHONHOME = $runtime
    $env:PYTHONNOUSERSITE = '1'
    $env:HF_HUB_OFFLINE = '1'
    Remove-Item Env:PYTHONPATH -ErrorAction SilentlyContinue
    Write-Host 'Checking the bundled model and recognition runtime offline...'
    & (Join-Path $runtime 'python.exe') -c 'import sys; from faster_whisper import WhisperModel; WhisperModel(sys.argv[1], device=sys.argv[2], compute_type=sys.argv[3], local_files_only=True)' $modelDestination cpu int8
    if ($LASTEXITCODE -ne 0) { throw 'Bundled speech recognition verification failed; DIST was not changed.' }
    Write-Host 'Speech model loaded successfully.'
}

try {
    if (-not $distPath.Equals((Join-Path $projectRoot 'DIST'), [StringComparison]::OrdinalIgnoreCase) -or
        -not $stagePath.StartsWith($buildPath.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Build paths are outside the project.'
    }
    if (Test-Path -LiteralPath $buildPath) {
        $buildItem = Get-Item -LiteralPath $buildPath -Force
        if (-not $buildItem.PSIsContainer -or ($buildItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            -not (Resolve-Path -LiteralPath $buildPath).Path.Equals($buildPath, [StringComparison]::OrdinalIgnoreCase)) {
            throw "The build folder must be a normal folder: $buildPath"
        }
    }
    if (Test-Path -LiteralPath $distPath) {
        $distItem = Get-Item -LiteralPath $distPath -Force
        if (-not $distItem.PSIsContainer -or ($distItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "DIST must be a normal folder, not a link: $distPath"
        }
        if (-not (Resolve-Path -LiteralPath $distPath).Path.Equals($distPath, [StringComparison]::OrdinalIgnoreCase)) {
            throw "DIST resolved to an unexpected location: $distPath"
        }
    }
    $distExe = Join-Path $distPath 'MediaScissors.exe'
    $distCliExe = Join-Path $distPath 'MediaScissors.Cli.exe'
    $knownExecutables = @($distExe, $distCliExe, (Join-Path $distPath 'AudioCutter.exe'), (Join-Path $distPath 'AudioCutter.Cli.exe'))
    $running = Get-Process -Name MediaScissors,MediaScissors.Cli,AudioCutter,AudioCutter.Cli -ErrorAction SilentlyContinue | Where-Object { $_.Path -in $knownExecutables }
    if ($running -and -not $StageOnly) { throw 'Close MediaScissors or Audio Cutter, or wait for the CLI running from DIST before building.' }

    New-Item -ItemType Directory -Path $stagePath -Force | Out-Null
    if ($Full) {
        Write-Host 'Publishing a self-contained Windows x64 executable...'
        & dotnet publish (Join-Path $projectRoot 'MediaScissors.csproj') -c Release -r win-x64 --self-contained true -o $stagePath -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:NuGetAudit=false
    }
    else {
        Write-Host 'Publishing the Release build...'
        & dotnet publish (Join-Path $projectRoot 'MediaScissors.csproj') -c Release --self-contained false -o $stagePath -p:NuGetAudit=false
    }
    if ($LASTEXITCODE -ne 0) { throw 'Release publish failed; the existing DIST folder was not changed.' }
    $cliStage = Join-Path $stagePath '_cli-publish'
    Write-Host 'Publishing the console application...'
    if ($Full) {
        & dotnet publish (Join-Path $projectRoot 'cli\MediaScissors.Cli.csproj') -c Release -r win-x64 --self-contained true -o $cliStage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:NuGetAudit=false
    }
    else {
        & dotnet publish (Join-Path $projectRoot 'cli\MediaScissors.Cli.csproj') -c Release --self-contained false -o $cliStage -p:NuGetAudit=false
    }
    if ($LASTEXITCODE -ne 0) { throw 'Console publish failed; the existing DIST folder was not changed.' }
    $cliFiles = @('MediaScissors.Cli.exe')
    if (-not $Full) { $cliFiles += @('MediaScissors.Cli.dll', 'MediaScissors.Cli.deps.json', 'MediaScissors.Cli.runtimeconfig.json') }
    foreach ($name in $cliFiles) {
        $path = Join-Path $cliStage $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Console publish is missing $name; DIST was not changed." }
        Copy-Item -LiteralPath $path -Destination $stagePath
    }
    Remove-ContentsSafely $cliStage $stagePath
    Remove-Item -LiteralPath $cliStage -Force
    $required = @('MediaScissors.exe', 'MediaScissors.Cli.exe', 'ffmpeg.exe', 'ffprobe.exe', 'recognize_voice.py', 'install_gpu.bat', 'install_gpu.ps1')
    if (-not $Full) { $required += @('MediaScissors.dll', 'MediaScissors.runtimeconfig.json') }
    foreach ($name in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $stagePath $name) -PathType Leaf)) { throw "Publish is missing $name; DIST was not changed." }
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE') -Destination (Join-Path $stagePath 'LICENSE.txt')
    foreach ($name in @('FFMPEG-LICENSE.txt', 'FFMPEG-README.txt')) {
        $notice = Join-Path (Join-Path $projectRoot 'tools') $name
        if (Test-Path -LiteralPath $notice -PathType Leaf) { Copy-Item -LiteralPath $notice -Destination $stagePath }
    }
    if ($Full) {
        Write-Host 'Bundling Python, speech recognition dependencies, and the cached small model...'
        Copy-FullRecognitionRuntime $stagePath
    }

    if ($StageOnly) {
        Write-Host "Verified build retained at: $stagePath"
        exit 0
    }

    if (-not (Test-Path -LiteralPath $distPath)) { New-Item -ItemType Directory -Path $distPath | Out-Null }
    $distItem = Get-Item -LiteralPath $distPath -Force
    if (-not $distItem.PSIsContainer -or ($distItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        -not (Resolve-Path -LiteralPath $distPath).Path.Equals($distPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw "DIST must be a normal folder: $distPath"
    }
    Write-Host "Emptying $distPath and copying the production build..."
    Remove-ContentsSafely $distPath $distPath
    Get-ChildItem -LiteralPath $stagePath -Force | Copy-Item -Destination $distPath -Recurse -Force
    Remove-ContentsSafely $stagePath $stagePath
    Remove-Item -LiteralPath $stagePath -Force
    Write-Host "Production build is ready: $distExe"
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if (Test-Path -LiteralPath $stagePath) { Write-Host "Staged files, if any, were retained at $stagePath" }
    exit 1
}
