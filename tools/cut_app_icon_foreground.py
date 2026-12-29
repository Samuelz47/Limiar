#!/usr/bin/env python3
"""Recorta art/app_icon_foreground.png (432, alpha) do mestre "Portal" (M4-T56, D-296).

Só recorte e redução: nenhum pixel é redesenhado. A silhueta é a carta (moldura de ouro e o que
ela cerca), mais a escada e a estrela solta, com o contorno escuro da própria arte; os raios do fundo
saem. O conjunto é reduzido (Lanczos, alpha pré-multiplicado) e centrado
para caber inteiro no círculo seguro do Android (66 dp de 108 = raio 132 px). Requer Pillow.
Uso: python3 tools/cut_app_icon_foreground.py
"""
import math, os
from PIL import Image, ImageDraw, ImageFilter

R = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CANVAS, SAFE_RADIUS = 432, 132
# Vãos (px do mestre) entre as pontas de baixo da moldura e a escada; fecham a silhueta.
BRIDGES = [((300, 862), (340, 838)), ((735, 800), (690, 790))]
OUTLINE = 6  # px do mestre: o contorno escuro que a arte já tem em volta do ouro

master = Image.open(f"{R}/art/app_icon_master.png").convert("RGB")
assert master.size == (1024, 1024)
raw = master.tobytes()
gold = Image.frombytes("L", master.size, bytes(
    255 if r > 75 and r > b * 1.35 and r > g * 0.95 else 0
    for r, g, b in zip(raw[0::3], raw[1::3], raw[2::3])))
draw = ImageDraw.Draw(gold)
for a, b in BRIDGES:
    draw.line([a, b], fill=255, width=10)
ImageDraw.floodfill(gold, (0, 0), 128)  # o que se alcança pela borda é fundo
solid = gold.point(lambda v: 0 if v == 128 else 255)

card = solid.copy()
ImageDraw.floodfill(card, (512, 960), 200)  # escada, ligada à carta
card = card.point(lambda v: 255 if v == 200 else 0)
ImageDraw.floodfill(solid, (897, 262), 200)  # estrela (cabe sem reduzir o conjunto)
card.paste(255, mask=solid.point(lambda v: 255 if v == 200 else 0))
mask = card.filter(ImageFilter.MaxFilter(2 * OUTLINE + 1))

cut = master.convert("RGBA")
cut.putalpha(mask)
cut = cut.crop(mask.getbbox())


def enclosing_circle(alpha):
    """Menor círculo que cobre os pixels visíveis (busca iterativa no centro)."""
    w, h = alpha.size
    data = alpha.tobytes()
    pts = []
    for y in range(h):  # só os extremos de cada linha importam
        row = data[y * w:(y + 1) * w]
        if any(row):
            pts.append((len(row) - len(row.lstrip(b"\0")), y + 0.5))
            pts.append((len(row.rstrip(b"\0")), y + 0.5))
    cx, cy, step = w / 2, h / 2, w / 4
    for _ in range(2000):
        fx, fy = max(pts, key=lambda p: math.dist(p, (cx, cy)))
        d = math.dist((fx, fy), (cx, cy))
        cx, cy = cx + (fx - cx) / d * step, cy + (fy - cy) / d * step
        step *= 0.995
    return cx, cy, max(math.dist(p, (cx, cy)) for p in pts)


cx, cy, radius = enclosing_circle(cut.getchannel("A"))
scale = (SAFE_RADIUS - 2) / radius  # 2 px de folga para a suavização da redução
size = (round(cut.width * scale), round(cut.height * scale))
small = cut.convert("RGBa").resize(size, Image.LANCZOS).convert("RGBA")
out = Image.new("RGBA", (CANVAS, CANVAS), (0, 0, 0, 0))
out.paste(small, (round(CANVAS / 2 - cx * scale), round(CANVAS / 2 - cy * scale)))
# Lanczos pode deixar alpha residual (1–3 de 255) longe da borda: zera.
out.putalpha(out.getchannel("A").point(lambda a: a if a > 8 else 0))

far = max(math.dist((x + 0.5, y + 0.5), (CANVAS / 2, CANVAS / 2))
          for y in range(CANVAS) for x in range(CANVAS) if out.getpixel((x, y))[3])
assert far <= SAFE_RADIUS, far
out.save(f"{R}/art/app_icon_foreground.png")
print(f"ok: escala {scale:.3f}, pixel visível mais distante {far:.1f} px de {SAFE_RADIUS}")
