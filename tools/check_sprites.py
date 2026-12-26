#!/usr/bin/env python3
"""Valida os sprites do Limiar (docs/05 §3.3, M3-T13). Só stdlib (leitor de PNG próprio).

Regras: nomes = SKUs (nenhum sobrando nem faltando), dimensões por SKU, cores opacas
em mobile/assets/palette.gpl, alpha binário (0/255), soma dos PNGs < 600 KB.
Uso: python3 tools/check_sprites.py [--self-test]
"""
import os
import re
import struct
import sys
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "mobile", "assets")
SPRITES = os.path.join(ASSETS, "sprites")
PALETTE = os.path.join(ASSETS, "palette.gpl")
BUDGET = 600 * 1024

FACES = ["m1", "1", "2", "3", "4", "5", "6", "7"]
BACKS = ["back_plain", "back_diamonds", "back_waves", "back_constellation",
         "back_eclipse", "back_stained_glass", "back_portal", "back_matte_gold"]
AVATARS = ["astronaut", "cat", "dragon", "fox", "owl", "phoenix", "robot", "wolf"]
ICONS = ["coin", "deck", "limit", "timer", "hit", "stay", "fold", "check", "allin", "reveal",
         "shop", "gift", "video", "settings", "sound_on", "sound_off", "back", "close", "lock",
         "crown", "warning", "wifi_off",
         # P-57 (D-045): ícones dos botões de aposta e da mesa
         "bet", "call", "leave", "confirm", "rebuy", "half_pot", "pot"]
CHIPS = ["graphite", "jade", "crimson", "gold"]
# M4-T6 (D-061): tela de Recompensas, padrão D (2x a grade em ap)
REWARDS = {**{f"moon_day_{d}": (64, 64) for d in range(1, 8)}, "stamp_claimed": (40, 40)}


def expected():
    """Mapa 'categoria/arquivo.png' -> (largura, altura) conforme docs/05 §3.3."""
    e = {}
    for v in FACES:
        e[f"faces/face_{v}.png"] = (112, 160)
        e[f"faces/face_{v}_mini.png"] = (56, 80)
    for b in BACKS:
        e[f"backs/{b}.png"] = (112, 160)
        e[f"backs/{b}_mini.png"] = (56, 80)
    for c in CHIPS:
        e[f"chips/chip_{c}_top.png"] = (12, 12)
        e[f"chips/chip_{c}_side.png"] = (12, 3)
    for a in AVATARS:
        e[f"avatars/avatar_{a}.png"] = (64, 64)
    for i in ICONS:
        # EXCECAO aprovada pelo PO (commit 27cd6ef, "padrão D", 2x o docs/05): 64x64 em vez de 16x16.
        e[f"icons/{i}.png"] = (64, 64)
    for r, size in REWARDS.items():
        e[f"rewards/{r}.png"] = size
    e["table/felt_border_9slice.png"] = (24, 24)
    for n, s in (("spark", 5), ("glint", 3), ("dust", 2)):
        e[f"fx/{n}.png"] = (s, s)
    e["brand/wordmark_limiar.png"] = (96, 24)
    # EXCECAO aprovada pelo PO (27cd6ef): imagem comum, sem pixelar, 64x64 (spec: 32x32).
    e["brand/app_icon_32.png"] = (64, 64)
    return e


# EXCECAO aprovada pelo PO (27cd6ef): app_icon_32 nao e pixel art, entao fica fora das
# checagens de paleta e de alpha binario (continua sujeito a nome, dimensao e orcamento).
EXEMPT_COLOR = {"brand/app_icon_32.png"}


def load_palette(text):
    cols = set()
    for line in text.splitlines():
        m = re.match(r"^\s*(\d+)\s+(\d+)\s+(\d+)\b", line)
        if m:
            cols.add(tuple(int(x) for x in m.groups()))
    return cols


def read_png(data):
    """Decodifica PNG 8 bits (tipos 2, 6, 3, 0, 4, nao entrelacado) para (w, h, [(r,g,b,a)...])."""
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("nao e PNG")
    pos, idat, plte, trns, hdr = 8, b"", None, None, None
    while pos < len(data):
        ln, typ = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + ln]
        pos += 12 + ln
        if typ == b"IHDR":
            hdr = struct.unpack(">IIBBBBB", body)
        elif typ == b"PLTE":
            plte = body
        elif typ == b"tRNS":
            trns = body
        elif typ == b"IDAT":
            idat += body
        elif typ == b"IEND":
            break
    w, h, depth, ct, _, _, il = hdr
    if depth != 8 or il != 0:
        raise ValueError("so PNG 8 bits sem entrelacamento")
    ch = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[ct]
    raw = zlib.decompress(idat)
    stride = w * ch
    rows, prev, p = [], bytearray(stride), 0
    for _ in range(h):
        f = raw[p]
        cur = bytearray(raw[p + 1:p + 1 + stride])
        p += 1 + stride
        for i in range(stride):
            a = cur[i - ch] if i >= ch else 0
            b = prev[i]
            c = prev[i - ch] if i >= ch else 0
            if f == 1:
                cur[i] = (cur[i] + a) & 255
            elif f == 2:
                cur[i] = (cur[i] + b) & 255
            elif f == 3:
                cur[i] = (cur[i] + (a + b) // 2) & 255
            elif f == 4:
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                pr = a if pa <= pb and pa <= pc else (b if pb <= pc else c)
                cur[i] = (cur[i] + pr) & 255
        rows.append(cur)
        prev = cur
    px = []
    for r in rows:
        for x in range(w):
            s = r[x * ch:(x + 1) * ch]
            if ct == 6:
                px.append(tuple(s))
            elif ct == 2:
                px.append((s[0], s[1], s[2], 255))
            elif ct == 0:
                px.append((s[0], s[0], s[0], 255))
            elif ct == 4:
                px.append((s[0], s[0], s[0], s[1]))
            else:
                i = s[0]
                a = trns[i] if trns and i < len(trns) else 255
                px.append((plte[3 * i], plte[3 * i + 1], plte[3 * i + 2], a))
    return w, h, px


def check_image(name, data, exp, palette):
    """Retorna lista de erros de um PNG."""
    errs = []
    try:
        w, h, px = read_png(data)
    except Exception as ex:  # noqa: BLE001
        return [f"{name}: PNG ilegivel ({ex})"]
    if name not in exp:
        return [f"{name}: nome desconhecido (nao e um SKU de docs/05 §3.3)"]
    if (w, h) != exp[name]:
        errs.append(f"{name}: dimensao {w}x{h}, esperado {exp[name][0]}x{exp[name][1]}")
    if name in EXEMPT_COLOR:
        return errs
    partial = sum(1 for p in px if p[3] not in (0, 255))
    if partial:
        errs.append(f"{name}: {partial} pixels com alpha parcial")
    bad = {p[:3] for p in px if p[3] == 255 and p[:3] not in palette}
    if bad:
        ex = ", ".join("#%02X%02X%02X" % c for c in sorted(bad)[:4])
        errs.append(f"{name}: {len(bad)} cores fora da paleta (ex.: {ex})")
    return errs


def run():
    exp = expected()
    palette = load_palette(open(PALETTE).read())
    errs, found, total = [], set(), 0
    for cat in sorted(os.listdir(SPRITES)):
        d = os.path.join(SPRITES, cat)
        if not os.path.isdir(d):
            continue
        for f in sorted(os.listdir(d)):
            name = f"{cat}/{f}"
            if not f.endswith(".png"):
                errs.append(f"{name}: arquivo inesperado")
                continue
            data = open(os.path.join(d, f), "rb").read()
            total += len(data)
            found.add(name)
            errs += check_image(name, data, exp, palette)
    for m in sorted(set(exp) - found):
        errs.append(f"{m}: faltando")
    if total >= BUDGET:
        errs.append(f"orcamento: {total} bytes >= {BUDGET}")
    for e in errs:
        print("ERRO", e)
    print(f"{len(found)} PNGs, {total / 1024:.0f} KB, {len(palette)} cores na paleta, {len(errs)} erro(s)")
    return 1 if errs else 0


def make_png(w, h, px, ct=6):
    def chunk(t, b):
        return struct.pack(">I", len(b)) + t + b + struct.pack(">I", zlib.crc32(t + b) & 0xFFFFFFFF)
    raw = b"".join(b"\x00" + b"".join(bytes(px[y * w + x]) for x in range(w)) for y in range(h))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, ct, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def self_test():
    pal = {(10, 15, 14), (198, 156, 69)}
    exp = {"fx/spark.png": (2, 2)}
    ok = [(10, 15, 14, 255), (198, 156, 69, 255), (0, 0, 0, 0), (10, 15, 14, 255)]
    cases = [
        ("valido", "fx/spark.png", make_png(2, 2, ok), 0),
        ("cor fora da paleta", "fx/spark.png", make_png(2, 2, [(1, 2, 3, 255)] + ok[1:]), 1),
        ("alpha parcial", "fx/spark.png", make_png(2, 2, [(10, 15, 14, 128)] + ok[1:]), 1),
        ("dimensao errada", "fx/spark.png", make_png(3, 2, ok + ok[:2]), 1),
        ("nome desconhecido", "fx/outro.png", make_png(2, 2, ok), 1),
        ("transparente ignora cor", "fx/spark.png", make_png(2, 2, [(1, 2, 3, 0)] + ok[1:]), 0),
    ]
    fail = 0
    for label, name, data, n in cases:
        got = len(check_image(name, data, exp, pal))
        good = (got == 0) if n == 0 else (got >= 1)
        print(("ok   " if good else "FALHA"), label, got)
        fail += 0 if good else 1
    return 1 if fail else 0


if __name__ == "__main__":
    sys.exit(self_test() if "--self-test" in sys.argv else run())
