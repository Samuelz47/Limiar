"""Gera output/index.html para ouvir, comparar e escolher as takes de cada SFX.

Uso:
    uv run build_preview.py      # depois abra output/index.html no navegador

Na página: escolha uma take por SFX e clique em "Exportar selection.json"; salve o arquivo
em output/selection.json e rode `uv run process.py --install`.
"""

from __future__ import annotations

import html
import json
import sys

from sfx_common import REPORT, ROOT, SELECTION, load_manifest

PITCH = {  # variação de pitch em runtime (docs/05 §6), para ouvir como no jogo
    "deal": (0.95, 1.05),
    "flip": (0.90, 1.12),
    "chip": (0.95, 1.08),
    "tick": (1.0, 1.25),
}

PAGE = """<!doctype html>
<html lang="pt-BR">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>SFX Limiar</title>
<style>
:root { --bg:#0f1115; --panel:#181b22; --line:#2a2f3a; --text:#e7e9ee; --muted:#9aa3b2; --accent:#d8b45a; --warn:#e8a33d; --bad:#e5534b; }
* { box-sizing: border-box; }
body { margin:0; background:var(--bg); color:var(--text); font:14px/1.45 system-ui, sans-serif; }
header { position:sticky; top:0; z-index:2; background:var(--bg); border-bottom:1px solid var(--line); padding:12px 16px; display:flex; flex-wrap:wrap; gap:8px; align-items:center; }
header h1 { font-size:16px; margin:0 12px 0 0; }
header .stat { color:var(--muted); margin-right:auto; }
button { background:var(--panel); color:var(--text); border:1px solid var(--line); border-radius:6px; padding:6px 10px; cursor:pointer; font:inherit; }
button:hover { border-color:var(--accent); }
button.primary { background:var(--accent); color:#111; border-color:var(--accent); font-weight:600; }
main { padding:16px; max-width:1200px; margin:0 auto; }
section { background:var(--panel); border:1px solid var(--line); border-radius:10px; padding:14px; margin-bottom:14px; }
section.done { border-color:#3c5a3a; }
.head { display:flex; flex-wrap:wrap; gap:8px 16px; align-items:baseline; }
.head h2 { margin:0; font-size:15px; }
.head .meta { color:var(--muted); }
.prompt { color:var(--muted); font-size:12px; margin:6px 0 10px; }
.takes { display:grid; grid-template-columns:repeat(auto-fill, minmax(230px, 1fr)); gap:10px; }
.take { border:1px solid var(--line); border-radius:8px; padding:10px; display:flex; flex-direction:column; gap:6px; }
.take.sel { border-color:var(--accent); box-shadow:0 0 0 1px var(--accent) inset; }
.take label { display:flex; gap:6px; align-items:center; font-weight:600; cursor:pointer; }
.take .nums { color:var(--muted); font-size:12px; font-variant-numeric:tabular-nums; }
.take .warn { color:var(--warn); font-size:12px; }
.take .err { color:var(--bad); }
.take .row { display:flex; gap:6px; flex-wrap:wrap; }
audio { width:100%; height:32px; }
</style>
</head>
<body>
<header>
  <h1>SFX Limiar</h1>
  <span class="stat" id="stat"></span>
  <button id="playSel">Tocar escolhidas</button>
  <button class="primary" id="export">Exportar selection.json</button>
</header>
<main>__SECTIONS__</main>
<script>
const INITIAL = __INITIAL__;
const SIZES = __SIZES__;
const TOTAL_MAX = __TOTAL_MAX__;
const KEY = "limiar-sfx-selection-__BUILD__";  // seleção salva vale só para este report.json
let sel = Object.assign({}, INITIAL);
try { Object.assign(sel, JSON.parse(localStorage.getItem(KEY) || "{}")); } catch (e) {}

function save() { try { localStorage.setItem(KEY, JSON.stringify(sel)); } catch (e) {} }
function refresh() {
  let n = 0, total = 0;
  document.querySelectorAll("section[data-id]").forEach(s => {
    const id = s.dataset.id, t = sel[id];
    s.classList.toggle("done", !!t);
    s.querySelectorAll(".take").forEach(c => c.classList.toggle("sel", c.dataset.take === t));
    const r = s.querySelector(`input[value="${t}"]`); if (r) r.checked = true;
    if (t && SIZES[id] && SIZES[id][t] != null) { n++; total += SIZES[id][t]; }
  });
  const ids = document.querySelectorAll("section[data-id]").length;
  const kb = (total / 1024).toFixed(1);
  document.getElementById("stat").textContent = `${n}/${ids} escolhidas · ${kb} KB de ${TOTAL_MAX} KB`;
}
document.addEventListener("change", e => {
  if (e.target.matches("input[type=radio]")) { sel[e.target.name] = e.target.value; save(); refresh(); }
});
document.addEventListener("click", e => {
  const b = e.target.closest("button[data-pitch]");
  if (!b) return;
  const [lo, hi] = b.dataset.pitch.split(",").map(Number);
  const a = new Audio(b.dataset.src);
  a.preservesPitch = false; a.mozPreservesPitch = false; a.webkitPreservesPitch = false;
  a.playbackRate = lo + Math.random() * (hi - lo);
  a.play();
});
document.getElementById("playSel").onclick = async () => {
  for (const s of document.querySelectorAll("section[data-id]")) {
    const t = sel[s.dataset.id]; if (!t) continue;
    const a = s.querySelector(`.take[data-take="${t}"] audio.proc`); if (!a) continue;
    s.scrollIntoView({ block: "center", behavior: "smooth" });
    a.currentTime = 0; await a.play().catch(() => {});
    await new Promise(r => { a.onended = r; setTimeout(r, 2500); });
    await new Promise(r => setTimeout(r, 350));
  }
};
document.getElementById("export").onclick = () => {
  const blob = new Blob([JSON.stringify(sel, null, 2) + "\\n"], { type: "application/json" });
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob); a.download = "selection.json"; a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
};
refresh();
</script>
</body>
</html>
"""


def esc(s: object) -> str:
    return html.escape(str(s), quote=True)


def main() -> None:
    if not REPORT.exists():
        sys.exit("output/report.json não existe: rode `uv run process.py` antes.")
    manifest = load_manifest()
    report = json.loads(REPORT.read_text(encoding="utf-8"))
    initial = json.loads(SELECTION.read_text(encoding="utf-8")) if SELECTION.exists() else {}

    sections, sizes = [], {}
    for item in manifest["sfx"]:
        entry = report.get(item["id"])
        if not entry:
            continue
        sizes[item["id"]] = {}
        cards = []
        for take, res in sorted(entry["takes"].items()):
            if "error" in res:
                cards.append(f'<div class="take" data-take="{esc(take)}"><b>{esc(take)}</b>'
                             f'<span class="err">{esc(res["error"])}</span></div>')
                continue
            sizes[item["id"]][take] = res["size_bytes"]
            proc = esc(res["file"].removeprefix("output/"))
            raw = esc(res["raw"].removeprefix("output/"))
            seed = res.get("generation", {}).get("seed", "?")
            warn = "".join(f'<span class="warn">⚠ {esc(w)}</span>' for w in res["warnings"])
            pitch = PITCH.get(item["id"])
            pitch_btn = (f'<button data-pitch="{pitch[0]},{pitch[1]}" data-src="{proc}">'
                         f'Pitch aleatório {pitch[0]}–{pitch[1]}</button>') if pitch else ""
            cards.append(f"""
      <div class="take" data-take="{esc(take)}">
        <label><input type="radio" name="{esc(item['id'])}" value="{esc(take)}"> {esc(take)} <span class="nums">seed {esc(seed)}</span></label>
        <audio class="proc" controls preload="none" src="{proc}"></audio>
        <div class="nums">{res['duration_ms']} ms · ataque {res.get('attack_ms', '?')} ms · {res['size_bytes'] / 1024:.1f} KB · q{res['vorbis_quality']}<br>
          pico {res['peak_dbfs']} dBFS · vol {res['loudness_db']} (alvo {res['target_loudness_db']}) · {esc(res['limited_by'])}</div>
        {warn}
        <div class="row">{pitch_btn}</div>
        <details><summary class="nums">bruto (antes do processamento)</summary><audio controls preload="none" src="{raw}"></audio></details>
      </div>""")
        prompt = next(iter(entry["takes"].values()), {}).get("generation", {}).get("prompt", item["prompt"])
        sections.append(f"""
  <section data-id="{esc(item['id'])}">
    <div class="head"><h2>{esc(item['file'])}</h2>
      <span class="meta">até {item['max_ms']} ms · gatilho: {esc(item['trigger'])}</span></div>
    <div class="prompt">{esc(prompt)}</div>
    <div class="takes">{''.join(cards)}</div>
  </section>""")

    page = (PAGE.replace("__SECTIONS__", "".join(sections))
                .replace("__INITIAL__", json.dumps(initial))
                .replace("__SIZES__", json.dumps(sizes))
                .replace("__BUILD__", str(REPORT.stat().st_mtime_ns))
                .replace("__TOTAL_MAX__", str(manifest["defaults"]["total_max_kb"])))
    out = ROOT / "output" / "index.html"
    out.write_text(page, encoding="utf-8")
    print(f"Prévia: {out}")


if __name__ == "__main__":
    main()
