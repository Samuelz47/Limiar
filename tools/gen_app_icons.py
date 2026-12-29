#!/usr/bin/env python3
"""Gera os tamanhos do ícone do app a partir dos mestres do PO (P-58, M4-T23; arte "Portal", M4-T56).

Entradas: art/app_icon_master.png (1024, opaco), art/app_icon_foreground.png (432, alpha),
art/app_icon_p58.json (cor de fundo). Saídas: iOS AppIcon.appiconset + LaunchImage, Android mipmap-*,
mobile/assets/sprites/brand/app_icon_32.png (app e ícone do site).
O primeiro plano sai de tools/cut_app_icon_foreground.py.
Integração, não criação (regra 13): só recorta e redimensiona (Lanczos). Requer Pillow (só dev).
Uso: python3 tools/gen_app_icons.py
"""
import json, math, os
from PIL import Image

R = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
master = Image.open(f"{R}/art/app_icon_master.png").convert("RGB")
fg = Image.open(f"{R}/art/app_icon_foreground.png").convert("RGBA")
assert master.size == (1024, 1024) and fg.size == (432, 432)
bg = json.load(open(f"{R}/art/app_icon_p58.json"))["background"]


def safe(px):
    """Primeiro plano em px×px, sem o resíduo da redução fora do círculo seguro (66 dp de 108)."""
    img = fg.resize((px, px), Image.LANCZOS)
    c, lim = px / 2, px * 33 / 108
    a = img.getchannel("A")
    a.putdata([v if math.hypot(i % px + 0.5 - c, i // px + 0.5 - c) <= lim else 0
               for i, v in enumerate(a.tobytes())])
    img.putalpha(a)
    return img


# iOS: mantém os nomes do Contents.json existente
ios = f"{R}/mobile/ios/Runner/Assets.xcassets"
for fn in os.listdir(f"{ios}/AppIcon.appiconset"):
    if not fn.endswith(".png"):
        continue
    base, scale = fn[len("Icon-App-"):-4].split("@")
    px = round(float(base.split("x")[0]) * int(scale[0]))
    master.resize((px, px), Image.LANCZOS).save(f"{ios}/AppIcon.appiconset/{fn}")

# Tela de abertura iOS: símbolo (primeiro plano) sobre a cor de fundo (definida no storyboard)
for fn, s in (("LaunchImage.png", 1), ("LaunchImage@2x.png", 2), ("LaunchImage@3x.png", 3)):
    px = 96 * s
    fg.crop((72, 72, 360, 360)).resize((px, px), Image.LANCZOS).save(f"{ios}/LaunchImage.imageset/{fn}")

# Sprite de marca (64×64, sem pixelar nem quantizar); o site copia este arquivo
master.resize((64, 64), Image.LANCZOS).convert("RGBA").save(f"{R}/mobile/assets/sprites/brand/app_icon_32.png")

# Android: legado (48 dp) e adaptativo (108 dp) por densidade
res = f"{R}/mobile/android/app/src/main/res"
dens = {"mdpi": 1, "hdpi": 1.5, "xhdpi": 2, "xxhdpi": 3, "xxxhdpi": 4}
for d, m in dens.items():
    os.makedirs(f"{res}/mipmap-{d}", exist_ok=True)
    master.resize((round(48 * m),) * 2, Image.LANCZOS).save(f"{res}/mipmap-{d}/ic_launcher.png")
    safe(round(108 * m)).save(f"{res}/mipmap-{d}/ic_launcher_foreground.png")
    # símbolo da splash do Android 12+ (mesma arte, 288 dp)
    safe(round(108 * m)).save(f"{res}/mipmap-{d}/ic_splash.png")
print("ok", bg)
