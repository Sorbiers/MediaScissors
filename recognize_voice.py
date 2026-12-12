"""Recognize cutting windows using the phrase splitter's faster-whisper setup."""
import json
import re
import subprocess
import sys
import types
import unicodedata

active_device = "cpu"

def filename_text(text, transliterate=True):
    if not transliterate:
        text = unicodedata.normalize("NFC", text)
        clean = "".join(char if char.isalnum() or unicodedata.category(char).startswith("M") else "_" for char in text)
        return re.sub(r"_+", "_", clean).strip("_")[:90].rstrip("_")
    cyrillic = dict(zip(
        "абвгдеёжзийклмнопрстуфхцчшщъыьэюя",
        ("a", "b", "v", "g", "d", "e", "yo", "zh", "z", "i", "y", "k", "l", "m", "n", "o", "p", "r", "s", "t", "u", "f", "kh", "ts", "ch", "sh", "shch", "", "y", "", "e", "yu", "ya")))
    cyrillic.update({"і": "i", "ї": "yi", "є": "ye", "ґ": "g"})
    text = "".join(cyrillic.get(char, char) for char in text.lower())
    text = text.replace("œ", "oe").replace("æ", "ae")
    text = unicodedata.normalize("NFKD", text)
    # Preserve scripts without a transliteration mapping instead of losing words.
    clean = "".join(char if char.isalnum() else "_" if not unicodedata.category(char).startswith("M") else "" for char in text)
    return re.sub(r"_+", "_", clean).strip("_")[:90].rstrip("_")


def main():
    global active_device
    import numpy as np
    import ctranslate2
    # The worker always supplies already decoded PCM. Prevent faster-whisper
    # from loading PyAV's separately bundled, potentially older FFmpeg DLLs.
    class DisabledPyAV(types.ModuleType):
        def __getattr__(self, name):
            raise RuntimeError("PyAV decoding is disabled; pass decoded PCM to faster-whisper.")
    sys.modules["av"] = DisabledPyAV("av")
    from faster_whisper import WhisperModel

    request = json.load(sys.stdin)
    streaming = request.get("stream", False)
    def emit(event):
        if streaming:
            print(json.dumps(event, ensure_ascii=False), flush=True)

    emit({"event": "stage", "message": "Loading the speech model"})
    def decode_pcm(start, duration):
        completed = subprocess.run([request["ffmpeg"], "-hide_banner", "-loglevel", "error", "-nostdin",
                                    "-ss", str(start), "-i", request["input"], "-t", str(duration),
                                    "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000",
                                    "-f", "s16le", "-acodec", "pcm_s16le", "-"],
                                   check=True, capture_output=True)
        return np.frombuffer(completed.stdout, dtype="<i2").astype(np.float32) / 32768.0
    requested = request.get("device", "auto")
    try:
        cuda_available = ctranslate2.get_cuda_device_count() > 0
    except Exception:
        cuda_available = False
    active_device = "cuda" if requested == "cuda" or (requested == "auto" and cuda_available) else "cpu"
    if active_device == "cuda":
        print("AUDIOCUTTER_GPU_ATTEMPT", file=sys.stderr, flush=True)
    model = WhisperModel(request.get("model", "small"), device=active_device, compute_type="int8_float16" if active_device == "cuda" else "int8")
    language = None if request["language"] == "auto" else request["language"]
    if language is None and not streaming:
        _, info = model.transcribe(decode_pcm(0, 30), language=None, beam_size=1, vad_filter=False)
        language = info.language
    results = []
    for index, clip in enumerate(request["clips"]):
        emit({"event": "stage", "message": "Preparing audio"})
        audio = decode_pcm(clip["start"], clip["end"] - clip["start"])
        emit({"event": "stage", "message": "Recognizing speech"})
        segments, info = model.transcribe(audio, language=language, beam_size=5, vad_filter=False,
                                          condition_on_previous_text=False)
        if language is None:
            language = info.language
        collected = []
        for segment in segments:
            collected.append(segment)
            if segment.text.strip():
                emit({"event": "segment", "clip": index, "start": segment.start, "end": segment.end,
                      "text": segment.text.strip(), "language": language, "device": active_device})
        text = " ".join(segment.text.strip() for segment in collected if segment.text.strip()).strip()
        results.append({"text": text, "name": filename_text(text, request.get("transliterate", True)),
                        "segments": [{"start": segment.start, "end": segment.end, "text": segment.text.strip()}
                                     for segment in collected if segment.text.strip()]})
    response = {"language": language, "results": results, "device": active_device}
    if streaming:
        emit({"event": "result", "value": response})
    else:
        json.dump(response, sys.stdout, ensure_ascii=False)


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(("AUDIOCUTTER_GPU_ERROR: " if active_device == "cuda" else "") + str(exc), file=sys.stderr)
        sys.exit(1)
