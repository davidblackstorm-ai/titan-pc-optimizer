"""Draws the original TITAN icon (VOLT bolt on a graphite tile) and the two tray variants, from vectors.

Deterministic: running it again gives the same files. Sizes: 16, 20, 24, 32, 40, 48, 64, 256 px.
  assets/titan.ico          app, window, taskbar, installer, Start menu, Apps entry
  assets/icons/tray-dark.ico   tray on a dark taskbar (orange bolt, light rim)
  assets/icons/tray-light.ico  tray on a light taskbar (orange bolt, anthracite rim)
"""
import os
import sys
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
ORANGE = (255, 138, 61, 255)
GRAPHITE = (16, 19, 24, 255)
ANTHRACITE = (38, 42, 48, 255)
IVORY = (250, 248, 244, 255)
# Bolt on a 24-unit grid, same outline as the logo in the app's top bar.
BOLT = [(9, 0), (1, 13), (7, 13), (5, 24), (15, 9), (9, 9)]


def bolt(draw, box, color, outline=None, width=0):
    x0, y0, x1, y1 = box
    sx, sy = (x1 - x0) / 16.0, (y1 - y0) / 24.0
    pts = [(x0 + px * sx, y0 + py * sy) for px, py in BOLT]
    if outline:
        draw.line(pts + [pts[0]], fill=outline, width=width, joint="curve")
    draw.polygon(pts, fill=color)


def app_icon(size):
    s = 8 * size  # supersampling, then downscale: smooth edges at every size
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    pad = s * 0.04
    rim = max(s * 0.045, 8)
    r = s * 0.2
    d.rounded_rectangle([pad, pad, s - pad, s - pad], radius=r, fill=ORANGE)
    d.rounded_rectangle([pad + rim, pad + rim, s - pad - rim, s - pad - rim], radius=r - rim, fill=GRAPHITE)
    h = s * (0.62 if size > 24 else 0.70)
    w = h * 16 / 24
    bolt(d, ((s - w) / 2, (s - h) / 2, (s + w) / 2, (s + h) / 2), ORANGE)
    return im.resize((size, size), Image.LANCZOS)


def tray_icon(size, rim_color):
    s = 8 * size
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    h = s * 0.92
    w = h * 16 / 24
    bolt(d, ((s - w) / 2, (s - h) / 2, (s + w) / 2, (s + h) / 2), ORANGE, outline=rim_color, width=int(s * 0.09))
    return im.resize((size, size), Image.LANCZOS)


def save_ico(images, path):
    images[-1].save(path, format="ICO", sizes=[(i.width, i.height) for i in images], append_images=images[:-1])


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else ROOT
    save_ico([app_icon(n) for n in SIZES], os.path.join(out, "assets", "titan.ico"))
    app_icon(256).save(os.path.join(out, "assets", "titan-256.png"))
    save_ico([tray_icon(n, IVORY) for n in SIZES], os.path.join(out, "assets", "icons", "tray-dark.ico"))
    save_ico([tray_icon(n, ANTHRACITE) for n in SIZES], os.path.join(out, "assets", "icons", "tray-light.ico"))


if __name__ == "__main__":
    main()
