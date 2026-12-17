# Licenças e origem dos assets

## Sprites gerados por IA (D-019, 2026-12-05)

| Arquivos | Origem |
|---|---|
| `sprites/faces/face_<v>.png`, `face_<v>_mini.png` | Montados em código a partir de 1 moldura e 1 lua gerados por IA; fase da lua, halo do 7, anel do −1 e numerais (fonte bitmap 7×11 própria) desenhados em código |
| `sprites/backs/back_constellation*`, `back_stained_glass*`, `back_matte_gold*` | Gerados por IA e pós-processados |
| `sprites/avatars/avatar_*.png` (8) | Gerados por IA e pós-processados |

- Modelo: Stable Diffusion XL Base 1.0 (Stability AI, licença CreativeML Open RAIL++-M) + VAE `madebyollin/sdxl-vae-fp16-fix`.
- LoRA: `nerijs/pixel-art-xl` (Hugging Face; licença no card do modelo).
- Prompts originais, sem nome de artista, marca ou personagem existente.
- Pós-processamento (recorte, realce, redução, quantização para a paleta de `docs/05` §2.1, alpha 0/255, contorno `ink900`) feito pelo pipeline externo `cardgame_assets_pipeline` (`scripts/limiar_sprites.py`, `scripts/compose_faces.py`, `scripts/card_numerals.py`).

## Sprites entregues pelo PO (M3-T13, PR #67)

| Arquivos | Origem |
|---|---|
| `sprites/backs/back_diamonds*`, `back_waves*` | Trilha A: gerados por IA (mesmo modelo, LoRA e pós-processamento acima) |
| `sprites/backs/back_plain*`, `chips/*`, `table/felt_border_9slice.png`, `fx/*`, `brand/wordmark_limiar.png` | Trilha B: desenhados por código (script Pillow do pipeline externo de assets) |
| `sprites/rewards/*` (8) | Trilha B: desenhados por código (`scripts/m4t6_rewards.py` do pipeline externo); as luas reaproveitam a lua gerada por IA das faces, com a fase feita em código |
| `sprites/icons/*` (22) | Trilha C: gerados por IA em 1024 px, reduzidos e retocados; 64×64 px ("padrão D", 2× o `docs/05`) |
| `sprites/brand/app_icon_32.png`, `art/app_icon_1024.png` | Trilha C, **exceção aprovada pelo PO**: imagem comum, sem pixelar nem quantizar (64×64 por Lanczos); fora das checagens de paleta/alpha |

- Seed, prompt e pós-processamento por arquivo: `sprites/sources.json` (fora do bundle do app). Validação: `tools/check_sprites.py` (CI).
- Paleta: `palette.gpl` (24 tokens de `docs/05` §2.1 + 6 cinzas de rampa para a borda da mesa e `fx/`).

## SFX gerados por IA (M3-T14)

| Arquivos | Origem |
|---|---|
| `sfx/*.ogg` (15) | Gerados na GPU do PO com o pipeline `tools/sfx-pipeline/` e escolhidos por curadoria humana |

- Modelo: Stable Audio 3 Small-SFX (`stabilityai/stable-audio-3-small-sfx`, Stability AI, **Stability AI Community License**). As saídas do modelo pertencem ao Limiar (§4.c.iii) e não são "Derivative Work" (§5): o app não redistribui o modelo, então não leva NOTICE nem "Powered by Stability AI". Uso comercial exige registro em stability.ai/community-license (P-18) e receita anual < US$ 1 milhão. Código de inferência: `Stability-AI/stable-audio-3`, commit fixado no `tools/sfx-pipeline/pyproject.toml`.
- Prompts originais (`tools/sfx-pipeline/sfx_manifest.json`), sem marca, jogo ou programa existente.
- Origem por arquivo (seed, prompt, take, commit): `sfx/sources.json`, gravado por `process.py --install`.
- Pós-processamento: ffmpeg (mono, 44,1 kHz, corte de silêncio, volume percebido BS.1770, pico −1 dBFS, OGG Vorbis).

## Fontes (M3-T2)

| Arquivos | Origem |
|---|---|
| `fonts/PixelifySans-Variable.ttf` | Pixelify Sans (The Pixelify Sans Project Authors, https://github.com/eifetx/Pixelify-Sans) |
| `fonts/Silkscreen-Regular.ttf`, `fonts/Silkscreen-Bold.ttf` | Silkscreen (The Silkscreen Project Authors, https://github.com/googlefonts/silkscreen) |

- Licença: SIL Open Font License 1.1 (textos em `fonts/OFL-PixelifySans.txt` e `fonts/OFL-Silkscreen.txt`). Uso comercial e redistribuição no app permitidos; não vender a fonte isolada.
- Baixadas do repositório `google/fonts` (pastas `ofl/pixelifysans` e `ofl/silkscreen`) em 2026-12-09. Nada gerado por IA.

