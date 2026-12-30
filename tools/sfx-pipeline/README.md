# Pipeline de SFX (M3-T14)

> **Fora de uso (D-305):** os SFX do app agora vêm prontos do OpenAI Sound (`mobile/assets/LICENSES.md`). Não rode `process.py --install`: ele voltaria os 15 antigos por cima e apagaria o `sources.json` atual.

Gera os 15 SFX de `docs/05` §6 na GPU local com **Stable Audio 3 Small-SFX** e pós-processa com **ffmpeg**. Decisão do PO (regra de ouro 13, P-12): os SFX saem da GPU do PO; a curadoria (escolha da take) é humana.

```text
sfx_manifest.json  →  generate.py  →  output/raw/<id>/take_XX.wav (+ takes.json: seed, prompt, modelo, commit)
                   →  process.py   →  output/processed/<id>/take_XX.ogg + output/report.json
                   →  build_preview.py → output/index.html (ouvir, comparar, escolher)
                   →  output/selection.json → process.py --install → mobile/assets/sfx/*.ogg + sources.json
```

## Pré-requisitos (Windows, uma vez)

```powershell
winget install astral-sh.uv
winget install Gyan.FFmpeg
```

Abra um terminal novo depois (PATH). O `uv` instala o Python 3.11/3.12 sozinho.

1. Aceite os termos do modelo em <https://huggingface.co/stabilityai/stable-audio-3-small-sfx> (modelo *gated*, licença **Stability AI Community License**).
2. Crie um token de leitura em <https://huggingface.co/settings/tokens>.
3. `copy .env.example .env` e preencha `HF_TOKEN=`. O `.env` está no `.gitignore`.

## Rodar

O repositório fica no OneDrive: deixe o ambiente (~2,5 GB) fora dele, ou o OneDrive tenta sincronizar o torch.

```powershell
$env:UV_PROJECT_ENVIRONMENT = "$env:LOCALAPPDATA\limiar-sfx\.venv"
cd tools/sfx-pipeline
uv sync                      # torch 2.7.1 + CUDA 12.6 e o stable-audio-3 no commit fixado
uv run generate.py           # 15 SFX × 6 takes (o small usa ~2 GB de VRAM; a 4060 Ti sobra)
uv run process.py
uv run build_preview.py
uv run python -m http.server 8765 -d output   # abra http://127.0.0.1:8765/index.html
```

Abra a prévia pelo servidor local: aberta direto do disco (`file://`), alguns navegadores e o painel do app bloqueiam o áudio.

Na prévia, escolha uma take por SFX (os sons com variação de pitch no jogo têm um botão para ouvir assim) e clique em **Exportar selection.json**. Salve em `output/selection.json` e rode:

```powershell
uv run process.py --install
```

Isso copia as 15 escolhidas para `mobile/assets/sfx/` e grava `mobile/assets/sfx/sources.json` com a origem de cada uma (modelo, commit, seed, prompt, take). Commite `output/selection.json`, `mobile/assets/sfx/*` e o `sources.json`.

### Iterar num som só

```powershell
uv run generate.py --only chip --takes 12     # mais takes (as que existem são mantidas)
uv run generate.py --only chip --force        # refaz depois de mudar o prompt
uv run process.py --only chip
uv run build_preview.py
```

Para trocar o som, mude o `prompt` (ou `gen_seconds`) no manifesto, não o código. A seed de cada take é `seed_base + crc32(id) % 100000 + take`: mesma seed + mesmo prompt + mesmo commit do modelo = mesmo áudio.

## O que o `process.py` faz

| Etapa | Como |
|---|---|
| Mono, 44,1 kHz, passa-alta 30 Hz | ffmpeg |
| Corta silêncio no início e no fim | limiar de `silence_threshold_db` (−50 dB) relativo ao pico da take; 1 ms de pré-ataque |
| Duração | corta em `max_ms` do manifesto, com fade-out de `fade_out_ms` (curva quadrática) e fade-in de 0,5 ms |
| Volume percebido | K-weighting do ITU-R BS.1770, janela de 100 ms (ou o clipe inteiro, se for menor); alvo `target_loudness_db` (−14) + `loudness_offset_db` por som |
| Pico | o ganho nunca leva o pico acima de −1 dBFS (−1,3 antes de codificar; confere de novo depois de decodificar o OGG) |
| OGG Vorbis | `libvorbis`, mono, sem metadados; desce a qualidade (q4 → q0) até caber em `max_kb` (40 KB) |

Quando o pico manda (som muito transiente), a take fica abaixo do alvo de volume e o relatório avisa se a diferença passar de 3 dB. O `--install` recusa take acima de 40 KB ou total acima de 600 KB.

## Licença do modelo

**Stability AI Community License.** As saídas (os `.ogg`) são nossas e não são "Derivative Work", então o app não precisa de atribuição. O uso comercial é gratuito abaixo de US$ 1 milhão/ano de receita, mas exige registro em <https://stability.ai/community-license> (P-18 em `docs/STATUS.md`).
