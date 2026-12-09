"""Limpa, normaliza e exporta as takes brutas para output/processed/<id>/take_XX.ogg.

Cadeia por take (docs/05 §6):
  ffmpeg: mono, 44,1 kHz, passa-alta 30 Hz  →  numpy: corta silêncio no início e no fim,
  limita a duração (max_ms) com fade-out, normaliza volume percebido (K-weighting BS.1770,
  janela curta) sem passar do pico  →  ffmpeg: OGG Vorbis mono, sem metadados, < max_kb.

Uso:
    uv run process.py                 # processa todas as takes de output/raw
    uv run process.py --only chip     # só alguns ids
    uv run process.py --install       # copia as takes de output/selection.json para o app
"""

from __future__ import annotations

import argparse
import json
import math
import shutil
import subprocess
import sys
from pathlib import Path

import numpy as np

from sfx_common import (
    PROCESSED_DIR,
    RAW_DIR,
    REPORT,
    ROOT,
    SELECTION,
    load_manifest,
    require_ffmpeg,
    select,
)

FFMPEG = FFPROBE = ""
PEAK_MARGIN_DB = 0.3  # folga para o codec não passar do pico depois de codificar
VORBIS_QUALITIES = (4, 3, 2, 1, 0)


# ---------- ffmpeg ----------

def run(cmd: list[str], data: bytes | None = None) -> bytes:
    proc = subprocess.run(cmd, input=data, capture_output=True)
    if proc.returncode != 0:
        sys.exit(f"ffmpeg falhou ({' '.join(cmd[:6])}…):\n{proc.stderr.decode(errors='replace')}")
    return proc.stdout


def decode(path: Path, sr: int, highpass: bool = True) -> np.ndarray:
    cmd = [FFMPEG, "-v", "error", "-i", str(path), "-ac", "1", "-ar", str(sr)]
    if highpass:
        cmd += ["-af", "highpass=f=30"]
    cmd += ["-f", "f32le", "-"]
    return np.frombuffer(run(cmd), dtype="<f4").astype(np.float64)


def encode_ogg(x: np.ndarray, sr: int, out: Path, quality: int) -> None:
    run(
        [FFMPEG, "-v", "error", "-y", "-f", "f32le", "-ar", str(sr), "-ac", "1", "-i", "-",
         "-c:a", "libvorbis", "-q:a", str(quality), "-map_metadata", "-1",
         "-fflags", "+bitexact", "-flags:a", "+bitexact", str(out)],
        data=x.astype("<f4").tobytes(),
    )


def duration_ms(path: Path) -> float:
    """Duração pelo granule do OGG (o que o player toca). O decode do ffmpeg por pipe não
    respeita o corte do fim do Vorbis e devolve alguns ms a mais."""
    out = run([FFPROBE, "-v", "error", "-select_streams", "a:0", "-show_entries",
               "stream=duration", "-of", "default=nw=1:nk=1", str(path)])
    return 1000 * float(out.decode().strip())


def check_vorbis() -> None:
    if "libvorbis" not in run([FFMPEG, "-v", "error", "-encoders"]).decode(errors="replace"):
        sys.exit("Este ffmpeg não tem libvorbis. Instale um build completo (winget install Gyan.FFmpeg).")


# ---------- DSP ----------

def biquad(x: np.ndarray, b: tuple[float, float, float], a: tuple[float, float]) -> np.ndarray:
    b0, b1, b2 = b
    a1, a2 = a
    y = np.empty_like(x)
    x1 = x2 = y1 = y2 = 0.0
    for i, xi in enumerate(x.tolist()):
        yi = b0 * xi + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
        x2, x1, y2, y1 = x1, xi, y1, yi
        y[i] = yi
    return y


def k_weight(x: np.ndarray, sr: int) -> np.ndarray:
    """Filtro K do ITU-R BS.1770 (coeficientes calculados para qualquer taxa)."""
    f0, gain_db, q = 1681.974450955533, 3.999843853973347, 0.7071752369554196
    k = math.tan(math.pi * f0 / sr)
    vh = 10 ** (gain_db / 20)
    vb = vh ** 0.4996667741545416
    a0 = 1 + k / q + k * k
    x = biquad(
        x,
        ((vh + vb * k / q + k * k) / a0, 2 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0),
        (2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0),
    )
    f0, q = 38.13547087602444, 0.5003270373238773
    k = math.tan(math.pi * f0 / sr)
    a0 = 1 + k / q + k * k
    return biquad(x, (1.0, -2.0, 1.0), (2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0))


def loudness_db(x: np.ndarray, sr: int, window_ms: float = 100.0) -> float:
    """Volume percebido do trecho mais alto (janela de 100 ms, ou o clipe inteiro se for menor)."""
    y = k_weight(x, sr) ** 2
    win = max(1, min(len(y), int(sr * window_ms / 1000)))
    csum = np.concatenate(([0.0], np.cumsum(y)))
    ms = (csum[win:] - csum[:-win]) / win
    return -0.691 + 10 * math.log10(max(float(ms.max()), 1e-12))


def limit(x: np.ndarray, sr: int, ceiling_db: float, lookahead_ms: float = 1.5,
          release_ms: float = 40.0) -> np.ndarray:
    """Limitador com lookahead: o ganho desce em rampa antes do pico (sem degrau audível)
    e volta com release exponencial. Nenhum sample passa de ceiling_db."""
    ceiling = 10 ** (ceiling_db / 20)
    la = max(1, int(sr * lookahead_ms / 1000))
    absx = np.concatenate([np.abs(x), np.zeros(la)])
    ahead = np.lib.stride_tricks.sliding_window_view(absx, la + 1).max(axis=1)  # máx. em [i, i+la]
    target = np.minimum(1.0, ceiling / np.maximum(ahead, 1e-12))
    # Média móvel de la+1 amostras terminando em i: em cada pico p, todas as amostras da
    # janela já "viam" p, então a média fica ≤ o ganho exigido em p.
    csum = np.concatenate(([0.0], np.cumsum(np.concatenate([np.ones(la), target]))))
    smooth = (csum[la + 1:] - csum[:-la - 1]) / (la + 1)
    coef = math.exp(-1.0 / (sr * release_ms / 1000))
    g = np.empty_like(smooth)
    prev = 1.0
    for i, t in enumerate(smooth.tolist()):
        prev = t if t < prev else t + (prev - t) * coef
        g[i] = prev
    return x * g


def peak_db(x: np.ndarray) -> float:
    return 20 * math.log10(max(float(np.abs(x).max()), 1e-9))


def envelope_db(x: np.ndarray, sr: int, hop_ms: float = 1.0) -> tuple[np.ndarray, int]:
    """RMS em blocos de 1 ms, em dB relativos ao bloco mais alto."""
    hop = max(1, int(sr * hop_ms / 1000))
    n = len(x) // hop * hop
    blocks = np.sqrt(np.mean(x[:n].reshape(-1, hop) ** 2, axis=1)) if n else np.abs(x)
    blocks = np.maximum(blocks, 1e-12)
    return 20 * np.log10(blocks / blocks.max()), hop


def attack_ms(x: np.ndarray, sr: int, level_db: float = -12.0) -> float:
    """Tempo do começo do arquivo até o envelope chegar a level_db do pico (atraso percebido)."""
    env, hop = envelope_db(x, sr)
    return 1000 * int(np.argmax(env >= level_db)) * hop / sr


def trim(x: np.ndarray, sr: int, onset_db: float, tail_db: float, max_ms: float,
         fade_ms: float) -> tuple[np.ndarray, bool]:
    if float(np.abs(x).max()) <= 0:
        return x[:0], False
    env, hop = envelope_db(x, sr)
    # Início: o primeiro bloco de 1 ms acima de onset_db do pico. O chiado de fundo que a
    # IA deixa antes do ataque fica abaixo disso e sai; recua 1 bloco para pegar a subida.
    first = int(np.argmax(env >= onset_db))
    start = max(0, (first - 1) * hop)
    # Fim: o último bloco acima de tail_db (deixa o decaimento natural) + 5 ms.
    last = len(env) - 1 - int(np.argmax(env[::-1] >= tail_db))
    end = min(len(x), (last + 1) * hop + int(sr * 0.005))
    x = x[start:end].copy()
    max_len = int(sr * max_ms / 1000)
    cut = len(x) > max_len
    x = x[:max_len]
    n = len(x)
    fade_in = min(int(sr * 0.001), n // 8)  # 1 ms: evita estalo quando o corte cai no meio da onda
    if fade_in:
        x[:fade_in] *= np.linspace(0.0, 1.0, fade_in, endpoint=False)
    fade_out = min(int(sr * fade_ms / 1000), n // 4)
    if fade_out:
        x[-fade_out:] *= np.linspace(1.0, 0.0, fade_out) ** 2
    return x, cut


# ---------- pipeline ----------

def process_take(item: dict, raw: Path, out: Path) -> dict:
    sr = int(item["sample_rate"])
    x = decode(raw, sr)
    x, cut = trim(x, sr, float(item["onset_threshold_db"]), float(item["silence_threshold_db"]),
                  float(item["max_ms"]), float(item["fade_out_ms"]))
    if len(x) == 0:
        return {"error": "take silenciosa"}

    target = float(item["target_loudness_db"]) + float(item.get("loudness_offset_db", 0.0))
    peak_target = float(item["peak_dbfs"]) - PEAK_MARGIN_DB
    loud = loudness_db(x, sr)
    gain_loud, gain_peak = target - loud, peak_target - peak_db(x)
    # Transiente forte: em vez de baixar o som inteiro por causa do pico, o limitador segura
    # o pico e deixa o volume subir até limiter_max_db acima do que o pico permitiria.
    limiter_db = min(max(gain_loud - gain_peak, 0.0), float(item["limiter_max_db"]))
    gain = min(gain_loud, gain_peak + limiter_db)
    limited_by = "pico" if gain < gain_loud - 0.05 else "loudness"
    max_bytes = int(item["max_kb"]) * 1024

    out.parent.mkdir(parents=True, exist_ok=True)
    for _attempt in range(4):
        y = x * 10 ** (gain / 20)
        if limiter_db > 0:
            y = limit(y, sr, peak_target)
        for q in VORBIS_QUALITIES:
            encode_ogg(y, sr, out, q)
            if out.stat().st_size <= max_bytes:
                break
        decoded = decode(out, sr, highpass=False)
        over = peak_db(decoded) - float(item["peak_dbfs"])
        if over <= 0.0:
            break
        gain -= over + 0.1  # o codec passou do pico: baixa e codifica de novo
        peak_target -= over + 0.1
        limited_by = "pico"

    size = out.stat().st_size
    dur_ms = duration_ms(out)
    warnings = []
    if size > max_bytes:
        warnings.append(f"{size / 1024:.1f} KB > {item['max_kb']} KB")
    atk = attack_ms(y, sr)
    if atk > float(item["max_attack_ms"]):
        warnings.append(f"ataque lento: {atk:.0f} ms até o pico (máx. {item['max_attack_ms']} ms)")
    if dur_ms < 0.4 * float(item["max_ms"]):
        warnings.append(f"curta: {dur_ms:.0f} ms (alvo {item['max_ms']} ms)")
    if limited_by == "pico" and gain_loud - gain > 3:
        warnings.append(f"{gain_loud - gain:.1f} dB abaixo do alvo de volume (limitada pelo pico)")
    return {
        "file": out.relative_to(ROOT).as_posix(),
        "duration_ms": round(dur_ms),
        "attack_ms": round(atk, 1),
        "size_bytes": size,
        "vorbis_quality": q,
        "peak_dbfs": round(peak_db(decoded), 2),
        "loudness_db": round(loudness_db(y, sr), 2),  # sinal final antes do codec (decode tem sobra no fim)
        "target_loudness_db": target,
        "gain_db": round(gain, 2),
        "limiter_db": round(limiter_db, 2),
        "limited_by": limited_by,
        "cut_at_max": cut,
        "warnings": warnings,
    }


def cmd_process(args: argparse.Namespace) -> None:
    check_vorbis()
    manifest = load_manifest()
    report = json.loads(REPORT.read_text(encoding="utf-8")) if REPORT.exists() else {}
    count = 0
    for item in select(manifest, args.only):
        raw_dir = RAW_DIR / item["id"]
        takes = sorted(raw_dir.glob("take_*.wav"))
        if not takes:
            print(f"  {item['id']}: sem takes em {raw_dir} (rode generate.py)")
            continue
        meta_path = raw_dir / "takes.json"
        meta = json.loads(meta_path.read_text(encoding="utf-8")) if meta_path.exists() else {}
        entry = report[item["id"]] = {"file": item["file"], "max_ms": item["max_ms"], "takes": {}}
        for raw in takes:
            out = PROCESSED_DIR / item["id"] / f"{raw.stem}.ogg"
            res = process_take(item, raw, out)
            res["raw"] = raw.relative_to(ROOT).as_posix()
            res["generation"] = meta.get(raw.name, {})
            entry["takes"][raw.stem] = res
            if "error" in res:
                line = f"  ✗ {res['error']}"
            else:
                line = (f"  {res['duration_ms']:>4} ms  {res['size_bytes'] / 1024:5.1f} KB  "
                        f"pico {res['peak_dbfs']:6.2f}  vol {res['loudness_db']:6.2f}")
                if res["warnings"]:
                    line += "  ⚠ " + "; ".join(res["warnings"])
            print(f"  {item['id']}/{raw.stem}{line}")
            count += 1
    REPORT.parent.mkdir(parents=True, exist_ok=True)
    REPORT.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"{count} takes processadas → {PROCESSED_DIR}\nRelatório: {REPORT}\nPróximo: uv run build_preview.py")


def cmd_install(args: argparse.Namespace) -> None:
    manifest = load_manifest()
    if not SELECTION.exists():
        sys.exit(f"{SELECTION} não existe: escolha as takes no output/index.html e exporte o selection.json.")
    selection = json.loads(SELECTION.read_text(encoding="utf-8"))
    report = json.loads(REPORT.read_text(encoding="utf-8")) if REPORT.exists() else {}
    dest = (ROOT / manifest["install_dir"]).resolve()
    defaults = manifest["defaults"]

    missing = [i["id"] for i in manifest["sfx"] if i["id"] not in selection]
    if missing:
        sys.exit(f"selection.json sem take para: {', '.join(missing)}")

    plan, total = [], 0
    for item in manifest["sfx"]:
        take = selection[item["id"]]
        src = PROCESSED_DIR / item["id"] / f"{take}.ogg"
        if not src.exists():
            sys.exit(f"{src} não existe (rode process.py)")
        size = src.stat().st_size
        if size > int(item["max_kb"]) * 1024:
            sys.exit(f"{item['id']}/{take}: {size / 1024:.1f} KB > {item['max_kb']} KB")
        gen = report.get(item["id"], {}).get("takes", {}).get(take, {}).get("generation", {})
        if gen.get("seed") is None or not gen.get("prompt"):
            sys.exit(f"{item['id']}/{take}: sem origem (seed/prompt) no report.json; "
                     "a take precisa vir do generate.py (docs/06, DoD da M3-T14)")
        total += size
        plan.append((item, take, src))
    if total > int(defaults["total_max_kb"]) * 1024:
        sys.exit(f"total {total / 1024:.1f} KB > {defaults['total_max_kb']} KB")

    dest.mkdir(parents=True, exist_ok=True)
    sources = {}
    for item, take, src in plan:
        shutil.copyfile(src, dest / item["file"])
        info = report.get(item["id"], {}).get("takes", {}).get(take, {})
        gen = info.get("generation", {})
        sources[item["file"]] = {
            "id": item["id"],
            "trigger": item["trigger"],
            "take": take,
            "model": gen.get("model"),
            "stable_audio_3_commit": gen.get("stable_audio_3_commit"),
            "seed": gen.get("seed"),
            "steps": gen.get("steps"),
            "prompt": gen.get("prompt"),
            "duration_ms": info.get("duration_ms"),
            "size_bytes": info.get("size_bytes"),
            "peak_dbfs": info.get("peak_dbfs"),
            "loudness_db": info.get("loudness_db"),
        }
        print(f"  {item['file']:<20} ← {item['id']}/{take}")
    (dest / "sources.json").write_text(json.dumps(sources, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"{len(plan)} arquivos, {total / 1024:.1f} KB no total → {dest}")


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--only", help="ids separados por vírgula")
    ap.add_argument("--install", action="store_true", help="copia as takes escolhidas para mobile/assets/sfx")
    args = ap.parse_args()
    global FFMPEG, FFPROBE
    FFMPEG, FFPROBE = require_ffmpeg()
    (cmd_install if args.install else cmd_process)(args)


if __name__ == "__main__":
    main()
