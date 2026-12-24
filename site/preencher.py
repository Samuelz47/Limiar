#!/usr/bin/env python3
"""Monta a pasta que vai ao ar, com os dados que não entram no git (M4-T41, na VPS).

    python3 site/preencher.py --valores ~/limiar-site.env --saida /srv/limiar-site/v1

--valores: arquivo fora do repositório, uma linha CHAVE=valor por marcador de
           site/marcadores.json.
--saida:   pasta nova, fora do repositório. Só é criada se passar em verificar.py.
"""
import argparse
import html
import os
import re
import shutil
import sys
import tempfile
from pathlib import Path

sys.dont_write_bytecode = True
import build  # noqa: E402
import verificar  # noqa: E402


def ler_valores(arquivo):
    valores = {}
    for linha in Path(arquivo).read_text(encoding="utf-8-sig").splitlines():
        if linha.strip() and not linha.lstrip().startswith("#"):
            chave, igual, valor = linha.partition("=")
            if not igual:
                raise build.Erro("linha sem '=' no arquivo de valores")
            valores[chave.strip()] = valor.strip()
    return valores


def preencher(valores, saida):
    saida = Path(saida).resolve()
    if saida.is_relative_to(build.RAIZ):
        raise build.Erro("--saida tem de ficar fora do repositório (ele é público)")
    if saida.exists():
        raise build.Erro(f"{saida} já existe; use uma pasta nova (a anterior é a volta)")
    conhecidos = verificar.marcadores()
    if set(valores) != set(conhecidos):
        raise build.Erro(f"o arquivo de valores precisa exatamente de: {', '.join(conhecidos)}")
    for chave, info in conhecidos.items():
        # A mensagem não repete o valor: é dado pessoal e pode ir para um log.
        if not re.fullmatch(info["formato"], valores[chave]):
            raise build.Erro(f"{chave} fora do formato: {info['exemplo_do_formato']}")
    if build.desatualizados(build.gerar(), build.PUBLIC):
        raise build.Erro("site/public/ desatualizado: rode `python3 site/build.py` e faça o commit antes")

    saida.parent.mkdir(parents=True, exist_ok=True)
    temp = Path(tempfile.mkdtemp(prefix=".preenchendo-", dir=saida.parent))
    try:
        shutil.copytree(build.PUBLIC, temp, dirs_exist_ok=True)
        for chave, info in conhecidos.items():
            for nome in info["arquivos"]:
                arq = temp / nome
                valor = html.escape(valores[chave]) if arq.suffix == ".html" else valores[chave]
                arq.write_text(arq.read_text(encoding="utf-8").replace("{{" + chave + "}}", valor),
                               encoding="utf-8")
        falhas = verificar.verificar(temp)
        if falhas:
            raise build.Erro("a pasta preenchida foi recusada:\n  " + "\n  ".join(falhas))
        for p in [temp, *temp.rglob("*")]:
            os.chmod(p, 0o755 if p.is_dir() else 0o644)
        temp.rename(saida)
    finally:
        shutil.rmtree(temp, ignore_errors=True)
    return saida


def main(argv=None):
    args = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    args.add_argument("--valores", required=True)
    args.add_argument("--saida", required=True)
    a = args.parse_args(argv)
    try:
        if Path(a.valores).resolve().is_relative_to(build.RAIZ):
            raise build.Erro("--valores tem de ficar fora do repositório (ele é público)")
        saida = preencher(ler_valores(a.valores), a.saida)
    except (build.Erro, OSError) as e:
        print(f"ERRO: {e}", file=sys.stderr)
        return 1
    print(f"OK: {saida} pronta para servir.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
