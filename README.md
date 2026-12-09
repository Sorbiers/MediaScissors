# MediaScissors

MediaScissors is a Windows app for cutting audio and video, recognizing speech, and extracting video frames.

![MediaScissors waveform and cutting windows](docs/screenshot.jpg)

## Download and run

Download the Windows x64 package from [Releases](https://github.com/Sorbiers/MediaScissors/releases), extract the entire ZIP, and run `MediaScissors.exe`. Keep the bundled FFmpeg files, Python runtime, recognition script, and speech model alongside it. The full package does not require a separate Python or .NET installation, and speech recognition works offline. Releases up to 3.2 use the previous name, Audio Cutter.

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

- Drag a frame or its colored edges to move or resize it. In **Multiple** mode, each frame has an editable name and its own controls. Select a row to bring an overlapping frame forward. Turning Multiple off keeps the first frame.
- Double-click a frame to play it, or right-click it for **Play segment**, **Save as**, and **Remove frame**. Press Delete to remove the current frame when a text field is not focused.
- In Multiple mode, press **Insert** to add a frame, or **Enter** / **Space** to play or stop the selected frame. Shortcuts do not take over text fields or buttons. New frames use the gap after the selection, or the first available gap, with a minimum length of 20 ms and a maximum of 5 seconds. If no gap is large enough, no frame is added.
- **Play** starts at the beginning; its button changes to **Stop** during playback. **Play current** plays or stops the active frame.
- In Multiple mode, use the checkboxes to choose frames for batch playback and saving. **Play all selected** plays them in chronological order; press **Stop all** to stop the sequence.
- The active row is marked **Current** independently of its checkbox. The footer shows the selected frames' combined duration and an estimated MP3 size at the chosen bitrate; tags, cover art and encoding overhead can make the files larger.
- Use the mouse wheel or the − / + buttons to zoom, **Fit** to show the whole file, and the horizontal scrollbar or Shift + wheel to move around when zoomed.
- **Save selected (N)** exports the checked frames as MP3; **Save selected (N) as video** exports them as MP4 when the source has video. In single mode both buttons operate on the current frame. The count updates as frames are checked, and batch exports avoid overwriting existing files.
- **Auto split by pause** detects silence and creates frames around speech, retaining approximately 100 ms at clip boundaries. Set **Pause (s)** to `auto` for an estimated threshold or enter a minimum pause in seconds (0.001–86400). Splitting replaces existing frames.
- **Recognize voice** uses the multilingual Whisper small model to fill frame names. Choose automatic language detection or one of its 99 supported languages. The ⓘ button shows model and last-run details. Review the results before saving; frames with no recognized text keep their names.
- **Edit tags** edits the selected fragment's title, artist, and album. Recognized speech fills the title; changing it also updates the filename used by the naming options or mask.
- For files containing a ComfyUI prompt graph, the app displays prompt text and model names found in the embedded metadata. Drag the handle below the prompt to change its height.
- Expand **Video preview and boundary frames** for a live preview and the first and last frame of the played interval. Drag the handle below the images to resize them together. Selecting or resizing a frame updates its still and boundary images. Right-click a boundary image to save it as a PNG at the video's original resolution. Right-click a waveform frame and choose **Save as video** to export it as MP4; video is re-encoded for accurate cuts.
- Right-click a video segment and choose **Save index picture** to create a PNG grid using a picture count, an interval, or comma-separated timestamps in milliseconds relative to the segment. Set the columns, tile width, and optional timestamps. The grid is limited to 500 pictures and 64 megapixels. **Save all frames** exports every decoded frame in the segment as a full-resolution PNG into a new folder. Both operations show progress and can be cancelled; partial frame exports remain in the new folder.

The source audio bitrate is displayed when available. Choose a fixed MP3 bitrate from 32 to 320 kbps or **Source** to approximate it using the closest supported MP3 constant bitrate. Lower bitrates produce smaller files with more quality loss. MP4 audio must be encoded to MP3, and MP3 fragments are also re-encoded. A variable-bitrate source is approximated using its reported average bitrate.

## Settings

Use the gear button to save preferences for recognition and filenames, the save destination, and the default pause. Settings persist between runs; the last open and save folders are tracked separately during the current session. If MediaScissors has no settings yet, it reads existing Audio Cutter settings; saving preferences writes them under the new app name.

MP3 tagging is enabled by default and can be disabled in settings. Set default artist and album there; an explicitly selected recognition language takes precedence over the default album, and each fragment's tag editor can override both. Exports discard metadata and chapters from the source, then write the chosen tags. FFmpeg may add its own encoder identification.

For MP4 sources, **Use the first video frame as MP3 cover art** optionally embeds a still image in the MP3. The option requires MP3 tagging to be enabled.

Recognition uses the multilingual [Whisper small](https://huggingface.co/Systran/faster-whisper-small) model (approximately 244 million parameters), running locally through faster-whisper and CTranslate2. CPU recognition uses int8 quantization. Automatic device selection tries NVIDIA CUDA with int8/float16 and falls back to CPU if the GPU runtime cannot be used; the status line reports the device. You can select CPU or NVIDIA explicitly in settings. NVIDIA recognition requires a compatible GPU driver, CUDA 12 cuBLAS, and cuDNN 9. Run `install_gpu.bat` in the extracted distribution to download and install the optional runtime (about 550 MB, from the Windows library archive recommended by faster-whisper), or place compatible DLLs on `PATH` or in a `cuda` folder next to the executable. The libraries have separate NVIDIA terms. See [faster-whisper GPU requirements](https://github.com/SYSTRAN/faster-whisper#gpu) for installation details. AMD and Intel GPUs are not supported by this Windows runtime.

Naming options include keeping the sequence number after recognition, adding language or bitrate, underscores, and transliteration. Transliteration handles common Cyrillic and accented Latin text; characters from unsupported scripts are retained. Alternatively, enable a filename mask. `###` inserts a zero-padded frame number and `%name%`, `%lang%`, and `%bitrate%` insert their corresponding values. The default mask is `###_*%name%_%lang%_*%bitrate%`; the `*` markers before tokens are optional and omitted from the resulting filename. Language is available after recognition.

Save destinations can be a selected folder, the source folder, or **Save as** for each export. The frame's right-click **Save as** always opens a save dialog. In Multiple mode, batch saving asks for a destination folder when the setting is **Save as**.

## Build from source

Install the .NET 8 SDK and obtain Windows builds of `ffmpeg.exe` and `ffprobe.exe` from [FFmpeg](https://ffmpeg.org/download.html); place both in `tools`. They are not stored in this repository. The app verifies both tools when loading a file.

Run `build_dist.bat` for a framework-dependent Release build or `build_full.bat` for a self-contained Windows x64 build with FFmpeg, Python, recognition dependencies, and the small model. Both scripts stage the build first and then **empty and replace `DIST`**; keep personal files elsewhere and close any app running from that directory before building. Pass `--no-pause` for automation.

The full build needs a local Python virtual environment with `faster-whisper` installed and a cached `Systran/faster-whisper-small` model. By default it uses `D:\phraseSplitter\.venv\Scripts\python.exe`; set `MEDIASCISSORS_PYTHON` to another environment. For example, after creating a Python virtual environment and installing `faster-whisper`, run in Command Prompt:

```bat
set MEDIASCISSORS_PYTHON=D:\path\to\venv\Scripts\python.exe
%MEDIASCISSORS_PYTHON% -c "from faster_whisper import WhisperModel; WhisperModel('small', device='cpu', compute_type='int8')"
build_full.bat
```

The first model load may download the model. To use a model outside the Hugging Face cache, set `MEDIASCISSORS_MODEL` to its folder. The older `AUDIOCUTTER_PYTHON` and `AUDIOCUTTER_MODEL` environment variables remain supported. The build verifies the bundled model offline before replacing `DIST`.

## License

MediaScissors is available under the [MIT License](LICENSE). FFmpeg, the speech model, Python, and their dependencies are separate third-party projects with their own licenses.

## Community and support

- Report bugs and request features in [Issues](https://github.com/Sorbiers/MediaScissors/issues).
- Ask questions and share ideas in [Discussions](https://github.com/Sorbiers/MediaScissors/discussions).
- If you find MediaScissors useful, you can [donate on Ko-fi](https://ko-fi.com/sorbiers).
