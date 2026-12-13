# Makes src/MapleTracker.App/MapleTracker.ico: the program's and the installer's icon. The same design as the window and
# tray icon the app draws (Theme.MakeIcon): the accent orange circle with a white bold "M".
# Usage: python tools/make-icon.py <bold font file> [preview.png]   (needs Pillow; made with Inter Bold)
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont
FONT = sys.argv[1]
OUT = Path(__file__).resolve().parent.parent / "src" / "MapleTracker.App" / "MapleTracker.ico"
PREVIEW = sys.argv[2] if len(sys.argv) > 2 else None
ORANGE = (0xF5, 0x8A, 0x1F, 255)   # Palette.Accent, the app's own orange

def draw(size):
    s = 8  # draw large, then shrink: smooth edges at every size
    big = size * s
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    inset = big * 1 / 32  # as Theme.MakeIcon: a circle of radius 15 in 32
    d.ellipse([inset, inset, big - inset, big - inset], fill=ORANGE)
    # Small sizes get a slightly larger M so it stays readable in the taskbar and tray.
    scale = 0.60 if size <= 24 else 0.55
    font = ImageFont.truetype(FONT, int(big * scale))
    l, t, r, b = d.textbbox((0, 0), "M", font=font)
    d.text(((big - (r - l)) / 2 - l, (big - (b - t)) / 2 - t), "M", font=font, fill="white")
    return img.resize((size, size), Image.LANCZOS)

sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
images = [draw(n) for n in sizes]
images[-1].save(OUT, sizes=[(n, n) for n in sizes], append_images=images[:-1])

if not PREVIEW:
    sys.exit(0)

# Preview: every size on a light and a dark background, like Explorer and the taskbar.
pad, gap = 24, 28
w = pad * 2 + sum(sizes) + gap * (len(sizes) - 1)
h = 256 + pad * 2
sheet = Image.new("RGBA", (w, h * 2), (0, 0, 0, 255))
for row, bg in enumerate([(243, 243, 243, 255), (32, 32, 32, 255)]):
    band = Image.new("RGBA", (w, h), bg)
    x = pad
    for img in images:
        band.alpha_composite(img, (x, (h - img.height) // 2))
        x += img.width + gap
    sheet.paste(band, (0, row * h))
sheet.convert("RGB").save(PREVIEW)
