# 05 — UI/UX e Estilo Visual

> Dono: **Mobile & Game Feel Dev**. Mudanças de paleta ou tipografia precisam de aprovação do Orquestrador. Implementação: `mobile/lib/app/theme/`, `mobile/lib/features/table/`, `mobile/shaders/`, `mobile/assets/`.
>
> Este documento **não** muda regra de jogo. Tudo o que a UI mostra vem do servidor (`03`), exceto a soma das **próprias** cartas, que o cliente pode somar só para exibir (`04` A2.1).

---

## 1. Direção de arte

**Clareira (D-299).** O jogador vê a floresta de cima, com o portal junto ao rio e a lua sobre a cachoeira. As cartas permanecem em primeiro plano. A câmera passa para uma vista superior da mesa quando a partida começa. Os retratos mostram o rosto e parte dos ombros. Ivo começa como viajante comum. O lobby, a fila, as mesas, o tutorial, o perfil, a loja e as recompensas seguem o protótipo aprovado pelo PO em 2026-12-30; no perfil só mudam os retratos e os nomes. As descrições anteriores de composição e fundo cedem à Clareira nas telas redesenhadas. Dourado fosco marca o que é valioso (pote, limite, vitória). Carmesim é reservado para perigo (estouro, timer acabando, all-in). A sensação é de jogo de cartas tátil e sério, sem neon de cassino, sem caça-níquel, sem dourado brilhante.

| Pilar | Faz | Não faz |
|---|---|---|
| Nitidez | Pixels inteiros, contorno de 1 px de arte, sem anti-aliasing em sprite | Sprites borrados, escala fracionária em repouso |
| Sobriedade | Paleta escura e fechada (§2.1), brilho só em eventos | Arco-íris, gradientes saturados, luzes piscando sem evento |
| Tato | Cartas com peso: mola, inclinação, idle sutil | Animações lineares e "flutuantes" sem física |
| Legibilidade | Números grandes, contraste AA, nunca só cor como informação | Texto pixelado abaixo de 12 dp |

### 1.1 Referência de game feel e limites de originalidade
A referência de **sensação** é um roguelike de cartas pixelado do mercado (Balatro): cartas vivas, mola, tilt, pop numérico. A referência vale **só para física e ritmo**. É proibido reproduzir:
- O fundo psicodélico em espiral saturada, a camada de efeito CRT e a paleta vermelho/azul dele.
- Fontes, layout de HUD (painel lateral), molduras de carta, ícones, curingas ou qualquer asset.
- Qualquer texto, nome ou símbolo de terceiros (`AGENTS.md`, regra 12).

O que nos diferencia: cenários da floresta em pixel art, cartas **só numéricas** (−1 a 7) com **faces lunares** (a fase da lua cresce com o valor; −1 = eclipse com anel `jade400`, 7 = lua cheia com halo dourado), borda de mesa em feltro e a paleta grafite/esmeralda/dourado fosco.

---

## 2. Design system (tokens)

Arquivo: `mobile/lib/app/theme/tokens.dart` (gerado à mão a partir desta tabela; a tabela é a fonte).

### 2.1 Cores

| Token | HEX | Uso |
|---|---|---|
| `abyss` | `#0A0F0E` | Fundo mais profundo, letterbox, vinheta |
| `felt900` | `#0E1B17` | Fundo base do shader (tom 1) |
| `felt800` | `#132822` | Shader (tom 2), painéis |
| `felt700` | `#1A3A30` | Shader (tom 3), superfície da mesa |
| `felt500` | `#2C5E4C` | Realces do feltro, bordas internas |
| `graphite800` | `#1B2023` | Barra de ações, sheets |
| `graphite600` | `#2A3135` | Botão secundário, slots vazios |
| `graphite400` | `#4B565B` | Divisores, ícones inativos |
| `ink900` | `#08090A` | Contorno de sprites (1 px de arte), sombras |
| `paper100` | `#EDE6D3` | Face da carta |
| `paper300` | `#C9C0A8` | Sombra interna da carta, texto sobre carmesim |
| `cardInk` | `#1C1B19` | Numerais em `PixelDigits` sobre papel |
| `text100` | `#ECE6D6` | Texto primário |
| `text300` | `#A8A190` | Texto secundário |
| `text500` | `#5F5A4E` | Desabilitado |
| `gold300` | `#E3C47E` | Brilho do dourado, flash do pop |
| `gold500` | `#C69C45` | **Destaque principal**: pote, limite, botão primário |
| `gold700` | `#87672A` | Sombra do dourado, borda do botão primário |
| `amber500` | `#DE8A2F` | Aviso: timer ≤ 5 s, aposta a pagar |
| `crimson300` | `#D64657` | Texto de perigo sobre fundo escuro |
| `crimson500` | `#B01F2E` | Estouro, all-in, timer ≤ 3 s |
| `crimson800` | `#560E17` | Flash de vinheta de estouro |
| `jade400` | `#47A98C` | Carta −1, "salvo!", confirmação, timer > 5 s |
| `jade700` | `#1F5C4B` | Fundo de toast positivo |

Regras:
- Texto primário sobre `felt900`/`graphite800`: contraste ≥ 7:1. `gold500` sobre `graphite800`: ≥ 4,5:1 (validado no M3-T2: 6,45:1).
- **Exceção aprovada pelo PO (D-037):** os usos da tabela que ficam abaixo de AA para texto normal permanecem como estão: `crimson300` sobre `felt900` (4,10:1) e `graphite800` (3,81:1), e `paper300` sobre `crimson500` (3,76:1). O piso é 3:1 (`test/theme/tokens_test.dart`) e vale a regra de baixo, "nunca só cor". Onde a tela permitir, `text100` sobre `crimson500` (5,47:1) é melhor.
- **Nunca só cor**: estouro = carmesim **e** ícone ⚠ **e** texto "ESTOUROU". −1 = jade **e** sinal "−" no numeral.
- Paleta-mestre de sprites: os 24 tokens acima + até 8 cores extras de rampa (documentadas em `mobile/assets/palette.gpl`). Total ≤ 32 cores.

### 2.2 Temas de mesa (cosméticos `table_theme` de `02` §4)
O cenário inclui piso, tampo e borda. As cores da tabela abaixo continuam como referência do shader legado. Os itens equipados conservam seus identificadores e o servidor continua responsável pelo catálogo, pelos preços e pela posse.

| Identificador | Aparência na Clareira |
|---|---|
| `theme_graphite` | Clássica, com vento e pedra cinza |
| `theme_night_neon` | Cratera Lunar |
| `theme_copper` | Sequoia |
| `theme_aurora` | Horizonte |
| `theme_jade` e `theme_spring` | Jade e Nascente, com venda condicionada à inclusão no catálogo do servidor |

Os retratos são Ivo (`avatar_fox`), Cerne (`avatar_wolf`), Náira (`avatar_owl`), Dólmen (`avatar_robot`), Minguim (`avatar_cat`) e Vélar (`avatar_astronaut`). Dragão e Fênix saíram do jogo: a Loja não os mostra, e uma conta que os tenha equipados aparece com o Ivo, como qualquer avatar sem retrato. O cliente usa o nome do catálogo para itens desconhecidos.

A arte da Clareira fica em `mobile/assets/clareira/`. Cenários de 200 × 400 px (lago de 200 × 176 px) e retratos e ícones de 64 × 64 px têm paleta própria, fora da paleta e das medidas de §3.3. São os retratos dos seis avatares e os ícones `ajuda`, `ajustes`, `bau`, `fechar`, `ficha`, `loja` e `seta`. A camada de movimento respeita a preferência de reduzir animações.

| SKU | `uColorDeep` | `uColorMid` | `uColorHi` | Tint da borda |
|---|---|---|---|---|
| `theme_graphite` (padrão) | `#0E1B17` | `#132822` | `#1A3A30` | `#2C5E4C` |
| `theme_night_neon` | `#0D0E1C` | `#15183A` | `#1F2550` | `#3D4A9E` |
| `theme_copper` | `#141110` | `#241B16` | `#3A2A1F` | `#9A5B34` |
| `theme_aurora` | `#0B1618` | `#10292C` | `#1D3D3F` | `#5E4A8C` |

### 2.3 Tipografia
Fontes empacotadas em `mobile/assets/fonts/` (licença SIL OFL 1.1). **Não** usar download em runtime (`google_fonts`): offline e privacidade.

| Estilo | Fonte | Tamanho (dp) | Peso | Uso |
|---|---|---|---|---|
| `display` | Pixelify Sans | 40 | 700 | Título de resultado ("VOCÊ VENCEU") |
| `title` | Pixelify Sans | 28 | 600 | Títulos de tela, nome da sala |
| `body` | Pixelify Sans | 16 | 400 | Texto corrido, nomes de jogador |
| `caption` | Pixelify Sans | 12 | 400 | Rótulos secundários (mínimo absoluto) |
| `button` | Silkscreen | 16 | 700 | Botões (CAIXA ALTA) |
| `buttonLg` | Silkscreen | 24 | 700 | PUXAR / PARAR |
| `label` | Silkscreen | 12 | 400 | Chips de status ("ALL-IN", "PAROU") |

Todos os estilos desligam a ligadura `liga` (`FontFeature.disable('liga')`): no Pixelify Sans, `fi` vira um glifo que se lê mal ("Perfil", "Grafite"; D-137, P-212).

**Números do jogo** (limite, pote, stacks, valores de carta, timer) **não** usam fonte: usam `PixelDigits`, um `CustomPainter` com glifos bitmap próprios de 5×7 px de arte (`0–9`, `−`, `+`, `k`, `M` e a vírgula decimal `,` de 2×7 px, que o formato `12,5k` abaixo exige). Motivos: largura fixa (o count-up não "pula"), nitidez em escala inteira e identidade própria.

| Uso de `PixelDigits` | Escala (px de arte por pixel do glifo) |
|---|---|
| Limite no centro da mesa | 4 |
| Pote | 3 |
| Seu stack, timer | 2 |
| Stack do oponente (com 5 no arco, a coluna tem 36 ap: em escala 2, 3 dígitos ocupam 34 ap e os vizinhos encostam) | 1 |
| Canto das cartas mini | 1 |

Exceção (D-019): o valor das faces em tamanho normal vem **desenhado no sprite** (`faces/face_<v>.png`, §3.3), com glifo próprio de 7×11 px de sprite ampliado por Scale2x, cor dourada (ou `jade400` no −1) sobre canto escurecido com dither. Não passa por `PixelDigits`.

Formatação: até 9.999 o número é exibido inteiro; de 10.000 a 999.999 usa `12,5k`; daí em diante, `1,2M`. Separador decimal: vírgula (pt-BR). O valor **trunca** (nunca arredonda para cima, para não mostrar mais fichas do que o jogador tem): `12.599` → `12,5k`, `999.999` → `999,9k`; sem casa decimal quando ela é zero (`12k`, `1M`). Implementação: `formatChips` em `mobile/lib/core/pixel/`.

### 2.4 Grade de pixel e renderização pixel-perfect

- **Pixel de arte (`ap`)**: unidade de layout de todo sprite e elemento pixelado.
- `artScale` (pixels físicos por `ap`) = `clamp(floor(larguraFísica / 180), 3, 8)`. Em 1080 px de largura → 6 (tela com 180 ap de largura).
- 1 `ap` em dp = `artScale / devicePixelRatio`. Fica centralizado em `PixelGrid.of(context)`.
- Sprites: `Image(filterQuality: FilterQuality.none, isAntiAlias: false)`, tamanho = `spriteSize × artScale / dpr`. Só **escala inteira** de `artScale`.
- **Sprites HD** (D-019): faces e versos de carta têm **4 px de sprite por `ap`** (112×160 px ocupam 28×40 ap; mini 56×80 px ocupam 14×20 ap) e avatares têm **2 px por `ap`** (64×64 px ocupam 32×32 ap). O layout continua em `ap`; o tamanho desenhado é o do layout, sempre com `FilterQuality.none` (exceção: o verso reduzido no assento do oponente, §4.4). A escala física por px de sprite é `artScale / 4` (cartas) e `artScale / 2` (avatares): inteira em `artScale` 4 e 8 (cartas) e em 4, 6 e 8 (avatares). Nos demais casos (`artScale` 3, 5, 6 e 7) o vizinho-mais-próximo repete linhas de forma irregular. **Decisão da M3-T7 (D-039, goldens `card_artscale{4,6,8}.png`):** a carta **mantém o tamanho do layout** com `FilterQuality.none`; **não** usa `floor` da escala nem filtro bilinear. Motivo: 4 px de sprite ocupam exatamente `artScale` px físicos, então a grade de 1 ap (contorno, moldura, formas) fica exata e a irregularidade fica **dentro** de cada ap (o detalhe HD, como o dither, alterna 1 e 2 px físicos, ≈ 0,5 dp numa tela de 1080 px). O `floor` encolheria a carta para 2/3 do layout em `artScale` 6 (1/2 em 3), quebrando o wireframe de §4; o bilinear borraria a arte.
- **Em repouso**, posições de sprites e painéis pixelados são arredondadas para múltiplos de 1 `ap` (`PixelSnap`). **Em movimento** (mola, tilt, voo de ficha) a posição é livre e o snap volta quando a animação acaba.
- `CustomPainter` pixelado desenha só retângulos alinhados ao grid (`canvas.drawRect` com coordenadas inteiras em `ap`), com `Paint()..isAntiAlias = false`.
- Espaçamento: múltiplos de 2 `ap` (`s1 = 2ap`, `s2 = 4ap`, `s3 = 6ap`, `s4 = 8ap`, `s6 = 12ap`).
- Alvos de toque: ≥ 48 dp, mesmo que o desenho seja menor (área de toque invisível).
- Impeller ligado (padrão). `RepaintBoundary` em cada assento, em cada carta e no fundo.

---

## 3. Pipeline de assets (zero 3D)

### 3.1 O que é código Flutter puro

| Elemento | Implementação |
|---|---|
| Face das cartas (−1 a 7) | **Sprite** (D-019, antes `CardFacePainter`): `faces/face_<v>.png` em 28×40 ap com o valor já desenhado nos cantos; mini `faces/face_<v>_mini.png` em 14×20 ap, sem valor no sprite, com `PixelDigits` escala 1 no canto por cima |
| Numerais (exceto o valor das faces em tamanho normal) | `PixelDigits` (§2.3) |
| Botões, painéis, sheets, toasts | `PixelPanel`: 9-slice desenhado em código (borda de 1 ap `ink900`, chanfro de 1 ap claro em cima e à esquerda, escuro embaixo e à direita) |
| HUD: placa do limite, pote, badges, chips de status | `PixelPanel` + `PixelDigits` + Pixelify/Silkscreen |
| Anel do timer | `TimerRingPainter`: 24 segmentos discretos em volta do avatar (apagam 1 a 1) |
| Slider de aposta | `PixelSlider`: trilho de 2 ap, thumb de 8×8 ap, marcas em ½ pote / pote |
| Moldura do avatar e indicador de vez | `PixelPanel` com borda `gold500` piscando em degrau (2 estados, 500 ms) |
| Pilha do baralho | Pilha de 3 a 5 versos (sprite) deslocados 1 ap, quantidade por `deckCount` |
| Partículas | Sistema simples em `CustomPainter` (posição/velocidade/vida), desenhando sprites de partícula |

### 3.2 Fragment shader (GLSL)

Só **1 shader** no MVP: `mobile/shaders/felt_waves.frag` (declarado em `pubspec.yaml > flutter > shaders`), carregado com `FragmentProgram.fromAsset`. Ele desenha o fundo inteiro da mesa e do lobby.

| Uniform | Tipo | Valor |
|---|---|---|
| `uSize` | vec2 | Tamanho em px físicos |
| `uTime` | float | Segundos (congelado se "Reduzir movimento") |
| `uPixel` | float | `artScale` (o shader pixeliza na mesma grade dos sprites) |
| `uColorDeep`, `uColorMid`, `uColorHi` | vec3 | Cores do tema (§2.2) |
| `uIntensity` | float | 0,0–1,0 (padrão 0,35; lobby 0,25) |
| `uVignette` | float | Força da vinheta (padrão 0,55) |
| `uPulse` | float | 0–1, anima flash de evento (estouro → carmesim, vitória → dourado) |
| `uPulseColor` | vec3 | `crimson800` ou `gold700` |

Algoritmo (esboço; o código final pertence ao M3-T9):

```glsl
#include <flutter/runtime_effect.glsl>
uniform vec2 uSize; uniform float uTime, uPixel, uIntensity, uVignette, uPulse;
uniform vec3 uColorDeep, uColorMid, uColorHi, uPulseColor;
out vec4 fragColor;

// Dither ordenado 4x4 sem arrays (o GLSL do Flutter não aceita array constante)
float bayer2(vec2 a) { a = floor(a); return fract(dot(a, vec2(0.5, a.y * 0.75))); }
float bayer4(vec2 a) { return bayer2(0.5 * a) * 0.25 + bayer2(a); }   // 0..1

void main() {
  vec2 cell = floor(FlutterFragCoord().xy / uPixel);          // grade de pixel de arte
  vec2 uv = (cell * uPixel - 0.5 * uSize) / uSize.y;
  float t = uTime * 0.06;                                      // muito lento
  float r = length(uv);
  float a = atan(uv.y, uv.x) + 0.35 * sin(r * 2.2 - t);        // torção leve (não espiral psicodélica)
  float w = sin(r * 7.0 - t * 2.0 + sin(a * 2.0 + t) * 0.8)
          + 0.5 * sin(uv.x * 5.0 + t * 1.3);
  w = 0.5 + 0.5 * (w / 1.5) * uIntensity;                      // 0..1 com amplitude contida
  float q = floor(w * 3.0 + bayer4(cell));                    // 3 tons + dither
  vec3 col = q < 1.0 ? uColorDeep : (q < 2.0 ? uColorMid : uColorHi);
  float vig = smoothstep(0.35, 1.05, r) * uVignette;
  col = mix(col, vec3(0.039, 0.059, 0.055), vig);              // abyss
  col = mix(col, uPulseColor, uPulse * (0.4 + 0.6 * vig));    // flash puxado para as bordas
  fragColor = vec4(col, 1.0);
}
```

Regras do shader:
- Custo-alvo ≤ 3 ms de GPU por frame no aparelho de referência (§7).
- Para (sem `uTime` avançando) com o app em background, com "Reduzir movimento" ligado e em telas sem animação (Loja).
- **Fallback**: se o tempo médio de raster for > 12 ms em 120 frames, `uTime` congela e o shader só redesenha em `uPulse`. Se `FragmentProgram` falhar ao carregar, usa um `Container` com `felt900` + `RadialGradient` de vinheta.

### 3.3 Sprites pixel art 2D

Faces, versos, recompensas e marca. Avatares, ícones e ficha são os da Clareira (§2.2). A ficha que voa é `assets/clareira/ficha.png` e a faísca da vitória é desenhada em código (D-299).

Ferramenta: Aseprite ou LibreSprite. Fontes `.aseprite` em `art/` (fora do bundle). Faces e versos ilustrados (D-019) vêm de um pipeline de IA (SDXL 1.0 + LoRA pixel art, renderizado fora do app) com pós-processamento em código: recorte, redução, quantização para a paleta §2.1, alpha binário e contorno; as faces são montadas a partir de **uma** moldura e **uma** lua, com a fase de cada valor feita em código. Modelos e licenças em `mobile/assets/LICENSES.md`. Export: PNG-32, só 1×, sem anti-aliasing, paleta §2.1, contorno de 1 ap `ink900`, luz vinda do topo-esquerda. Caminho: `mobile/assets/sprites/<categoria>/<nome>.png`.

| Categoria | Arquivos | Tamanho (ap) | Qtde |
|---|---|---|---|
| Faces de carta (D-019) | `faces/face_<v>.png` + `faces/face_<v>_mini.png`, `v` ∈ `m1`, `1`…`7` (`m1` = −1) | 112×160 e 56×80 px (28×40 e 14×20 ap) | 16 |
| Versos de carta (`card_back`, `02` §4) | `backs/<sku>.png` + `backs/<sku>_mini.png` para os 8 SKUs; Losangos, Maré, Eclipse e Portal são desenhados por `tools/gen_card_backs.py` (D-238) | 112×160 e 56×80 px (28×40 e 14×20 ap) | 16 |
| Marca | `brand/wordmark_limiar.png`, `brand/app_icon_32.png` (64×64, ícone do site). Ícone do app e tela de abertura: arte "Portal" (`art/app_icon_*`, D-296), com fundo `#031A17` | 96×24, 64×64 | 2 |
| Recompensas (M4-T6, D-061) | `rewards/moon_day_<d>.png`, `d` ∈ 1…7: a lua das faces com a fase do dia da sequência (dia 7 = cheia + halo dourado); `rewards/stamp_claimed.png`: selo de cera `jade700`/`jade400` com ✓ `paper100` (dia resgatado e vídeo assistido) | 64×64 px (32×32 ap) e 40×40 px (20×20 ap) | 8 |
| **Total** | | | **42** |

Validação automática (`tools/check_sprites.py`, task M3-T13): toda cor ∈ `palette.gpl`, dimensões iguais às da tabela, sem pixels semitransparentes (alpha ∈ {0, 255}), nome igual a um SKU do catálogo de `02` (faces: `face_<v>`).

Orçamento: soma dos PNGs < 600 KB; memória decodificada < 8 MB.

---

## 4. Wireframe da mesa (retrato, uma mão)

Referência: 360×780 dp (180×390 ap com `artScale/dpr = 2`). Percentuais da altura útil (descontada a safe area).

```
┌──────────────────────────────────────────┐
│ [←]  INICIANTE · ANTE 10        [⚙] [🔇] │  6%  Barra superior
├──────────────────────────────────────────┤
│        ┌────┐     ┌────┐     ┌────┐      │
│        │ O2 │     │ O3 │     │ O4 │      │      Arco de oponentes: até 5
│        └────┘     └────┘     └────┘      │      (3 no topo, 2 nas laterais)
│       5 ▒ ▒     2 ▒ ▒ 3      1 ▒ ▒       │      5 = cartinha à mostra, só o número
│         540       90         1,2k        │ 28%  ▒ = carta fechada, o verso (§4.4)
│        ●40    ●20     —                  │      avatar 32 ap + anel do timer
│ ┌────┐                            ┌────┐ │      ● = aposta da rodada (§4.4)
│ │ O1 │                            │ O5 │ │
│ └────┘                            └────┘ │
│ 4 ▒ ▒ 1                          3 ▒ ▒   │
│  300                              80     │
│ ●20                              —       │
├──────────────────────────────────────────┤
│ [baralho 14]    ╔═══════════╗            │
│                 ║  LIMITE   ║            │ 18%  Placa do limite (dourado),
│                 ║     9     ║            │      pote(s), baralho, banner de fase
│                 ╚═══════════╝            │
│       POTE 250  ·  PARALELO 120          │
├──────────────────────────────────────────┤
│  ┌───┐ ┌───┐  ┆  ┌───┐ ┌───┐              │
│  │ 2 │ │ 1 │  ┆  │ 5 │ │ 1 │   SOMA 9 / 9 │ 22%  Suas cartas (28×40 ap, leque)
│  │   │ │   │  ┆  │ ★ │ │ + │   STACK 380  │      ★ = revelada, + = comprada
│  └───┘ └───┘  ┆  └───┘ └───┘   APOSTA 40  │      soma local só para exibir
│   NA MÃO      ┆    À MOSTRA                │      dois grupos separados (§4.4)
├──────────────────────────────────────────┤
│  ◔ 7s  SUA VEZ                           │
│ ┌──────────────────┐ ┌──────────────────┐│ 26%  ZONA DO POLEGAR
│ │      PUXAR       │ │      PARAR       ││      barra de ações contextual
│ └──────────────────┘ └──────────────────┘│
└──────────────────────────────────────────┘
```

Posições dos oponentes por tamanho de mesa (o jogador local fica sempre embaixo; os assentos giram para manter a ordem horária):

| Jogadores | Posições (sentido horário a partir do jogador local) |
|---|---|
| 2 (mesa esperando) | O3 topo centro |
| 3 (mesa esperando) | O2 topo esquerda, O4 topo direita |
| 4 | O1 lateral esquerda, O3 topo centro, O5 lateral direita |
| 5 | O1 lateral esquerda, O2 topo esquerda, O4 topo direita, O5 lateral direita |
| 6 | O1, O2, O3, O4, O5 (todas) |

### 4.1 Barra de ações por fase (35% inferiores da tela, polegar)

| Fase | Conteúdo |
|---|---|
| Esperando (não é sua vez) | Texto "VEZ DE {nome}" + anel do timer do jogador da vez. Sem botões |
| `ChoosingReveal` | Tira de status: "ESCOLHA A CARTA PARA MOSTRAR" e, sob o leque, a dica "TOQUE NUMA CARTA" no lugar da legenda `NA MÃO`, em `gold300`, até haver uma carta tocada (D-049). A carta tocada sobe (seleção). Botão primário `MOSTRAR` (dourado), habilitado após a seleção. Dá para trocar até o fim do tempo. Depois do `MOSTRAR` aceito pelo servidor (`yourChoice.slot` preenchido), a tira passa a "AGUARDANDO OS OUTROS JOGADORES" |
| `Betting`, `toCall == 0` | `PASSAR` (secundário) · `APOSTAR ▲` (primário). Sem `DESISTIR` (D-006) |
| `Betting`, `toCall > 0` | `DESISTIR` (secundário, carmesim no texto) · `PAGAR {x}` (secundário) · `AUMENTAR ▲` (primário) |
| Sheet de aposta (sobe acima da barra) | Valor em `PixelDigits` escala 3 · `PixelSlider` de `minBet/minRaiseTo` até `allInAmount` · atalhos `½ POTE`, `POTE`, `ALL-IN` · `CONFIRMAR`. Arrastar para baixo fecha. Os valores de `½ POTE` e `POTE` são o `halfPotTo` e o `potTo` do `legal` (o `amount` que o app manda); `null` = atalho desabilitado (D-231) |
| `HitOrStay` | `PUXAR` e `PARAR` grandes, 50/50, `buttonLg` |
| Fim da mão | Resultado no centro e destaque de quem ganhou (§4.4). A barra fica **sem botões** até a próxima mão: `SAIR DA MESA` não mora mais aqui (§4.4, D-049) |
| `RebuyOffer` | Sheet: slider de recompra do `min` até o menor entre `max` e `walletBalance`, com `Saldo: {x}` sob o título, `RECOMPRAR` / `SAIR`. Saldo abaixo do `min`: `Saldo: {x}. A recompra mínima é {min}.` e `RECOMPRAR` desabilitado. O servidor confere o saldo de novo (D-244) |

- Os botões habilitados vêm **só** do objeto `legal` do servidor. Sem `legal` → nada habilitado.
- O toque envia o comando e deixa o botão em estado "enviando" (pressionado, sem spinner) até o ack. Com erro, volta e mostra um toast curto.
- **Motivo do erro** (`error.reason`, `03` §3.4, D-231): quando vem um motivo conhecido, o toast usa o texto dele e fica 6 s em vez de 3 (é sobre dinheiro). `REBUY_PENDING`: `A recompra não entrou na mesa. Se o valor saiu da carteira, ele volta sozinho.` `TABLE_SUSPENDED`: `Esta mesa vai encerrar. Não há recompra nela.` Motivo desconhecido: o texto do `code`.
- **Fichas e fim da mão** (`03` §3.6, regras 6 a 8): o app copia `stack`, `handContrib` e `status` dos eventos, limpa a mesa no `handCleared` e passa de `Showdown` a `Payout` quando o relógio do servidor chega no `payoutAt` (também depois de reconectar, pelo `ending` do snapshot). O estouro e o "SALVO!" (§5.2) seguem pela soma local, só cosmética.

### 4.2 Outras telas (layout resumido)

| Tela | Estrutura (topo → polegar) |
|---|---|
| Lobby | Perfil, saldo e ajustes no topo. Logo e leque de cartas sobre a clareira. Setas alternam a faixa de entrada em fichas, sem exibir nomes de sala. Jogar abre o seletor de entrada. Como jogar abre o tutorial em janela. Loja e Recompensas ficam no rodapé; com o social ligado, Amigos entra à direita e Recompensas fica ao centro (§4.12). O avatar e o nome no topo abrem o Perfil. Na volta da mesa (botão, fim da mesa, expulsão ou `NOT_SEATED`), relê `/api/me`, `/api/wallet` e `/api/rooms`; como o cash-out termina depois do ack, o `/api/wallet` é relido 1 s depois e, enquanto vier `inPlay` > 0 ou a rede falhar, mais vezes (2, 4, 8 e 16 s depois). O saldo na tela é sempre o que o servidor devolveu (P-483) |
| Procurando mesa | Tela inteira do `JOGAR` até a primeira mão começar (D-237, D-242): no lugar do lobby enquanto o jogador está na fila e, como o servidor senta na hora e só depois chama os bots (`03` §4), por cima da mesa enquanto ela está em `WaitingForPlayers` sem nenhuma mão desde a entrada. Entre duas mãos, ao entrar numa mesa com mão em curso e ao reabrir o app, a mesa aparece direto. Mostra 3 cartas com o verso equipado subindo em onda (paradas com "Reduzir movimento"), `Procurando mesa...`, o valor de entrada e `Sair da fila` na zona do polegar (já sentado, envia `LeaveTable`, sem confirmação; o voltar do sistema faz o mesmo). Não diz quando nem com quem a mesa começa. Sem asset novo |
| Recompensas | A lua do dia ilumina o lago. Calendário de sete dias com selo de resgate, destaque para hoje e halo no sétimo dia. Resgate manual, vídeos e contagem até a renovação do servidor. |
| Loja | Mercador na mata. O item selecionado flutua sobre o balcão. Abas de mesas, versos, avatares e fichas (§4.10). Prateleira horizontal, prévia de mesa e confirmação antes de comprar. |
| Perfil (S1-T19) | Clareira, com voltar, título e ajustes da mesa (§5.5). Avatar em destaque, painel com nome gerado e saldo do servidor. Com o social ligado, o nick substitui o nome quando existir, e aparecem `Editar nick` e `Compartilhar perfil` (§4.12). Equipados em uma moldura com Mesa, Verso e Avatar. `Conta e privacidade` leva à seção abaixo, na mesma rolagem, com [Política de Privacidade](https://limiar.mastsoft.tech/privacidade/) e [Termos de Uso](https://limiar.mastsoft.tech/termos) (navegador ou endereço em região viva se falhar, P-925), vínculos e estado da conta, salvar, código da conta e `EXCLUIR CONTA` no fim do painel, sem submenu (§4.8), privacidade dos anúncios quando o UMP exigir (§4.6), Licenças, Como jogar (§4.11), nomes dos itens equipados e atalho para a Loja. |
| Amigos | Só com o social ligado (§4.12). Avatar e nick próprios, `Adicionar` e `Pedidos`, a turma e os bloqueados. |
| Meu nick (S1-T15, só com o social ligado) | Campo de até 16 caracteres, com maiúsculas e minúsculas como digitadas · o texto diz que o nick aparece no lobby, no Perfil e para os amigos, e qual é o nome gerado que continua na mesa pública · sem nick e sem troca anterior, ou se o servidor pedir (`RULES_REQUIRED`): as regras de conduta (texto aprovado pelo PO: "Nada de nick ofensivo ou que se passe por outra pessoa." e "Respeite os outros: assédio pode ser denunciado.") e a caixa de aceite, desmarcada · `Voltar ao nome gerado`, com confirmação, só para quem tem nick e também durante a espera · espera: a hora em que dá para trocar (`nextChangeAt`) e quanto falta pelo relógio do servidor; `Salvar nick` fica preso até lá, menos se esse relógio não estiver sincronizado. O app só confere o formato (`03` §3.10.2). O erro e `Cancelar` / `Salvar nick` ficam fora da rolagem, sempre acima do teclado; recusa ou falha não apaga o campo, e mudar o texto tira o erro. Salvar volta ao Perfil, ou a Amigos para quem veio de lá sem nick, já com o nick novo em todas as telas. O voltar do sistema fecha a confirmação, depois a tela |
| Licenças | `VOLTAR` e título · "Fontes (SIL OFL 1.1)": um botão por família empacotada · "Bibliotecas": um botão por pacote, em ordem alfabética · o toque abre o texto completo da licença (`LicenseRegistry`); o voltar (botão ou sistema) vai do texto à lista e da lista ao Perfil |

### 4.3 Conexão encerrada pelo servidor e dessincronia (D-043)

O cliente não decide nada disso (`AGENTS.md` §4, regra 1): ele só reage ao que o servidor mandou (`03` §3.1, §3.3). Tudo é desenhado em código, com `PixelPanel` e os tokens de `§2`, sem asset novo.

**Estados terminais** (o hub para de vez, `HubStatus.closed`): **tela cheia**, não toast. O app não consegue jogar nesse estado, então um aviso que some deixaria o jogador tocando em botões que não fazem nada. A tela cobre o lobby e a mesa, é opaca (fundo `felt900`), engole todo toque e é uma região "viva" para leitor de tela (lê título e texto ao aparecer). Painel centrado, título em `LimiarText.title`, texto em `LimiarText.body`, botão (quando há) com alvo ≥ 48 dp. Não há timer nem haptic.

| Estado | Gatilho (`03`) | Título | Texto | Ação |
|---|---|---|---|---|
| Sessão em outro aparelho | `SessionReplaced` | `Sessão em outro aparelho` | `Sua conta foi aberta em outro aparelho. Só um aparelho joga por vez.` | Botão `JOGAR AQUI`: reconecta e assume a sessão (a outra é que cai). Nunca reconecta sozinho: brigar pela sessão derrubaria o outro aparelho em loop |
| App desatualizado | `ClientOutdated` (`pv` abaixo do mínimo) | `Atualização necessária` | `Esta versão do Limiar é antiga demais para jogar. Atualize o app na loja e abra de novo.` | Botão `ATUALIZAR` (D-275): abre a página do app na loja, fora do app (ver abaixo). Não há reconexão: o servidor recusaria de novo |

**Botão `ATUALIZAR`** (D-275). Já vai na primeira versão publicada: uma instalação sem ele nunca o ganha depois de ficar antiga demais.

- Android: `https://play.google.com/store/apps/details?id=tech.mastsoft.limiar` (o `applicationId`).
- iOS: `https://apps.apple.com/app/id6854238569`. O ID numérico (App Store Connect, Informações do app, "ID Apple") é público e entra no build por `--dart-define=APP_STORE_ID=6854238569`. Sem ele, ou fora do formato (só dígitos), a tela do iOS fica **sem botão**. `tools/check_release_defines.sh` recusa o release de produção sem o ID ou com outro número (D-327); no teste fechado ele continua opcional.
- Se a loja não abrir, a tela fica como está, o botão continua valendo e aparece abaixo dele, como região "viva": `Não foi possível abrir a loja. Abra a loja do aparelho e atualize o Limiar.`

Depois do `JOGAR AQUI`, o cliente pede o estado de novo (o servidor manda o `TableSnapshot` ao conectar se o jogador ainda está sentado; senão vale o aviso abaixo).

**Aviso "você não está mais na mesa"** (P-33): se o `Resync` volta `NOT_SEATED` enquanto o cliente achava que o jogador estava sentado (saiu por AFK ou falta de fichas enquanto estava offline, e o `PlayerRemoved` se perdeu), o app **descarta a mesa e volta ao lobby**, e mostra no lobby o painel de aviso (o mesmo painel `danger` das mensagens de erro do lobby, região viva para leitor de tela) com o texto `Você não está mais nessa mesa.` O aviso fica até o jogador tocar em `JOGAR` (some ao iniciar a ação). Se o jogador mesmo pediu para sair (`LeaveTable` em andamento), volta ao lobby sem aviso.

**Aviso de mesa** (`ServerNotice`, `03` §3.6; D-231): painel `sheet` sobre um véu que engole o toque, título em `LimiarText.title`, texto em `LimiarText.body`, um botão `ENTENDI`, região viva para leitor de tela. Sem timer, sem haptic e sem asset novo. Cada aviso aparece **uma vez por mesa** (mesmo repetido ou logo depois do snapshot) e fica até o toque, também depois da volta ao lobby. O voltar do sistema só fecha o aviso. Código desconhecido é ignorado.

| `code` | Quando aparece | Título | Texto |
|---|---|---|---|
| `TABLE_SUSPENDED` | `tableId` da mesa atual | `A MESA VAI ENCERRAR` | `Houve uma falha no servidor. A mão em andamento não conta. Você recebe o último valor gravado, que pode ser diferente do que aparece na mesa.` |
| `DRAINING` | Jogador numa mesa (não aparece no lobby). Se a mesma mesa for suspensa, vale o texto de suspensão | `MANUTENÇÃO` | `A mesa encerra no fim desta mão e suas fichas voltam para a carteira.` |

**Mesa sem snapshot** (P-34): "Sincronizando a mesa..." é só um estado de passagem. Se a mesa deve aparecer e o cliente não tem snapshot (ele chegou antes de a tela existir), o cliente pede `Resync`; se a chamada falhar, pede de novo quando a conexão voltar. A resposta é um snapshot (a mesa aparece) ou `NOT_SEATED` (aviso acima).

### 4.4 Ajustes de mesa do playtest (D-049)

Vêm do playtest da M3-T15 (P-54, P-55, P-59, P-60, P-61). Tudo é desenhado em código, mais a `ficha` da Clareira. O cliente só **exibe** o que o servidor mandou (`AGENTS.md` §4, regra 1): nada aqui soma apostas, compara mãos ou decide quem ganhou.

**Sair da mesa (P-54, D-305).** Alvo discreto de pelo menos 48 dp no alto, sem moldura, fora da barra de ações. Na mão em curso, **Sair ao fim** programa a saída depois do pagamento, antes do novo ante. Mostrar **Cancelar saída** só com a programação confirmada pelo servidor. A opção acompanha o assento na reconexão. Enquanto aguarda resposta, não repetir o comando. Se a mão já acabou, **Sair** sai em um toque por comando condicionado àquela mão. A resposta tardia nunca deve desistir da mão seguinte. O caminho para desistir imediatamente durante a mão continua pedindo a confirmação abaixo. Na falta de suporte do servidor, preservar a saída com confirmação e não simular o agendamento no aparelho.

| Elemento | Especificação |
|---|---|
| Painel | Centrado na tela, sobre um véu opaco que **engole o toque** (tocar fora não fecha: um toque repetido não pode fechar nem confirmar nada). Título `SAIR DA MESA?` (`LimiarText.title`), texto "Você deixa a mesa e volta ao lobby." (`LimiarText.body`) |
| Botões | `FICAR` (primário, à esquerda, é a saída segura) e `SAIR` (secundário, à direita). Alvos ≥ 48 dp. `SAIR` só chama o `LeaveTable` (o servidor decide o que acontece com a mão) |
| Sem `onLeave` | (já saindo) `SAIR` desabilitado |
| Recompra | O sheet de recompra (§4.1) já tem `RECOMPRAR`/`SAIR` como escolha explícita de dois botões e não ganha confirmação |

**Voltar do sistema na mesa (P-502, D-187; Android).** Com o jogador sentado, o voltar **nunca fecha o app** e não manda nada ao servidor. Ele age sobre o que está por cima, nesta ordem:

| Na tela | O voltar |
|---|---|
| Confirmação de sair | fecha só a confirmação |
| Sheet de ajustes | fecha só o sheet (§5.5) |
| Sheet de recompra | nada: a oferta é do servidor e tem `RECOMPRAR`/`SAIR` próprios |
| Sheet de aposta | fecha só o sheet |
| Painel das cartas de um oponente (§4.4, D-252) | fecha só o painel |
| Só a mesa (ou "Sincronizando a mesa...") | abre a **mesma** confirmação do `←`; se o `←` está desligado (já saindo), nada |

Com uma tela cheia por cima da mesa (conexão encerrada pelo servidor, §4.3; sessão encerrada ou conta bloqueada, §4.5), o voltar fica com o sistema. A confirmação não sobrevive à mesa: se o jogador é removido com ela aberta, a próxima mesa abre sem ela.

**Escolha da carta revelada (P-55).** A tira de status e a dica seguem a linha `ChoosingReveal` de §4.1; a dica mora sob o leque (e não numa segunda linha da tira) porque com texto 1,3 a tira já ocupa as duas linhas só com o título. A legenda reserva o espaço da dica enquanto a janela está aberta, então o leque não pula quando a carta é tocada. A decisão vem de `yourChoice` do servidor: `slot == null` = ainda não escolheu (mostrar a dica); `slot` preenchido = escolheu (esperar os outros). `yourChoice == null` = fora da mão ("AGUARDANDO A PRÓXIMA MÃO").

**Cartas à mostra × cartas na mão (P-59).** O leque do jogador local tem **dois grupos**, separados por um vão de 5 ap e uma linha pontilhada vertical de 1 ap (`graphite400`):

| Grupo | Cartas | Legenda (`LimiarText.label`, `text300`, centrada sob o grupo) |
|---|---|---|
| `NA MÃO` (à esquerda) | As que só você vê: as iniciais ainda fechadas para a mesa e, no showdown, as que o servidor abriu | `NA MÃO` |
| `À MOSTRA` (à direita) | As que a mesa inteira vê: a revelada (`origin: reveal`, marcador ★) e as compradas (`origin: hit`, marcador +) | `À MOSTRA` |

Um grupo vazio some (e o vão com ele). Os dois grupos usam o mesmo passo entre cartas, calculado para caber na faixa (mínimo 8 ap). A legenda entra na linha dos marcadores, abaixo da carta; `TableMinimums.handAp` sobe de 58 para 66 ap por causa dela. O alvo de toque de cada carta continua ≥ 48 dp e a chave do alvo segue o índice da carta no snapshot, não a posição na tela.

**Aposta da rodada por assento (P-60).** O assento mostra `Seat.roundContrib` exatamente como veio (o `BetPlaced` e o snapshot trazem o valor do assento; o cliente **não soma** nada):

| Quem | Onde | Forma |
|---|---|---|
| Oponente | Última linha do assento, abaixo do stack (+8 ap na altura do assento) | `ficha` de 7 ap + `PixelDigits` escala 1, `text100` |
| Você | Terceiro bloco da coluna à direita do leque, abaixo de `STACK`, com o rótulo `APOSTA` | `PixelDigits` escala 2, `text100` |

Só aparece com `roundContrib > 0` (zero é "ainda não apostou nesta rodada" e some junto com o fim da rodada, que o servidor zera). Leitor de tela: "apostou N na rodada".

**Leitura da mesa e fim de mão (D-305, prévia 3 aprovada).** Manter os valores das cartas abertas em papel e os versos nas fechadas (§4.4). O centro mostra o título `LIMITE` e o número grande abaixo em `PixelDigits`. Ao entrar em cada rodada de apostas, mostrar `Apostas` com o algarismo 1 ou 2 em destaque sobre fundo dourado. Na passagem para compras e na revelação, sinalizar a mudança sem interceptar as ações.

- **Showdown** (3 s para contar). Abrir as cartas autorizadas e deixar o limite livre. Mostrar uma barra de tempo por `ending.payoutAt`. Preservar os stacks anteriores à premiação. Ainda não indicar o vencedor por cor, ordem, valor, destaque das cartas, moldura, texto, som, vibração ou voo de fichas. Não somar cartas alheias.
- **Payout** (3 s). Somente agora mostrar os stacks pagos, os destaques dos assentos e um aviso central compacto de cerca de 70% da largura, com o desfecho do próprio jogador por extenso e o valor líquido com sinal. **Vitória** em verde, **Derrota** em coral, **Empate** em azul, desistência local em tom neutro. Mostrar o tempo restante para a próxima mão por `ending.nextHandAt`. Por W.O., ir direto ao pagamento sem expor cartas. O resultado não cobre o limite nem as cartas. O prazo é do servidor nas duas fases, inclusive na reconexão.
- Copiar o resultado e a variação enviados pelo servidor. Exemplo para o mesmo pote de 360 e contribuição efetiva de 120: ganhar tudo dá **+240**, dividir em duas partes iguais dá **+60** e não receber nada dá **−120**. Resultado e variação são independentes. Sem resumo, não inferir o líquido a partir dos potes ou stacks.
- Tocar a comemoração e vibração de vitória apenas para vitória com ganho positivo. Ao sincronizar, restaurar o estado visível sem repetir sons ou movimento do prêmio. Com movimento reduzido, manter rótulos e valores sem voos nem partículas. A fila de efeitos não segura uma mudança de fase.

**Quem ganhou a mão (P-61).** A partir do pagamento, além das fichas voando, o assento premiado (todo `seat` em `PotsAwarded.pots[*].winners`, inclusive vitória por W.O.) ganha, até o início da próxima mão:

| Elemento | Especificação |
|---|---|
| Moldura | O anel em volta do avatar vira sólido `gold500` (1 ap), sem timer |
| Valor ganho | Etiqueta dourada (`PixelPanelStyle.primary`) com `+{amount}`, no lugar da linha da aposta. O `amount` é o do `winners[]` do servidor, um por pote em que o assento ganhou, na ordem do pote (`index`): o cliente **não soma** prêmios de potes diferentes |
| Movimento | Nenhum: o destaque é estático (vale com "Reduzir movimento"). As fichas e o pop do stack (§5.2) seguem como estão |

A "melhor mão" do showdown (§5.1) continua só nas cartas e só para quem chegou ao showdown; a moldura e o valor valem para qualquer premiado.

---

**Cartas do oponente (P-144, D-131).** O assento mostra **só o número** de cada carta à mostra, numa cartinha de papel, e, no lugar de cada carta fechada, uma cartinha do mesmo tamanho com **o verso que o dono equipou** (`cardBackSku` do servidor; `02` §4: visível para toda a mesa). O estilo é o mesmo para qualquer quantidade de cartas. O cliente separa por `faceUp`, acha a revelada e as compradas por `origin` e não calcula nada: nenhuma soma ou total da mão alheia aparece.

| Elemento | Especificação |
|---|---|
| À mostra | 7×9 ap (o −1, 9×9 ap): papel `paper100` com os cantos de 1 ap cortados, sombra `ink900` de 1 ap no feltro, `PixelDigits` escala 1 em `cardInk` com sombra `paper300`. O −1 é `jade700`, com sinal estreito de 3 ap (o glifo de 5 ap levaria a carta a 13 ap) |
| Fechada | 7×9 ap: `backs/<sku>_mini.png` reduzido (≈ metade), com a mesma sombra no feltro. Exceção à regra de §2.4: `FilterQuality.medium`, porque com `none` a redução perde linhas do desenho e o verso não se reconhece. SKU sem sprite: verso desenhado por código |
| Ordem | Revelada, fechadas, compradas (ordem do servidor): `5 ▒ ▒ 1 2`. No showdown o número entra no lugar do verso |
| Vão | 1 ap; nada cobre um valor, então todo valor visível aparece inteiro |
| Melhor mão | Contorno `gold500` de 1 ap nas cartinhas, sem subir |
| Desistiu | Tudo a 55% de brilho |

*Conta de largura* (assento de 34 ap; colunas de 36 ap em 180 ap): revelada + 2 fechadas + 1 comprada = 4 × 7 + 3 vãos = **31 ap** (33 com um −1), uma fileira; com 2 compradas são 39 ap, duas fileiras. O pior caso (`01` §2–3: 35 cartas, mínimo 4 jogadores × 3 = 12 distribuídas, 23 para um só assento comprar) é **2 fechadas + 24 à mostra**, e **26 à mostra** no showdown.

1. Coube em 34 ap: **uma fileira**, em `y` 37–46 ap, toda abaixo do avatar.
2. Não coube: as três iniciais em cima (`y` 32–41) e as compradas embaixo (42–51).
3. As compradas não cabem numa fileira: tudo corre nas duas, na mesma ordem, e cada verso a partir do 2º se encaixa no anterior (sobram 3 ap dele).
4. Ainda não coube: as **compradas mais antigas** viram `+k` (`text300`, sem fundo), logo depois das iniciais. A revelada e as fechadas nunca somem. Com 2 fechadas, até 5 à mostra nada some, e cabem 7 positivas. Com `+k` ficam visíveis pelo menos 5 positivas, ou 4 com vários −1 (2 no extremo, com 10 ou mais resumidas).

- Com duas fileiras, a de cima cobre 2 ap da base do anel do avatar, nunca o rosto.
- Quando o servidor abre uma fechada (revelação e showdown), o verso se fecha (`scaleX` 1 → 0), as posições são refeitas e o número abre (0 → 1), com os tempos e o escalonamento de "Virar" (§5.1), sem o overshoot. "Reduzir movimento": 150 ms, sem escalonar.
- O nome fica em 52 ap: o assento tem 70 ap + nome (≈ 79,5 ap com texto 1,3, dentro dos 80 ap mínimos do arco).
- **Nome que não cabe (P-544, D-200).** O nome ocupa uma linha de 35 ap (0,5 ap além do assento de cada lado, 1 ap de vão entre vizinhos) e **nunca** corta o fim, onde está o número. Cabendo, aparece inteiro. Não cabendo, o nome gerado (`Adjetivo_Animal_NNN`, `03` §3.5) vira três letras de cada palavra e o número (`Valente_Morcego_227` → `Val_Mor_227`); três letras bastam para nenhuma das 400 combinações de palavras virar o mesmo rótulo (um teste lê as listas do servidor). Outro formato guarda o começo e os 4 últimos caracteres (`Inter…_999`). O que ainda sobrar (texto ampliado) encolhe a fonte, sem reticências. O leitor de tela lê o nome inteiro.
- Leitor de tela: "N fechadas, M à mostra" (grupo vazio omitido), com M contando todas, inclusive as resumidas em `+k`.
- Sem asset novo: papel, número e sombra em código; o verso é o sprite que já existe.

**Cartas antigas ao toque (M4-T44, D-252; P-342).** As compradas que o assento resume em `+k` aparecem num painel.

| Item | Especificação |
|---|---|
| Quando | Só com `+k` no assento: é o sinal de que há carta escondida, e sem ele o painel só repetiria o que já se vê |
| Alvo | O assento inteiro (34 ap de largura, ≥ 48 dp). Toque com `selectionClick` (§5.4). Os assentos não tinham outro toque |
| Conteúdo | O nome do oponente, **todas** as cartas dele na mão, na ordem de cima (revelada, fechadas, compradas), e `FECHAR` (≥ 48 dp). As mesmas cartinhas do assento com o dobro do tamanho, em quantas linhas precisar; fechada = o verso equipado. Melhor mão e desistência iguais às do assento |
| Nunca | Soma, total, contagem na tela, estouro, ranking ou dica sobre a mão alheia; valor de carta fechada (nem na semântica). O painel só mostra o que o assento já recebeu no snapshot (`AGENTS.md` §4, regras 1 e 3) |
| Lugar | Entre a barra superior e a zona do polegar: **não cobre** a barra de ações nem a tira do turno (o seu relógio). No máximo 600 dp de largura (§4.7). O véu escurece só essa faixa |
| Atualização | Segue o snapshot: carta comprada entra, fechada aberta pelo servidor troca de lado (sem giro). A sua vez pode chegar com ele aberto |
| Fecha | Toque fora dele ou em `FECHAR`; voltar do sistema (§4.4, tabela acima); quando a mão acaba (as cartas saem da mesa ou começa outra mão; no showdown elas ainda estão na mesa e o painel continua); quando o assento esvazia ou troca de jogador. Um toque na barra de ações ou na barra superior fecha o painel **e vale** como sempre |
| Movimento | Aparece e some sem animação, então "Reduzir movimento" não muda nada |
| Leitor de tela | O assento com `+k` é um botão ("ver todas as cartas"); no painel, cada carta é "carta N" ou "carta fechada", na ordem |

---

### 4.5 Conta guest: sessão perdida e bloqueios (D-054)

A conta é criada **em silêncio** no 1º acesso (`03` §3.7, `POST /api/auth/guest`; com o perfil da loja, §4.8.1): não existe tela de login, cadastro nem pergunta nossa. Antes dela só vem a checagem de idade da loja (§4.9). O jogador só vê algo quando o servidor diz que o app **não pode mais continuar com a conta que tinha**. O cliente não decide isso (`AGENTS.md` §4, regra 1): reage ao código de erro. Mesmo desenho dos estados terminais de `§4.3` (tela cheia, opaca, engole todo toque, região "viva" para leitor de tela, só `PixelPanel` e tokens, sem asset novo); o lobby e a mesa ficam montados por baixo.

| Estado | Gatilho (`03` §3.7) | Título | Texto | Ação |
|---|---|---|---|---|
| Sessão perdida | `401 INVALID_REFRESH` ao renovar (refresh vencido, desconhecido, reusado ou encerrado pelo 6º aparelho) | `Sessão encerrada` | `Não deu para manter a sessão neste aparelho. Se a conta estiver salva no perfil da loja, ela volta. Senão, abrimos uma conta nova, sem as fichas da anterior.` | Botão `CONTINUAR`: **só então** o app entra de novo (§4.8.1: loja primeiro, convidado depois). Sem o toque, nada é criado: criar uma conta sem avisar esconderia a perda das fichas |
| Conta suspensa | `403 ACCOUNT_BANNED` no `refresh` ou no `store` | `Conta suspensa` | `Esta conta está suspensa e não pode jogar.` | Sem botão. O `403` se repete a cada abertura (`03` §3.7): o app **mantém** os tokens, não cria outra conta e mostra o aviso de novo. Desfeita a suspensão, a mesma conta volta |
| Muitas contas na rede | `429 GUEST_LIMIT` | `Muitas contas novas` | `Esta rede abriu contas novas demais hoje. Tente de novo mais tarde ou em outra rede.` | Botão `TENTAR DE NOVO` |

- Falha de **rede** ou erro 5xx ao renovar **não** é sessão perdida: os tokens ficam como estão e o hub tenta de novo no backoff dele (`HubClient`). Só a recusa explícita do servidor apaga a conta do aparelho.
- Depois de `CONTINUAR`, se a rede falhar ao abrir a conta nova, o app não repete o aviso: a próxima conexão cria a conta em silêncio.
- `403 ACCOUNT_BANNED` vindo do `link` ou do `switch` fala **do perfil da loja ou da conta salva**, não da conta em uso: não bloqueia o app (§4.8.3).
- Depois da conta nova, o app reconecta o hub na hora (sem esperar o backoff).
- Os tokens ficam no Keychain/Keystore (`flutter_secure_storage`); o `deviceId` é um id aleatório gravado ali, na primeira abertura.

### 4.6 Vídeos recompensados (M4-T8, D-085)

Só **Rewarded** (`02` §3.3): nenhum banner, intersticial, rewarded interstitial, app open ou nativo. A compra de fichas com dinheiro real (`02` §8) não é anúncio: tem tela própria (§4.10) e não se mistura com o vídeo. O vídeo só é pedido na tela de Recompensas (o servidor recusa com `409 SEATED` a quem está numa mesa).

**Fluxo** (`02` §3.4; o app nunca credita): toque no slot → `POST /api/ads/session` (`nonce`) → `RewardedAd.load` do bloco do build → SSV com `userId` = `users.id` da conta e `customData` = `nonce` → `show()`. O callback `onUserEarnedReward` **não muda o saldo**: só marca que o anúncio foi até o fim. Com o anúncio fechado, o app consulta `GET /api/rewards/status` a cada 1 s, até 10 vezes, esperando `ads.usedToday` subir; o saldo mostrado é o do status (MOB-06). Se o servidor não confirmar em 10 s, o aviso é "Vídeo concluído. As fichas entram quando o servidor confirmar." e a próxima abertura da tela consulta de novo (o SSV do Google pode atrasar). Anúncio fechado antes do fim não consulta nada.

| Slot (`index` × `usedToday`) | Texto | Ação |
|---|---|---|
| `index < usedToday` | `ASSISTIDO` + selo | nenhuma |
| `index == usedToday`, build com vídeo, sem espera | `ASSISTIR +<amount>` (cor de botão) | toque abre o fluxo; alvo mínimo 48 dp |
| `index == usedToday`, sessão/anúncio em andamento | `ABRINDO VÍDEO...` / `CONFIRMANDO...` | nenhuma (sem toque duplo) |
| `index == usedToday`, `ads.nextAvailableAt` no futuro | `LIBERA EM HH:MM:SS` (`deadline − serverNow`, 1 s) | nenhuma; volta sozinho ao chegar a zero |
| `index > usedToday`, ou build sem vídeo | `ASSISTIR +<amount>` apagado | nenhuma |

Avisos (PT-BR, banner acima do botão `RESGATAR`; erro em `danger`, aviso em `surface`): vídeo confirmado `Vídeo confirmado: +300 fichas.` (SFX `purchase` + haptic médio, como o resgate, P-123); recusas `Saia da mesa para assistir a um vídeo.`, `Você já assistiu aos vídeos de hoje. Volte amanhã.`, `Aguarde um instante para o próximo vídeo.`, `Muitos pedidos. Tente de novo em instantes.`; falhas `Nenhum vídeo disponível agora. Tente mais tarde.`, `Vídeos indisponíveis nesta versão.` (prod sem ID real), `Assista ao vídeo até o fim para ganhar as fichas.` (fechou antes), `Sem conexão com o servidor. Tente de novo.`.

**IDs do AdMob** (`core/ads/ad_units.dart`; P-113): **dev e staging só usam os IDs de teste públicos do Google** (clicar em anúncio de produção da própria conta é tráfego inválido), com a exceção do experimento da P-173 no `staging`, abaixo; **prod exige os IDs reais** e, sem eles **ou com um bloco de teste do Google** no `--dart-define`, não mostra vídeo em vez de cair num ID de teste (SEC-R121-02, P-196; o servidor já recusa o `ad_unit` de teste quando `Ads__AdMob__AdUnitIds` está preenchida). Os IDs reais vêm da conta AdMob do PO e entram assim:

| ID | Onde entra |
|---|---|
| Bloco Rewarded Android / iOS (`ca-app-pub-…/…`) | build do app: `--dart-define=ADMOB_REWARDED_ANDROID=…` e `--dart-define=ADMOB_REWARDED_IOS=…`; servidor: `Ads__AdMob__AdUnitIds__0` (Android) e `__1` (iOS) no compose/`.env` (lista vazia = o SSV aceita qualquer bloco assinado pelo Google) |
| ID do **app** Android (`ca-app-pub-…~…`) | `-PadmobAppId=…` no Gradle (`android/app/build.gradle.kts`; manifesto `com.google.android.gms.ads.APPLICATION_ID`). Um build de **release** (`assembleRelease`/`bundleRelease`) com o ID de teste **falha** (M4-T28) |
| ID do **app** iOS | `ADMOB_APP_ID` num `ios/Flutter/AdMob.xcconfig` **fora do git** (como o `Signing.xcconfig`), incluído pelo `Release.xcconfig` (`Info.plist`, `GADApplicationIdentifier`). O padrão do repositório continua o de teste (build local); o release o troca e `tools/check_ads_formats.sh --binary <ipa> --release` recusa o de teste (rodar no release, M4-T16) |

`tools/check_ads_formats.sh --source` e `test/core/ads/ad_formats_test.dart` barram qualquer formato fora do escopo no código (inclusive os caminhos que não escrevem o nome da classe: preloaders de intersticial e app open, banner fluido e o canal de plataforma do plugin; D-096) e só deixam `core/ads/admob_gateway.dart` e `core/ads/consent_gateway.dart` importarem `google_mobile_ads`; `--binary <apk|aab|ipa> [--release]` faz a busca de classes no snapshot Dart do build e, no release, recusa o ID de app de teste. SDK: `google_mobile_ads` 9.3.0 (Apache-2.0; traz `webview_flutter*`, BSD-3-Clause).

**Teto de classificação dos anúncios (P-530, D-201).** `maxAdContentRating`: **iOS `MA`**, **Android `T`** até o IARC do Play confirmar 18 anos (depois, `MA`; D-176). O gateway aplica por `updateRequestConfiguration` antes do `initialize` e de todo pedido; se falhar, não pede anúncio. O valor do app prevalece sobre o do console.

#### Experimento: bloco próprio em anúncio de teste no `staging` (P-173, D-187)

**É um experimento, autorizado pelo PO em 2026-12-24.** Os blocos públicos não são da conta do PO, então o SSV deles não aponta para o nosso servidor. **Nenhuma fonte oficial do Google que encontramos diz que o callback de SSV dispara para anúncio de teste de um bloco próprio**; só a prova em aparelho responde, e a P-173 continua aberta até ela. O que as fontes dizem (lidas em 2026-12-24):

- um aparelho de teste recebe anúncios de produção em modo de teste com os blocos da própria conta: <https://support.google.com/admob/answer/9691433>, <https://developers.google.com/admob/android/test-ads>, <https://support.google.com/admob/answer/9388275>;
- o AdMob chama a URL de SSV a cada anúncio recompensado assistido até o fim, sem falar de anúncio de teste: <https://support.google.com/admob/answer/9603226>, <https://developers.google.com/admob/android/ssv>.

**O bloco do experimento é criado só para isto**, separado dos dois blocos de produção, com a URL de SSV apontando para o `staging`, e é **apagado ou desativado no fim** (SEC-R223-01). O APK é privado e do PO: **não vai para testadores nem para o repositório**.

**Regra do build** (os três `--dart-define` só existem para isto):

| Build | Bloco usado |
|---|---|
| `staging` com `ADMOB_STAGING_REWARDED_ANDROID` (ou `_IOS`) **e** `ADMOB_TEST_DEVICE` válidos | o próprio |
| `staging` com um dos dois ausente, malformado ou sendo bloco de teste | o público do Google |
| `staging` com o bloco próprio igual a `ADMOB_REWARDED_ANDROID` ou `_IOS` do mesmo build | o público do Google |
| `dev` | sempre o público |
| `prod` | nada muda: exige `ADMOB_REWARDED_*` reais e recusa bloco de teste; os três defines acima são ignorados |

`ADMOB_TEST_DEVICE` é o ID que o SDK escreve no log do aparelho (32 dígitos hexadecimais). O app o registra com `RequestConfiguration(testDeviceIds:)` **antes** de pedir o anúncio; se o registro falhar, não pede anúncio. O ID do **app** AdMob continua vindo de `-PadmobAppId` (tabela abaixo). Nenhum ID real vai para o repositório.

**Limite conhecido:** o app **não consegue conferir** que o ID informado é o do aparelho em que está rodando (o plugin não expõe essa consulta, e a guarda de anúncios proíbe chamar o SDK nativo). O mesmo APK em **outro** aparelho pediria anúncio de produção do bloco próprio. Por isso esse APK é só do aparelho do PO, e o PO liga também a proteção do console do AdMob (aparelho de teste e, para a versão do app, "app de teste"). Antes de tocar num anúncio, conferir o selo de teste nele; sem o selo, fechar sem tocar e desfazer o experimento.

#### Consentimento e privacidade dos anúncios (M4-T28, D-096; P-170, P-198)

O consentimento usa o **UMP** (User Messaging Platform) que já vem no `google_mobile_ads`: nenhuma dependência nova. A tela do consentimento é do SDK (a UI é do Google); o app não desenha nada e não tem asset novo.

**Quando roda.** Dentro do `RewardedService.watch()`, no toque num slot de vídeo e **antes** do pedido da sessão ao servidor e de qualquer `MobileAds.initialize`/`RewardedAd.load`. O app não fala com o AdMob na abertura, e quem nunca toca num vídeo nunca vê o aviso de consentimento. A única outra chamada é a do **Perfil** (abaixo, D-104 e D-110): ao abrir, num build com bloco de anúncio, ele atualiza as informações de consentimento (`requestConsentInfoUpdate`), sem mostrar formulário e sem pedir anúncio, e não repete enquanto a última atualização bem-sucedida tiver menos de 24 h (P-272, D-118). A ordem do `watch()` é: conta → ID do bloco → **consentimento** → `POST /api/ads/session` → anúncio. O consentimento antes da sessão evita deixar um nonce aberto no servidor para um anúncio que não vai carregar.

**O que o fluxo faz** (`core/ads/consent.dart` define o contrato e a regra; `core/ads/consent_gateway.dart` é o único que fala com o UMP): (1) `requestConsentInfoUpdate` (com `tagForUnderAgeOfConsent: false`: o app é 18+, ver `docs/release/termos.md`), (2) `loadAndShowConsentFormIfRequired` (só mostra se o Google exigir; o passo 1 nunca corre em dobro com o do Perfil, ver abaixo), (3) lê `canRequestAds` e o `ConsentStatus`. Uma falha de rede no passo 1 **não** bloqueia por si: vale o `canRequestAds` guardado da sessão anterior, como o Google recomenda. O app **não** guarda o resultado: o fluxo é refeito a cada vídeo (o formulário só aparece se o Google exigir); quem guarda a escolha entre sessões é o SDK (D-104).

**Regra do pedido** (função pura `AdConsentState`; testada):

| `canRequestAds` | `ConsentStatus` | O que acontece |
|---|---|---|
| `false` | qualquer | **Nenhum pedido de anúncio.** `RewardedUnavailable(consentRequired)` e o aviso `Para assistir a vídeos, responda ao aviso de privacidade.` O servidor não abre sessão |
| `true` | `obtained` | pedido **sem `npa`** (`AdRequest()`): a personalização segue o TC string |
| `true` | `notRequired`, `required`, `unknown` | pedido **não personalizado** (`AdRequest(nonPersonalizedAds: true)`) |

Atenção (SEC-R132-01, D-104): `obtained` só diz que o jogador **respondeu** ao formulário, inclusive recusando. Com `obtained` o app não marca `npa`, e a personalização segue a escolha gravada pelo UMP no aparelho (TC string do IAB TCF v2), que o SDK do Google lê em cada pedido; a prova em aparelho é a P-215. Ou seja: **o app só deixa de marcar `npa` depois de o jogador responder**. `RewardedAdGateway.loadAndShow` recebe `personalized` sem valor padrão, de modo que nenhum caminho esquece a escolha.

**LGPD (proposta de decisão, P-206).** O UMP só mostra o formulário onde a conta AdMob tem uma mensagem para a região. A página do Google lista a mensagem das leis europeias (EEA, Reino Unido e Suíça), a dos estados regulados dos EUA e uma de controle da personalização para as demais regiões; o app não tem lista própria de regiões, segue o que o SDK responde. No Brasil, o status volta `notRequired`, e a regra acima trata "não foi pedido" como "sem consentimento": **anúncio não personalizado**. É a leitura conservadora da LGPD (base legal para anúncio personalizado = consentimento) e custa receita por anúncio. O PO pode trocar depois (por exemplo, configurando a mensagem no AdMob também para o Brasil, caso o console permita) sem mudar código: o app já deixa de marcar `npa` quando o status é `obtained`.

**ATT (iOS).** `Info.plist` ganha `NSUserTrackingUsageDescription` (texto em PT-BR, abaixo) e o `SKAdNetworkItems` do Google. O app **não** chama o prompt do ATT por conta própria (isso pediria um pacote novo e uma decisão `D-xxx`): quem o mostra é o formulário do UMP, se o PO configurar no AdMob (Privacidade e mensagens) a **mensagem de explicação do IDFA**. Sem a autorização do ATT, o SDK não recebe o IDFA e o anúncio sai sem ele. Texto da chave: `O Limiar usa o identificador de publicidade do aparelho só para mostrar anúncios nos vídeos de recompensa e medir o resultado deles. Você escolhe se permite.` A lista de `SKAdNetworkItems` é a da página do Google (AdMob iOS, "Set up Google Mobile Ads SDK", copiada em 2026-12-20: o próprio Google e compradores de terceiros) e deve ser conferida a cada atualização do SDK.

**Opções de privacidade (UMP).** Onde o Google exige (`PrivacyOptionsRequirementStatus.required`: quem decide a região é o SDK, conforme as mensagens configuradas no AdMob, como EEA, Reino Unido, Suíça e estados regulados dos EUA), o app precisa de um ponto de entrada permanente para o jogador rever a escolha. Sem bloco de anúncio no build (a mesma guarda do `watch()`), `RewardedService.privacyOptionsRequired()` devolve `false` **sem chamar o UMP** (SEC-R142-02, D-110). Com bloco, antes de responder, ele atualiza as informações de consentimento (`requestConsentInfoUpdate`, **sem** `loadAndShowConsentFormIfRequired`), porque o Google só garante o requisito depois da atualização; se a atualização falhar ou não responder em 20 s, vale o valor que o SDK guardou (SEC-R132-02, D-104). Para o Perfil, uma atualização bem-sucedida (a do próprio Perfil ou a de um vídeo) **vale 24 h** (`kConsentInfoTtl`, D-118): dentro do prazo, abrir o Perfil de novo ou reler o requisito depois do formulário de opções só lê; vencido (ou se o relógio do aparelho voltou para antes da atualização), a abertura seguinte atualiza de novo, sem reiniciar o app; se ela falhou, a abertura seguinte tenta de novo. **Uma atualização em voo só:** vídeo e Perfil que se cruzam esperam a mesma chamada ao `requestConsentInfoUpdate`; se ela falhar ou não responder em 20 s, cada um segue o caminho fechado de sempre (o vídeo lê o `canRequestAds` guardado, o Perfil o requisito guardado) e a próxima tentativa pede outra. Fora desse cruzamento o fluxo do vídeo não muda: o `gather()` atualiza a cada vídeo, sem olhar o prazo. O **Perfil** mostra `Privacidade dos anúncios`, só quando `RewardedService.privacyOptionsRequired()` for verdadeiro, e o toque chama `RewardedService.showPrivacyOptions()`. **Botão (M4-T30, D-101; P-208).** `AdPrivacyButton` no `ProfileScreen`, logo acima de `IR PARA A LOJA`: botão de texto no estilo `LobbyButton` (`button`), rótulo `Privacidade dos anúncios`, alvo de toque ≥ 48 dp, **sem ícone nem asset**. O Perfil pergunta `privacyOptionsRequired()` ao abrir e **não desenha nada** enquanto a resposta não vem, se ela for `false` ou se falhar (falha fechada); sem `RewardedService` (build sem anúncios) o botão não existe. O toque chama `showPrivacyOptions()` (o formulário é do SDK) e, ao voltar, pergunta de novo, porque a escolha pode ter mudado a exigência.

**Permissões do SDK no Android (P-198).** O manifesto do app declara `INTERNET` e, agora de forma **explícita**, `com.google.android.gms.permission.AD_ID` (o SDK a mescla de qualquer jeito; declarar deixa a decisão visível e coberta por teste). **Fica o `AD_ID`**: sem `npa`, o pedido pode ser personalizado e usar o ID de publicidade (conforme a escolha no UMP); removê-lo (`tools:node="remove"`) só faz sentido se o PO optar por **só** anúncio não personalizado, e passa pelo Security. As demais (`ACCESS_NETWORK_STATE`, `ACCESS_ADSERVICES_AD_ID`, `ACCESS_ADSERVICES_ATTRIBUTION`, `ACCESS_ADSERVICES_CUSTOM_AUDIENCE`, `ACCESS_ADSERVICES_TOPICS`) vêm do SDK no build e entram no formulário das lojas (`docs/release/formulario-de-dados.md`); conferir o manifesto mesclado do primeiro build (`bundletool dump manifest`). O `user_id` do SSV (`users.id`, UUID interno sem nome) também vai ao Google em todo anúncio, e a Política de Privacidade (P-64) tem de dizê-lo.

**Teste em aparelho** (só dev/staging): `--dart-define=ADMOB_UMP_DEBUG_GEOGRAPHY=eea` (ou `other`) e `--dart-define=ADMOB_UMP_TEST_DEVICE=<hash do logcat/console>` forçam o formulário. Em **prod** os dois são ignorados.

### 4.7 iPad (M4-T42, D-200)

O app sai também para iPad, **só em retrato** e em tela cheia: `Info.plist` declara só `UIInterfaceOrientationPortrait` (iPhone e iPad) e `UIRequiresFullScreen`, sem o qual o iPadOS ignora a orientação escolhida e a loja exige as quatro. A Apple marcou essa chave como obsoleta (TN3192): num build com o SDK do iOS 27 ou mais novo ela deixa de valer, e o app vai precisar aceitar janela redimensionável (P-588).

| Tela | No iPad |
|---|---|
| Lobby, Loja, Perfil, Recompensas, Licenças e telas de conta (§4.8) | Conteúdo com no máximo **600 dp** de largura, centrado; o fundo ocupa a tela toda |
| Avisos de tela cheia (§4.3, §4.5) e confirmação de sair (§4.4) | Painel com no máximo 600 dp |
| Mesa, barra de ações e sheets | Largura inteira: os percentuais de §4 e a grade de §2.4 valem (`artScale` 8 no 13", `ap` = 4 dp, 258 ap de largura) |

No telefone nada muda (a largura nunca passa de 600 dp). O texto continua no tamanho do sistema (não cresce com o `ap`). Na grade da Loja, um preço que não caiba na coluna encolhe.

**Cenários (D-302):** em tela com lado menor ≥ 600 dp, a floresta e a loja mantêm a proporção da arte (200 × 400), centradas na altura toda, e as laterais continuam com a mesma arte espelhada; na loja, as pontas escurecem. O lago cobre a largura, cortando céu e água. A mesa continua esticada até as bordas, porque o tampo acompanha os assentos. No celular nada muda.

Conferido por teste em 1032×1376 dp (iPad de 13"), 834×1210 dp (11") e 744×1133 dp (mini), texto 1,0 e 1,3. A conferência em simulador é a das capturas (`docs/release/ficha-da-loja.md`).

### 4.8 Conta: salvar na loja, recuperar e excluir (M4-T34, D-209)

O contrato é o `03` §3.8. O app só mostra o que o servidor diz e manda a intenção; quem decide saldo, bônus, dono do perfil e exclusão é o servidor. Perfil da loja = jogador do **Google Play Games** (Android) ou do **Game Center** (iOS). Sem asset novo: só `PixelPanel`, texto e tokens (sem logotipo nem botão oficial das lojas; a tela de entrada do Game Center é do sistema, e o Play Games não exige botão).

**Nomes das lojas em texto** (conferido em 2026-12-25): o Google permite `Google Play`, `Google Play Games` e `Play Games` para se referir ao serviço ([marca do Play Games](https://developer.android.com/games/pgs/branding)); o ícone do controle é exigido só em botões que abrem as telas de conquistas, placar e jogos salvos, que o app não usa. A Apple não abrevia nem traduz marcas e não permite o logotipo sem licença ([uso de marcas](https://www.apple.com/legal/intellectual-property/guidelinesfor3rdparties.html)): escreve-se sempre `Game Center`, por extenso. A arte oficial da Apple é pedida para atalhos às telas do Game Center ([HIG](https://developer.apple.com/design/human-interface-guidelines/game-center)), que o app não tem.

#### 4.8.1 Entrada na abertura

A conta nasce num ponto só do app (`AuthSession`), e só depois da checagem de idade (§4.9).

| Situação | O que o app faz |
|---|---|
| Sem tokens no aparelho (1ª abertura, aparelho novo, depois de `CONTINUAR`) e perfil da loja disponível | `POST /api/auth/store/{google\|apple}` com a prova: volta a conta salva ou cria uma já salva |
| Sem tokens e sem perfil (recusado, desligado, build sem os IDs, mais de 10 s sem resposta) | `POST /api/auth/guest`, sem aviso. **Recusar não impede de jogar** |
| `store` com prova recusada, `501`, `503`, `409 ACCOUNT_DELETING` ou outro erro do servidor | `POST /api/auth/guest` (a conta convidada não depende da loja) |
| `store` com `403 ACCOUNT_BANNED` | Aviso de conta suspensa; **não** cria convidada |
| `store` sem rede ou `429 RATE_LIMITED` | Nada é criado; a próxima conexão tenta de novo, pela loja |
| `store` com `429 GUEST_LIMIT` | Aviso de §4.5 |
| Com tokens e conta **sem** vínculo da loja deste aparelho (`/api/me` → `links`), fora da mesa, com o perfil disponível | O app **pergunta** (§4.8.1a) e só vincula com toque. Não pergunta de novo depois da resposta, nem se o jogador escolheu `CONTINUAR NESTA` para esta conta, nem com exclusão pedida pelo site |

A entrada automática é a que a Política de Privacidade descreve: o sistema pode pedir o perfil já na abertura. No Android, quem **não tem** perfil do Play Games não recebe o convite para criar um na abertura (`SUPPRESS_GAME_PROFILE_CREATION`); o botão `SALVAR` ainda pede a entrada.

**4.8.1a Pergunta antes de vincular uma conta que já existe.** O vínculo não se desfaz, e quem é dono do perfil abre a conta em qualquer aparelho (um celular emprestado, um tablet da família): **uma conta existente nunca é vinculada sem toque** (SEC-R243-01). Tela cheia (desenho de §4.3): título `Salvar a conta?`, texto `Salvar esta conta no perfil do <loja> deste aparelho? Quem usar esse perfil poderá abrir a conta em outro aparelho, com as fichas e os itens. Não dá para trocar de perfil depois.`, botões `SALVAR` e `AGORA NÃO`. A resposta fica guardada por conta. Do `SALVAR`, só o sucesso (vínculo ou conflito) conta como resposta: qualquer falha, inclusive a da renovação da sessão sem rede, deixa a tela com o recado (SEC-R243-06). O conflito (§4.8.3) aparece depois do `SALVAR`. O `store` da 1ª abertura segue automático: a conta nasce ali, sem nada a perder.

Todo pedido que leva a sessão (`link`, `switch`, excluir e cancelar a exclusão) vale só para a conta do toque: se a sessão já é de outra, nada é enviado.

#### 4.8.2 Painel Conta no Perfil

Substitui o aviso "conta convidada: vincular em breve". De cima para baixo:

1. `Google Play Games: salva` ou `não salva`, e `Game Center: salva` ou `não salva` (os dois de `/api/me` → `links`).
2. Estado da loja **deste** aparelho (abaixo), com o botão quando há.
3. `Uma conta salva no Android não abre no iPhone por esse caminho, e vice-versa.`
4. `Código da conta` (o `userId`, usado no pedido de exclusão pelo site) e botão `COPIAR` (vira `COPIADO`).
5. Botão `EXCLUIR CONTA` (§4.8.4).

| Estado | Quando | Texto | Botão |
|---|---|---|---|
| **Vinculada** | `links` da loja do aparelho = `true` | `Sua conta está salva no <loja>. Quem usa esse perfil abre a conta em outro aparelho <Android\|Apple>, com as fichas e os itens.` | — |
| **Convidada** | sem vínculo, perfil disponível ou ainda não conferido | `Conta convidada: seu progresso fica neste aparelho.` | `SALVAR NO PLAY GAMES` / `SALVAR NO GAME CENTER` |
| **Recusada** | a loja diz que o jogador não entrou | Android: `Você não entrou no Play Games. A conta segue como convidada, só neste aparelho.` iOS: `Você não entrou no Game Center. Para salvar, entre em Ajustes > Game Center e abra o Limiar de novo.` | o mesmo de **Convidada** (pede a entrada ao sistema) |
| **Outra conta no perfil** | o jogador escolheu `CONTINUAR NESTA` | `Conta não salva: este perfil já guarda outra conta.` | `VER AS DUAS CONTAS` (refaz o `link` e abre §4.8.3) |
| **Perfil suspenso** | `link`/`switch` com `403 ACCOUNT_BANNED` | `Este perfil está ligado a uma conta suspensa. Sua conta segue neste aparelho.` | — |
| **Indisponível** | sem loja no build ou `501` | `Salvar a conta não está disponível agora. Seu progresso fica neste aparelho.` | — |

Falha de rede, `503` ou prova recusada ao tocar em `SALVAR`: o estado fica e aparece `Não deu para falar com o <loja>. Tente de novo mais tarde.` (no vínculo automático, nada aparece). `409 ALREADY_LINKED`: `Esta conta já está salva em outro perfil desta loja.` O nome da loja no botão vai com a grafia dela (`Play Games`, `Game Center`); a fonte dos botões já desenha em caixa alta. Acima do botão de salvar: `Quem usar o perfil do <loja> poderá abrir a conta. Não dá para trocar de perfil depois.`

#### 4.8.3 Conflito: o perfil já tem outra conta (`409 LINK_CONFLICT`)

Tela cheia (mesmo desenho de §4.3), título `Duas contas`, texto `Este perfil do <loja> já tem uma conta salva. Escolha qual usar. Elas não são somadas.`

- Dois painéis, **Conta salva** (nome, fichas, `desde dd/mm/aaaa`) e **Conta deste aparelho** (nome, fichas), com os valores que o servidor mandou.
- Aviso: com `current.linked = false`, `Se usar a conta salva, a deste aparelho fica para trás com <fichas> fichas. Ela não está salva: não há como voltar a ela.`; com `true`, `A conta deste aparelho continua salva no outro perfil.`
- `USAR A CONTA SALVA`: `POST /api/auth/switch` com o `ticket`. Deu certo: o app troca de sessão, recarrega o lobby e reconecta o hub. `409 SEATED`: `Saia da mesa antes de trocar de conta.` `401 INVALID_TICKET`: o app refaz o `link` e mostra o conflito de novo. Sem rede: `Sem resposta. Tente de novo.`
- `CONTINUAR NESTA`: nada muda no servidor; o app guarda a escolha desta conta e **não pergunta de novo sozinho**.

#### 4.8.4 Excluir a conta

`EXCLUIR CONTA` abre uma tela cheia: título `Excluir conta`, texto `Suas fichas, inclusive as compradas, e seus itens são apagados para sempre. Excluir não é pedir reembolso: isso é com a loja. Se você estiver numa mesa, desiste da mão.`, uma caixa `Entendi que não há volta.` (o botão só liga depois dela), `EXCLUIR CONTA` e `CANCELAR` (o voltar do sistema cancela). Enquanto o pedido anda: `Excluindo a conta…`, sem botões. O app manda `POST /api/me/delete` com o refresh e `"EXCLUIR"`.

| Resposta | Tela | Ação |
|---|---|---|
| `200 deleted` | `Conta excluída` · `Sua conta foi excluída. Cópias de segurança podem guardar dados até dd/mm/aaaa.` (`backupUntil`) | `COMEÇAR DE NOVO` |
| `202 deleting` | `Excluindo a conta` · `Você estava numa mesa. A exclusão termina sozinha quando as fichas saírem dela.` | `COMEÇAR DE NOVO` |
| Sem resposta, `5xx` ou outra recusa | `Sem resposta do servidor. Se a exclusão já tiver sido feita, o app avisa.` | `TENTAR DE NOVO` / `CANCELAR` |
| Depois de uma resposta perdida, `401 INVALID_REFRESH` (a nota do pedido guarda de qual conta é) | `Conta excluída` | `COMEÇAR DE NOVO` |

Nas telas `Conta excluída` e `Excluindo a conta`, os tokens já foram apagados e **nada é criado** até o toque em `COMEÇAR DE NOVO` (que segue §4.8.1). Se o app for fechado antes, a próxima abertura cria a conta normalmente (`03` §3.8.6, exemplo 8).

**Exclusão agendada pelo site** (`/api/me` → `deletion`): ao abrir o app, fora da mesa, tela cheia `Exclusão pedida` · `Pediram a exclusão desta conta pelo site. Ela será excluída em dd/mm/aaaa.` (`scheduledFor`, no fuso do aparelho) com `CANCELAR A EXCLUSÃO` (`POST /api/me/delete/cancel`; `409 NOTHING_SCHEDULED` só fecha o aviso) e `EXCLUIR AGORA` (abre a confirmação acima). O app não decide o prazo: só mostra a data.

#### 4.8.5 Ponte com o sistema

Canal próprio `tech.mastsoft.limiar/store_account`, sem pacote no `pubspec` (D-209): `signedIn` (a entrada automática já aconteceu?), `signIn` (pede a entrada) e `proof` (a prova do `03` §3.8.1 ou §3.8.2, repassada como veio). Só a prova atravessa o canal: nada de nome, foto, conquistas nem amigos, e o código, a assinatura e o id do jogador nunca vão para log. Toda chamada tem limite de tempo: 10 s sem tela e 2 min no pedido de entrada, que abre tela do sistema.

| | Android | iOS |
|---|---|---|
| Biblioteca | `com.google.android.gms:play-services-games-v2`, versão fixa (Android SDK License, `minSdk` 24) | GameKit, do sistema |
| Escopo pedido | Só o `authCode` do servidor (`requestServerSideAccess` sem escopo extra) | Só com `isAuthenticated` e `scopedIDsArePersistent()` |
| Manifesto | Sem a `PlayGamesAppShortcutsActivity` do SDK (exportada, para atalhos que o app não tem): o build recusa activity do Play Games exportada | — |
| Configuração de build | `-PplayGamesAppId=<id do projeto do Play Games>` e `-PplayGamesServerClientId=<client id Web do servidor>`. Debug sem eles: loja indisponível. **Release sem eles falha**, e `tools/check_release_defines.sh` recusa os fictícios | Capability Game Center (`Runner.entitlements`); o id é o do app |

Os ids dos consoles entram só na configuração do build, nunca no repositório. Sem a parte nativa, ou sem os IDs, o app trata a loja como **indisponível** e segue como convidado.

### 4.9 Idade na abertura (M4-T43, D-205, D-213)

Regra em `02` §8.3; o que a lei e as lojas pedem em `docs/release/politica-das-lojas.md` §7.4. **A cada abertura do app**, antes de criar ou retomar a conta e antes de qualquer contato com anúncio, o app pergunta à loja a faixa de idade. Não existe pergunta nossa de idade nem de data de nascimento. Sem asset novo.

**Abertura** é cada vez que o app começa do zero (o `main` roda). Voltar do segundo plano não conta, mesmo dias depois: limite conhecido. O lado nativo não guarda resultado. O `hub.start()` só roda depois da liberação.

#### 4.9.1 O que acontece

| Sinal | O que o app faz |
|---|---|
| **18 ou mais** (`adult`) | Entra (§4.8.1). A compra de fichas pode abrir (M4-T40) |
| **Menor de 18** (`minor`) | Tela de bloqueio (§4.9.2). Nenhuma conta é criada nem retomada, o hub não conecta, nenhum anúncio |
| **Sem sinal** (`none`): não compartilhado, verificação pendente, erro, sem Play Store, sistema antigo, build sem a parte nativa, demora | Entra, sem aviso. A compra fica fechada, com o recado de `02` §8.3 quando o jogador tentar |

**Espera.** A loja pode abrir uma tela do sistema pedindo autorização, então um limite curto cortaria a resposta de quem ainda está lendo:

| Tempo desde o pedido | O que aparece |
|---|---|
| 0 a 1 s | Só o fundo (`felt900`): quem já autorizou não vê nada piscar |
| 1 s | `Conferindo sua idade com a loja…` (região "viva") |
| 10 s | O mesmo texto e o botão `ENTRAR SEM CONFIRMAR` (toque = sem sinal) |
| 2 min | Entra sozinho, como sem sinal |

**Resposta atrasada.** O pedido continua valendo depois de entrar. Chegou `adult`: só libera a compra, sem aviso. Chegou `minor`: o app para o hub (`stop()`, para poder voltar), desmonta o jogo e mostra o bloqueio; se havia mesa, o servidor trata como desconexão. Depois de um `minor`, **nesta abertura só um `adult` desbloqueia**.

- **Pedido de conta já enviado** (criar, renovar, trocar, excluir) termina e o resultado é **gravado**, mas nenhum token é entregue: descartar um par novo perderia a conta.
- **Vídeo em andamento:** o app confere a trava antes do consentimento, da sessão, de carregar e de mostrar. Anúncio já na tela não é interrompido; ao fechar, aparece o bloqueio.
- **Um pedido por vez:** quem pedir com outro em voo espera o mesmo. Depois de 2 min sem resposta, um novo toque abre outro; do antigo, só um `minor` ainda vale.

**Quem entrou sem sinal e quer comprar** não precisa reabrir o app: a tela de compra (M4-T40) pode refazer o pedido por um toque, com a mesma regra (um `minor` ali também bloqueia o app). Se o Google responder `VERIFICATION_REQUIRED`, é a Play Store que resolve: o recado manda abri-la.

**Nada é guardado.** O resultado vive só na memória e é pedido de novo na próxima abertura. Nem a faixa nem o resultado vão para log, anúncio ou servidor. A única exceção é o "liberada ou não" ao abrir uma compra (`03` §3.9.3).

#### 4.9.2 Tela de bloqueio

Desenho de §4.3 (tela cheia, opaca, `PixelPanel`). O voltar do sistema fecha o app.

- Título `Só para maiores de 18 anos`.
- Texto `A loja deste aparelho informou que quem usa esta conta tem menos de 18 anos. Por isso o Limiar não abre aqui.`
- Texto `Se a idade estiver errada, corrija na sua conta <Google|Apple> e toque em CONFERIR DE NOVO. Só a loja muda essa informação. Para ajuda ou para excluir a conta, escreva para mastsoftware.contato@gmail.com.`
- No iPhone e no iPad, também o caminho: `Ajustes > seu nome > Informações Pessoais > Faixa etária para Apps` (nome em português a conferir em aparelho, P-598). A Apple guarda a resposta: quem fez 18 pode precisar atualizá-la ali.
- Se há conta guardada no aparelho: `Código da conta`, o código, `Um responsável pode pedir a exclusão desta conta por esse e-mail.` e o botão `COPIAR CÓDIGO`. O código é lido do aparelho, sem falar com o servidor.
- Botões `CONFERIR DE NOVO` (novo pedido, com a mesma espera; aos 10 s o botão é `VOLTAR`, e sem resposta a tela continua bloqueada) e `COPIAR E-MAIL` (vira `COPIADO`).

O app não apaga a conta nem os tokens: se a loja estava errada, tudo volta. A contestação (art. 27 do Decreto 12.880; leitura nossa) é a correção na loja mais o atendimento por e-mail. O atendimento não libera o app: explica a correção, trata exclusão e reembolso e desfaz exclusão agendada, cujo aviso (§4.8.4) quem está bloqueado não vê. Nunca pede nem guarda documento.

#### 4.9.3 Leitura do sinal

A ponte nativa recebe da loja dois limites, inferior e superior, e devolve ao Dart só `adult`, `minor` ou `none`:

1. inferior ≥ 18 → `adult`;
2. senão, superior preenchido e **≤ 18** → `minor`;
3. senão → `none`.

| Loja | Inferior | Superior | Resultado |
|---|---|---|---|
| Google | 18 | — | `adult` |
| Google | 16 | 17 | `minor` |
| Google | — | — | `none` (não compartilhado) |
| Google | 15 | — | `none` (só com faixa personalizada, que não usamos) |
| Apple | 18 | — | `adult` |
| Apple | — | 12 | `minor` (região com cortes próprios) |
| Apple | 13 | 15 | `minor` (idem) |
| Apple | 16 | 17 | `minor` (idem) |
| Apple | — | **18** | `minor`: com um corte só, o superior é o próprio corte pedido, não a idade máxima ([documentação](https://developer.apple.com/documentation/declaredagerange/agerangeservice/agerange/upperbound)) |

A forma de confirmação (autodeclarada, documento, cartão) não muda o resultado (`politica-das-lojas.md` §7.4.4). A regra fica numa função pura em cada linguagem, com a mesma tabela.

#### 4.9.4 Ponte com o sistema

Canal próprio `tech.mastsoft.limiar/age_signal`, com um método, `check`, sem pacote no `pubspec`. Se o canal falhar ou não existir, vale `none`.

| | Android | iOS |
|---|---|---|
| Biblioteca | `com.google.android.play:age-signals:0.0.6`, versão fixa, **em beta** (Android SDK License). **Dependência nova, D-213** | `DeclaredAgeRange`, do sistema |
| Pedido | `requestAgeSignalsAccess(Activity)`; só com `SHARED`, `checkAgeSignals()` ([Google](https://developer.android.com/google/play/age-signals/request-age-signals)) | `requestAgeRange(ageGates: 18, in:)` |
| Sem sinal | `NOT_SHARED`, `VERIFICATION_REQUIRED` ou exceção | `declinedSharing`, qualquer erro ou iOS abaixo do 26 |
| Configuração | Nada no manifesto. No Play Console, não criar faixa personalizada | Permissão `com.apple.developer.declared-age-range` no `Runner.entitlements` e no App ID; compilar com o Xcode 26.2 ou mais novo |

- **iOS:** o código só confere iOS 26 e usa o que a API responder. No Brasil, a Apple informa o [iOS 27.1 como mínimo](https://developer.apple.com/support/age-assurance/); abaixo dele o esperado é erro ou nada, que vira sem sinal: joga e não compra.
- **Game Center:** a entrada automática (§4.8.5) passa a começar **depois** da checagem, para a tela dele não cair em cima da tela de idade.
- **Play Games:** o kit do Google continua se ligando sozinho na abertura, antes da checagem, como a Política já diz (§4.4 dela). O app só pede algo a ele depois.
- **Teste sem loja** (só `dev` e `staging`): `--dart-define=AGE_SIGNAL_FAKE=adult|minor|none`. Em `prod` é ignorado, e resolvido em tempo de compilação, como o `ACCESS_TOKEN`, para o valor nem ir no binário. Um app instalado por fora do Play não recebe sinal, salvo em conta de teste de licença do Play Console, então o staging precisa disso para testar a compra.

---

### 4.10 Compra de fichas (M4-T40, D-215)

Regra em `02` §8; contrato em `03` §3.9. Sem asset novo: texto e o ícone de ficha que já existe. O app **não calcula nada**: o preço é o que a loja devolve, a quantidade e a permissão vêm do servidor, e o saldo só muda pelo que o servidor responde.

**Dependência nova, D-215.** `in_app_purchase` 3.3.2 (flutter.dev, BSD-3-Clause), com `in_app_purchase_android` 0.5.5, `in_app_purchase_storekit` 0.4.17+1 e `in_app_purchase_platform_interface` 1.4.1, versões fixas. No Android traz `com.android.billingclient:billing:9.1.0` (Android SDK License), que acrescenta a permissão `com.android.vending.BILLING` e puxa bibliotecas do Google Play services (entre elas `play-services-location` 19.0.0, que **não** pede permissão de localização nem `AD_ID`) e o DataTransport (envio de métricas do próprio Google; o manifesto dele pede `INTERNET` e `ACCESS_NETWORK_STATE`). No iOS usa o StoreKit 2 do sistema. Só `core/purchases/in_app_purchase_gateway.dart` importa esses pacotes.

**Dependência nova, D-265.** `url_launcher` 6.3.3 (flutter.dev, BSD-3-Clause), para abrir os Termos no navegador. No Android sobe `androidx.browser` para 1.9.0, `androidx.core` para 1.17.0 e `androidx.activity` para 1.9.0 (todas Apache 2.0, já no inventário), sem permissão nova nem `<queries>` (o app não chama `canLaunchUrl`); no iOS usa o sistema, com manifesto de privacidade próprio e vazio, sem chave no `Info.plist`. Só `core/browser/external_browser.dart` o importa.

#### 4.10.1 Onde fica

- Aba **`FICHAS`**, a quarta da Loja. A Loja abre sempre em `MESA`: a aba de fichas só abre por toque do jogador.
- **Nada fora da Loja oferece compra.** Sem janela automática (inclusive ao zerar na mesa), notificação, contagem regressiva, oferta relâmpago, "primeira compra em dobro", preço riscado, selo "mais vendido" nem texto que sugira ganhar dinheiro ou recuperar perda (`02` §8.4).
- **Nunca sentado.** Sentado, na fila ou entrando numa sala, o botão fica apagado e o app não abre compra; o servidor também recusa (`409 SEATED`). (IAP-07)
- **Cobrança abrindo segura o resto** (SEC-R253-03): entre o toque e o desfecho da loja, não se entra em sala, não se troca de conta e não se exclui a conta (`Uma compra está abrindo. Aguarde um instante.`), para a tela de pagamento não abrir por cima da mesa. A espera acaba com o desfecho da loja, 3 s depois de voltar ao app ou, se a loja nunca responder, **60 s** depois de pedir a cobrança. Passado o prazo só a tela é liberada: a cobrança não é dada como falha, e o desfecho que chegar depois ainda vale. Se chegar um cancelamento ou erro que pode ser de mais de uma cobrança (a aberta agora, uma vencida sem resposta ou uma deixada por troca de conta), não se sabe de qual é: a tela é liberada **sem** dizer que nada foi cobrado (SEC-R253-09 e 14).

#### 4.10.2 O que a tela mostra

Coluna rolável (no iPad, no máximo 600 dp, §4.7). Os textos obrigatórios de `02` §8.8 vêm **antes** dos botões de compra, nesta ordem:

1. Aviso do estado atual (compra em andamento, pendente, recusa do servidor e afins).
2. `Fichas são virtuais: não valem dinheiro, não podem ser sacadas nem trocadas por prêmio.` e `Somente para maiores de 18 anos.`
3. Só para conta sem vínculo (convidada): `Esta conta não está salva. A compra fica só nela: sem salvar no <Google Play Games|Game Center>, perder a conta perde as fichas, e a loja não as devolve.`
4. **Reembolso:** `Você pode pedir o reembolso. Em até 7 dias da compra, é sempre aceito; depois, só se as fichas do pacote não foram gastas. As fichas são retiradas da conta, e o que já foi gasto vira dívida de fichas.` e a linha da loja: Android `No Google Play, até 48 horas depois da compra o caminho mais rápido é o Google. Depois, escreva para o suporte.`; iOS `Na App Store, o pedido é à Apple, em reportaproblem.apple.com. Se ela negar um pedido feito nos 7 dias, escreva para o suporte.`
5. **Termos e suporte:** o botão `TERMOS E DADOS DO VENDEDOR` (alvo ≥ 48 dp) abre no navegador do aparelho `https://limiar.mastsoft.tech/termos#5-compra-de-fichas`. Se não abrir, a tela diz `Não foi possível abrir o navegador. Copie o endereço:` e mostra o endereço por extenso com `COPIAR TERMOS`. O suporte, `mastsoftware.contato@gmail.com`, segue por extenso com `COPIAR SUPORTE`. Os botões de copiar viram `COPIADO`.
6. **Vendedor:** na tela, só `Vendedor: <nome>` (Decreto 7.962 art. 2º; P-569; D-265). O CPF e o endereço ficam só na página publicada dos Termos (§5), preenchidos fora do git: **não vão para o repositório nem para o app**, e `tools/check_release_defines.sh` recusa o build que receba `SELLER_DOCUMENT` ou `SELLER_ADDRESS`. `SELLER_NAME` é opcional (o padrão é o dos Termos). A venda não depende de define do vendedor em nenhum flavor.
7. Os pacotes, um por cartão: ícone de ficha, `<N> fichas`, o **preço que a loja devolveu** e `COMPRAR` (alvo ≥ 48 dp). Sem destaque, ordem do servidor. Um pacote que a loja não conhece mostra `Indisponível na loja` e não tem botão ativo.

#### 4.10.3 Estados

| Estado | Quando | Texto | O que se pode fazer |
|---|---|---|---|
| Carregando | servidor e loja ainda não responderam | `Abrindo a loja de fichas...` | nada |
| Falha ao abrir | `GET /api/purchases/offers` falhou | `Sem conexão com o servidor. Tente de novo.` | `TENTAR DE NOVO` |
| Venda desligada | `reason = PURCHASES_DISABLED` | `A compra de fichas está indisponível no momento.` | sem pacotes |
| Sem loja | cobrança da loja indisponível no aparelho | `Não foi possível acessar a loja deste aparelho.` | `TENTAR DE NOVO` |
| Idade não confirmada | a liberação de idade está fechada (§4.9) | ver abaixo | `CONFERIR DE NOVO` |
| Sentado | sentado, na fila ou `reason = SEATED` | `Saia da mesa para comprar fichas.` | nada |
| Dívida | `reason = CHIP_DEBT` | `Sua conta tem uma dívida de fichas.` e `Faltam <N> fichas. Até quitar, toda ficha que entrar abate a dívida.` | nada |
| Suspensa | `reason = PURCHASES_SUSPENDED` | `Compras novas suspensas depois de reembolsos repetidos. Fale com o suporte.` | nada |
| Limite | `reason = PURCHASE_LIMIT` | `Limite de compras da primeira semana.` e `Libera em <dd/mm> às <hh:mm>.` (hora do aparelho; sem contagem regressiva) ou, sem hora, `Libera quando uma compra pendente terminar.` | nada |
| Abrindo | entre o toque e a resposta da loja (no máximo 60 s depois de pedir a cobrança, §4.10.1) | botão `ABRINDO...` | nada (sem toque duplo, sala, troca ou exclusão de conta) |
| Cancelada | a loja devolveu cancelamento | `Compra cancelada. Nada foi cobrado.` | comprar de novo |
| Falhou | a loja devolveu erro ou não abriu | `A compra não foi concluída. Se a loja cobrou, as fichas entram quando ela confirmar.` | comprar de novo |
| Pendente | loja ou servidor dizem pendente | `Pagamento pendente. As fichas entram quando a loja confirmar, mesmo com o app fechado.` | o mesmo pacote fica apagado. Na Apple, a pendência sem recibo ("Pedir para comprar" ou verificação do banco) libera o pacote ao reabrir a aba: negada, a loja não avisa; aprovada, chega como compra. O **aviso** continua por até 24 h, mesmo fechando o app (§4.10.6) |
| Em conferência | compra feita, sem resposta definitiva (rede, `503`, `429`, `INVALID_RECEIPT`) | `Compra em conferência. Ela não se perde: o app confere de novo.` Depois de 3 `INVALID_RECEIPT` do mesmo recibo, mais `Se continuar assim, fale com o suporte: mastsoftware.contato@gmail.com.` | `CONFERIR AGORA`; o mesmo pacote fica apagado |
| Creditada | `status = credited` | `Compra confirmada: +<N> fichas.` e, com `debtPaid > 0`, `<N> fichas abateram sua dívida de fichas.` (SFX `purchase` + haptic médio) | comprar de novo |
| Já entregue | `status = already_credited` | `Essa compra já está na sua conta.` | comprar de novo |
| Reembolsada | `status = refunded` | `Essa compra foi cancelada ou reembolsada.` | comprar de novo |
| Outra conta | `status = other_account` | `Essa compra é de outra conta do Limiar. Fale com o suporte.` No Google, com `finish: true` (a outra recebeu): `Essa compra é de outra conta do Limiar. As fichas entram na conta que comprou.` Na Apple `finish` não diz se houve crédito, então vale o primeiro texto | na Apple com `finish: true`, o app finaliza e o pacote volta; sem `finish`, o pacote fica apagado |
| Recusada | `status = rejected` | Android: `A compra não foi entregue e nada foi creditado. O Google devolve o dinheiro em até 3 dias; até lá, este pacote fica indisponível.` iOS: `A compra não foi entregue e nada foi creditado. Peça o reembolso à Apple (reportaproblem.apple.com) ou escreva para o suporte.` (P-620) | o mesmo pacote fica apagado. Na Apple com `finish: true`, o recado traz `ENTENDI`: só o toque finaliza e libera o pacote (SEC-R253-01). O recado aparece mesmo com a venda desligada |

**Recado de idade.** `Não foi possível confirmar sua idade pela loja. A compra fica indisponível.` No Android, o mesmo recado acrescenta `Se a Play Store pedir uma verificação, abra a Play Store, conclua e toque em CONFERIR DE NOVO.` `CONFERIR DE NOVO` refaz o pedido de idade (§4.9.1), com `Conferindo sua idade com a loja…` enquanto espera. Se a resposta for menor de 18, o app inteiro é bloqueado (§4.9.2) e a compra não segue. A tela só sabe "liberada ou não". **Sem sinal de idade, uma compra já paga continua sendo entregue.**

#### 4.10.4 O caminho de uma compra

1. Toque em `COMPRAR`. O app confere a liberação de idade e se o jogador está fora da mesa.
2. `POST /api/purchases/intents` com `ageCleared: true`, **uma abertura nova logo antes de cada cobrança**. Um `intentId` que não seja uuid não vai para a loja (no iOS o plugin o descartaria calado e cobraria sem dono; SEC-R253-06): `Não foi possível abrir a compra. Tente de novo.` Recusas na tabela abaixo.
3. Antes de abrir a tela de pagamento, o app confere **de novo** a liberação, a mesa e se a conta ainda é a do toque. Se algo mudou, para aqui e nada é cobrado.
4. A loja cobra, levando o identificador da abertura (`obfuscatedAccountId` no Google, `appAccountToken` na Apple), nunca o `userId`.
5. O recibo vai para `POST /api/purchases/confirm` (Google: `purchaseToken`; Apple: número da transação). **O app nunca finaliza sem `finish: true`; na recusada, só depois do `ENTENDI`** (`03` §3.9), e no Google **nunca** consome nem reconhece a compra: é o servidor que consome (`03` §3.9.6).

| Recusa ao abrir (`error.code`) | O que o app mostra |
|---|---|
| `PURCHASES_DISABLED`, `AGE_NOT_CONFIRMED`, `SEATED`, `CHIP_DEBT`, `PURCHASES_SUSPENDED`, `PURCHASE_LIMIT` | a `message` do servidor, **menos em `CHIP_DEBT`**, que usa o texto da linha "Dívida" (§4.10.3: a dívida também nasce de crédito na conta errada, `02` §8.6.3, e o app não sabe a origem); `CHIP_DEBT` e `PURCHASE_LIMIT` com os dados do estado correspondente |
| `RATE_LIMITED` | `Muitos pedidos. Tente de novo em instantes.` |
| `UNAUTHORIZED`, `UNKNOWN_ITEM`, `INVALID_REQUEST` e outros | `Não foi possível abrir a compra. Tente de novo.` |
| sem resposta | `Sem conexão com o servidor. Tente de novo.` |

#### 4.10.5 Retomada (compra paga e não entregue)

- O app lista as compras não finalizadas da loja (Google: compras não consumidas, inclusive pendentes; Apple: transações não finalizadas) e manda cada uma ao servidor: **ao chegar ao lobby** com a conta pronta, **ao voltar do segundo plano**, ao abrir a aba `FICHAS`, ao tocar em `CONFERIR AGORA`, e de tempo em tempo enquanto houver algo em conferência (5 s, 15 s, 60 s e 5 min; depois, só nos gatilhos anteriores). O app nunca cria conta só para retomar uma compra, nem antes da checagem de idade.
- Eventos da loja em tempo real (inclusive aprovação tardia de compra pendente) seguem o mesmo caminho, mesmo com a Loja fechada.
- A mesma compra nunca vai ao servidor em dobro ao mesmo tempo. Resposta perdida e repetida credita uma vez: o servidor responde `already_credited`.
- **Só a resposta definitiva finaliza** (`finish: true`): creditada, já creditada, reembolsada ou de outra conta e, **só na Apple**, recusada, depois do `ENTENDI` (se o app fechar antes, o recado volta na próxima abertura). Pendente nunca. Erro, queda, app fechado ou bloqueio de idade no meio deixam a compra aberta na loja, e ela volta na próxima retomada. Falha ao finalizar tenta de novo na retomada seguinte.
- **Loja que não responde** (SEC-R253-04): listar, finalizar, perguntar se a loja existe e pedir preços esperam no máximo **15 s** e depois contam como falha comum; a resposta atrasada é descartada. A cobrança aberta não tem prazo de falha.
- A retomada que reencontra um recibo já avisado nesta abertura não troca `Compra confirmada` por `Essa compra já está na sua conta.` (SEC-R253-07).
- Recusada não é reenviada na mesma abertura do app; na abertura seguinte, o app pergunta de novo.
- **Conta trocada:** a compra é da conta que abriu. O saldo devolvido só vale para a tela se a conta ainda for a mesma do pedido; `other_account` não traz saldo.
- **Excluir a conta** com compra não entregue: a tela de exclusão avisa antes (`Há uma compra ainda não entregue. Conta excluída não recebe fichas: espere a entrega antes de excluir.`). O lembrete de §4.10.6 conta.
- Nada de recibo, token ou número de transação em log, nem em mensagem de erro.

#### 4.10.6 Lembrete de pagamento pendente na Apple (P-657, D-220)

Na Apple, a compra que espera a aprovação do responsável ou a verificação do banco chega ao app **sem número de transação**, e a loja não a lista entre as não finalizadas: fechado o app, nada no aparelho a lembraria. O app guarda um lembrete.

- **O que mostra:** na aba `FICHAS`, `Pagamento pendente. As fichas entram quando a loja confirmar, mesmo com o app fechado.` e `Se o pedido for negado, a loja não avisa o app: este aviso sai sozinho em até 24 horas.`; na exclusão da conta, o aviso de compra não entregue (§4.10.5).
- **Prazo de 24 h** desde que o app recebeu a pendência, sem botão de dispensar. É o prazo do "Pedir para comprar": [sem aprovação em 24 horas, o pedido tem de ser feito de novo](https://support.apple.com/en-us/105055). Negado, [o app não recebe transação nenhuma](https://developer.apple.com/documentation/storekit/testing-ask-to-buy-in-xcode). Para a [verificação do banco](https://developer.apple.com/support/sca/) a Apple não publica prazo: passadas as 24 h só o aviso sai, e a compra que se completar depois chega como qualquer outra.
- **É só aviso.** Não apaga pacote, não credita, não decide resultado e não muda quando a transação é finalizada (regra de ouro 1).
- **Sai** quando o servidor dá a resposta definitiva de uma compra daquele pacote (`credited`, `already_credited`, `refunded`, `rejected` ou `other_account`), ou no prazo. Cancelar ou falhar outra cobrança não o apaga. Enquanto o recibo daquela compra está em conferência, vale o aviso de conferência, não o lembrete. Dois pedidos do mesmo pacote contam dois: cada entrega tira um.
- **É por conta:** fica preso à conta que abriu a cobrança e só aparece para ela. Trocar ou recuperar não mostra o de outra pessoa; **excluir a conta o apaga** do aparelho. Se a exclusão acontecer com o app fechado (pedida pelo site), ele nunca é mostrado a outra conta e é apagado na primeira abertura depois das 24 h.
- **O que fica no aparelho:** no armazenamento protegido (Keychain), só o identificador da conta, o produto e a hora. Sem recibo, token, número de transação, preço nem dado pessoal, e nada vai ao servidor. Conteúdo ilegível é ignorado, sem afetar a loja.
- **Google:** nada muda (a pendência tem recibo e é registrada no servidor).

### 4.11 Como jogar (M4-T52, D-291, D-295)

Tutorial para quem nunca viu o jogo entender em menos de um minuto o que fazer na primeira mão. Só **explica** as regras do `01`, que continuam valendo se divergirem. Os exemplos são **fixos** (texto e imagem): nada no app soma cartas, compara mãos ou decide vencedor (`AGENTS.md` §4, regra 1). Nada vai ao servidor e o contrato não muda.

#### 4.11.1 A tela

Janela sobre a tela de origem (lobby ou Perfil), no máximo 600 dp de largura (§4.7), com `X` no canto. De cima para baixo: a página (desliza para os lados; se não couber, rola e mostra uma barra de rolagem sempre visível) · `Próximo` (primário), que na última página vira `Entendi` · embaixo, `Pular` à esquerda (na segunda página em diante vira `Voltar`) e o contador `1 / 8` à direita (região viva "Página N de 8"). O voltar do sistema volta uma página e, na primeira, fecha. Com "Reduzir movimento", os botões trocam de página sem animar. Em 360×640 com texto 1,0 **nenhuma página rola** (há teste): regra nova que não couber ganha outra página. Os algarismos dos textos usam Silkscreen, porque no Pixelify Sans o 5 se lê "S"; o leitor de tela segue lendo a frase inteira.

#### 4.11.2 As páginas

Texto sempre em widget (cresce com a escala de texto, lido pelo leitor de tela). Cada imagem tem descrição própria em `Semantics`.

| Página | Título | Print | O que ensina (`01`) |
|---|---|---|---|
| 1 | `O OBJETIVO` | `limite` (centro da mesa, limite 9) e 3 cartas | Maior soma sem passar do limite, sorteado de 5 a 12 a cada mão (§1, §3) |
| 2 | `O BARALHO` | — (as 8 cartas, com a quantidade de cada) | 35 cartas, embaralhadas a cada mão: −1 ×7, 1 ×7, 2 ×6, 3 ×5, 4 ×4, 5 ×3, 6 ×2, 7 ×1; o número ao lado do monte, na mesa, é quantas restam (§2) |
| 3 | `SUAS CARTAS` | `escolha` (suas 3 cartas e `MOSTRAR`) | Recebe 3, mostra 1; as outras 2 só você vê (§5.1) |
| 4 | `AS APOSTAS` | `apostar` (barra de ações) | Ante; duas rodadas, antes e depois das compras; `PASSAR` e `APOSTAR`, com os rótulos de §4.1 (§5, §5.2) |
| 5 | `ALGUÉM APOSTOU` | `pagar` (barra de ações) | `PAGAR`, `AUMENTAR` e `DESISTIR` (§5.2) |
| 6 | `PUXAR OU PARAR` | `puxar` (limite 6, mão 3 + 2 + 2 = 7) | A carta comprada fica aberta; a −1 pode salvar quem passou; passar não tira da mão (§5.3, RANK-01) |
| 7 | `QUEM VENCE` | `resultado` (6 com 4 cartas vence 6 com 3) | Maior soma válida e desempate por quantidade de cartas (§6) |
| 8 | `TODOS PASSARAM?` | — (limite 6: você 4 + 3 + 2 = 9, Nuvem 3 + 3 + 2 = 8) | Entre quem não desistiu, se todos passarem vence a maior soma; basta um dentro do limite para vencer quem passou; empate total divide; 10 s por jogada e saída na 2ª seguida sem responder (§6, §7) |

As cartas das páginas 2 e 8 são o `CardWidget` do jogo, paradas, com constantes; cada carta do baralho e cada mão são lidas pelo leitor de tela como uma frase só.

#### 4.11.3 Prints do próprio app

Decisão do PO (regra de ouro 13), **só para prints do próprio Limiar**: nenhuma arte, som ou fonte nova. Os prints saem da `TableScreen` de verdade, com fontes e sprites reais, a partir de estados montados à mão (possíveis pelas regras do `01`, com apelidos fictícios, sem dado de conta nem endereço). Recorte e destaque (moldura `gold500`, resto escurecido) são feitos pelo próprio gerador. Ficam em `mobile/assets/tutorial/`, a 720 px de largura para uma tela de 360 dp, mostrados com `FilterQuality.medium` (são capturas, não sprites; exceção a §2.4). Total ≤ 500 KB.

**Como refazer** (sempre que a mesa mudar de cara; o teste falha se mais de 2% do print ficar diferente da mesa de hoje; a folga cobre o antialias entre sistemas), em `mobile/`:

```bash
flutter test --update-goldens test/features/tutorial/tutorial_prints_test.dart
```

As cenas estão em `mobile/test/support/tutorial_scenes.dart`. Os prints são feitos com "Reduzir movimento" ligado (cartas paradas e sem o relógio do feltro); no aparelho a mesa se mexe.

#### 4.11.4 Quando aparece

- Sozinho **uma vez por aparelho**, no lobby, depois da checagem de idade (§4.9) e com a conta criada, quando o `/api/me` confirma que o jogador **não está sentado**. Não aparece enquanto houver algo por cima ou no lugar do lobby: bloqueio de idade, sessão perdida ou conta bloqueada (§4.5), telas da conta (§4.8), conexão encerrada (§4.3), aviso de mesa, aviso de erro do lobby, fila ou mesa. Se a mesa chegar com ele aberto, ele sai sem contar como visto e volta depois. **Nunca** fica por cima da mesa.
- A marca de "já visto" fica em `shared_preferences` (`tutorial.seenVersion`, versão atual 1), gravada ao concluir **ou** pular. Falha de leitura vale "não visto"; falha de gravação não trava: nesta abertura ele não volta sozinho.
- Reabrir quando quiser: `?` no lobby e `COMO JOGAR` no Perfil (§4.2). Fechar volta para a tela de onde veio. O `?` vai na linha do título porque ela já existe: no 360×640 com texto ampliado, uma linha nova empurraria o buy-in para fora (P-462).
- **Não** há botão no sheet de ajustes da mesa: a tela cheia esconderia o turno e o relógio de uma jogada de 10 s.

### 4.12 Amigos (S1-T8, D-319)

Contrato: `03` §3.10. A tela mostra o que o `GET /api/friends` devolveu e manda intenções; o servidor decide tudo.

**Quando aparece.** O botão Amigos só entra no rodapé se o `GET /api/me`, que o lobby já lê, trouxer a chave `nickname` (`Social:Enabled`). Sem ela, sem conta guest ou sem servidor, o lobby é o de sempre. O lobby não faz chamada a mais: a lista é lida ao abrir a tela. Com nick, ele toma o lugar do nome gerado no topo do lobby e no Perfil.

| Parte | O que tem |
|---|---|
| Amigos | Moldura com avatar e nick próprios, que abre o **mesmo** Perfil (e ele volta para Amigos) · `Adicionar` e `Pedidos (n)` · `Minha turma`: retrato, nick, presença e "Antes: nick anterior"; sem presença nem nick anterior, "Amigos desde" · `Bloqueados (n)`, só quando há algum |
| Compartilhar perfil (S1-T19) | No Perfil, só com o social ligado. Ao abrir, consulta Amigos e mostra o mesmo QR, código e link de amizade de Adicionar. O nome gerado e o código da conta ficam fora do convite. |
| Adicionar | Meu código: QR do link, código em dois grupos de cinco, `COMPARTILHAR`, `Copiar código` e `Copiar link`, `Trocar código` (pede confirmação: código e link antigos param de funcionar, os pedidos recebidos em aberto são descartados e os amigos continuam) · `Tenho um código`: campo, `Colar` e `Enviar pedido` |
| Pedidos | Recebidos: `Aceitar`, `Recusar` e o aviso de nick parecido (`similarToFriend`) · Enviados: só as datas e `Cancelar` |
| Opções (três pontos) | Amigo: remover, bloquear, denunciar. Pedido recebido: bloquear, denunciar. Bloqueado: desbloquear, denunciar. Remover e bloquear pedem confirmação; denunciar pede o motivo |

- **Presença, só na turma** (decisão do PO): `online` de cada amigo no `GET /api/friends`. `true` mostra "Online" com um ponto verde; `false`, "Offline"; ausente ou nulo não mostra nada. Vale o da última leitura da lista: a tela não consulta de novo por isso. Nunca em pedidos, bloqueados ou confirmação de link.
- **Nunca mostra** "em mesa", "visto por último", saldo ou ranking de amigo, nem o nome gerado. Nick nulo: "Jogador sem nick". Na interface, a palavra é sempre "nick".
- **Link de amizade** (aberto ou colado no campo): sempre uma janela de confirmação com o código; nada é enviado antes do toque. Aberto fora do lobby parado, espera a próxima ida ao lobby.
- **Sem nick:** explica por que ele é preciso e leva ao Perfil.
- **Estados:** carregando; erro na primeira leitura, com `Tentar de novo`; falha ao reler, que mantém a lista com o aviso de desatualizada; vazio; indisponível (`404`), e o botão some do rodapé. Cada erro do contrato tem o seu texto (`friends_texts.dart`), como região viva.
- **Voltar do sistema:** fecha a janela, depois a parte aberta, depois a tela.
- **QR:** preto sobre branco, módulos em pixels físicos inteiros e margem de 4 módulos, desenhado em código sobre o pacote `qr` (Dart puro, BSD-3). **Ler QR (S1-T17):** botão junto do campo de código, em Amigos e na sala. A permissão da câmera só é pedida no toque; negada, o código digitado continua valendo. Só links do Limiar são aceitos, e levam à mesma confirmação do código digitado: ler nunca envia pedido nem entra na sala. A leitura é feita no aparelho e nenhuma imagem é guardada.
- **Compartilhar:** folha do sistema pelo canal próprio `limiar/share` (`text`: abre com o texto e responde se abriu), sem pacote. Se não abrir, o link vai para a área de transferência, com aviso.
- **Ícone:** `clareira/amigos.png`, arte aprovada pelo PO, 64 × 64 px como os outros.

### 4.13 Sala de espera (P-971, D-331)

Em Amigos, **Jogar com amigos** aparece quando as salas estão disponíveis. A sala usa o cenário, a barra de voltar, os painéis e os retratos da Clareira. O conteúdo rola em telas pequenas e com texto ampliado.

- **Entrada.** Criar, convidar, consultar um link externo, entrar e sair exigem toque. Antes de aceitar, o jogador vê que a espera não desconta fichas e que todos na sala veem nick e avatar. Se o servidor pedir, há uma segunda confirmação para entrar com alguém bloqueado.
- **Sala.** A faixa, a entrada, os bots e o mínimo de pessoas vêm da sala (`03` §3.11). “Você” identifica `yourMemberId`. Os demais têm ações de bloquear e denunciar. Só o anfitrião pode tirar alguém, convidar ou ver o link ativo. O aviso de bloqueados mostra a quantidade de `blockedPresent`, sem identificar ninguém.
- **Atualização.** Com a sala visível em primeiro plano, o app relê `current` no intervalo de `refreshAfterMs`, uma leitura por vez. Na mesma sala, o app descarta versões menores. Com versão igual, atualiza também nick, avatar e a quantidade de bloqueados. Uma ação do jogador invalida a leitura que já estava em andamento. O intervalo fica entre 2 e 60 segundos e dobra a cada falha até 60 segundos, voltando ao normal no sucesso. Com `429`, espera 60 segundos mesmo ao retomar o app e, com sessão indisponível, pausa as leituras automáticas. Falha na leitura mantém a sala com aviso e permite atualizar no toque. “Sala ocupada” permite tentar de novo e “Todas as salas estão ocupadas” orienta a tentar mais tarde.
- **Voltar** fecha a parte aberta e permite voltar a Amigos e ao lobby sem sair da sala. Outro link de sala recebido do sistema espera a saída confirmada (`leave` com sucesso ou `current` com `404 NOT_FOUND`). Um `404` vazio indica recurso desligado.

### 4.14 Partida privada (D-334, desligada)

Comportamento e textos; o contrato é o `03` §3.12. O visual é o da Clareira, com as peças da S1-T7f.

- **Começar.** Só o anfitrião vê o botão. Com `canStart: false`, ele fica apagado com o motivo: "Faltam pessoas para começar", "A partida já está em andamento" ou "O jogo ainda não está disponível".
- **Confirmar a entrada** (todos, inclusive o anfitrião): "200 fichas saem do seu saldo", o saldo, quem joga e, com bots, "A mesa será completada com bots, que usam apelidos comuns como os dos jogadores." Botões `Entrar com 200` e `Agora não`. Nada é enviado sem o toque. A janela abre sozinha só na tela da sala. Fora dela, nada aparece por cima de outra tela e a rodada vence sozinha.
- **Quem ainda não pode entrar** (`yourEntry`) vê o aviso na própria sala desde que chega, só para si, e continua esperando com os outros. O convidado tem o botão `Salvar a conta`, que abre o fluxo do Perfil (§4.8) e volta à sala; salva a conta, o aviso some. Se a loja já tiver outra conta e a pessoa trocar para ela, entra de novo pelo link.
- **Espera pelas confirmações:** quem já confirmou e o tempo até o `deadline`, pelo relógio do servidor. Sem dizer por que alguém falta.
- **Na mesa:** tudo igual à mesa pública. Não há botão de tirar alguém nem marca de bot. Bloquear e denunciar ficam na sala e em "quem já esteve com você".
- **Ao sair ou acabar,** o app volta à sala (`privateTable: true`), e não ao lobby. Quem saiu antes vê "Partida em andamento. Você pode jogar a próxima."
- **Reconexão sem mesa e sem sala:** "A sala acabou. As fichas que estavam na mesa voltaram ao seu saldo." O saldo é relido antes do aviso.

| Aviso ou erro | Texto |
|---|---|
| `START_DECLINED` / `START_EXPIRED` | "Alguém não quis entrar agora." / "Nem todos confirmaram a tempo." + "Ninguém pagou." |
| `START_CHANGED`, `START_OVER`, `ROOM_CHANGED` | "A sala mudou. Confirmem de novo." |
| `START_FAILED` | "Não deu para começar com este grupo agora. Ninguém pagou." O mesmo texto sempre |
| `YOUR_BALANCE`, `INSUFFICIENT_BALANCE` | "Você não tem 200 fichas para entrar." Sem levar à loja |
| `YOU_ARE_SEATED`, `SEATED` | "Você já está em outra mesa ou na fila." |
| `YOUR_ENTRY`, `ENTRY_NOT_ALLOWED` | "Sua conta não pode entrar numa partida privada agora." |
| `YOUR_ACCOUNT`, `STORE_ACCOUNT_REQUIRED` | Na sala: "Para jogar com fichas entre amigos, salve sua conta no Google Play Games." (iOS: "no Game Center.") + "Você pode esperar na sala enquanto isso." Botão `Salvar a conta`. Na recompra (na mesa): "Para jogar com fichas entre amigos, salve sua conta no Google Play Games." (iOS: "no Game Center.") |
| `YOUR_LIMIT`, `PRIVATE_LOSS_LIMIT` | "Esta entrada passaria do limite de 1.200 fichas perdidas em 24 horas na sala de amigos. Você pode entrar de novo a partir de <hoje/amanhã>, <hh:mm>." O número vem de `limit`, e o horário, de `retryAt`, no fuso do aparelho, arredondado para o minuto seguinte. Na recompra, sem horário: "Esta recompra passaria do limite de fichas perdidas em 24 horas na sala de amigos." Só um botão, `Entendi` |
| `YOUR_DEBT`, `CHIP_DEBT` | "Sua conta tem uma dívida de fichas. Por enquanto, ela não entra em partidas com amigos." Sem levar à loja |
| `LEFT_FOR_TABLE` | "Você saiu da sala ao sentar em outra mesa." |
| `MATCH_FEW_PEOPLE` / `MATCH_STOPPED` | "A partida acabou: falta gente na mesa." / "A partida foi encerrada pelo servidor." + "N fichas voltaram ao seu saldo", com `returned` |
| `ROOM_BUSY`, `ROOMS_FULL`, `NOT_AVAILABLE` | Os textos da sala (§4.13); o último, "O jogo ainda não está disponível." |

---

## 5. Game feel e movimento

Física: `SpringSimulation` + `AnimationController.animateWith` (sem pacote extra). Um único `Ticker` por mesa (`TableAnimator`) movimenta idle e partículas.

### 5.1 Cartas

| Efeito | Especificação |
|---|---|
| **Idle** | Translação Y = `sin(2π·t/P + φ) × 1 ap`, rotação = `sin(2π·t/(P·1,3) + φ) × 1,0°`. `P` ∈ [2,4 s; 3,2 s] e `φ` sorteados por carta (seed = índice). Só nas suas cartas e na placa do limite |
| **Distribuir / comprar** | Voa do baralho até o slot: mola `mass 1, stiffness 260, damping 22` na posição; rotação inicial −12° → 0° com a mesma mola; intervalo de 70 ms entre cartas |
| **Virar** | `scaleX` 1 → 0 (90 ms, easeIn), troca verso/face, 0 → 1 (90 ms, easeOut) + overshoot de mola leve (`stiffness 600, damping 20`, partindo de 1,0 com velocidade 4/s: ≈ 10% de overshoot; D-039) |
| **Selecionar** (escolha da revelada) | Sobe −6 ap, escala 1,06, mola `stiffness 520, damping 26`; as outras cartas escurecem para 70% |
| **Tilt pseudo-3D** (tocar/arrastar) | `Matrix4.identity()..setEntry(3, 2, 0.0015)..rotateX(-dy·θ)..rotateY(dx·θ)`, com `dx, dy` ∈ [−1, 1] (posição do dedo em relação ao centro da carta) e `θ` máx. 14°. Uma faixa de brilho de 1 ap (`paper100` → branco 30%) desliza na direção oposta. Ao soltar: volta com mola `stiffness 300, damping 16` (1 balanço visível) |
| **Desistir** | As cartas deslizam 12 ap para baixo, inclinam 8° e somem (220 ms, easeIn). As cartas do oponente ficam a 55% de brilho no lugar (§4.4). Quem entra na mesa já desistido (snapshot, reconexão) vê as cartas apagadas, sem animar |
| **Revelação simultânea** | Todas as reveladas viram juntas, 40 ms de diferença em ordem horária a partir do jogador local, que não entra na conta (só cosmético; o evento é único) |
| **Showdown** | As fechadas viram em sequência por assento (120 ms), na mesma ordem horária. Só no pagamento, a melhor mão sobe 4 ap com borda `gold500` (1 ap, por fora da carta); no assento do oponente, só a borda (§4.4). **"Melhor mão" é decisão do servidor** (`AGENTS.md` §4, regra 1): os vencedores do pote principal (`PotsAwarded.pots[0].winners`) que chegaram ao showdown; empate acende todos; vitória por W.O. (`byForfeit`) não acende ninguém. O cliente nunca compara mãos |

### 5.2 Números, fichas e tela

| Efeito | Especificação |
|---|---|
| **Pop numérico** (pote, stack, saldo) | Count-up de 450 ms, `easeOutCubic`, em `PixelDigits`; escala 1 → 1,18 → 1 com mola `stiffness 700, damping 18`; flash `gold300` de 120 ms nos dígitos |
| **Fichas voando** | Aposta: de 1 a 6 sprites de ficha do assento ao pote em arco (Bézier quadrática, 300 ms, intervalo de 40 ms). Prêmio: pote → vencedor, mesmo movimento, e pop no stack |
| **Sorteio do limite** | Por 600 ms, a placa cicla números 5–12 (puramente cosmético) e para no valor do evento `LimitRolled`. A animação **só começa depois** do evento chegar |
| **Screen shake: all-in próprio ou alheio** | 200 ms, amplitude de 3 ap com decaimento exponencial, direção aleatória a 30 Hz, deslocamento arredondado para ap inteiro. All-in alheio: 120 ms, 2 ap |
| **Screen shake: estouro** (sua soma local > L) | 280 ms, 4 ap + `uPulse` carmesim 0 → 0,6 → 0 (350 ms) |
| **Salvo pelo −1** | Carta −1 com contorno `jade400` pulsando 2× + toast "SALVO!" |
| **Vitória** | 12 partículas `spark` saindo do pote, `uPulse` dourado 0,35, pop do stack |
| **Timer** | Anel de **perímetro em pixels** (1 ap de espessura, esvazia no sentido horário a partir do meio do topo): **não** são 24 segmentos (D-049: o perímetro já passou pelo playtest da M3-T15, bloco E). A cor sai dos **segundos restantes** `s = ⌈(deadline − serverNow) / 1000⌉`, nunca da fração do turno: `s > 5` → `jade400` (a cor do jogo, D-239); `s ≤ 5` → `amber500`; `s ≤ 3` → `crimson500` e pulso de escala 1,08 por segundo. Os dígitos dentro do anel seguem a mesma regra, com `crimson300` no lugar de `crimson500` (texto, §2.1). Nunca só cor: o anel também encolhe e pulsa |

### 5.3 Fila de animação × estado do servidor
- Os eventos atualizam o **estado** na hora (`TableStore`). As animações rodam numa fila (`AnimationQueue`) por cima.
- Se a fila acumular > 1,5 s de atraso, ela faz **fast-forward**: termina tudo instantaneamente e renderiza o snapshot atual.
- A barra de ações e o timer usam sempre o estado atual (nunca esperam animação): o jogador não perde tempo de turno por causa de animação.
- `Resync`/`TableSnapshot` limpa a fila e renderiza sem animar.

### 5.4 Haptics (`HapticFeedback`)

| Momento | Chamada |
|---|---|
| Selecionar carta, passo do slider (a cada 10% do range), toque em botão | `selectionClick()` |
| Receber carta, ficha batendo | `lightImpact()` |
| Começo do **seu** turno; cada segundo ≤ 3 s no seu turno | `mediumImpact()` |
| All-in (seu), vitória | `heavyImpact()` |
| Resgate de recompensa (login diário ou vídeo confirmado pelo servidor), com `sfx_purchase` (`§6`) | `mediumImpact()` |
| Seu estouro | `heavyImpact()` + `heavyImpact()` com 90 ms de intervalo |

### 5.5 Acessibilidade de movimento
- O ajuste "Reduzir movimento" (padrão = `MediaQuery.disableAnimations`) desliga idle, shake, tilt e `uTime`. Molas viram transições de 150 ms.
- Ajuste "Vibração" (padrão ligado) desliga todos os haptics.
- "Som", "Música", "Vibração" e "Reduzir movimento" valem no app inteiro (mesa, lobby e telas internas) e ficam guardados no aparelho (`shared_preferences`, nada vai ao servidor; o backup e a transferência entre aparelhos do Android ficam desligados, então eles não são restaurados num aparelho novo). São lidos antes do 1º quadro (espera máxima de 2 s); falha de leitura ou de gravação vale o padrão, sem travar o app. "Reduzir movimento" nunca mudado segue o sistema.
- O sheet de ajustes é um só: abre pela barra superior da mesa e, fora dela, pelo Perfil. Não passa aberto de uma tela para a outra. Com ele aberto, o voltar do sistema (Android) fecha só o sheet, nos dois lugares: não sai da tela nem manda nada ao servidor.
- Escala de texto limitada a 1,0–1,3 (`TextScaler.clamp`). O layout é testado nos dois extremos (MOB-03).

---

## 6. Efeitos sonoros (SFX) e música

Formato: OGG Vorbis, mono, 44,1 kHz, pico −1 dBFS, normalizado por volume percebido. Cada arquivo < 40 KB, total < 600 KB. Os 17 efeitos originais aprovados pelo PO (D-305) substituem os 15 anteriores e acrescentam duas transições. Licença e origem em `mobile/assets/LICENSES.md`. Reprodução com `audioplayers`.

**Luz na mata** (D-305). Trilha instrumental original, AAC estéreo, 48 kHz, em loop de 60 s, em volume de fundo. O ajuste persistente “Música” controla a trilha independentemente dos efeitos, sob o interruptor geral “Som”. Silenciar tudo preserva a preferência musical. Respeitar modo silencioso, pausar em segundo plano e retomar apenas se habilitada, sem sobrepor duas reproduções. Manter o clima tranquilo sem intensificar a música em função de perdas ou ganhos.

| ID | Arquivo | Gatilho | Caráter | Variação |
|---|---|---|---|---|
| `sfx_shuffle` | `shuffle.ogg` | `HandStarted` | Riffle curto de papel, 600 ms | — |
| `sfx_deal` | `deal.ogg` | Cada carta distribuída/comprada | "Fsst" de carta deslizando | Pitch 0,95–1,05 |
| `sfx_flip` | `flip.ogg` | Virar carta | Estalo seco de papel | **Pitch 0,90–1,12 aleatório** |
| `sfx_chip` | `chip.ogg` | Ficha batendo (aposta) | Clique de cerâmica | Pitch 0,95–1,08; até 3 sobrepostos |
| `sfx_chips_collect` | `chips_collect.ogg` | Potes formados, prêmio | Cascata de fichas, 500 ms | — |
| `sfx_check` | `check.ogg` | Passar | 2 toques na mesa | — |
| `sfx_fold` | `fold.ogg` | Desistir | Varrida de cartas | — |
| `sfx_allin` | `allin.ogg` | All-in | Baque grave + fichas | — |
| `sfx_turn` | `turn.ogg` | Início do seu turno | Ping curto de 2 notas | — |
| `sfx_tick` | `tick.ogg` | 3, 2, 1 s do **seu** turno | Tique de relógio retrô | Pitch sobe a cada segundo (1,0 → 1,12 → 1,25) |
| `sfx_win` | `win.ogg` | Vitória local com ganho líquido positivo, no pagamento | Arpejo de madeira e vidro | — |
| `sfx_bust` | `bust.ogg` | Seu estouro | Zumbido grave descendente, 400 ms | — |
| `sfx_save` | `save.ogg` | −1 salva você do estouro | Sino suave ascendente | — |
| `sfx_ui` | `ui_click.ogg` | Botões de UI fora da mesa | Clique de 30 ms | — |
| `sfx_purchase` | `purchase.ogg` | Compra na loja / recompensa | Moeda + brilho | — |
| `sfx_phase` | `phase.ogg` | Entrada em fase de apostas ou compras | Folhas e toque de madeira | — |
| `sfx_reveal` | `reveal.ogg` | Revelação final em disputa | Folhas e brilho breve | — |

No lobby, `sfx_ui` toca uma vez por toque em cada botão habilitado (salas, buy-in, atalhos, `JOGAR`, `CANCELAR`).

Ajustes: "Som" liga/desliga tudo (no sheet aberto pela engrenagem da mesa ou do Perfil; no Perfil, cada toque toca `sfx_ui` se o Som estiver ligado). Por padrão respeita o modo silencioso do iOS (`AVAudioSession` ambient).

---

## 7. Orçamento de desempenho

| Item | Alvo |
|---|---|
| Aparelho de referência | Android intermediário de 2022 com 4 GB de RAM; iPhone 11 |
| FPS na mesa com 6 jogadores e animação ativa | 60 (p95 do frame ≤ 16 ms em profile mode) |
| Shader | ≤ 3 ms de GPU por frame |
| Sprites decodificados | < 8 MB |
| Assets do app (sprites + fontes + SFX) | < 2 MB |
| Trilha musical (D-305) | Até 800 KB adicionais |
| Rebuild por evento | Só os widgets do assento ou da área afetada (seletores Riverpod por assento) |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-012 | Versão inicial: paleta Dark High-Stakes, pixel grid, 1 shader, 56 sprites, 15 SFX | Mobile & Game Feel Dev |
| 2026-12-05 | D-019 | Faces das cartas viram sprite (fases da lua, valor desenhado no canto); sprites HD: cartas/versos 112×160 (mini 56×80), avatares 64×64, mesmo layout em `ap`; pipeline de IA; 72 sprites | PO + Claude |
| 2026-12-09 | D-036 | §2.3: `PixelDigits` ganha a vírgula decimal (glifo de 2 px) e a regra de truncar na formatação (M3-T2); sem mudança de paleta ou de tipografia | Mobile & Game Feel Dev |
| 2026-12-09 | D-037 | §2.1: o PO aprova manter `crimson300` e `paper300` nos usos da tabela mesmo abaixo de AA (piso 3:1, testado); fecha a P-19 | PO + Mobile & Game Feel Dev |
| 2026-12-09 | D-039 | §2.4: a carta mantém o tamanho do layout com `FilterQuality.none` nas escalas não inteiras (sem `floor`), decidido pelos goldens da M3-T7 em `artScale` 4, 6 e 8; §5.1: a mola do overshoot do flip parte com velocidade 4/s (≈ 10%) | Mobile |
| 2026-12-10 | D-043 | §4.3: estados terminais `SessionReplaced` (tela cheia, `JOGAR AQUI`) e `ClientOutdated` (tela cheia, sem botão), aviso "você não está mais na mesa" (`Resync` → `NOT_SEATED`) e regra da mesa sem snapshot (`Resync`); sem asset novo (M3-T17; P-32, P-33, P-34) | Mobile |
| 2026-12-10 | D-044 | §5.1: M3-T18. A "melhor mão" do showdown é a dos vencedores do pote principal no `PotsAwarded` (nada de ranking no cliente), a ordem do flip é horária a partir do jogador local (que não conta), e quem chega já desistido vê as cartas apagadas; o pulso do anel nos 3 s finais (§5.2) sai do relógio do servidor (`deadline − serverNow`) | Mobile & Game Feel Dev |
| 2026-12-16 | D-049 | §4.1, §4.4 (novo) e §5.2: ajustes do playtest da M3-T15 (M4-T21). `SAIR DA MESA` sai da barra e vira confirmação no `←` (P-54); tira "ESCOLHA A CARTA PARA MOSTRAR" + dica (P-55); leque em `NA MÃO` × `À MOSTRA` (P-59); aposta da rodada por assento lida de `roundContrib` (P-60); coroa, moldura e `+valor` do premiado (P-61); anel do timer fica em perímetro, com cor por segundos restantes (P-52). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-16 | D-054 | §4.5 (novo): conta guest criada sem tela; aviso em tela cheia quando o refresh é recusado (`CONTINUAR` abre a conta nova), conta suspensa e limite de contas na rede; sem asset novo (M4-T4; P-74 lado do cliente) | Mobile & Game Feel Dev |
| 2026-12-16 | D-061 | §3.3 e §4.2: sprites da tela de Recompensas (M4-T6), decisão do PO: calendário de 7 dias em fases da lua (`rewards/moon_day_1..7`, 64×64, padrão D) e selo de resgatado (`rewards/stamp_claimed`, 40×40), trilha B (desenhados em código a partir da lua das faces); estados do tile no app | PO (via pipeline de assets) |
| 2026-12-19 | D-085 | §4.6 (novo): vídeos recompensados no app (M4-T8). Fluxo sessão → anúncio com SSV → consulta ao status (1 s, até 10 s), estados e textos dos 3 slots, `nextAvailableAt` como `LIBERA EM`, IDs de teste em dev/staging e IDs reais só em prod (onde cada um entra), escopo só Rewarded barrado por script e teste; `google_mobile_ads` 9.3.0 (Apache-2.0). Sem regra nova de `01`/`02` e sem mudança de contrato; sem asset novo | Mobile & Game Feel Dev |
| 2026-12-20 | D-096 | §4.6 (consentimento e privacidade dos anúncios, M4-T28; P-170, P-195, P-196, P-198): UMP dentro do `RewardedService` antes da sessão e do `load`; pedido personalizado só com consentimento (`obtained`), não personalizado nos demais casos (leitura conservadora da LGPD, P-206), sem pedido se `canRequestAds` for falso; ATT via mensagem do UMP + `NSUserTrackingUsageDescription` e `SKAdNetworkItems` no `Info.plist`; `AD_ID` declarado e mantido; guarda de escopo ampliada. Sem regra de `01`/`02`, sem mudança de contrato; sem asset novo | Mobile & Game Feel Dev |
| 2026-12-20 | D-101 | §4.2: lobby, Loja e Perfil como ficaram na M4-T10 (fileira `PRÊMIOS`/`LOJA`/`PERFIL` acima do `JOGAR`, saldo no canto, preço moeda + fichas acima de `COMPRAR`, prévia do verso com `CardWidget` em idle, Perfil com saldo e atalho para a loja; P-213); §4.6: botão `Privacidade dos anúncios` no Perfil, só onde o UMP exige (M4-T30; P-208). Sem asset | Mobile & Game Feel Dev |
| 2026-12-21 | D-104 | §4.6: `obtained` só diz que o jogador respondeu (sem `npa`; a personalização segue o TC string que o SDK lê); o fluxo do UMP é refeito a cada vídeo; o Perfil atualiza as informações de consentimento, sem formulário, antes de ler o requisito das opções de privacidade (P-214 texto, P-216; SEC-R132-01..03). Sem regra de `01`/`02`, sem mudança de contrato; sem asset novo | Mobile & Game Feel Dev |
| 2026-12-21 | D-110 | §4.6: o Perfil não chama o UMP num build sem bloco de anúncio; uma atualização bem-sucedida das informações de consentimento por sessão do app basta para o Perfil, e a falha é tentada de novo na abertura seguinte (P-249, SEC-R142-02); o fluxo do vídeo não muda. Sem regra de `01`/`02`, sem mudança de contrato; sem asset novo | Mobile & Game Feel Dev |
| 2026-12-22 | D-118 | §4.6: a atualização das informações de consentimento feita para o Perfil vale 24 h (antes: enquanto o processo vivesse) e vídeo e Perfil esperam a mesma atualização em voo (P-272, SEC-R147-01 e 02); regiões do UMP descritas como no SDK e na página do Google, não só EEA e Reino Unido (P-274, SEC-R147-04). Sem regra de `01`/`02`, sem mudança de contrato; sem asset novo | Mobile & Game Feel Dev |
| 2026-12-22 | D-131 | §4, §4.4 e §5.1: cartas do oponente viram cartinhas só com o número (sombra no número, fundo de papel), com o verso equipado em cartinha do mesmo tamanho nas fechadas; até duas fileiras, e `+k` nas mãos grandes; abertura própria no showdown (M4-T26; P-144). Sem asset novo, sem mudança de contrato | Mobile & Game Feel Dev (escolha do PO) |
| 2026-12-22 | D-137 | §2.3: os estilos de texto desligam a ligadura `liga` (P-212). Sem asset novo, sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-23 | D-148 | §4.2, §5.5 e §6: ajustes Som / Vibração / Reduzir movimento guardados no aparelho e valendo no app inteiro (P-45); `sfx_ui` nos botões do lobby (P-46); tela de Licenças aberta pelo Perfil (P-65). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-23 | D-153 | §4.2, §5.5 e §6: o sheet de ajustes da mesa também abre pelo Perfil (P-422); o Perfil rola quando não cabe; nota de que o backup do Android fica desligado (SEC-M4L2-09 b, P-119). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-23 | D-158 | §4.2: com texto ampliado o cartão de sala empilha ante e "N jogando", e o lobby rola a parte de cima quando não cabe, com o `JOGAR` e os atalhos fixos no pé (P-443); §5.5: o voltar do sistema fecha o sheet de ajustes também na mesa (P-442), e a frase sobre a leitura antes do 1º quadro volta para a linha dos ajustes guardados. Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-23 | D-168 | §4: posições dos oponentes com menos de 4 sentados (P-37); §4.2: o lobby relê o saldo na volta da mesa (P-483); §5.4: haptic `medium` e `sfx_purchase` no resgate de recompensa (P-123). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-24 | D-187 | §4.4: o voltar do sistema na mesa abre a confirmação de sair em vez de fechar o app; com confirmação ou sheet aberto, fecha só ele (P-502). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-24 | D-187 | §4.6: experimento da P-173 (autorizado pelo PO): só no `staging`, bloco Rewarded próprio por `--dart-define` junto do ID do aparelho de teste; sem um dos dois, bloco público; `dev` e `prod` sem mudança. Sem confirmação oficial de que o SSV dispara em anúncio de teste. Sem asset novo, sem pacote novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-24 | D-200 | §4.7 (novo): iPad em retrato e tela cheia, menus e avisos com no máximo 600 dp (M4-T42, P-546); §4.4: o nome do oponente nunca perde o número, abrevia `Adj_Animal_NNN` (P-544); §4.2: lobby compacto em tela baixa com texto ampliado, buy-in sem rolar (P-462). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-25 | D-209 | Dependência nativa aprovada pelo Orquestrador: canal próprio do app, `play-services-games-v2` no Android (versão fixa; Android SDK License) e GameKit no iOS, sem pacote no `pubspec`; sem imagem nova (botões de texto). §4.8 (novo): conta no app (M4-T34): entrada pelo Play Games/Game Center com queda para convidado, painel Conta no Perfil no lugar do aviso antigo, conflito entre contas, exclusão no app e a agendada pelo site; §4.2, §4.5 (texto da sessão perdida; suspensão repetida a cada abertura) e §4.7. Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-25 | D-213 | §4.9 (novo): idade na abertura (M4-T43, D-205): três resultados, botão aos 10 s e teto de 2 min, resposta atrasada, tela de bloqueio com contestação, leitura dos limites de cada loja e ponte nativa; o Game Center só entra depois da checagem; §4.5 e §4.8.1 apontam para ela. **Dependência nativa nova:** `com.google.android.play:age-signals:0.0.6` (beta), que traz também o `com.google.android.play:core-common` 2.0.4, sob os Play Core SDK Terms of Service (P-658). Sem asset novo, sem pacote no `pubspec` e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-25 | D-215 | §4.10 (novo): compra de fichas no app (M4-T40): aba Fichas na Loja, textos obrigatórios, estados, recusas por código do servidor, retomada, recado de idade; §4.6 deixa de dizer "nem IAP" e §4.2 cita a aba. **Dependência nova:** `in_app_purchase` 3.3.2 (+ `_android` 0.5.5, `_storekit` 0.4.17+1, `_platform_interface` 1.4.1), com `billing` 9.1.0 no Android. Sem asset novo | Mobile & Game Feel Dev |
| 2026-12-25 | D-215 | §4.10: ajustes da revisão do Security (#253): na Apple a recusada com `finish: true` é finalizada depois do `ENTENDI`; cobrança abrindo segura sala, troca e exclusão de conta (até 60 s); prazo de 15 s nas perguntas à loja; textos de outra conta, reembolsada e `INVALID_RECEIPT` repetido; pendência sem recibo esquecida ao reabrir a aba; `intentId` que não é uuid não cobra | Mobile & Game Feel Dev |
| 2026-12-26 | D-220 | §4.10.6 (novo, P-657): na Apple, o aviso de pagamento pendente sobrevive a fechar o app, por até 24 h (o prazo do "Pedir para comprar"), por conta, apagado na exclusão; só aviso, sem apagar pacote nem decidir compra; §4.10.3 (linha "Pendente") e §4.10.5 ajustados. Google não muda. Sem asset novo | Mobile & Game Feel Dev |
| 2026-12-26 | D-231 | App no contrato da D-228 e no `TableSnapshot.ending` (P-28 a P-30, P-40, P-142, P-151, P-710): §4.1 (atalhos `½ POTE`/`POTE` pelo `legal`, texto por `error.reason`, fichas e `payoutAt` copiados do servidor) e §4.3 (aviso de mesa suspensa e de manutenção). Goldens novos do sheet com atalhos e do aviso. Sem asset novo e sem mudança de `protocolVersion` | Mobile & Game Feel Dev |
| 2026-12-26 | D-237 | §4.2: tela própria de procura de mesa e cartão de sala sem o "N jogando" (decisões do PO no playtest do iPhone). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-26 | D-238 | §3.3: 8 versos em vez de 6; Losangos e Maré refeitos, Eclipse e Portal novos, desenhados por código com a paleta de §2.1 (P-750) | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-26 | D-239 | §5.2 e §2.1: o anel do timer é `jade400` acima de 5 s (era `gold300`); os avisos de 5 s (âmbar) e 3 s (carmesim, com pulso) ficam como estavam (P-73) | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-26 | D-242 | §4.2: a tela de procura vai até a primeira mão começar. Antes só aparecia na fila de mesa cheia, e a espera pelos bots era numa mesa vazia (playtest do PO). Sem mudança de contrato | Mobile & Game Feel Dev |
| 2026-12-26 | D-244 | §4.1: a recompra para no saldo da carteira e mostra o saldo (antes ia até o teto da sala e o servidor recusava com o tempo correndo). Sem mudança de contrato: o `walletBalance` já vinha na oferta. No mesmo PR: barra de navegação do Android escura e prévia do verso sem achatar no iPad | Mobile & Game Feel Dev |
| 2026-12-27 | D-249 | §2.3: stack do oponente em escala 1, como o app já desenha (P-36). O PO confirmou no iPhone que dá para ler; nada muda na tela | Orquestrador (decisão do PO) |
| 2026-12-27 | D-252 | §4.4: com `+k`, tocar no assento do oponente abre um painel com todas as cartas dele na mão (só o que o snapshot traz como público), e o voltar do sistema o fecha (M4-T44; P-342). Sem asset novo e sem mudança de contrato | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-27 | D-262 | §4.10 (P-784, SEC-R300-06): os textos de dívida deixam de citar reembolso, porque a dívida também nasce de troca de conta (`02` §8.6.3); na recusa `CHIP_DEBT` o app usa o próprio texto, não a `message` do servidor. Sem contrato novo, sem asset | Mobile & Game Feel Dev |
| 2026-12-27 | D-265 | §4.10 (P-794): na aba de fichas saem o CPF e o endereço do vendedor; o botão `TERMOS E DADOS DO VENDEDOR` abre os Termos no navegador (`url_launcher` 6.3.3, flutter.dev, BSD-3-Clause), com o `COPIAR` só se não abrir. Troca a D-217, que punha documento e endereço também na tela de compra | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-28 | D-275 | §4.3 (P-44): a tela de `ClientOutdated` ganha o botão `ATUALIZAR`, que abre a página do app na loja (Android pelo `applicationId`; iOS pelo `APP_STORE_ID` do build, sem botão se faltar), com aviso se a loja não abrir. Sem asset, pacote nem mudança de contrato | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-29 | D-291 | §4.11 (nova) e §4.2: tutorial "Como jogar" na primeira entrada (M4-T52), com prints reais do próprio app em `assets/tutorial/` (decisão do PO na regra 13, só para prints do app; nenhuma arte, som ou fonte nova), `?` no lobby e `COMO JOGAR` no Perfil; no mesmo PR, links da Política e dos Termos no Perfil (§4.2, P-925). Sem pacote nem mudança de contrato | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-29 | D-295 | §4.11: página nova `O BARALHO` (35 cartas e quantas de cada) e a última vira `TODOS PASSARAM?`, com exemplo em cartas (pedido do PO, antes do teste fechado); 8 páginas; sem asset novo, `tutorial.seenVersion` segue 1 | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-29 | D-296 | §2.7 (Marca): o ícone do app passa a ser o "Portal" (M4-T56), arte gerada pelo PO no Codex (regra 13, opção a); primeiro plano adaptativo e abertura só com recorte e redução dele, fundo `#031A17` tirado da arte | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-30 | D-299 | Clareira aprovada pelo PO. Atualiza os cenários, a entrada por faixa de fichas, os retratos e as telas em §1, §2.2, §4.2 e §4.11. Tira a arte anterior (§3.3, §4.4 e §6): fichas, avatares, ícones dos botões, borda e partículas em sprite, a coroa do premiado e o botão de som da barra da mesa. | Mobile |
| 2026-12-30 | D-302 | §4.7: no iPad, floresta, loja e lago deixam de esticar | Mobile & Game Feel Dev (pedido do PO) |
| 2026-12-30 | D-305 | §§4.4, 5–7: anúncio de fase, revelação antes do resultado, saída por mão, 17 SFX e trilha da Clareira com ajuste próprio | Mobile & Game Feel Dev (prévia 3 aprovada pelo PO) |
| 2026-12-31 | D-319 | §4.2 e §4.12: tela Amigos com presença entre amigos, rodapé do lobby com Amigos quando o social está ligado, canal `limiar/share` e QR (S1-T8) | Dev Full Stack (prévia aprovada pelo PO) |
| 2026-12-31 | D-321 | §4.2 e §4.12: tela Meu nick, `Editar nick` no Perfil e `Trocar código` em Amigos; "nick" como palavra única; duas regras de conduta no primeiro nick, texto aprovado pelo PO (S1-T15) | Dev Full Stack (decisão do PO) |
| 2026-12-31 | D-323 | §4.2 e §4.12: Perfil na Clareira, compartilhamento por QR e seção Conta e privacidade (S1-T19) | Dev Full Stack (prévia aprovada pelo PO) |
| 2026-12-31 | D-327 | §4.3 (P-835): o ID Apple `6854238569` entra no texto e nos comandos, e o release de produção recusa outro `APP_STORE_ID` | Dev Full Stack |
| 2026-12-31 | D-328 | §4.12: ler QR dentro do app (câmera só no toque, só links do Limiar); a notificação de convite usa a silhueta do ícone do app no Android (S1-T17) | Dev Full Stack (decisão do PO) |
| 2026-12-31 | D-331 | §4.13 (P-971) Sala de espera na Clareira, atualização pelo servidor e navegação com link pendente | Dev Full Stack |
| 2027-01-01 | D-334 | §4.14 nova: comportamento e textos da partida privada (desligada), com limite de perda, conta salva e dívida; contrato em `03` §3.12 | Dev Full Stack |
