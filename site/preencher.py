#!/usr/bin/env python3
"""Monta a pasta que vai ao ar, com os dados que não entram no git (M4-T41, na VPS).

    python3 site/preencher.py --valores ~/limiar-site.env --saida /srv/limiar-site/v1

--valores: arquivo fora do repositório, uma linha CHAVE=valor por marcador de
           site/marcadores.json.
--saida:   pasta nova, fora do repositório. Só é criada se passar em verificar.py.
"""
import argparse
import html
import json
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
    obrigatorios = {k for k, info in conhecidos.items() if not info.get("opcional")}
    desconhecidos = sorted(set(valores) - set(conhecidos))
    if desconhecidos:
        raise build.Erro(f"marcador desconhecido no arquivo de valores: {', '.join(desconhecidos)}")
    faltando = sorted(k for k in obrigatorios if not valores.get(k))
    if faltando:
        raise build.Erro(f"o arquivo de valores precisa de: {', '.join(sorted(obrigatorios))}")
    for chave, info in conhecidos.items():
        valor = valores.get(chave, "")
        if info.get("opcional") and not valor:
            continue
        # A mensagem não repete o valor: é dado pessoal e pode ir para um log.
        if not re.fullmatch(info["formato"], valor):
            raise build.Erro(f"{chave} fora do formato: {info['exemplo_do_formato']}")
    if build.desatualizados(build.gerar(), build.PUBLIC):
        raise build.Erro("site/public/ desatualizado: rode `python3 site/build.py` e faça o commit antes")

    saida.parent.mkdir(parents=True, exist_ok=True)
    temp = Path(tempfile.mkdtemp(prefix=".preenchendo-", dir=saida.parent))
    try:
        shutil.copytree(build.PUBLIC, temp, dirs_exist_ok=True)
        for chave, info in conhecidos.items():
            valor = valores.get(chave, "")
            if info.get("opcional") and not valor:
                for nome in info["arquivos"]:
                    arq = temp / nome
                    if arq.is_file():
                        arq.unlink()
                continue
            for nome in info["arquivos"]:
                arq = temp / nome
                if chave == "ANDROID_APP_LINKS_SHA256":
                    dados = json.loads(arq.read_text(encoding="utf-8"))
                    dados[0]["target"]["sha256_cert_fingerprints"] = valor.split(",")
                    arq.write_text(json.dumps(dados, indent=2) + "\n", encoding="utf-8")
                else:
                    sub = html.escape(valor) if arq.suffix == ".html" else valor
                    arq.write_text(arq.read_text(encoding="utf-8").replace("{{" + chave + "}}", sub),
                                   encoding="utf-8")
        well_known = temp / ".well-known"
        if well_known.is_dir() and not any(well_known.iterdir()):
            well_known.rmdir()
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
