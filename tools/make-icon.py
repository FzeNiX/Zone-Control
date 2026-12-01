"""Draws the ZoneControl icon (gaming-style italic "Z") and writes assets/icon.png + assets/icon.ico.

    python tools/make-icon.py

Drawn at 1024 px with Pillow, then downsampled; the .ico holds 16–256 px frames (small frames drop the glow and
speed lines so the Z stays crisp).
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "assets"
S = 1024

BG_TOP, BG_BOTTOM = (30, 34, 43), (13, 15, 19)
ACCENT_A, ACCENT_B = (46, 125, 255), (0, 232, 255)   # blue -> cyan, matches the panel accent


def skew(points, k=0.22, cy=512):
    """Italic slant: shift x by how far above the centre line the point is."""
    return [(x + (cy - y) * k, y) for x, y in points]


def z_polygon():
    # Upright Z with chamfered outer corners (coordinates on a 1024 canvas), then slanted.
    l, r, t, b = 330, 754, 250, 774
    bar = 112            # bar thickness
    c = 46               # chamfer size
    pts = [
        (l + c, t), (r, t), (r, t + bar),                 # top bar, top-left corner chamfered
        (l + bar + 150, b - bar),                         # diagonal down to the bottom bar
        (r, b - bar), (r, b - c), (r - c, b),             # bottom bar, bottom-right corner chamfered
        (l, b), (l, b - bar),
        (r - bar - 150, t + bar),                         # diagonal back up
        (l, t + bar), (l, t + c),
    ]
    return skew(pts)


def gradient(size, a, b):
    """Diagonal gradient image from colour a (top-left) to b (bottom-right)."""
    w, h = size
    g = Image.new("RGB", size)
    px = g.load()
    for y in range(h):
        for x in range(w):
            t = (x + y) / (w + h - 2)
            px[x, y] = tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))
    return g


def rounded_mask(size, radius):
    m = Image.new("L", (size, size), 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return m


def draw(detail=True):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # background: rounded square, vertical gradient, thin light rim
    bg = Image.new("RGB", (S, S))
    d = ImageDraw.Draw(bg)
    for y in range(S):
        t = y / (S - 1)
        d.line([(0, y), (S, y)], fill=tuple(int(BG_TOP[i] + (BG_BOTTOM[i] - BG_TOP[i]) * t) for i in range(3)))
    mask = rounded_mask(S, 210)
    img.paste(bg, (0, 0), mask)
    rim = ImageDraw.Draw(img)
    rim.rounded_rectangle([3, 3, S - 4, S - 4], radius=208, outline=(255, 255, 255, 38), width=6)

    z = z_polygon()
    zmask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(zmask).polygon(z, fill=255)

    if detail:
        # glow behind the Z
        glow = zmask.filter(ImageFilter.GaussianBlur(38))
        glow_col = Image.new("RGBA", (S, S), ACCENT_B + (0,))
        glow_col.putalpha(glow.point(lambda v: int(v * 0.55)))
        img.alpha_composite(glow_col)

        # speed lines on the left, slanted like the Z
        lines = Image.new("L", (S, S), 0)
        ld = ImageDraw.Draw(lines)
        for i, (y, length) in enumerate([(430, 110), (512, 150), (594, 90)]):
            x1 = 290 - (i % 2) * 24
            ld.polygon(skew([(x1 - length, y - 14), (x1, y - 14), (x1, y + 14), (x1 - length, y + 14)]), fill=255)
        lines_col = gradient((S, S), (40, 90, 200), ACCENT_A).convert("RGBA")
        lines_col.putalpha(lines.point(lambda v: int(v * 0.8)))
        img.alpha_composite(lines_col)

    # the Z itself: gradient fill + light top edge
    zfill = gradient((S, S), ACCENT_A, ACCENT_B).convert("RGBA")
    zfill.putalpha(zmask)
    img.alpha_composite(zfill)
    hl = Image.new("L", (S, S), 0)
    ImageDraw.Draw(hl).line(z[:3], fill=255, width=10)
    hl_col = Image.new("RGBA", (S, S), (255, 255, 255, 0))
    hl_col.putalpha(Image.composite(hl, Image.new("L", (S, S), 0), zmask).point(lambda v: int(v * 0.45)))
    img.alpha_composite(hl_col)

    # keep everything inside the rounded square
    img.putalpha(Image.composite(img.getchannel("A"), Image.new("L", (S, S), 0), mask))
    return img


def main():
    OUT.mkdir(exist_ok=True)
    full = draw(detail=True)
    simple = draw(detail=False)
    full.save(OUT / "icon.png")
    full.resize((256, 256), Image.LANCZOS).save(OUT / "icon-256.png")
    frames = []
    for size in (16, 24, 32, 48, 64, 128, 256):
        src = full if size >= 48 else simple
        frames.append(src.resize((size, size), Image.LANCZOS))
    frames[-1].save(OUT / "icon.ico", format="ICO", sizes=[(f.width, f.height) for f in frames], append_images=frames[:-1])
    # preview sheet: all sizes on light and dark backgrounds
    shown = frames[:-1]  # 16..128 at real size, plus a 256 px one on the right
    width = sum(f.width + 16 for f in shown) + 256 + 26
    sheet = Image.new("RGBA", (width, 2 * 276), (240, 240, 240, 255))
    sheet.paste(Image.new("RGBA", (width, 276), (32, 32, 32, 255)), (0, 276))
    for y0 in (10, 286):
        x = 10
        for f in shown:
            sheet.alpha_composite(f, (x, y0 + (256 - f.height) // 2))
            x += f.width + 16
        sheet.alpha_composite(frames[-1], (x, y0))
    sheet.save(OUT / "icon-preview.png")
    print("wrote", OUT / "icon.png", OUT / "icon.ico")


if __name__ == "__main__":
    main()
