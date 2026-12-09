"""Utilitários compartilhados pelos scripts do pipeline de SFX (sem dependências pesadas)."""

from __future__ import annotations

import json
import os
import shutil
import sys
import zlib
from pathlib import Path

# O console do Windows costuma vir em cp1252, que não tem "⚠", "✗" e "→".
for _stream in (sys.stdout, sys.stderr):
    if hasattr(_stream, "reconfigure"):
        _stream.reconfigure(encoding="utf-8", errors="replace")

ROOT = Path(__file__).resolve().parent
MANIFEST = ROOT / "sfx_manifest.json"
RAW_DIR = ROOT / "output" / "raw"
PROCESSED_DIR = ROOT / "output" / "processed"
REPORT = ROOT / "output" / "report.json"
SELECTION = ROOT / "output" / "selection.json"


def load_manifest(path: Path = MANIFEST) -> dict:
    data = json.loads(path.read_text(encoding="utf-8"))
    defaults = data.get("defaults", {})
    ids = set()
    for item in data["sfx"]:
        if item["id"] in ids:
            sys.exit(f"manifest: id duplicado '{item['id']}'")
        ids.add(item["id"])
        for key, value in defaults.items():
            item.setdefault(key, value)
    return data


def select(manifest: dict, only: str | None) -> list[dict]:
    items = manifest["sfx"]
    if not only:
        return items
    wanted = {s.strip() for s in only.split(",") if s.strip()}
    unknown = wanted - {i["id"] for i in items}
    if unknown:
        sys.exit(f"ids desconhecidos: {', '.join(sorted(unknown))}")
    return [i for i in items if i["id"] in wanted]


def take_seed(item: dict, take: int) -> int:
    """Seed estável por (id, take): muda o manifesto de ordem e a seed continua a mesma."""
    return int(item["seed_base"]) + zlib.crc32(item["id"].encode()) % 100_000 + take


def full_prompt(item: dict) -> str:
    return f"{item.get('prompt_prefix', '')}{item['prompt']}{item.get('prompt_suffix', '')}"


def load_dotenv(path: Path = ROOT / ".env") -> None:
    """Lê KEY=VALUE do .env sem sobrescrever variáveis já definidas no ambiente."""
    if not path.exists():
        return
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, _, value = line.partition("=")
        value = value.strip().strip('"').strip("'")
        if value:
            os.environ.setdefault(key.strip(), value)


def require_ffmpeg() -> tuple[str, str]:
    ffmpeg, ffprobe = shutil.which("ffmpeg"), shutil.which("ffprobe")
    if not ffmpeg or not ffprobe:
        sys.exit(
            "ffmpeg/ffprobe não encontrados no PATH.\n"
            "  Windows: winget install Gyan.FFmpeg  (e abra um terminal novo)"
        )
    return ffmpeg, ffprobe
