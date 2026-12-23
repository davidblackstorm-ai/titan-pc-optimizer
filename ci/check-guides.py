#!/usr/bin/env python3
"""The guides shipped with the installer never describe settings or modes the app no longer has."""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
GONE = [
    r"modalit[àa] (semplice|avanzata)", r"simple mode", r"advanced mode",
    r"impostazioni\s*→\s*modalit[àa]", r"settings\s*→\s*mode",
    r"lingua, modalit[àa]", r"language, mode",  # the Settings row: there is no mode setting any more
]
failures = []
for name in ("docs/GUIDA.md", "docs/GUIDE.md", "README.md"):
    for n, line in enumerate((ROOT / name).read_text(encoding="utf-8").splitlines(), 1):
        for pat in GONE:
            if re.search(pat, line, re.IGNORECASE):
                failures.append(f"{name}:{n}: describes something that no longer exists ({pat}): {line.strip()[:100]}")
if failures:
    print("\n".join(failures))
    sys.exit(1)
print("guides check ok")
