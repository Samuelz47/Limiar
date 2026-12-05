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
