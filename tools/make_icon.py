# Builds src/Fototeka/fototeka.ico (16–256 px) from the same design as the phone's launcher icon
# (the phone app's launcher icon: 2x2 photo tiles, one with a mountain and sun,
# on the dark #17181B background). Needs Pillow:
#   pip install pillow
#   python tools\make_icon.py [preview.png]
import sys
from pathlib import Path
from PIL import Image, ImageDraw

BG = "#17181B"
SS = 1024  # drawn large, scaled down for each size (smooth edges)
# the phone's design lives in 108 units with the tiles in 32..76; the desktop tile shows 26..82 of it
X0, SPAN = 26.0, 56.0


def u(v):
    return (v - X0) / SPAN * SS


def draw():
    im = Image.new("RGBA", (SS, SS), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.rounded_rectangle([0, 0, SS - 1, SS - 1], radius=SS * 0.18, fill=BG)
    r = SS * 0.035
    for (x, y, c) in [(32, 32, "#4F9CF7"), (56, 32, "#39D353"), (32, 56, "#F9D057"), (56, 56, "#F2F4F7")]:
        d.rounded_rectangle([u(x), u(y), u(x + 20), u(y + 20)], radius=r, fill=c)
    # mountain: M57,75 l7,-10 l5,6 l3,-4 l4,8 z
    pts = [(57, 75), (64, 65), (69, 71), (72, 67), (76, 75)]
    d.polygon([(u(x), u(y)) for x, y in pts], fill="#1E2A38")
    cx, cy, rr = 70, 62, 3  # sun
    d.ellipse([u(cx - rr), u(cy - rr), u(cx + rr), u(cy + rr)], fill="#EF6B6B")
    return im


def main():
    root = Path(__file__).resolve().parent.parent
    big = draw()
    sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    frames = [big.resize((s, s), Image.LANCZOS) for s in sizes]
    out = root / "src" / "Fototeka" / "fototeka.ico"
    frames[-1].save(out, format="ICO", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
    print("ikona:", out)
    if len(sys.argv) > 1:
        # preview: every size side by side, on light and dark
        w = sum(sizes) + 12 * len(sizes) + 12
        prev = Image.new("RGBA", (w, 2 * 256 + 36), "#FFFFFF")
        ImageDraw.Draw(prev).rectangle([0, 256 + 24, w, 2 * 256 + 36], fill="#202020")
        x = 12
        for f in frames:
            prev.alpha_composite(f, (x, 12 + 256 - f.height))
            prev.alpha_composite(f, (x, 256 + 24 + 256 - f.height))
            x += f.width + 12
        prev.save(sys.argv[1])
        print("podgląd:", sys.argv[1])


if __name__ == "__main__":
    main()
