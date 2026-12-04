"""Генерує власні іконки MyLauncher (блок трави) та картинки інсталятора."""
import random
from pathlib import Path

from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent.parent / "assets"


def block(size: int, kind: str = "grass") -> Image.Image:
    """Ізометричний блок: трава або бедрок. Текстури генеруються, чужих ресурсів нема."""
    rng = random.Random(5 if kind == "grass" else 11)
    S = 512
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    n = 8
    top, left, right, bottom = (256, 24), (36, 140), (476, 140), (256, 256)
    drop = 232

    def face(origin, ex, ey, color_at, light):
        for i in range(n):
            for j in range(n):
                pts = [(origin[0] + ex[0] * (i + a) / n + ey[0] * (j + b) / n,
                        origin[1] + ex[1] * (i + a) / n + ey[1] * (j + b) / n)
                       for a, b in ((0, 0), (1, 0), (1, 1), (0, 1))]
                k = rng.randint(-12, 12)
                d.polygon(pts, fill=tuple(max(0, min(255, int((c + k) * light))) for c in color_at(i, j)) + (255,))

    grey = ((40, 40, 44), (80, 80, 84), (125, 125, 128), (62, 62, 66))
    top_c = (lambda i, j: (98, 186, 62)) if kind == "grass" else (lambda i, j: rng.choice(grey))
    fringe = [rng.choice((2, 2, 3)) for _ in range(n)]
    side_c = ((lambda i, j: (92, 168, 56) if j < fringe[i] else (140, 98, 62)) if kind == "grass" else top_c)
    face(left, (top[0] - left[0], top[1] - left[1]), (bottom[0] - left[0], bottom[1] - left[1]), top_c, 1.08)
    face(left, (bottom[0] - left[0], bottom[1] - left[1]), (0, drop), side_c, 0.82)
    face(bottom, (right[0] - bottom[0], right[1] - bottom[1]), (0, drop), side_c, 0.64)
    return img.resize((size, size), getattr(Image, "Resampling", Image).LANCZOS)


def main() -> None:
    OUT.mkdir(exist_ok=True)
    big = block(256)
    big.save(OUT / "icon.png")
    big.save(OUT / "mylauncher.ico", sizes=[(s, s) for s in (16, 24, 32, 48, 64, 128, 256)])
    block(256, "bedrock").save(OUT / "bedrock.png")
    for name, size, isz in (("wizard.bmp", (164, 314), 130), ("wizard_small.bmp", (55, 58), 50)):
        im = Image.new("RGB", size, (16, 32, 58))
        ic = block(isz)
        im.paste(ic, ((size[0] - isz) // 2, (size[1] - isz) // 2), ic)
        im.save(OUT / name)


if __name__ == "__main__":
    main()
