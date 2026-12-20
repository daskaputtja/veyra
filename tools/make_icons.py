#!/usr/bin/env python3
"""Draws Veyra's mark: a 'V' of two converging rounded strokes, white and white at 55%
(monochrome, deliberately unlike Silo's three-bar logo). Writes the app icon and the title-bar mark."""
import pathlib, sys
from PIL import Image, ImageDraw

S = 1024  # supersampled canvas

def stroke(draw, a, b, width, fill):
    draw.line([a, b], fill=fill, width=width)
    r = width // 2
    for (x, y) in (a, b):
        draw.ellipse([x - r, y - r, x + r, y + r], fill=fill)

def mark(size_px: int, tile: bool) -> Image.Image:
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if tile:
        d.rounded_rectangle([0, 0, S - 1, S - 1], radius=int(S * 0.23), fill=(10, 10, 12, 255))
        d.rounded_rectangle([6, 6, S - 7, S - 7], radius=int(S * 0.22), outline=(255, 255, 255, 34), width=6)
    inset = 0.24 if tile else 0.08
    top, bottom = S * (inset + 0.04), S * (1 - inset - 0.02)
    left, right, mid = S * inset, S * (1 - inset), S / 2
    w = int(S * (0.13 if tile else 0.16))
    stroke(d, (right, top), (mid, bottom), w, (237, 237, 237, 140))
    stroke(d, (left, top), (mid, bottom), w, (237, 237, 237, 255))
    return img.resize((size_px, size_px), Image.LANCZOS)

def main(out_dir: str) -> None:
    out = pathlib.Path(out_dir); out.mkdir(parents=True, exist_ok=True)
    mark(256, tile=False).save(out / "VeyraMark.png")
    tile = mark(256, tile=True)
    tile.save(out / "VeyraTile.png")
    tile.save(out / "Veyra.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])

if __name__ == "__main__":
    main(sys.argv[1])
