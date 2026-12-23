#!/usr/bin/env python3
"""Theme checks run in CI (Linux, no Windows minutes):
1. WCAG 2.1 contrast of every text/background token pair, in the light and the dark palette (text >= 4.5:1, focus ring >= 3:1).
2. No hard-coded colour anywhere in the app's XAML or C# outside Themes/Dark.xaml and Themes/Light.xaml.
Exit code 1 on any failure, with the list of problems."""
import re, sys, pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "Titan.App"
THEMES = {"dark": APP / "Themes" / "Dark.xaml", "light": APP / "Themes" / "Light.xaml"}

TEXT = ["Text", "TextMuted", "TextDisabled", "Accent", "Safe", "Warning", "Danger"]
SURFACES = ["Window", "Panel", "PanelAlt", "Hover", "Popup"]
PAIRS = [(t, b, 4.5) for t in TEXT for b in SURFACES]
PAIRS += [(t, f"Map{i}", 4.5) for t in ("Text", "TextMuted") for i in range(1, 9)]
PAIRS += [("Text", "Selection", 4.5), ("Text", "AccentSoft", 4.5), ("TextMuted", "AccentSoft", 4.5), ("Text", "DemoBanner", 4.5),
          ("AccentText", "Accent", 4.5), ("AccentText", "AccentHi", 4.5), ("Focus", "Window", 3.0), ("Focus", "Panel", 3.0), ("Accent", "Selection", 4.5),
          ("SelectionText", "Selection", 4.5), ("SelectionText", "Hover", 4.5), ("SelectionMark", "Selection", 3.0)]


def palette(path):
    return {m.group(1): m.group(2) for m in re.finditer(r'x:Key="Brush\.(\w+)"\s+Color="#([0-9A-Fa-f]{6})"', path.read_text(encoding="utf-8"))}


def lum(hex6):
    def ch(v):
        c = int(v, 16) / 255
        return c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4
    r, g, b = ch(hex6[0:2]), ch(hex6[2:4]), ch(hex6[4:6])
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def ratio(a, b):
    la, lb = sorted([lum(a), lum(b)], reverse=True)
    return (la + 0.05) / (lb + 0.05)


problems = []
keys = None
for name, path in THEMES.items():
    p = palette(path)
    keys = keys or set(p)
    if set(p) != keys:
        problems.append(f"{name}: tokens differ from the other palette: {sorted(set(p) ^ keys)}")
    for fg, bg, need in PAIRS:
        if fg not in p or bg not in p:
            problems.append(f"{name}: missing token {fg if fg not in p else bg}")
            continue
        r = ratio(p[fg], p[bg])
        status = "ok " if r >= need else "LOW"
        print(f"{name:5} {status} {fg:>12} on {bg:<10} {r:5.2f}:1 (need {need})")
        if r < need:
            problems.append(f"{name}: {fg} #{p[fg]} on {bg} #{p[bg]} = {r:.2f}:1 < {need}:1")

# Hard-coded colours outside the two palettes.
colour = re.compile(r'(?<![\w.])(?:Foreground|Background|Fill|Stroke|BorderBrush|Color|CaretBrush|SelectionBrush)="(?:#[0-9A-Fa-f]{3,8}|(?!Transparent\b)[A-Z][a-z]+)"')
code = re.compile(r'\b(?:Brushes|Colors)\.(?!Transparent\b)\w+|Color\.From(?:Rgb|Argb)\(|new SolidColorBrush\(\s*Color')
for f in list(APP.rglob("*.xaml")) + list(APP.rglob("*.cs")):
    if "obj" in f.parts or "bin" in f.parts or f in THEMES.values():
        continue
    for i, line in enumerate(f.read_text(encoding="utf-8").splitlines(), 1):
        if "theme-check: allow" in line:
            continue
        if (f.suffix == ".xaml" and colour.search(line)) or (f.suffix == ".cs" and code.search(line)):
            problems.append(f"hard-coded colour: {f.relative_to(ROOT)}:{i}: {line.strip()[:120]}")

if problems:
    print("\nTHEME CHECK FAILED:")
    print("\n".join("  " + p for p in problems))
    sys.exit(1)
print("\ntheme check ok")
