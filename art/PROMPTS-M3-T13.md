# Pacote de prompts: os 42 sprites que faltam (M3-T13)

Para rodar no seu fluxo (Colab, SDXL + LoRA pixel art), como nas faces, versos e avatares (D-019). **Os agentes não geram asset** (`AGENTS.md` regra 13): você gera, confere e entrega os arquivos; a M3-T13 só valida (`check_sprites.py`), registra no `pubspec.yaml` e fecha.

Spec de origem: `docs/05` §1 (direção de arte), §2.1 (paleta), §2.4 (grade) e §3.3 (lista). Nomes de arquivo = SKUs de `docs/02` §4.

---

## 0. Regras que valem para tudo

1. **Originalidade (regra 12).** Nenhum prompt cita jogo, série, programa, marca ou artista. Nada de "estilo de X". Os prompts abaixo já seguem isso: não acrescente referências.
2. **Paleta fechada.** As 24 cores do `docs/05` §2.1 (as que as 30 imagens atuais já usam, exatamente). Até 8 cores extras, só onde indicado (cinzas da borda da mesa e brilhos das partículas).
3. **Pixel de arte nítido.** Sem anti-aliasing, alpha só 0 ou 255, contorno de 1 px de arte em `ink900` (`#08090A`), luz vinda do **topo-esquerda**, sombra para baixo-direita.
4. **Clima:** "mesa à meia-luz": grafite-esmeralda quase preto, dourado fosco para o que é valioso, carmesim só para perigo. Sem neon, sem brilho de cassino, sem arco-íris.
5. **Escala:** 1× = 1 px de sprite por pixel de arte (chips, ícones, fx, borda, marca). Cartas usam 4 px por pixel de arte (HD), como as atuais.

### Paleta (24 tokens)

| Token | Hex | | Token | Hex |
|---|---|---|---|---|
| abyss | `#0A0F0E` | | gold300 | `#E3C47E` |
| felt900 | `#0E1B17` | | gold500 | `#C69C45` |
| felt800 | `#132822` | | gold700 | `#87672A` |
| felt700 | `#1A3A30` | | amber500 | `#DE8A2F` |
| felt500 | `#2C5E4C` | | crimson300 | `#D64657` |
| graphite800 | `#1B2023` | | crimson500 | `#B01F2E` |
| graphite600 | `#2A3135` | | crimson800 | `#560E17` |
| graphite400 | `#4B565B` | | jade400 | `#47A98C` |
| ink900 | `#08090A` | | jade700 | `#1F5C4B` |
| paper100 | `#EDE6D3` | | text100 | `#ECE6D6` |
| paper300 | `#C9C0A8` | | text300 | `#A8A190` |
| cardInk | `#1C1B19` | | text500 | `#5F5A4E` |

**Rampa extra (máx. 8; a T13 grava em `palette.gpl`):** cinzas `#1E1E1E` `#484848` `#727272` `#A0A0A0` `#D2D2D2` e branco `#F4F4F4`. Só para `table/felt_border_9slice.png` (escala de cinza, o tema tinge em runtime) e para os brilhos de `fx/`.

---

## 1. Parâmetros de geração (use os mesmos que funcionaram nos versos/avatares)

- SDXL Base 1.0 + VAE `madebyollin/sdxl-vae-fp16-fix` + LoRA `nerijs/pixel-art-xl`, **o mesmo peso/sampler/steps/CFG** do seu fluxo atual.
- **Truque do ÷8:** gere em resolução 8× o alvo e reduza com vizinho-mais-próximo. Cartas: `896×1280` → `112×160`. Fica pixel-perfect sem reamostragem.
- Gere **8 a 16 seeds** por arte, escolha a melhor, e registre seed + prompt (§5).
- Pós-processamento (seu pipeline `limiar_sprites.py`): recorte → ÷8 → quantizar para a paleta → alpha binário → contorno `ink900` de 1 px.

**Prefixo comum (positivo):**
```
pixel art, game asset, flat shading, limited palette, dark graphite and deep emerald green
with matte gold accents, clean 1px dark outline, light from top-left, crisp pixels,
no anti-aliasing, no gradients, centered, plain flat background
```

**Negativo comum:**
```
photo, realistic, 3d render, blurry, smooth gradient, anti-aliasing, glow, neon, rainbow,
text, letters, watermark, signature, logo, frame border, brand, character, face, hands,
busy background, noise, jpeg artifacts
```

---

## 2. O que dá para fazer por IA e o que não

A IA acerta bem **arte de carta** (112×160). Ela **erra** em sprites minúsculos (12×12, 16×16, 5×5) e em letras. Por isso:

| Trilha | Arquivos | Como |
|---|---|---|
| **A. IA (SDXL)** | `backs/back_diamonds*`, `backs/back_waves*` | prompts do §3 |
| **B. Código ou à mão** (Aseprite/LibreSprite, ou script Pillow) | `backs/back_plain*`, `chips/*` (8), `table/felt_border_9slice.png`, `fx/*` (3), `brand/wordmark_limiar.png` | descrição do §4, são desenhos simples e geométricos |
| **C. IA em alta + retoque manual** | `icons/*` (22), `brand/app_icon_32.png` | gere o ícone em 1024, reduza e **corrija pixel a pixel**; o §3.3 tem o conceito de cada um |

Se preferir **placeholders** (opção c do P-12) para B e C, avise a T13: ela faz um validador e deixa o resto para depois.

---

## 3. Prompts

### 3.1 Versos de carta (trilha A): 112×160 e mini 56×80
Gerar em `896×1280`, reduzir ÷8 para o HD; o **mini** é o HD reduzido ÷2 (vizinho-mais-próximo, depois quantizar de novo). Os versos atuais (`constellation`, `stained_glass`, `matte_gold`) têm moldura de 4–6 px, miolo escuro e filigrana dourada: mantenha a mesma família.

**`back_diamonds` (Losangos, Comum)**
```
<prefixo comum>, playing card back, full vertical card, repeating diamond lattice pattern,
thin matte gold lines on dark graphite, small diamond studs at intersections,
symmetrical, rounded rectangle card shape, narrow gold border
```
Cores: fundo `graphite800`, linhas `gold700`/`gold500`, brilhos pontuais `gold300`.

**`back_waves` (Ondas, Comum)**
```
<prefixo comum>, playing card back, full vertical card, rolling wave lines pattern,
ordered dither shading, dark emerald felt tones, soft stepped waves,
symmetrical, rounded rectangle card shape, narrow border
```
Cores: `felt900`, `felt800`, `felt700`, `felt500`, borda `gold700`. Deve lembrar o fundo da mesa (ondas de feltro com dither).

### 3.2 Verso liso: `back_plain` (trilha B, sugerido por código)
Sem arte: miolo `graphite800`, moldura interna de 1 ap `gold700` a 3 ap da borda, losango pequeno `gold500` no centro. É o **verso padrão** (as fixtures usam `back_plain`), então precisa existir antes do playtest.

### 3.3 Ícones UI (trilha C): 16×16, `icons/<nome>.png`
Gerar 1 ícone por imagem (`1024×1024`), centralizado, e reduzir. Corpo `text100`/`gold500`, contorno `ink900`; **fundo transparente**.

Prompt-modelo: `<prefixo comum>, tiny UI icon, <conceito>, single object, bold simple silhouette, readable at 16x16`

| Arquivo | Conceito (o `<conceito>` do prompt) |
|---|---|
| `coin` | round gold coin seen from the front with a notch rim |
| `deck` | stack of three cards seen from the side, slightly fanned |
| `limit` | gold ceiling line above a short bar, "threshold" meter |
| `timer` | round clock face with a single hand |
| `hit` | one card sliding out of a deck, arrow pointing out |
| `stay` | open hand palm facing forward, flat, stop gesture |
| `fold` | card folded in half pointing downward |
| `check` | closed fist knocking on a table, two small impact marks |
| `allin` | tall stack of coins with an arrow pointing up |
| `reveal` | card flipping, half face-up half face-down |
| `shop` | small shop awning with a tag |
| `gift` | wrapped gift box with ribbon |
| `video` | rounded play triangle inside a screen |
| `settings` | gear |
| `sound_on` | speaker with two sound waves |
| `sound_off` | speaker with a diagonal slash |
| `back` | left arrow |
| `close` | X mark |
| `lock` | padlock |
| `crown` | three-point crown |
| `warning` | triangle with an exclamation mark (this one is `crimson500`, with the ! in `paper100`) |
| `wifi_off` | wifi arcs with a diagonal slash |

Sinais obrigatórios (`docs/05` §2.1, "nunca só cor"): o `warning` precisa do `!`; o `sound_off` e o `wifi_off`, da barra diagonal.

**`brand/app_icon_32`** (32×32): `<prefixo comum>, app icon, crescent moon in matte gold above a thin horizontal threshold line, dark graphite square background, centered, minimal`. O nome "Limiar" é "limite/soleira"; a lua faz par com as faces lunares das cartas.

---

## 4. Descrições para a trilha B (código ou à mão)

| Arquivo | Tamanho | Descrição |
|---|---|---|
| `chips/chip_<cor>_top.png` | 12×12 | Ficha vista de cima: disco, contorno `ink900`, aro de 1 px na cor clara, 4 entalhes (N/S/L/O) em `paper100`, miolo na cor. |
| `chips/chip_<cor>_side.png` | 12×3 | Ficha de lado: 3 linhas, listras verticais alternadas (cor/`paper100`), contorno `ink900`. |
| cores (`<cor>`) | | `graphite` (`graphite600`/`graphite400`), `jade` (`jade700`/`jade400`), `crimson` (`crimson800`/`crimson500`), `gold` (`gold700`/`gold500`/`gold300`). |
| `table/felt_border_9slice.png` | 24×24 | Borda de feltro para 9-slice, **escala de cinza** (rampa extra), canto arredondado de 6 px, borda interna mais clara, dither ordenado leve. O tema tinge em runtime. |
| `fx/spark.png` | 5×5 | Estrela de 4 pontas `gold300` com centro `paper100`. |
| `fx/glint.png` | 3×3 | Cruz `paper100`. |
| `fx/dust.png` | 2×2 | 2×2 `text300`, alpha binário. |
| `brand/wordmark_limiar.png` | 96×24 | Palavra "LIMIAR" na **Silkscreen Bold** (já está em `mobile/assets/fonts/`), `gold500` com sombra `gold700` 1 px e contorno `ink900`. Renderize a fonte sem anti-aliasing; **não gere texto por IA**. |

---

## 5. Entrega

1. Arquivos em `mobile/assets/sprites/<categoria>/<nome>.png`, com os nomes exatos acima (PNG-32, só 1×, alpha 0/255).
2. Um `mobile/assets/sprites/sources.json` com a origem de cada arquivo (como no `sfx/sources.json`):
   ```json
   { "backs/back_diamonds.png": { "trilha": "A", "modelo": "SDXL base 1.0 + pixel-art-xl", "seed": 123456,
     "prompt": "…", "negativo": "…", "pos": "÷8, quantizado p/ paleta, contorno ink900" },
     "chips/chip_gold_top.png": { "trilha": "B", "metodo": "script Pillow" } }
   ```
3. Total **< 600 KB** (os 30 atuais ocupam 199 KB: sobram ~400 KB para os 42) e memória decodificada < 8 MB.
4. Depois me chame com a decisão do P-12 e o ZIP (ou a branch): a sessão da M3-T13 roda o `check_sprites.py`, grava `palette.gpl`, atualiza `LICENSES.md` e o `pubspec.yaml` e abre o PR.

### Conferência rápida no Colab (antes de entregar)

```python
from PIL import Image; import glob, os
PAL = {"0A0F0E","0E1B17","132822","1A3A30","2C5E4C","1B2023","2A3135","4B565B","08090A","EDE6D3","C9C0A8","1C1B19",
       "ECE6D6","A8A190","5F5A4E","E3C47E","C69C45","87672A","DE8A2F","D64657","B01F2E","560E17","47A98C","1F5C4B"}
EXTRA = {"1E1E1E","484848","727272","A0A0A0","D2D2D2","F4F4F4"}
SIZES = {"backs": {(112,160),(56,80)}, "chips": {(12,12),(12,3)}, "icons": {(16,16)}, "table": {(24,24)},
         "fx": {(5,5),(3,3),(2,2)}, "brand": {(96,24),(32,32)}}
total = 0
for f in sorted(glob.glob("mobile/assets/sprites/*/*.png")):
    cat = f.split("/")[-2]; im = Image.open(f).convert("RGBA"); total += os.path.getsize(f)
    if cat in SIZES and im.size not in SIZES[cat]: print("TAMANHO", f, im.size)
    for n, (r, g, b, a) in im.getcolors(1 << 20):
        if a not in (0, 255): print("ALPHA", f, a); break
        if a == 255 and f"{r:02X}{g:02X}{b:02X}" not in PAL | EXTRA: print("COR", f, (r, g, b)); break
print("total KB:", total // 1024)
```
