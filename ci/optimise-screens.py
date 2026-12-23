"""Converts the raw review screenshots to small palette PNGs (<= 300 KB each) and writes an index (README.md)."""
import os
import sys

from PIL import Image

LIMIT = 300 * 1024
src, dst = sys.argv[1], sys.argv[2]
os.makedirs(dst, exist_ok=True)
names = sorted(f for f in os.listdir(src) if f.endswith(".png"))
for name in names:
    img = Image.open(os.path.join(src, name)).convert("RGB")
    out = os.path.join(dst, name)
    for colors, scale in ((256, 1.0), (128, 1.0), (128, 0.8), (64, 0.7)):
        im = img if scale == 1.0 else img.resize((int(img.width * scale), int(img.height * scale)), Image.LANCZOS)
        im.quantize(colors=colors, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).save(out, optimize=True)
        if os.path.getsize(out) <= LIMIT:
            break
    print(f"{name}: {os.path.getsize(out) // 1024} KB")
    if os.path.getsize(out) > LIMIT:
        sys.exit(f"{name} is still larger than 300 KB")

import shutil
for name in sorted(f for f in os.listdir(src) if f.endswith(".json")):
    shutil.copyfile(os.path.join(src, name), os.path.join(dst, name))  # readability numbers

with open(os.path.join(dst, "README.md"), "w", encoding="utf-8") as f:
    f.write("# Schermate di revisione\n\nGenerate dalla CI (workflow «screens») con **dati dimostrativi**. Tema scuro e chiaro.\n\n")
    for name in names:
        f.write(f"## {name[:-4]}\n\n![{name[:-4]}]({name})\n\n")
