"""Copy only pinned distributions from a dedicated recognition environment."""
import importlib.metadata
import json
from pathlib import Path
import shutil
import sys

site = Path(sys.argv[1]).resolve()
destination = Path(sys.argv[2]).resolve()
requirements = Path(sys.argv[3]).read_text(encoding="utf-8").splitlines()
if sys.version_info[:2] != (3, 11) or sys.maxsize <= 2**32:
    raise RuntimeError("Use 64-bit Python 3.11 for the pinned recognition environment.")
manifest = {}
for line in requirements:
    line = line.strip()
    if not line or line.startswith("#"):
        continue
    name, expected = line.split("==", 1)
    distribution = importlib.metadata.distribution(name)
    if distribution.version != expected:
        raise RuntimeError(f"{name}: expected {expected}, found {distribution.version}. Install requirements-recognition.txt in a dedicated venv.")
    if name.lower() == "av":
        continue  # Recognition supplies PCM and never imports PyAV.
    manifest[name] = expected
    if distribution.files is None:
        raise RuntimeError(f"{name} has no installed file manifest.")
    for entry in distribution.files:
        relative = Path(str(entry))
        if relative.is_absolute() or ".." in relative.parts or "__pycache__" in relative.parts or relative.suffix == ".pyc":
            continue
        source = (site / relative).resolve()
        if not source.is_relative_to(site):
            raise RuntimeError(f"Package file resolves outside site-packages: {relative}")
        if not source.is_file():
            continue
        target = destination / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
(destination / "mediascissors-package-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
