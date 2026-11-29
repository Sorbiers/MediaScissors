# Audio Cutter

A Windows desktop app for taking fragments from `.mp3` and `.mp4` files and saving them as MP3s.

![Audio Cutter waveform and cutting windows](docs/screenshot.jpg)

## Features

- Load MP3 or MP4 and view a decoded waveform. You can use **Load file**, drop a file onto the window, or pass a file path on the command line.
- Move or resize the highlighted cutting window directly on the waveform.
- Play the source or only the selected window.
- **Play** starts the source at the beginning and changes to **Stop** while audio is playing. Stop returns the playhead to the beginning; **Play selected** starts at the selected window.
- While a selected window is playing, **Play selected** and that window's row button change to **Stop**; click either to stop it. Clicking another row's Play button switches to that window.
- Save the selection as MP3 at 128, 192, 256, or 320 kbps, with an optional bitrate suffix in the name.
- Switch to **Multiple** mode for several colored cutting windows, each with an editable output name and its own Play / Save / Remove controls.
- Drag any window's colored edge on the waveform to resize it. Use its **Select** button to bring it forward when windows overlap, then drag inside it to move it.
- Press **Delete** to remove the selected window. Delete edits text normally while a filename or other text field is focused. If the last window is removed in single mode, use **Add frame** to create another.
- **Save all** lets you choose one folder and exports every window using the selected MP3 quality and its filename. Existing files and duplicate names get numbered suffixes and are not overwritten.
- Use **Auto split by pause** to create windows from detected silences. It follows the pause-threshold approach used by `D:\phraseSplitter` (detect short silences, estimate a useful cutoff, and retain 100 ms around clips).
- Set **Pause (s)** to `auto` (or leave it blank) for automatic estimation, or enter a minimum pause length in seconds from 0.001 to 86400, such as `0.45`. Shorter pauses usually create more windows. Splitting replaces the existing windows.
- **Recognize voice** transcribes the current windows and replaces their names with numbered, filename-safe text. Leave **Transliterate** checked for Latin transliterations, or uncheck it to retain the original alphabet and accents. Choose automatic language detection, English, Russian, or French. Windows with no recognized text keep their existing names. Review the names before saving.
- The source audio stream's bitrate is shown when available; the MP3 quality selector controls the output bitrate.
- Choose **Source → … kbps** to export at the closest supported MP3 constant bitrate to the source audio stream's reported bitrate. A variable-bitrate source is approximated by its reported average; MP4 audio is re-encoded as MP3. The sample rate is adjusted if necessary to produce the selected MP3 bitrate.

## Requirement

FFmpeg and FFprobe are third-party tools and are not stored in this source repository. To make a distributable build, obtain a Windows build from [FFmpeg](https://ffmpeg.org/download.html) and put `ffmpeg.exe` and `ffprobe.exe` in the project's `tools` folder. The build copies them next to the app. For development, you can instead put them beside `AudioCutter.exe` or add their folder to `PATH`.

The app tests both executables when a file is loaded and gives a direct error if either cannot run.

Voice recognition uses `D:\phraseSplitter\.venv\Scripts\python.exe` and its `faster-whisper` package. Set the environment variable `AUDIOCUTTER_PYTHON` to another Python executable with `faster-whisper` installed if needed. Recognition uses the `small` model on CPU; its first use may download the model. Keep `recognize_voice.py` beside the app.

## Build and run

Run `build_dist.bat` to publish the latest Release build into `DIST\AudioCutter.exe`. Close any copy running from `DIST` before building. The script publishes to a staging folder first, then empties `DIST` completely and copies the new build there; keep personal files elsewhere. Use `build_dist.bat --no-pause` in scripts.

Run `build_full.bat` for a self-contained Windows x64 executable with the .NET runtime, FFmpeg, Python recognition dependencies, and the `small` speech model. It uses the installed `D:\phraseSplitter\.venv` and cached faster-whisper model as build inputs; set `AUDIOCUTTER_PYTHON` and `AUDIOCUTTER_MODEL` to alternative local paths if needed. The full package is large. Keep the `runtime` and `models` folders, FFmpeg executables, and `recognize_voice.py` beside `AudioCutter.exe`. This build also replaces everything in `DIST` after staging succeeds, and can recognize speech offline without an installed Python or .NET runtime.

To open a source directly, run for example:

```powershell
.\DIST\AudioCutter.exe "D:\path to audio\recording.mp4"
```

Create a portable framework-dependent release folder with:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false
```

The executable is then in `bin\Release\net8.0-windows\win-x64\publish`.

## License

The Audio Cutter source is available under the [MIT License](LICENSE). FFmpeg, the speech model, Python, and their dependencies are separate third-party projects with their own licenses.
