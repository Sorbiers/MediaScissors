"""Generate a Windows x64 / Python 3.11 hash lock from downloaded wheels."""
import hashlib
from pathlib import Path
import re
import sys

requirements = Path(sys.argv[1])
wheels = Path(sys.argv[2])
output = Path(sys.argv[3])
normalize = lambda name: re.sub(r"[-_.]+", "-", name).lower()
lines = ["# Windows x64, Python 3.11 wheels. Generate with tools/lock_recognition_packages.py."]
for line in requirements.read_text(encoding="utf-8").splitlines():
    line = line.strip()
    if not line or line.startswith("#"):
        continue
    name, version = line.split("==", 1)
    matches = [path for path in wheels.glob("*.whl") if normalize(path.name.split("-", 1)[0]) == normalize(name)
               and path.name.split("-", 2)[1] == version]
    if len(matches) != 1:
        raise RuntimeError(f"Expected exactly one wheel for {line}, found {len(matches)}")
    with matches[0].open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    lines.append(f"{line} --hash=sha256:{digest}")
output.write_text("\n".join(lines) + "\n", encoding="utf-8")
