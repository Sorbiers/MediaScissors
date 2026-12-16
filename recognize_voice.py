"""Recognize cutting windows using the phrase splitter's faster-whisper setup."""
import json
import re
import subprocess
import sys
import types
import unicodedata

active_device = "cpu"

# The portable package does not ship the speech model; it is downloaded on first use.
# Pin the revision and file hashes so every download matches the verified model.
MODEL_REPOSITORY = "Systran/faster-whisper-small"
MODEL_REVISION = "536b0662742c02347bc0e980a01041f333bce120"
MODEL_FILES = {
    "config.json": "b55496ac7940a7ae47d2c01eab40edfd8701feec1229d9cce3b40014383fb828",
    "model.bin": "3e305921506d8872816023e4c273e75d2419fb89b24da97b4fe7bce14170d671",
    "tokenizer.json": "fb7b63191e9bb045082c79fd742a3106a12c99513ab30df4a0d47fa6cb6fd0ab",
    "vocabulary.txt": "34ce3fe1c5041027b3f8d42912270993f986dbc4bb34cf27f951e34a1e453913",
}


def download_model(target, emit):
    """Download the pinned speech model into target, verifying every file before it is used."""
    import hashlib
    import os
    import shutil
    import tempfile
    if os.path.isfile(os.path.join(target, "model.bin")):
        return
    emit({"event": "stage", "message": "Downloading the speech model (about 480 MB, first use only)"})
    parent = os.path.dirname(os.path.abspath(target))
    try:
        os.makedirs(parent, exist_ok=True)
        staging = tempfile.mkdtemp(prefix=".download-", dir=parent)
    except OSError as exc:
        raise RuntimeError(f"Cannot write the speech model to {parent}. Extract MediaScissors to a writable folder. ({exc})")
    try:
        from huggingface_hub import snapshot_download
        try:
            snapshot_download(MODEL_REPOSITORY, revision=MODEL_REVISION, local_dir=staging,
                              allow_patterns=list(MODEL_FILES))
        except Exception as exc:
            raise RuntimeError("Could not download the speech model from Hugging Face. "
                               f"Check the internet connection and try again. ({exc})")
        emit({"event": "stage", "message": "Verifying the speech model"})
        for name, expected in MODEL_FILES.items():
            digest = hashlib.sha256()
            with open(os.path.join(staging, name), "rb") as stream:
                for block in iter(lambda: stream.read(1 << 20), b""):
                    digest.update(block)
            if digest.hexdigest() != expected:
                raise RuntimeError(f"The downloaded speech model file {name} failed verification.")
        os.makedirs(target, exist_ok=True)
        # model.bin goes last: its presence marks a complete model.
        for name in sorted(MODEL_FILES, key=lambda item: item == "model.bin"):
            os.replace(os.path.join(staging, name), os.path.join(target, name))
    finally:
        shutil.rmtree(staging, ignore_errors=True)

def audio_chunks(duration, chunk_seconds=300, overlap=1):
    """Yield bounded decode ranges and their non-overlapping ownership ranges."""
    start = 0.0
    while start < duration:
        end = min(duration, start + chunk_seconds)
        decode_start = max(0.0, start - overlap)
        decode_end = min(duration, end + overlap)
        yield decode_start, decode_end - decode_start, start, end
        start = end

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

    if request.get("download_model"):
        download_model(request["download_model"], emit)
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
        collected = []
        duration = clip["end"] - clip["start"]
        for offset, length, core_start, core_end in audio_chunks(duration):
            emit({"event": "stage", "message": "Preparing audio"})
            audio = decode_pcm(clip["start"] + offset, length)
            emit({"event": "stage", "message": "Recognizing speech"})
            segments, info = model.transcribe(audio, language=language, beam_size=5, vad_filter=False,
                                              condition_on_previous_text=False)
            if language is None:
                language = info.language
            for segment in segments:
                start = max(0.0, offset + segment.start)
                end = min(duration, offset + segment.end)
                midpoint = (start + end) / 2
                text = segment.text.strip()
                if not text or end <= start or midpoint < core_start or (midpoint >= core_end and core_end < duration):
                    continue
                collected.append({"start": start, "end": end, "text": text})
                emit({"event": "segment", "clip": index, "start": start, "end": end,
                      "text": text, "language": language, "device": active_device})
        text = " ".join(segment["text"] for segment in collected)
        results.append({"text": text, "name": filename_text(text, request.get("transliterate", True)),
                        "segments": collected})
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
