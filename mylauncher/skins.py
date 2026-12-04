"""3D-перегляд скіна: програмне малювання кубів засобами Pillow."""
import math

from PIL import Image, ImageDraw


def load_skin(source) -> Image.Image:
    """RGBA 64x64. Старий формат 64x32 добудовується (ліві кінцівки копіюють праві)."""
    im = Image.open(source).convert("RGBA")
    if im.size == (64, 64):
        return im
    if im.size != (64, 32):
        raise ValueError(f"{im.width}x{im.height}")
    full = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    full.paste(im, (0, 0))
    full.paste(im.crop((0, 16, 16, 32)), (16, 48))
    full.paste(im.crop((40, 16, 56, 32)), (32, 48))
    return full


def default_skin() -> Image.Image:
    """Власний простий скін-заглушка для перегляду (не текстура гри)."""
    im = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    d.rectangle([0, 0, 31, 15], fill=(198, 150, 110, 255))
    d.rectangle([8, 0, 23, 7], fill=(90, 60, 40, 255))
    d.rectangle([10, 11, 11, 11], fill=(50, 80, 160, 255))
    d.rectangle([13, 11, 14, 11], fill=(50, 80, 160, 255))
    d.rectangle([16, 16, 39, 31], fill=(70, 150, 90, 255))
    for box in ((40, 16, 55, 31), (32, 48, 47, 63)):
        d.rectangle(box, fill=(198, 150, 110, 255))
    for box in ((0, 16, 15, 31), (16, 48, 31, 63)):
        d.rectangle(box, fill=(60, 70, 110, 255))
    return im


def _faces(u, v, w, h, d):
    """Ділянки текстури коробки: перед, зад, правий і лівий бік, верх."""
    return {"front": (u + d, v + d, w, h), "back": (u + 2 * d + w, v + d, w, h),
            "right": (u, v + d, d, h), "left": (u + d + w, v + d, d, h), "top": (u + d, v, w, d)}


def render(skin: Image.Image, yaw: float = 25.0, model: str = "classic", height: int = 320) -> Image.Image:
    arm = 3 if model == "slim" else 4
    # (x, y, z, w, h, d, uv базового шару, uv верхнього шару); y росте вгору
    parts = [(-4, 24, -4, 8, 8, 8, (0, 0), (32, 0)), (-4, 12, -2, 8, 12, 4, (16, 16), (16, 32)),
             (-4 - arm, 12, -2, arm, 12, 4, (40, 16), (40, 32)), (4, 12, -2, arm, 12, 4, (32, 48), (48, 48)),
             (-4, 0, -2, 4, 12, 4, (0, 16), (0, 32)), (0, 0, -2, 4, 12, 4, (16, 48), (0, 48))]
    scale = 2
    unit = height * scale / 36.0
    W, H = int(height * 0.7) * scale, height * scale
    a, tilt = math.radians(yaw), math.radians(12)
    px = skin.load()
    quads = []

    def project(x, y, z):
        xr = x * math.cos(a) + z * math.sin(a)
        zr = -x * math.sin(a) + z * math.cos(a)
        yy = (y - 16) * math.cos(tilt) - zr * math.sin(tilt)
        depth = (y - 16) * math.sin(tilt) + zr * math.cos(tilt)
        return (W / 2 + xr * unit, H / 2 - yy * unit), depth

    for x, y, z, w, h, d, base_uv, over_uv in parts:
        for layer, (uv, grow) in enumerate(((base_uv, 0.0), (over_uv, 0.28))):
            x0, y0, z0 = x - grow, y - grow, z - grow
            w2, h2, d2 = w + 2 * grow, h + 2 * grow, d + 2 * grow
            # грань: нормаль, початок, вектор по стовпцях, вектор по рядках, яскравість
            geo = {"front": ((0, 0, 1), (x0, y0 + h2, z0 + d2), (w2, 0, 0), (0, -h2, 0), 1.0),
                   "back": ((0, 0, -1), (x0 + w2, y0 + h2, z0), (-w2, 0, 0), (0, -h2, 0), 0.7),
                   "right": ((-1, 0, 0), (x0, y0 + h2, z0), (0, 0, d2), (0, -h2, 0), 0.8),
                   "left": ((1, 0, 0), (x0 + w2, y0 + h2, z0 + d2), (0, 0, -d2), (0, -h2, 0), 0.8),
                   "top": ((0, 1, 0), (x0, y0 + h2, z0), (w2, 0, 0), (0, 0, d2), 1.1)}
            for name, (tu, tv, tw, th) in _faces(uv[0], uv[1], w, h, d).items():
                normal, origin, ex, ey, light = geo[name]
                nz = -normal[0] * math.sin(a) + normal[2] * math.cos(a)
                if normal[1] * math.sin(tilt) + nz * math.cos(tilt) <= 0.001:
                    continue  # грань відвернута від глядача
                for i in range(tw):
                    for j in range(th):
                        r, g, b, al = px[tu + i, tv + j]
                        if al < 10:
                            if layer == 1:
                                continue
                        pts, depth = [], 0.0
                        for di, dj in ((0, 0), (1, 0), (1, 1), (0, 1)):
                            p = [origin[k] + ex[k] * (i + di) / tw + ey[k] * (j + dj) / th for k in range(3)]
                            s, z_ = project(*p)
                            pts.append(s)
                            depth += z_
                        col = tuple(min(255, int(c * light)) for c in (r, g, b)) + (255,)
                        quads.append((depth / 4 + layer * 0.01, pts, col))
    img = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)
    for _z, pts, col in sorted(quads, key=lambda q: q[0]):
        draw.polygon(pts, fill=col)
    return img.resize((W // scale, H // scale), getattr(Image, "Resampling", Image).LANCZOS)
