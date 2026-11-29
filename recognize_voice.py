"""Recognize cutting windows using the phrase splitter's faster-whisper setup."""
import json
import re
import subprocess
import sys
import tempfile
import unicodedata
from pathlib import Path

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
    import ctranslate2
    from faster_whisper import WhisperModel

    request = json.load(sys.stdin)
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
    if language is None:
        _, info = model.transcribe(request["input"], language=None, beam_size=1, vad_filter=False)
        language = info.language
    results = []
    with tempfile.TemporaryDirectory(prefix="audio_cutter_") as temp:
        for index, clip in enumerate(request["clips"]):
            path = str(Path(temp) / f"clip_{index:04d}.wav")
            subprocess.run([request["ffmpeg"], "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                            "-ss", str(clip["start"]), "-i", request["input"],
                            "-t", str(clip["end"] - clip["start"]), "-map", "0:a:0", "-vn",
                            "-ac", "1", "-ar", "16000", path], check=True, capture_output=True)
            segments, _ = model.transcribe(path, language=language, beam_size=5, vad_filter=False,
                                          condition_on_previous_text=False)
            text = " ".join(segment.text.strip() for segment in segments if segment.text.strip()).strip()
            results.append({"text": text, "name": filename_text(text, request.get("transliterate", True))})
    json.dump({"language": language, "results": results, "device": active_device}, sys.stdout, ensure_ascii=False)


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        print(("AUDIOCUTTER_GPU_ERROR: " if active_device == "cuda" else "") + str(exc), file=sys.stderr)
        sys.exit(1)
