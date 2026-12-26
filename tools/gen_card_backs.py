#!/usr/bin/env python3
"""Versos de carta desenhados por código (docs/05 §3.3, P-750, D-238).

Desenha em 56x80 (o mini) e amplia 2x sem suavizar para o HD de 112x160. Só cores da paleta de docs/05 §2.1.
Requer Pillow (só dev). Uso: uv run --with pillow python tools/gen_card_backs.py
"""
import math
import os

from PIL import Image, ImageDraw

OUT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                   "mobile", "assets", "sprites", "backs")
C = {k: tuple(int(v[i:i+2], 16) for i in (0, 2, 4)) + (255,) for k, v in dict(
    abyss="0A0F0E", felt900="0E1B17", felt800="132822", felt700="1A3A30", felt500="2C5E4C",
    g800="1B2023", g600="2A3135", g400="4B565B", ink="08090A", p100="EDE6D3", p300="C9C0A8",
    au300="E3C47E", au500="C69C45", au700="87672A", amber="DE8A2F", j400="47A98C", j700="1F5C4B",
    t500="5F5A4E").items()}
W, H = 56, 80
CX, CY = 27.5, 39.5
BAYER = [[0, 8, 2, 10], [12, 4, 14, 6], [3, 11, 1, 9], [15, 7, 13, 5]]
def dith(x, y, t): return t > (BAYER[y % 4][x % 4] + .5) / 16
def base(bg):
    im = Image.new("RGBA", (W, H), C[bg]); return im
def frame(im, line="au700", band="g800", corner="au500", inset=3, stud=True):
    d = ImageDraw.Draw(im)
    for k in range(inset): d.rectangle([k, k, W-1-k, H-1-k], outline=C[band])
    d.rectangle([0, 0, W-1, H-1], outline=C["ink"])
    d.rectangle([inset, inset, W-1-inset, H-1-inset], outline=C[line])
    d.rectangle([inset+1, inset+1, W-2-inset, H-2-inset], outline=C["ink"])
    if stud:
        for x in (inset, W-1-inset):
            for y in (inset, H-1-inset):
                d.rectangle([x-1, y-1, x+1, y+1], fill=C[corner]); im.putpixel((x-1, y-1), C["au300"])
    for x in (0, W-1):
        for y in (0, H-1): im.putpixel((x, y), (0, 0, 0, 0))
    return im
def star(im, x, y, big=False, c="p300"):
    im.putpixel((x, y), C["p100" if big else c])
    if big:
        for dx, dy in ((1,0),(-1,0),(0,1),(0,-1)): im.putpixel((x+dx, y+dy), C["au700"])

def losangos():
    im = base("g800")
    for y in range(H):
        for x in range(W):
            u, v = abs(x-CX), abs(y-CY)
            a, b = (x-28+(y-40)) % 12, (x-28-(y-40)) % 12
            if a == 0 or b == 0: c = "g600"
            else: c = "g800"
            if a == 0 and b == 0: c = "au700"
            m = u*1.1 + v*.78          # medalhão
            if m < 25: c = "ink"
            if m < 24: c = "au500" if y < CY else "au700"
            if m < 22.6: c = "felt900"
            if m < 20.5: c = "felt800"
            if m < 15: c = "au700"
            if m < 13.8: c = "felt900"
            if m < 12: c = ("j400" if x < CX else "j700") if y < CY else ("felt500" if x < CX else "felt700")
            if m < 6.2: c = "ink"
            if m < 5: c = ("au300" if x < CX else "au500") if y < CY else ("au500" if x < CX else "au700")
            im.putpixel((x, y), C[c])
    return frame(im)

def mare():
    im = base("abyss"); hor = 38
    mx, my, r = 27.5, 23.5, 10
    for y in range(H):
        for x in range(W):
            d = math.hypot(x-mx, y-my)
            c = "abyss"
            if y < hor and dith(x, y, max(0, (y-12)/70)): c = "felt800"
            if d < r+6 and dith(x, y, .45*(1-(d-r)/6)): c = "felt700"
            if d < r: c = "p100"
            if d < r and math.hypot(x-mx+2, y-my+2) > r-.2: c = "p300"
            im.putpixel((x, y), C[c])
    for (x, y, q) in ((23,20.5,2.3),(31.5,25.5,2.9),(30.5,18,1.3),(24.5,28,1.6)):
        for yy in range(H):
            for xx in range(W):
                if math.hypot(xx-x, yy-y) < q: im.putpixel((xx, yy), C["p300"])
    for x, y, b in ((10,12,1),(45,16,0),(13,27,0),(43,31,1),(37,9,0),(18,9,0),(9,33,0),(47,25,0)): star(im, x, y, b)
    # ondas em escamas: arcos concêntricos, de trás para a frente
    R, row = 8, 0
    for cy in range(hor+6, H+12, 5):
        off = 0 if row % 2 else R
        for cx in range(-R+off, W+R+1, 2*R):
            for y in range(max(hor-3, cy-R), min(H, cy+1)):
                for x in range(max(0, cx-R), min(W, cx+R)):
                    d = math.hypot(x-cx+.5, y-cy)
                    if d < R:
                        lit = abs(cx-28) <= 8
                        c = ("au300" if lit else "j400") if d >= R-1.1 else "felt900" if d >= R-2.6 else \
                            ("au700" if lit else "j700") if d >= R-3.7 else "felt800" if d >= R-5.2 else "felt500"
                        im.putpixel((x, y), C[c])
        row += 1
    return frame(im)

def eclipse():
    im = base("abyss")
    for y in range(H):
        for x in range(W):
            dx, dy = x-CX, y-CY; d = math.hypot(dx, dy); a = math.atan2(dy, dx)
            c = "abyss"
            t = (a/(2*math.pi)*16) % 1; k = round(a/(2*math.pi)*16) % 2
            off = min(t, 1-t)/16*2*math.pi*d     # distância até o raio mais próximo
            tip = (24 if abs(dx) < 5 else 28) if k == 0 else 23
            if 17 < d < tip and off < 1.7*(1-(d-17)/(tip-17)) + .25: c = "au500" if d < 22 else "au700"
            if d < 19 and dith(x, y, (19.5-d)/3): c = "au700"
            if d < 16.6: c = "au500"
            if d < 15.4: c = "au300"
            if d < 14.2: c = "ink"
            if d < 13.4: c = "abyss"
            im.putpixel((x, y), C[c])
    # anel de diamante
    for dx, dy, c in ((0,0,"p100"),(1,0,"p100"),(0,1,"p100"),(-1,0,"p100"),(0,-1,"p100"),(2,0,"au300"),(-2,0,"au300"),(0,2,"au300"),(0,-2,"au300"),(1,1,"au300"),(-1,-1,"au300"),(1,-1,"au300"),(-1,1,"au300")):
        im.putpixel((38+dx, 29+dy), C[c])
    # fases em cima e embaixo
    disc = {0: (1, 4), 1: (0, 5), 2: (0, 5), 3: (0, 5), 4: (0, 5), 5: (1, 4)}
    for cy in (7, 67):
        for i in range(5):
            x0 = 9 + i*8
            for yy, (l, r) in disc.items():
                for xx in range(l, r+1):
                    lit = {0: xx <= l+1, 1: xx <= 2, 2: True, 3: xx >= 3, 4: xx >= r-1}[i]
                    im.putpixel((x0+xx, cy+yy), C["au300" if lit else "g600"])
    for x, y, b in ((9,20,0),(46,20,0),(9,59,0),(46,59,0),(12,40,0)): star(im, x, y, b, "au700")
    return frame(im)

def portal():
    im = base("g800")
    tones = ["g800", "ink", "g600", "ink", "felt800", "ink", "felt700", "ink", "j700", "ink"]
    def arch(x, y, w, top):   # dentro do arco de meia-largura w
        dx = abs(x-CX)
        if dx > w: return False
        return y >= top+w or math.hypot(dx, y-(top+w)) <= w+.2
    floor = 58
    for y in range(H):
        for x in range(W):
            c = "g800"
            if y < floor:
                for i, (w, top) in enumerate(((21.6,8),(20.6,9),(17.6,13),(16.6,14),(13.6,19),(12.6,20),(9.6,25),(8.6,26))):
                    if arch(x, y, w, top): c = ["au700","g600","ink","felt800","ink","felt700","ink","j700"][i]
                if arch(x, y, 6.6, 30): c = "au700"
                if arch(x, y, 5.6, 31): c = "au300"
                if arch(x, y, 3.6, 35): c = "p100"
                if c in ("felt700", "j700", "felt800"):   # brilho que vaza
                    d = math.hypot(x-CX, (y-46)*.7)
                    if dith(x, y, max(0, (17-d)/16)): c = {"j700": "j400", "felt700": "j700", "felt800": "felt700"}[c]
            else:
                s = (y-floor)//4; e = (y-floor) % 4      # degraus
                half = 9 + s*4 + 3
                c = "ink" if e == 3 else ("g400" if e == 0 else "g600")
                if abs(x-CX) > half: c = "g800"
                beam = 5.6 + (y-floor)*.55
                if abs(x-CX) <= beam and abs(x-CX) <= half:
                    c = "ink" if e == 3 else ("au300" if e == 0 else "au500" if s < 2 else "au700")
            im.putpixel((x, y), C[c])
    for x, y, b in ((9,9,0),(46,9,0),(13,8,0),(42,8,0)): star(im, x, y, b, "au700")
    return frame(im)


# SKU de docs/02 §4 -> desenho
BACKS = {"back_diamonds": losangos, "back_waves": mare, "back_eclipse": eclipse, "back_portal": portal}

if __name__ == "__main__":
    for sku, draw in BACKS.items():
        mini = draw()
        mini.save(os.path.join(OUT, f"{sku}_mini.png"), optimize=True)
        mini.resize((W * 2, H * 2), Image.NEAREST).save(os.path.join(OUT, f"{sku}.png"), optimize=True)
        print(sku)
