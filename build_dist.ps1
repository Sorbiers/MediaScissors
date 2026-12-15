param([switch] $Full, [switch] $StageOnly, [switch] $IncludeTranslationModel, [switch] $PublicPackage, [switch] $Archive)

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
    $dedicatedPython = Join-Path $buildPath 'recognition-venv\Scripts\python.exe'
    $python = if ($env:MEDIASCISSORS_PYTHON) { $env:MEDIASCISSORS_PYTHON } elseif ($env:AUDIOCUTTER_PYTHON) { $env:AUDIOCUTTER_PYTHON } elseif (Test-Path -LiteralPath $dedicatedPython -PathType Leaf) { $dedicatedPython } else { 'D:\phraseSplitter\.venv\Scripts\python.exe' }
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
    $runtimeSitePackages = Join-Path $runtimeLib 'site-packages'
    New-Item -ItemType Directory -Path $runtimeSitePackages -Force | Out-Null
    # Copy only pinned runtime distributions; exclude PyAV's separate FFmpeg DLLs.
    & $python (Join-Path $projectRoot 'tools\copy_recognition_packages.py') $sitePackages $runtimeSitePackages (Join-Path $projectRoot 'requirements-recognition.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Could not copy the pinned recognition dependencies. DIST was not changed.' }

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
    & (Join-Path $runtime 'python.exe') -c 'import importlib.util,sys,types; name=chr(97)+chr(118); assert importlib.util.find_spec(name) is None; sys.modules[name]=types.ModuleType(name); from faster_whisper import WhisperModel; WhisperModel(sys.argv[1], device=sys.argv[2], compute_type=sys.argv[3], local_files_only=True)' $modelDestination cpu int8
    if ($LASTEXITCODE -ne 0) { throw 'Bundled speech recognition verification failed; DIST was not changed.' }
    Write-Host 'Speech model loaded successfully.'
}

function Copy-FullTranslationRuntime([string] $destination) {
    if (-not (Test-Path -LiteralPath (Join-Path $destination 'llama\llama-server.exe') -PathType Leaf)) {
        throw 'The offline translation engine is missing. Run install_llama.ps1 before building.'
    }
    if ($IncludeTranslationModel -and -not $PublicPackage) {
    $translationModel = if ($env:MEDIASCISSORS_TRANSLATION_MODEL) { $env:MEDIASCISSORS_TRANSLATION_MODEL } else {
        'F:\LMStudio\lmstudio-community\Mistral-Small-3.2-24B-Instruct-2506-GGUF\Mistral-Small-3.2-24B-Instruct-2506-Q4_K_M.gguf'
    }
    if (-not (Test-Path -LiteralPath $translationModel -PathType Leaf)) {
        throw 'Offline GGUF translation model not found. Set MEDIASCISSORS_TRANSLATION_MODEL to the full path of a suitable GGUF model.'
    }
    $inputFile = Get-Item -LiteralPath $translationModel
    if ($inputFile.Extension -ne '.gguf' -or $inputFile.Length -lt 100000000) { throw 'The translation model must be a complete GGUF file.' }
    $stream = [IO.File]::OpenRead($inputFile.FullName)
    try {
        $magic = [byte[]]::new(4)
        if ($stream.Read($magic, 0, 4) -ne 4 -or [Text.Encoding]::ASCII.GetString($magic) -ne 'GGUF') { throw 'The translation model does not have a GGUF header.' }
    } finally { $stream.Dispose() }
    $folder = Join-Path $destination 'models\translation'
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    $target = Join-Path $folder 'model.gguf'
    Write-Host "Copying the offline translation model ($([math]::Round($inputFile.Length / 1GB, 1)) GB). This can take several minutes..."
    Copy-Item -LiteralPath $inputFile.FullName -Destination $target
    if ((Get-Item -LiteralPath $target).Length -ne $inputFile.Length) { throw 'The offline translation model copy is incomplete.' }
    Write-Host 'Verifying the translation model copy...'
    if ((Get-FileHash -LiteralPath $inputFile.FullName -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash) {
        throw 'The offline translation model copy failed verification.'
    }
    $compactModel = if ($env:MEDIASCISSORS_COMPACT_MODEL) { $env:MEDIASCISSORS_COMPACT_MODEL } else { Join-Path $distPath 'models\translation\Qwen3.5-4B-Q4_K_M.gguf' }
    if ($env:MEDIASCISSORS_COMPACT_MODEL -and -not (Test-Path -LiteralPath $compactModel -PathType Leaf)) { throw 'MEDIASCISSORS_COMPACT_MODEL does not point to a file.' }
    if (Test-Path -LiteralPath $compactModel -PathType Leaf) {
        $compactFile = Get-Item -LiteralPath $compactModel
        if ($compactFile.Extension -ne '.gguf' -or $compactFile.Length -lt 100000000) { throw 'The compact translation model must be a complete GGUF file.' }
        $compactStream = [IO.File]::OpenRead($compactFile.FullName)
        try {
            $magic = [byte[]]::new(4)
            if ($compactStream.Read($magic, 0, 4) -ne 4 -or [Text.Encoding]::ASCII.GetString($magic) -ne 'GGUF') { throw 'The compact model does not have a GGUF header.' }
        } finally { $compactStream.Dispose() }
        $compactTarget = Join-Path $folder 'Qwen3.5-4B-Q4_K_M.gguf'
        Write-Host 'Copying and verifying the optional compact translation model...'
        Copy-Item -LiteralPath $compactModel -Destination $compactTarget
        if ((Get-FileHash -LiteralPath $compactModel -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $compactTarget -Algorithm SHA256).Hash) {
            throw 'The compact model copy failed verification.'
        }
    }
    }
    $cudaSource = if ($env:MEDIASCISSORS_CUDA_DIR) { $env:MEDIASCISSORS_CUDA_DIR } elseif (Test-Path -LiteralPath (Join-Path $projectRoot 'tools\cuda\cublas64_12.dll')) {
        Join-Path $projectRoot 'tools\cuda'
    } else { Join-Path $projectRoot 'build\cuda-test' }
    $cudaFiles = @('cublas64_12.dll', 'cublasLt64_12.dll', 'cudnn64_9.dll', 'cudnn_ops64_9.dll', 'cudnn_cnn64_9.dll', 'cudnn_adv64_9.dll', 'cudnn_graph64_9.dll', 'cudnn_heuristic64_9.dll', 'cudnn_engines_precompiled64_9.dll', 'cudnn_engines_runtime_compiled64_9.dll')
    foreach ($name in $cudaFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $cudaSource $name) -PathType Leaf)) {
            throw 'The CUDA runtime is missing. Set MEDIASCISSORS_CUDA_DIR to the folder containing the CUDA 12/cuDNN 9 DLLs.'
        }
    }
    Write-Host 'Bundling the NVIDIA speech-recognition runtime...'
    $cudaTarget = Join-Path $destination 'cuda'
    New-Item -ItemType Directory -Path $cudaTarget -Force | Out-Null
    foreach ($name in $cudaFiles) { Copy-Item -LiteralPath (Join-Path $cudaSource $name) -Destination $cudaTarget }
    $vcDir = if ($env:MEDIASCISSORS_VC_DIR) { $env:MEDIASCISSORS_VC_DIR } else { Join-Path $env:SystemRoot 'System32' }
    foreach ($name in @('vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll')) {
        $source = Join-Path $vcDir $name
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "The Visual C++ runtime DLL is missing: $source" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $destination 'llama')
    }
}

function Preserve-TranslationModels([string] $previous, [string] $destination) {
    $oldFolder = Join-Path $previous 'models\translation'
    if (-not (Test-Path -LiteralPath $oldFolder -PathType Container)) { return }
    $newFolder = Join-Path $destination 'models\translation'
    New-Item -ItemType Directory -Path $newFolder -Force | Out-Null
    foreach ($model in Get-ChildItem -LiteralPath $oldFolder -File -Filter '*.gguf') {
        if (($model.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Cannot safely preserve a linked model: $($model.FullName)" }
        $target = Join-Path $newFolder $model.Name
        if (Test-Path -LiteralPath $target) {
            Write-Host "Verifying existing model $($model.Name)..."
            if ((Get-Item -LiteralPath $target).Length -ne $model.Length -or
                (Get-FileHash -LiteralPath $model.FullName -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash) {
                throw "A different model already exists in DIST: $($model.Name). Move it to a safe location before building."
            }
        } else {
            Write-Host "Preserving existing model $($model.Name)..."
            Copy-Item -LiteralPath $model.FullName -Destination $target
            if ((Get-Item -LiteralPath $target).Length -ne $model.Length -or
                (Get-FileHash -LiteralPath $model.FullName -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash) { throw "Could not preserve $($model.Name)." }
        }
    }
}

try {
    if ($PublicPackage -and (-not $Full -or -not $StageOnly)) { throw 'PublicPackage requires Full and StageOnly; it cannot replace DIST.' }
    if ($Archive -and -not $PublicPackage) { throw 'Archive requires PublicPackage.' }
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
        & dotnet publish (Join-Path $projectRoot 'MediaScissors.csproj') -c Release -r win-x64 --self-contained true -o $stagePath -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:RuntimeFrameworkVersion=10.0.16 -p:NuGetAudit=false
    }
    else {
        Write-Host 'Publishing the Release build...'
        & dotnet publish (Join-Path $projectRoot 'MediaScissors.csproj') -c Release --self-contained false -o $stagePath -p:NuGetAudit=false
    }
    if ($LASTEXITCODE -ne 0) { throw 'Release publish failed; the existing DIST folder was not changed.' }
    $cliStage = Join-Path $stagePath '_cli-publish'
    Write-Host 'Publishing the console application...'
    if ($Full) {
        & dotnet publish (Join-Path $projectRoot 'cli\MediaScissors.Cli.csproj') -c Release -r win-x64 --self-contained true -o $cliStage -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:RuntimeFrameworkVersion=10.0.16 -p:NuGetAudit=false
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
    Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $stagePath 'README.md')
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs\THIRD-PARTY-SOURCES.md') -Destination (Join-Path $stagePath 'THIRD-PARTY-SOURCES.md')
    foreach ($name in @('FFMPEG-LICENSE.txt', 'FFMPEG-README.txt')) {
        $notice = Join-Path (Join-Path $projectRoot 'tools') $name
        if (Test-Path -LiteralPath $notice -PathType Leaf) { Copy-Item -LiteralPath $notice -Destination $stagePath }
    }
    if ($Full) {
        Write-Host 'Bundling Python, speech recognition dependencies, and the cached small model...'
        Copy-FullRecognitionRuntime $stagePath
        Copy-FullTranslationRuntime $stagePath
    }

    if (-not $PublicPackage) { Preserve-TranslationModels $distPath $stagePath }


    if ($StageOnly) {
        if ($Archive) {
            $requiredPublic = @('MediaScissors.exe', 'MediaScissors.Cli.exe', 'ffmpeg.exe', 'ffprobe.exe', 'runtime\python.exe', 'models\faster-whisper-small\model.bin', 'llama\llama-server.exe', 'cuda\cublas64_12.dll', 'FFMPEG-LICENSE.txt', 'FFMPEG-README.txt', 'THIRD-PARTY-SOURCES.md')
            foreach ($name in $requiredPublic) { if (-not (Test-Path -LiteralPath (Join-Path $stagePath $name) -PathType Leaf)) { throw "Public package is missing $name" } }
            if (Get-ChildItem -LiteralPath $stagePath -Filter '*.gguf' -File -Recurse) { throw 'Public package unexpectedly contains a translation model.' }
            if (Test-Path -LiteralPath (Join-Path $stagePath 'runtime\Lib\site-packages\av')) { throw 'Public package unexpectedly contains PyAV.' }
            $archivePath = Join-Path $buildPath ('MediaScissors-portable-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.zip')
            Write-Host "Creating portable archive: $archivePath"
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::CreateFromDirectory($stagePath, $archivePath, [IO.Compression.CompressionLevel]::Fastest, $false)
            $zip = [IO.Compression.ZipFile]::OpenRead($archivePath)
            try {
                $entries = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
                foreach ($name in $requiredPublic) { if ($name.Replace('\', '/') -notin $entries) { throw "Archive is missing $name" } }
                if (@($entries | Where-Object { $_ -match '(?i)\.gguf$|^runtime/Lib/site-packages/(av/|av\.libs/|av-[^/]+/)' }).Count) { throw 'Archive contains a forbidden translation model or PyAV.' }
            } finally { $zip.Dispose() }
            $hash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
            [IO.File]::WriteAllText($archivePath + '.sha256', ($hash + '  ' + [IO.Path]::GetFileName($archivePath) + "`n"), [Text.UTF8Encoding]::new($false))
            Write-Host "Portable archive and SHA-256: $archivePath"
        }
        Write-Host "Verified build retained at: $stagePath"
        exit 0
    }

    if (-not (Test-Path -LiteralPath $distPath)) { New-Item -ItemType Directory -Path $distPath | Out-Null }
    $distItem = Get-Item -LiteralPath $distPath -Force
    if (-not $distItem.PSIsContainer -or ($distItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        -not (Resolve-Path -LiteralPath $distPath).Path.Equals($distPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw "DIST must be a normal folder: $distPath"
    }
    $running = Get-Process -Name MediaScissors,MediaScissors.Cli,AudioCutter,AudioCutter.Cli -ErrorAction SilentlyContinue | Where-Object { $_.Path -in $knownExecutables }
    if ($running) { throw 'Close MediaScissors or wait for the CLI running from DIST before replacing the distribution.' }
    $backupPath = [IO.Path]::GetFullPath((Join-Path $buildPath ('dist-backup-' + [guid]::NewGuid().ToString('N'))))
    if (-not $backupPath.StartsWith($buildPath.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $backupPath)) {
        throw 'Invalid or occupied distribution backup path.'
    }
    $stageItem = Get-Item -LiteralPath $stagePath -Force
    if (-not $stageItem.PSIsContainer -or ($stageItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        -not (Resolve-Path -LiteralPath $stagePath).Path.Equals($stagePath, [StringComparison]::OrdinalIgnoreCase)) {
        throw "The staged build must be a normal folder: $stagePath"
    }
    Write-Host "Replacing $distPath with the staged build..."
    [IO.Directory]::Move($distPath, $backupPath)
    try { [IO.Directory]::Move($stagePath, $distPath) }
    catch {
        if (-not (Test-Path -LiteralPath $distPath)) {
            try { [IO.Directory]::Move($backupPath, $distPath) }
            catch { throw "Could not restore DIST automatically. The previous distribution is retained at $backupPath. $($_.Exception.Message)" }
        }
        throw
    }
    try {
        Remove-ContentsSafely $backupPath $backupPath
        Remove-Item -LiteralPath $backupPath -Force
    }
    catch { Write-Warning "The old distribution is retained at $backupPath. Remove it after verifying the new DIST. $($_.Exception.Message)" }
    Write-Host "Production build is ready: $distExe"
    exit 0
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if (Test-Path -LiteralPath $stagePath) { Write-Host "Staged files, if any, were retained at $stagePath" }
    exit 1
}
