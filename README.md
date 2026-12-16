# MediaScissors

MediaScissors is a Windows app for cutting audio and video, recognizing speech, and extracting video frames.

![MediaScissors waveform and cutting windows](docs/screenshot.jpg)

## Download and run

Download the Windows x64 package from [Releases](https://github.com/Sorbiers/MediaScissors/releases) and extract the entire ZIP to a writable folder. The package contains only MediaScissors itself. Before the first start, run `install_prerequisites.bat` in that folder once; it downloads and installs:

- the .NET 10 Desktop Runtime and the Microsoft Visual C++ runtime, if they are not installed yet (Windows asks for permission);
- FFmpeg 9.1, a Python 3.11 runtime with the speech recognition packages, and the llama.cpp translation engine, into the MediaScissors folder;
- the Whisper small speech model (about 480 MB).

Every download is pinned to an exact version and verified by SHA-256 (the Visual C++ runtime, published only at a rolling URL, by its Microsoft signature). Run `install_prerequisites.bat --gpu` to also install the optional NVIDIA CUDA runtime for faster recognition. The installer skips components that are already present, so it can be run again after an interrupted download. If the speech model is missing, the first recognition downloads it. After installation, recognition and translation work offline. Releases up to 3.2 use the previous name, Audio Cutter.

Open a file with **Load file**, drop it onto the window, or pass its path as a command-line argument:

```powershell
.\MediaScissors.exe "D:\path to audio\recording.mp4"
```

Click the app title to open **About**, including the version, project links, and donation link.

## Command-line batch processing

`MediaScissors.Cli.exe` runs without opening a window. It splits an MP4 at pauses, recognizes speech, and exports the fragments to the specified folder:

```powershell
.\DIST\MediaScissors.Cli.exe --input "D:\videos\recording.mp4" --output "D:\audio\fragments"
```

By default it writes MP3s at the closest supported bitrate to the source audio, preserving recognized text in the Title tag. Filenames use the original alphabet and spaces, with Windows-invalid characters removed or replaced. A fragment without recognized speech gets a fallback name. Existing files are not overwritten; duplicates receive numbered suffixes.

Use `--pause 0.3` to set a minimum silence in seconds, `--language uk` to select a recognition language, and `--device cpu` or `--device cuda` to choose the processor. `--bitrate 192` sets an MP3 audio bitrate in kbps. Optional `--format mp4` exports video instead, or `--format both` exports both; MP4 video and audio bitrates default to the reported source bitrates when available. `--video-bitrate` overrides the video bitrate in kbps. Both MP3 audio and MP4 video are re-encoded. Use `--transliterate` or `--underscores` to change filename style. See `--help` for all options and exit codes.

## Cutting and playback

- Drag a segment or its colored edges to move or resize it. In **Multiple segments** mode, each segment has an editable name and its own controls. Select a row to bring an overlapping segment forward. Turning the mode off asks before keeping only the first segment.
- Double-click a segment to play it, or right-click it for **Play segment**, **Save as**, and **Remove segment**. Press Delete to remove the current segment when a text field is not focused.
- In Multiple mode, press **Insert** to add a segment, or **Enter** / **Space** to play or stop the current segment. Shortcuts do not take over text fields or buttons. New segments use the gap after the selection, or the first available gap, with a minimum length of 20 ms and a maximum of 5 seconds. If no gap is large enough, no segment is added.
- **Play** starts at the beginning; its button changes to **Stop** during playback. **Play current** plays or stops the active segment.
- In Multiple mode, use the checkboxes to choose segments for batch playback and saving. **Play all selected** plays checked segments in chronological order; **Play all segments** plays every segment regardless of its checkbox. Either sequence can be stopped with the same button.
- The active row is marked **Current** independently of its checkbox. The footer shows the selected segments' combined duration and an estimated MP3 size at the chosen bitrate; tags, cover art and encoding overhead can make the files larger.
- Use the mouse wheel or the − / + buttons to zoom, **Fit** to show the whole file, and the horizontal scrollbar or Shift + wheel to move around when zoomed.
- **Save selected (N) as…** lets you save checked segments as separate files or merge them in chronological order, as MP3 or (for video sources) MP4. In single mode **Save current segment as…** uses the current segment. The count updates as segments are checked, and batch exports avoid overwriting existing files. Merged exports show progress and can be canceled.
- In the save dialog, **Change speed** applies a 0.25×–4× speed to the selected segments while preserving audio pitch. Choose **Time-lapse video** to capture one source frame at a chosen interval and encode it at the selected FPS; time-lapse output has no audio. Both options work for separate files or merged segments and show an approximate output duration.
- **Append to timeline…** adds an MP3 or MP4 after the current timeline while keeping existing segments. The app warns about temporary space and re-encoding before it starts, shows progress, and allows cancellation. Original files remain unchanged. Audio-only timelines are decoded to PCM; timelines containing video are re-encoded to H.264/AAC, and audio-only portions show a black picture. Appending again rebuilds from the original files instead of repeatedly encoding the previous temporary file.
- **Auto split by pause** detects silence and creates segments around speech, retaining approximately 100 ms at clip boundaries. Set **Pause (s)** to `auto` for an estimated threshold or enter a minimum pause in seconds (0.001–86400). Splitting asks before replacing existing segments.
- **Name segments from speech** uses multilingual Whisper small to fill segment names. Choose automatic language detection or one of its 99 supported languages. The ⓘ button shows model and last-run details. Review the results before saving; segments with no recognized text keep their names.
- **Edit tags** edits the selected segment's title, artist, and album. Recognized speech fills the title; changing it also updates the filename used by the naming options or mask.
- **Subtitles…** opens an editor for the entire source or the current segment. Recognize speech, edit the start/end times and original text, add or remove lines, and optionally translate between languages in the speech language list. Language coverage and translation quality depend on the selected local model. Recognition and translation show progress and elapsed time and can be canceled; translated lines appear as they are completed. Translation uses small batches, retries individual lines after incomplete responses, and marks any lines it still cannot translate; **Find skipped** locates them. If empty lines remain, saving asks whether to omit them or return to editing. Choose Original or Translation at the bottom and save an SRT or WebVTT file, or save an MP4 with a selectable subtitle track. **Burn subtitles into video** instead draws text permanently on the picture. For a segment, times and the exported video start at zero. Video is re-encoded using the same settings as the existing video export. Subtitle and translation text should be reviewed before saving.

- For files containing a ComfyUI prompt graph, the app displays prompt text and model names found in the embedded metadata. Drag the handle below the prompt to change its height.
- Expand **Video preview and boundary frames** for a live preview and the first and last frame of the played interval. Drag the handle below the images to resize them together. Selecting or resizing a segment updates its still and boundary images. Right-click a boundary image to save it as a PNG at the video's original resolution. Right-click a waveform segment and choose **Save as video** to export it as MP4; video is re-encoded for accurate cuts.
- Right-click a video segment and choose **Save index picture** to create a PNG grid using a picture count, an interval, or comma-separated timestamps in milliseconds relative to the segment. Set the columns, tile width, and optional timestamps. The grid is limited to 500 pictures and 64 megapixels. **Save all frames** exports every decoded frame in the segment as a full-resolution PNG into a new folder. Both operations show progress and can be canceled; partial frame exports remain in the new folder.

Offline translation uses llama.cpp and a separate GGUF model. The downloadable distribution does **not** include a translation model. For a smaller option, download [Qwen3.5 4B Q4_K_M](https://huggingface.co/lmstudio-community/Qwen3.5-4B-GGUF/blob/main/Qwen3.5-4B-Q4_K_M.gguf) (about 2.52 GiB), place it in `models\translation` beside `MediaScissors.exe`, and use **Choose GGUF** if it is not selected automatically. Alternatively, use [Mistral Small 3.2 24B Q4_K_M](https://huggingface.co/lmstudio-community/Mistral-Small-3.2-24B-Instruct-2506-GGUF) (about 13.3 GiB), or another local instruction model. Existing local translation models in `DIST` are preserved when rebuilding. Mistral may give better results but requires substantially more memory; check translations before publishing.

Choose **Offline GGUF only** or leave the mode on **Auto**. Auto uses a selected LM Studio model when available and falls back to the GGUF model if its server is unavailable. With no LM Studio model selected it uses the offline model directly. **Prefer GPU** is enabled by default: llama.cpp automatically offloads what fits; LM Studio models already loaded keep their existing device settings. Translation runs locally and can be canceled. Changing the range in the subtitle editor takes effect on the next recognition, so existing edits are not silently discarded.

To use an LM Studio model instead, start its local server on `127.0.0.1:1234`, click **Refresh models**, and select an instruction model. LM Studio is optional and is not included in the distribution.

The source audio bitrate is displayed when available. Choose a fixed MP3 bitrate from 32 to 320 kbps or **Source** to approximate it using the closest supported MP3 constant bitrate. Lower bitrates produce smaller files with more quality loss. MP4 audio must be encoded to MP3, and MP3 fragments are also re-encoded. A variable-bitrate source is approximated using its reported average bitrate.

## Settings

Use the gear button to save preferences for recognition and filenames, the save destination, and the default pause. Settings persist between runs; the last open and save folders are tracked separately during the current session. If MediaScissors has no settings yet, it reads existing Audio Cutter settings; saving preferences writes them under the new app name.

MP3 tagging is enabled by default and can be disabled in settings. Set default artist and album there; an explicitly selected recognition language takes precedence over the default album, and each fragment's tag editor can override both. Exports discard metadata and chapters from the source, then write the chosen tags. FFmpeg may add its own encoder identification.

For MP4 sources, **Use the first video frame as MP3 cover art** optionally embeds a still image in the MP3. The option requires MP3 tagging to be enabled.

Recognition uses the multilingual [Whisper small](https://huggingface.co/Systran/faster-whisper-small) model (approximately 244 million parameters), running locally through faster-whisper and CTranslate2. CPU recognition uses int8 quantization. Automatic device selection tries NVIDIA CUDA with int8/float16 and falls back to CPU if the GPU runtime cannot be used; the status line reports the device. You can select CPU or NVIDIA explicitly in settings. Install CUDA 12 cuBLAS and cuDNN 9 with `install_prerequisites.bat --gpu` or `install_gpu.bat`, or place compatible DLLs in a `cuda` folder next to the executable; a compatible NVIDIA driver is required. The local full build includes them. The libraries have separate NVIDIA terms. See [faster-whisper GPU requirements](https://github.com/SYSTRAN/faster-whisper#gpu). AMD and Intel GPUs are not supported by this speech-recognition runtime.

Naming options include keeping the sequence number after recognition, adding language or bitrate, underscores, and transliteration. Transliteration handles common Cyrillic and accented Latin text; characters from unsupported scripts are retained. Alternatively, enable a filename mask. `###` inserts a zero-padded frame number and `%name%`, `%lang%`, and `%bitrate%` insert their corresponding values. The default mask is `###_*%name%_%lang%_*%bitrate%`; the `*` markers before tokens are optional and omitted from the resulting filename. Language is available after recognition.

Save destinations can be a selected folder, the source folder, or **Save as** for each export. The frame's right-click **Save as** always opens a save dialog. In Multiple mode, batch saving asks for a destination folder when the setting is **Save as**.

## Build from source

Install the .NET 10 SDK and obtain Windows builds of `ffmpeg.exe` and `ffprobe.exe` from [FFmpeg](https://ffmpeg.org/download.html); place both in `tools`. They are not stored in this repository. The app verifies both tools when loading a file.

The distribution uses the FFmpeg 9.1 release branch (build 2026-12-11). This includes the fix for [CVE-2026-8461](https://www.ffmpeg.org/security.html) and post-8.1.2 fixes including [CVE-2026-145314](https://nvd.nist.gov/vuln/detail/CVE-2026-145314). Recognition decodes input with the bundled FFmpeg and passes PCM arrays to faster-whisper; the full package excludes PyAV's separately bundled FFmpeg libraries. Keep FFmpeg current; a version number does not guarantee immunity to future vulnerabilities. Build provenance is recorded in `FFMPEG-README.txt`.

Run `build_dist.bat` for a framework-dependent Release build or `build_full.bat` for a self-contained Windows x64 build with FFmpeg, Python, Whisper, llama.cpp, and CUDA libraries. Both stage the build first and then **empty and replace `DIST`**; existing GGUF files in `DIST\models\translation` are preserved, but keep other personal files elsewhere. Close any app running from that directory before building. Pass `--no-pause` for automation. The full build needs enough free disk space for staging and the finished distribution. The full build is for local use only and is never published. To produce the public ZIP without changing `DIST`, run `build_portable.bat`; it writes the archive and SHA-256 to `build`. The public ZIP is framework-dependent and contains only MediaScissors, its scripts and notices; the build refuses to package FFmpeg, Python, llama.cpp, CUDA or any model, which `install_prerequisites.bat` installs instead.

The full build needs a 64-bit Python 3.11 virtual environment with the exact dependencies in `requirements-recognition.txt` and a cached `Systran/faster-whisper-small` model. Run `powershell -NoProfile -File prepare_recognition_env.ps1` to create a dedicated environment in `build` using SHA-256-locked Windows wheels. The build selects it automatically; `MEDIASCISSORS_PYTHON` overrides the path, and the old `D:\phraseSplitter\.venv` location remains a fallback. For example, after creating the dedicated environment, run in Command Prompt:

```bat
set MEDIASCISSORS_PYTHON=%CD%\build\recognition-venv\Scripts\python.exe
%MEDIASCISSORS_PYTHON% -c "from faster_whisper import WhisperModel; WhisperModel('small', device='cpu', compute_type='int8')"
build_full.bat
```

The first model load may download the model. To use a model outside the Hugging Face cache, set `MEDIASCISSORS_MODEL` to its folder. The older `AUDIOCUTTER_PYTHON` and `AUDIOCUTTER_MODEL` environment variables remain supported. Run `powershell -NoProfile -File install_llama.ps1` to install the pinned llama.cpp runtime. Set `MEDIASCISSORS_CUDA_DIR` to CUDA 12/cuDNN 9 DLLs; the build also recognizes `tools\cuda` and the legacy `build\cuda-test`. Builds never include translation models; public portable archives are checked to contain no GGUF files. See [third-party source and security review](docs/THIRD-PARTY-SOURCES.md) before distributing a release.

For dependency advisories, install `pip-audit` in a separate audit environment and run `audit_dependencies.ps1` with `MEDIASCISSORS_PYTHON` pointing to it. This check needs network access; also review FFmpeg and llama.cpp advisories separately.

## License

MediaScissors is available under the [MIT License](LICENSE). FFmpeg, llama.cpp, the Mistral and Whisper models, Python, CUDA, and their dependencies are separate third-party projects with their own licenses; relevant notices accompany the distribution.

## Community and support

- Report bugs and request features in [Issues](https://github.com/Sorbiers/MediaScissors/issues).
- Ask questions and share ideas in [Discussions](https://github.com/Sorbiers/MediaScissors/discussions).
- If you find MediaScissors useful, you can [donate on Ko-fi](https://ko-fi.com/sorbiers).
