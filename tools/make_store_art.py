# Images for the Microsoft Store package and listing, from the app icon's design (tools\make_icon.py).
#   py -I tools\make_store_art.py msix <Assets folder>   -> StoreLogo, Square44x44Logo, Square150x150Logo, Wide310x150Logo
#   py -I tools\make_store_art.py store <folder>         -> app tile icon 300x300, box art 2160x2160, poster art 1440x2160
# Needs Pillow (pip install pillow).
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, str(Path(__file__).resolve().parent))
from make_icon import draw  # noqa: E402

ACCENT = (0x60, 0xCD, 0xFF)


def icon(size):
    return draw().resize((size, size), Image.LANCZOS)


def centered(w, h, scale, path):
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    s = int(min(w, h) * scale)
    im.alpha_composite(icon(s), ((w - s) // 2, (h - s) // 2))
    im.save(path)


def font(size, bold=False):
    for name in (["segoeuisb.ttf", "seguisb.ttf"] if bold else []) + ["segoeui.ttf"]:
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            pass
    return ImageFont.load_default()


def gradient(w, h):
    top, bottom = (0x2E, 0x2E, 0x2E), (0x12, 0x12, 0x12)
    im = Image.new("RGBA", (w, h))
    d = ImageDraw.Draw(im)
    for y in range(h):
        t = y / max(1, h - 1)
        d.line([(0, y), (w, y)], fill=tuple(int(a + (b - a) * t) for a, b in zip(top, bottom)) + (255,))
    return im


def art(w, h, path, with_name):
    im = gradient(w, h)
    if not with_name:
        s = int(w * 0.7)
        im.alpha_composite(icon(s), ((w - s) // 2, (h - s) // 2))
    else:
        s = int(min(w, h) * 0.42)
        y = int(h * 0.5 - s * 0.72)
        im.alpha_composite(icon(s), ((w - s) // 2, y))
        d = ImageDraw.Draw(im)
        f1, f2 = font(int(w * 0.095), True), font(int(w * 0.042))
        t1 = "Fototeka"
        ty = y + s + int(w * 0.06)
        d.text(((w - d.textlength(t1, font=f1)) / 2, ty), t1, font=f1, fill=(255, 255, 255))
        t2 = "Kindtools"
        d.text(((w - d.textlength(t2, font=f2)) / 2, ty + int(w * 0.13)), t2, font=f2, fill=ACCENT)
    im.convert("RGB").save(path)


def main():
    kind, out = sys.argv[1], Path(sys.argv[2])
    out.mkdir(parents=True, exist_ok=True)
    if kind == "msix":
        centered(50, 50, 1.0, out / "StoreLogo.png")
        centered(44, 44, 1.0, out / "Square44x44Logo.png")
        centered(150, 150, 0.66, out / "Square150x150Logo.png")
        centered(310, 150, 0.66, out / "Wide310x150Logo.png")
    else:
        art(300, 300, out / "app-tile-icon-300x300.png", False)
        art(2160, 2160, out / "box-art-2160x2160.png", True)
        art(1440, 2160, out / "poster-art-1440x2160.png", True)
    print("\n".join(str(p) for p in sorted(out.glob("*.png"))))


main()
