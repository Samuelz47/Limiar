"""Gera as takes brutas de cada SFX com Stable Audio 3 (GPU local) em output/raw/<id>/.

Uso:
    uv run generate.py                       # todas as takes que ainda não existem
    uv run generate.py --only chip,flip      # só alguns ids
    uv run generate.py --takes 10 --force    # refaz tudo com 10 takes por SFX
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import time

from sfx_common import RAW_DIR, full_prompt, load_dotenv, load_manifest, select, take_seed

SA3_COMMIT = "4007b6f2987bcb760626c2b4ae3e3541753984e9"  # igual ao pyproject.toml


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--only", help="ids separados por vírgula")
    ap.add_argument("--takes", type=int, help="takes por SFX (padrão: manifesto)")
    ap.add_argument("--model", help="sobrescreve o modelo do manifesto (ex.: small-sfx-base)")
    ap.add_argument("--device", default="cuda", help="cuda (padrão) ou cpu")
    ap.add_argument("--force", action="store_true", help="regera takes que já existem")
    args = ap.parse_args()

    load_dotenv()
    if not os.environ.get("HF_TOKEN"):
        sys.exit("HF_TOKEN ausente: copie .env.example para .env e preencha (veja README.md).")

    import numpy as np
    import soundfile as sf
    import torch
    from stable_audio_3 import StableAudioModel

    if args.device == "cuda" and not torch.cuda.is_available():
        sys.exit(
            "CUDA indisponível neste torch (torch.version.cuda="
            f"{torch.version.cuda}). Rode `uv sync` de novo ou use --device cpu."
        )

    manifest = load_manifest()
    items = select(manifest, args.only)

    models: dict[str, StableAudioModel] = {}
    total = 0
    t0 = time.perf_counter()
    for item in items:
        model_id = args.model or item["model"]
        if model_id not in models:
            print(f"Carregando {model_id} em {args.device}…")
            try:
                models[model_id] = StableAudioModel.from_pretrained(model_id, device=args.device)
            except Exception as exc:  # noqa: BLE001 — a mensagem do Hub é o que importa aqui
                if type(exc).__name__ in ("GatedRepoError", "HfHubHTTPError") or "403" in str(exc):
                    sys.exit(
                        f"Sem acesso a stabilityai/stable-audio-3-{model_id}: abra "
                        f"https://huggingface.co/stabilityai/stable-audio-3-{model_id}, aceite os termos "
                        "com a conta do token e espere o acesso ser liberado.\n"
                        f"Hub: {str(exc).splitlines()[-1]}"
                    )
                raise
        model = models[model_id]
        sample_rate = int(model.model.sample_rate)

        out_dir = RAW_DIR / item["id"]
        out_dir.mkdir(parents=True, exist_ok=True)
        meta_path = out_dir / "takes.json"
        meta = json.loads(meta_path.read_text(encoding="utf-8")) if meta_path.exists() else {}
        prompt = full_prompt(item)
        n_takes = args.takes or int(item["takes"])

        for take in range(n_takes):
            seed = take_seed(item, take)
            wav = out_dir / f"take_{take:02d}.wav"
            if wav.exists() and not args.force:
                continue
            audio = model.generate(
                prompt=prompt,
                duration=float(item["gen_seconds"]),
                steps=int(item["steps"]),
                seed=seed,
                batch_size=1,
            )
            data = audio[0].detach().float().cpu().numpy().T  # (amostras, canais)
            sf.write(wav, np.ascontiguousarray(data), sample_rate, subtype="FLOAT")
            meta[wav.name] = {
                "seed": seed,
                "prompt": prompt,
                "model": f"stabilityai/stable-audio-3-{model_id}",
                "steps": int(item["steps"]),
                "gen_seconds": float(item["gen_seconds"]),
                "sample_rate": sample_rate,
                "stable_audio_3_commit": SA3_COMMIT,
            }
            total += 1
            print(f"  {item['id']}/{wav.name}  seed={seed}")
        meta_path.write_text(json.dumps(meta, indent=2, ensure_ascii=False), encoding="utf-8")

    print(f"{total} takes geradas em {time.perf_counter() - t0:.1f} s → {RAW_DIR}")


if __name__ == "__main__":
    main()
