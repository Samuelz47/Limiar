# Prompts dos ícones (P-57 e P-58, D-045)

> O PO gera na própria GPU. Mesmo modelo de prompt dos ícones da M3-T13 (`mobile/assets/sprites/sources.json`), para o estilo combinar.

## Como entregar

- **Ícones dos botões (P-57):** 64×64 px, fundo transparente, só cores da `mobile/assets/sprites/palette.gpl`. Gerar grande e reduzir com **vizinho mais próximo** (nearest neighbor), sem suavizar. Salvar com os nomes abaixo em `mobile/assets/sprites/icons/`. O `tools/check_sprites.py` confere tamanho e paleta.
- **Ícone do app (P-58):** mestre 1024×1024 sem transparência + primeiro plano 432×432 com transparência + uma cor de fundo (hex da paleta). O MOB gera os tamanhos de iOS e Android e a tela de abertura.

## Ícones novos (7)

### `bet.png` — APOSTAR / AUMENTAR
```
pixel art game item icon of a short stack of gold poker chips with a bold plus sign above it, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `call.png` — PAGAR
```
pixel art game item icon of two equal stacks of gold poker chips side by side with a small equals sign between them, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `leave.png` — SAIR DA MESA / SAIR
```
pixel art game item icon of an open doorway with a bold arrow pointing out to the right, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `confirm.png` — CONFIRMAR
```
pixel art game item icon of a bold thick check mark symbol, engraved matte gold check mark on a small dark graphite round button, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `rebuy.png` — RECOMPRAR
```
pixel art game item icon of a small pile of gold coins with a bold circular arrow wrapping around it, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `half_pot.png` — ½ POTE
```
pixel art game item icon of a round gold pot of coins cut exactly in half, only the left half visible, flat side clean and straight, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `pot.png` — POTE
```
pixel art game item icon of a round gold pot overflowing with coins, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

## Ícones para refazer (4)

### `fold.png` — DESISTIR (o atual parece um verso de carta)
```
pixel art game item icon of two playing cards face down being tossed away, tilted and sliding to the left, with two short motion lines, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `check.png` — PASSAR
```
pixel art game item icon of a bold double chevron arrow pointing right, matte gold on a small dark graphite round button, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `reveal.png` — MOSTRAR
```
pixel art game item icon of a single playing card face up with a bold open eye symbol above it, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

### `settings.png` — Ajustes
```
pixel art game item icon of three horizontal slider bars with round gold knobs at different positions, single isolated object, front view, bold simple shapes, thick dark outline, centered, muted palette of dark graphite, deep emerald green and matte gold, light from top left, plain flat light gray background, sharp pixels, readable at small size
```

## Ícone do app (iOS e Android)

### `app_icon_master.png` — 1024×1024, sem transparência
```
pixel art mobile app icon, square tile filling the whole image, dark graphite and deep emerald background, a large matte gold crescent moon floating above a thin glowing gold horizontal threshold line, a few tiny gold stars, symmetrical, centered, minimal, bold simple shapes, sharp pixels, light from top left, no text
```
Mesmo prompt do `brand/app_icon_32.png` atual. Para um visual novo, troque só a descrição do objeto.

### `app_icon_foreground.png` — 432×432, com transparência (ícone adaptativo do Android)
```
pixel art, a large matte gold crescent moon above a thin glowing gold horizontal line, a few tiny gold stars, centered, small inside the frame with wide empty margins, bold simple shapes, thick dark outline, sharp pixels, light from top left, plain flat solid magenta background, no text
```
Recortar o magenta para transparente. A arte precisa caber no círculo central de 288 px.
