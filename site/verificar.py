#!/usr/bin/env python3
"""Recusa publicar o site com problema (M4-T31).

    python3 site/verificar.py PASTA    # pasta já preenchida, a que vai ao ar

Sai com erro se sobrar `{{`, `}}`, `[PO]` ou `[REVISÃO JURÍDICA]`, se o
app-ads.txt não estiver no formato do Google, se houver link interno quebrado,
script, recurso de outro site, comentário ou falha básica de acessibilidade.
"""
import json
import re
import sys
from html.parser import HTMLParser
from pathlib import Path

SITE = Path(__file__).resolve().parent
OBRIGATORIOS = [
    "index.html", "termos/index.html", "privacidade/index.html", "faq/index.html",
    "excluir-conta/index.html", "contato/index.html", "amigo/index.html", "sala/index.html",
    "404.html", "app-ads.txt", "assets/site.css",
]
PROIBIDAS = ("[PO]", "[REVISÃO JURÍDICA]")
EDITOR_DE_TESTE = "pub-3940256099942544"
PACOTE_APP = "tech.mastsoft.limiar"
WELL_KNOWN_JSON = {
    ".well-known/assetlinks.json",
    ".well-known/apple-app-site-association",
}
ROTAS_UNIVERSAL_LINKS = [
    {"/": "/amigo"},
    {"/": "/amigo/"},
    {"/": "/sala"},
    {"/": "/sala/"},
]
SHA256_RE = re.compile(r"[0-9A-F]{2}(:[0-9A-F]{2}){31}")
APPLE_APP_ID_RE = re.compile(r"[A-Z0-9]{10}\." + re.escape(PACOTE_APP))
EXEMPLO_REPO = {
    "ID_DO_EDITOR_ADMOB": "pub-0000000000000000",
    "ANDROID_APP_LINKS_SHA256": ":".join(["11"] * 32),
    "APPLE_TEAM_ID": "ABCDE12345",
}


def marcadores():
    return json.loads((SITE / "marcadores.json").read_text(encoding="utf-8"))


class Pagina(HTMLParser):
    def __init__(self):
        super().__init__()
        self.ids, self.links, self.recursos, self.falhas, self.titulos = [], [], [], [], []
        self.lang = self.viewport = self.titulo = False
        self.comentarios = []

    def handle_comment(self, data):
        self.comentarios.append(data.strip())

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if tag in ("script", "iframe", "object", "embed", "form", "base", "style"):
            self.falhas.append(f"elemento proibido <{tag}>")
        self.falhas += [f"atributo proibido {k} em <{tag}>" for k in a if k.startswith("on") or k == "style"]
        if "id" in a:
            self.ids.append(a["id"])
        if tag == "html":
            self.lang = a.get("lang") == "pt-BR"
        if tag == "meta" and a.get("name") == "viewport":
            self.viewport = True
        if tag == "title":
            self.titulo = True
        if re.fullmatch(r"h[1-6]", tag):
            self.titulos.append(int(tag[1]))
        if tag == "a":
            self.links.append(a.get("href") or "")
        if tag == "link" and a.get("rel") != "canonical":
            self.recursos.append(a.get("href") or "")
        if "src" in a or "srcset" in a:
            self.recursos.append(a.get("src") or a.get("srcset"))
        if tag == "img":
            if "alt" not in a:
                self.falhas.append(f"imagem sem atributo alt: {a.get('src')}")
            if not (a.get("width") and a.get("height")):
                self.falhas.append(f"imagem sem largura/altura: {a.get('src')}")


def _verificar_assetlinks(nome, texto):
    try:
        dados = json.loads(texto)
    except ValueError:
        return [f"{nome}: JSON inválido"]
    if not isinstance(dados, list) or len(dados) != 1 or not isinstance(dados[0], dict):
        return [f"{nome}: estrutura inesperada (esperada lista com 1 item)"]
    item = dados[0]
    if set(item.keys()) != {"relation", "target"}:
        return [f"{nome}: chaves inesperadas no item"]
    target = item.get("target")
    if item.get("relation") != ["delegate_permission/common.handle_all_urls"] or not isinstance(target, dict):
        return [f"{nome}: relation ou target fora do padrão do Android App Links"]
    if set(target.keys()) != {"namespace", "package_name", "sha256_cert_fingerprints"}:
        return [f"{nome}: chaves inesperadas em target"]
    if target.get("namespace") != "android_app" or target.get("package_name") != PACOTE_APP:
        return [f"{nome}: pacote diferente de {PACOTE_APP}"]
    prints = target.get("sha256_cert_fingerprints")
    if not isinstance(prints, list) or not prints or not all(isinstance(p, str) and SHA256_RE.fullmatch(p) for p in prints):
        return [f"{nome}: sha256_cert_fingerprints vazio ou fora do formato"]
    if len(prints) != len(set(prints)):
        return [f"{nome}: sha256_cert_fingerprints repetido"]
    return []


def _verificar_aasa(nome, texto):
    try:
        dados = json.loads(texto)
    except ValueError:
        return [f"{nome}: JSON inválido"]
    if not isinstance(dados, dict) or set(dados.keys()) != {"applinks"}:
        return [f"{nome}: chaves inesperadas na raiz (esperado só applinks)"]
    applinks = dados.get("applinks")
    if not isinstance(applinks, dict) or set(applinks.keys()) != {"details"}:
        return [f"{nome}: chaves inesperadas em applinks (esperado só details)"]
    details = applinks.get("details")
    if not isinstance(details, list) or len(details) != 1 or not isinstance(details[0], dict):
        return [f"{nome}: applinks.details fora do padrão"]
    det = details[0]
    if set(det.keys()) != {"appIDs", "components"}:
        return [f"{nome}: chaves inesperadas em applinks.details[0]"]
    app_ids = det.get("appIDs")
    if not isinstance(app_ids, list) or len(app_ids) != 1 or not isinstance(app_ids[0], str) or not APPLE_APP_ID_RE.fullmatch(app_ids[0]):
        return [f"{nome}: appIDs fora do formato <TEAM_ID>.{PACOTE_APP}"]
    if det.get("components") != ROTAS_UNIVERSAL_LINKS:
        return [f"{nome}: components deve liberar apenas /amigo e /sala (com e sem barra)"]
    return []


def verificar(pasta, publicacao=True):
    pasta = Path(pasta)
    conhecidos = marcadores()
    falhas = [f"{n}: falta" for n in OBRIGATORIOS if not (pasta / n).is_file()]
    if not publicacao:
        for info in conhecidos.values():
            for n in info["arquivos"]:
                if n not in OBRIGATORIOS and not (pasta / n).is_file():
                    falhas.append(f"{n}: falta")
    if falhas:
        return falhas
    paginas = {}
    for arq in sorted(p for p in pasta.rglob("*") if p.is_file()):
        nome = arq.relative_to(pasta).as_posix()
        if arq.suffix not in (".html", ".txt", ".css", ".json") and nome not in WELL_KNOWN_JSON:
            continue
        texto = arq.read_text(encoding="utf-8")
        falhas += [f"{nome}: sobrou {m}" for m in PROIBIDAS if m in texto]
        if not publicacao:
            # No repositório os marcadores conhecidos ficam, cada um no seu arquivo.
            for chave, info in conhecidos.items():
                if nome in info["arquivos"]:
                    if "{{" + chave + "}}" not in texto:
                        falhas.append(f"{nome}: falta o marcador {chave}")
                    texto = texto.replace("{{" + chave + "}}", EXEMPLO_REPO.get(chave, "x"))
        if "{{" in texto or (arq.suffix != ".css" and "}}" in texto):
            achados = sorted(set(re.findall(r"\{\{[^{}\n]*\}\}", texto))) or ["chaves duplas"]
            falhas.append(f"{nome}: sobrou marcador {', '.join(achados)}")
        if nome == "app-ads.txt":
            linha = re.fullmatch(r"google\.com, (pub-\d{16}), DIRECT, f08c47fec0942fa0\n", texto)
            if not linha:
                falhas.append(f"{nome}: fora do formato 'google.com, pub-…, DIRECT, f08c47fec0942fa0'")
            elif linha[1] == EDITOR_DE_TESTE:
                falhas.append(f"{nome}: é o ID de teste do Google")
        if nome == ".well-known/assetlinks.json":
            falhas += _verificar_assetlinks(nome, texto)
        if nome == ".well-known/apple-app-site-association":
            falhas += _verificar_aasa(nome, texto)
        if arq.suffix == ".css":
            if re.search(r"@import|url\(\s*['\"]?(?:https?:|//|data:)", texto):
                falhas.append(f"{nome}: recurso de outro site")
            for u in re.findall(r"url\(\s*['\"]?([^)'\"\s]+)['\"]?\s*\)", texto):
                if u.startswith(("https:", "http:", "//", "data:")):
                    continue
                if not u.startswith("/assets/"):
                    falhas.append(f"{nome}: recurso CSS fora de /assets/: {u}")
                elif not (pasta / u.lstrip("/")).is_file():
                    falhas.append(f"{nome}: recurso CSS quebrado {u}")
        if arq.suffix == ".html":
            p = Pagina()
            p.feed(texto)
            paginas[nome] = p
            falhas += [f"{nome}: {f}" for f in p.falhas]
            if p.comentarios[:1] != ["Gerado por site/build.py a partir de docs/release/. Não edite à mão."] \
                    or len(p.comentarios) != 1:
                falhas.append(f"{nome}: comentário HTML que não devia aparecer")
            if not (p.lang and p.viewport and p.titulo):
                falhas.append(f"{nome}: falta lang, viewport ou título")
            if p.titulos.count(1) != 1 or p.titulos[0] != 1:
                falhas.append(f"{nome}: precisa de um único h1, antes dos outros títulos")
            if any(b > a + 1 for a, b in zip(p.titulos, p.titulos[1:])):
                falhas.append(f"{nome}: nível de título pulado")
            if len(p.ids) != len(set(p.ids)):
                falhas.append(f"{nome}: id repetido")
            if "**" in texto:
                falhas.append(f"{nome}: Markdown não convertido")

    def alvo(origem, url):
        caminho, _, frag = url.split("?")[0].partition("#")
        if caminho == "":
            nome = origem
        else:
            nome = caminho.lstrip("/")
            if caminho.endswith("/"):
                nome += "index.html"
        if not (pasta / nome).is_file():
            return f"{origem}: link quebrado {url}"
        if frag and (nome not in paginas or frag not in paginas[nome].ids):
            return f"{origem}: âncora quebrada {url}"
        return None

    for nome, p in paginas.items():
        for url in p.links:
            if re.match(r"(https?|mailto):", url):
                continue
            if not url.startswith(("/", "#")) or url.startswith("//"):
                falhas.append(f"{nome}: link relativo ou vazio {url!r}")
            elif erro := alvo(nome, url):
                falhas.append(erro)
        for url in p.recursos:
            if not url.startswith("/") or url.startswith("//"):
                falhas.append(f"{nome}: recurso de outro site ou relativo {url!r}")
            elif erro := alvo(nome, url):
                falhas.append(erro)
    return falhas


def main(argv):
    if len(argv) != 1:
        print(__doc__, file=sys.stderr)
        return 2
    falhas = verificar(argv[0])
    if falhas:
        print("RECUSADO: não publique.", *falhas, sep="\n  ", file=sys.stderr)
        return 1
    print("OK: pode publicar.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
