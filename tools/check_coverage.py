#!/usr/bin/env python3
"""Gate de cobertura do Limiar.Engine (docs/06: Gate M1, M1-T4, M1-T6, M1-T7).

Lê todos os relatórios Cobertura (coverlet.collector) gerados por
`dotnet test --collect:"XPlat Code Coverage" --results-directory <dir>` e
junta as linhas de cada arquivo pelo MÁXIMO de hits entre os relatórios.
O join pelo máximo é necessário porque cada projeto de teste gera o próprio
relatório do Engine (ex.: Limiar.Bots.Tests reporta o Engine com 0 hits).

Regras:
  - Limiar.Engine: >= 90% de linhas no total.
  - Cada pasta (e subpasta) em Betting/, Pots/ e Showdown/: 100% de linhas.
    Pasta ainda inexistente no relatório e no disco é ignorada com aviso.

Sai com código 0 se passou, 1 se o gate falhou, 2 em erro de uso/entrada.
Só biblioteca padrão.
"""
from __future__ import annotations

import argparse
import os
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_ENGINE_ROOT = REPO_ROOT / "backend" / "src" / "Limiar.Engine"
ENGINE_PACKAGE = "Limiar.Engine"
ENGINE_MIN_PERCENT = 90.0
STRICT_FOLDERS = ("Betting", "Pots", "Showdown")


def resolve_filename(filename: str, sources: list[str]) -> str:
    """Resolve o `filename` (relativo) contra os <source> do relatório.

    Cobertura permite vários <source>; o arquivo é relativo a um deles.
    Prefere o candidato que existe em disco; senão, o primeiro.
    """
    if os.path.isabs(filename):
        return os.path.normpath(filename)
    candidates = [os.path.normpath(os.path.join(s, filename)) for s in sources]
    for c in candidates:
        if os.path.isfile(c):
            return c
    return candidates[0] if candidates else os.path.normpath(filename)


def collect(results_dir: Path) -> tuple[dict[str, dict[int, int]], int]:
    """Retorna {caminho_absoluto: {linha: max_hits}} só do pacote do Engine."""
    reports = sorted(results_dir.rglob("coverage.cobertura*.xml"))
    merged: dict[str, dict[int, int]] = defaultdict(dict)
    for report in reports:
        root = ET.parse(report).getroot()
        sources = [(s.text or "").strip() for s in root.iter("source")]
        sources = [s for s in sources if s]
        for package in root.iter("package"):
            if package.get("name") != ENGINE_PACKAGE:
                continue
            for cls in package.iter("class"):
                path = resolve_filename(cls.get("filename", ""), sources)
                lines = merged[path]
                # Só o <lines> direto da classe: o de cada <method> o repete.
                lines_el = cls.find("lines")
                if lines_el is None:
                    continue
                for line in lines_el.findall("line"):
                    number = int(line.get("number"))
                    hits = int(line.get("hits", "0"))
                    if hits > lines.get(number, -1):
                        lines[number] = hits
    return merged, len(reports)


def ranges(numbers: list[int]) -> str:
    """[3,4,5,9] -> '3-5, 9'."""
    out: list[str] = []
    start = prev = None
    for n in sorted(numbers):
        if start is None:
            start = prev = n
        elif n == prev + 1:
            prev = n
        else:
            out.append(f"{start}" if start == prev else f"{start}-{prev}")
            start = prev = n
    if start is not None:
        out.append(f"{start}" if start == prev else f"{start}-{prev}")
    return ", ".join(out)


def pct(covered: int, total: int) -> float:
    return 100.0 if total == 0 else 100.0 * covered / total


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("results_dir", type=Path,
                        help="pasta passada em --results-directory do dotnet test")
    parser.add_argument("--engine-root", type=Path, default=DEFAULT_ENGINE_ROOT,
                        help="pasta do projeto Limiar.Engine (padrão: %(default)s)")
    args = parser.parse_args()

    if not args.results_dir.is_dir():
        print(f"ERRO: pasta de resultados não existe: {args.results_dir}")
        return 2
    engine_root = os.path.realpath(args.engine_root)

    merged, n_reports = collect(args.results_dir)
    if n_reports == 0:
        print(f"ERRO: nenhum coverage.cobertura*.xml em {args.results_dir}")
        return 2

    # Caminho relativo à raiz do Engine, com '/' como separador.
    files: dict[str, dict[int, int]] = {}
    for path, lines in merged.items():
        rel = os.path.relpath(os.path.realpath(path), engine_root)
        if rel.startswith(".."):
            print(f"AVISO: arquivo do pacote {ENGINE_PACKAGE} fora de "
                  f"{engine_root}: {path}")
            continue
        rel = rel.replace(os.sep, "/")
        # Código gerado pelo build (obj/) não conta.
        if rel.startswith(("obj/", "bin/")):
            continue
        files[rel] = lines

    if not files:
        print(f"ERRO: nenhum arquivo do {ENGINE_PACKAGE} encontrado nos relatórios")
        return 2

    # Agrega por pasta (caminho completo do diretório; raiz = '.').
    by_folder: dict[str, list[int]] = defaultdict(lambda: [0, 0])
    total_cov = total_valid = 0
    for rel, lines in files.items():
        folder = os.path.dirname(rel) or "."
        cov = sum(1 for h in lines.values() if h > 0)
        by_folder[folder][0] += cov
        by_folder[folder][1] += len(lines)
        total_cov += cov
        total_valid += len(lines)

    failures: list[str] = []

    print(f"Relatórios lidos: {n_reports} | arquivos do {ENGINE_PACKAGE}: {len(files)}")
    print()
    print(f"{'Pasta':<28} {'Linhas':>13} {'Cobertura':>10}  Regra")
    print("-" * 66)
    for folder in sorted(by_folder):
        cov, valid = by_folder[folder]
        top = folder.split("/")[0]
        rule = "100%" if top in STRICT_FOLDERS else "-"
        mark = ""
        if rule == "100%" and cov < valid:
            mark = "  FALHOU"
        print(f"{folder + '/':<28} {f'{cov}/{valid}':>13} "
              f"{pct(cov, valid):>9.2f}%  {rule}{mark}")
    print("-" * 66)
    engine_pct = pct(total_cov, total_valid)
    engine_ok = engine_pct >= ENGINE_MIN_PERCENT
    print(f"{'Limiar.Engine (total)':<28} {f'{total_cov}/{total_valid}':>13} "
          f"{engine_pct:>9.2f}%  >= {ENGINE_MIN_PERCENT:.0f}%"
          f"{'' if engine_ok else '  FALHOU'}")
    print()

    if not engine_ok:
        failures.append(f"{ENGINE_PACKAGE}: {engine_pct:.2f}% de linhas "
                        f"(mínimo {ENGINE_MIN_PERCENT:.0f}%)")

    for strict in STRICT_FOLDERS:
        in_report = [r for r in files if r.startswith(strict + "/")]
        if not in_report:
            if any(Path(engine_root, strict).rglob("*.cs")):
                # Código existe mas nenhum relatório o instrumentou.
                failures.append(f"{strict}/: tem arquivos .cs mas não aparece "
                                f"em nenhum relatório de cobertura")
            else:
                print(f"AVISO: {strict}/ ainda não existe; "
                      f"regra de 100% ignorada por enquanto.")
            continue
        for rel in sorted(in_report):
            missed = [n for n, h in files[rel].items() if h == 0]
            if missed:
                failures.append(f"{rel}: linhas não cobertas {ranges(missed)}")

    if failures:
        print("GATE DE COBERTURA FALHOU:")
        for f in failures:
            print(f"  - {f}")
        return 1
    print("Gate de cobertura OK.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
