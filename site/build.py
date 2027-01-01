#!/usr/bin/env python3
"""Gera site/public/ a partir de docs/release/ (M4-T31). Só biblioteca padrão.

    python3 site/build.py           # regrava site/public/
    python3 site/build.py --check   # falha se site/public/ estiver desatualizado ou quebrado

Nenhum texto legal é escrito aqui: os textos vêm dos documentos. Este arquivo
só tem a moldura das páginas (menu, rodapé, avisos de navegação).
"""
import html
import json
import re
import sys
import unicodedata
from pathlib import Path

sys.dont_write_bytecode = True
import verificar  # noqa: E402

RAIZ = Path(__file__).resolve().parent.parent
DOCS = RAIZ / "docs" / "release"
SITE = RAIZ / "site"
PUBLIC = SITE / "public"
ENDERECO = "https://limiar.mastsoft.tech"

# destino em public/assets -> origem (imagens e fontes que já existem no repositório)
COPIAS = {
    "site.css": "site/src/site.css",
    "PixelifySans.ttf": "mobile/assets/fonts/PixelifySans-Variable.ttf",
    "Silkscreen-Bold.ttf": "mobile/assets/fonts/Silkscreen-Bold.ttf",
    "OFL-PixelifySans.txt": "mobile/assets/fonts/OFL-PixelifySans.txt",
    "OFL-Silkscreen.txt": "mobile/assets/fonts/OFL-Silkscreen.txt",
    "icone.png": "mobile/assets/sprites/brand/app_icon_32.png",
    "limiar.png": "mobile/assets/sprites/brand/wordmark_limiar.png",
    "floresta.png": "mobile/assets/clareira/forest.png",
    "carta-m1.png": "mobile/assets/sprites/faces/face_m1.png",
    "carta-3.png": "mobile/assets/sprites/faces/face_3.png",
    "carta-7.png": "mobile/assets/sprites/faces/face_7.png",
    "avatar-ivo.png": "mobile/assets/clareira/avatar_fox.png",
    "avatar-cerne.png": "mobile/assets/clareira/avatar_wolf.png",
    "avatar-naira.png": "mobile/assets/clareira/avatar_owl.png",
    "avatar-dolmen.png": "mobile/assets/clareira/avatar_robot.png",
    "avatar-minguim.png": "mobile/assets/clareira/avatar_cat.png",
    "avatar-velar.png": "mobile/assets/clareira/avatar_astronaut.png",
    "tela-mesa.png": "art/loja/site/mesa.png",
    "tela-loja.png": "art/loja/site/loja.png",
    "tela-recompensas.png": "art/loja/site/recompensas.png",
}

TELAS = [
    (
        "tela-mesa.png",
        "Mesa do Limiar com jogadores ao redor do limite da rodada, cartas na mão e opções de ação",
        "A mesa: puxe, pare ou blefe antes de estourar o limite.",
    ),
    (
        "tela-loja.png",
        "Loja do mercador na floresta com temas de mesa, versos de carta e avatares",
        "A loja: temas de mesa, versos de carta e avatares.",
    ),
    (
        "tela-recompensas.png",
        "Tela de recompensas sobre o lago ao luar com calendário de sete dias em fases da lua",
        "Recompensas: bônus diário em fases da lua e vídeos opcionais.",
    ),
]

GUARDIOES = [
    ("avatar-ivo.png", "Ivo", "Retrato de Ivo, viajante de cabelo verde-azulado e capuz ocre"),
    ("avatar-cerne.png", "Cerne", "Retrato de Cerne, guardião de madeira e folhas com galhos"),
    ("avatar-naira.png", "Náira", "Retrato de Náira, figura de manto azul luminoso"),
    ("avatar-dolmen.png", "Dólmen", "Retrato de Dólmen, rosto de pedra antiga com musgo"),
    ("avatar-minguim.png", "Minguim", "Retrato de Minguim, gato cinzento de óculos dourados"),
    ("avatar-velar.png", "Vélar", "Retrato de Vélar, figura de capuz branco com detalhes dourados"),
]

MENU = [
    ("/", "Início"),
    ("/termos/", "Termos"),
    ("/privacidade/", "Privacidade"),
    ("/faq/", "Perguntas frequentes"),
    ("/excluir-conta/", "Excluir conta"),
    ("/contato/", "Contato"),
]


class Erro(Exception):
    pass


# --- Markdown (só o que os documentos usam; o resto é erro, não sai torto) ----

def sem_comentarios(texto):
    return re.sub(r"<!--.*?-->", "", texto, flags=re.S)


def slug(texto):
    t = unicodedata.normalize("NFKD", re.sub(r"<[^>]+>", "", html.unescape(texto)))
    t = "".join(c for c in t if not unicodedata.combining(c)).lower()
    return re.sub(r"[^a-z0-9]+", "-", t).strip("-")


def href(url):
    """Links para o próprio site viram caminhos locais (o texto não muda)."""
    if url == ENDERECO or url.startswith(ENDERECO + "/"):
        caminho = url[len(ENDERECO):].strip("/")
        return f"/{caminho}/" if caminho else "/"
    if not url.startswith(("https://", "http://", "mailto:")):
        raise Erro(f"link relativo nos documentos, sem destino no site: {url}")
    return url


def ancora(url, texto):
    url = href(url)
    extra = ' rel="noopener noreferrer"' if url.startswith("http") else ""
    return f'<a href="{html.escape(url)}"{extra}>{texto}</a>'


def inline(texto):
    guardados = []

    def guardar(pedaco):
        guardados.append(pedaco)
        return f"\x00{len(guardados) - 1}\x00"

    texto = re.sub(r"`([^`]+)`", lambda m: guardar(f"<code>{html.escape(m[1])}</code>"), texto)
    texto = re.sub(r"<(https?://[^>\s]+)>", lambda m: guardar(ancora(m[1], html.escape(m[1]))), texto)
    texto = re.sub(r"\[([^\[\]]+)\]\(([^()\s]+)\)", lambda m: guardar(ancora(m[2], inline(m[1]))), texto)
    texto = re.sub(r"[\w.+-]+@[\w-]+(?:\.[\w-]+)+",
                   lambda m: guardar(f'<a href="mailto:{m[0]}">{m[0]}</a>'), texto)
    if "<" in texto:
        raise Erro(f"HTML cru nos documentos: {texto!r}")
    texto = html.escape(texto, quote=False)
    texto = re.sub(r"\*\*(.+?)\*\*", r"<strong>\1</strong>", texto)
    if "**" in texto or re.search(r"(?<!\*)\*(?!\*)", texto):
        raise Erro(f"ênfase que o gerador não entende: {texto!r}")
    return re.sub(r"\x00(\d+)\x00", lambda m: guardados[int(m[1])], texto)


ITEM = re.compile(r"^( *)([-•]|\d+\.) +(.*)$")


def celulas(linha):
    return [c.strip() for c in linha.strip().strip("|").split("|")]


def markdown(texto, desloca=0):
    """Devolve (html, [(nivel, id, titulo_html)])."""
    linhas = sem_comentarios(texto).split("\n")
    saida, titulos, ids = [], [], {}
    nivel, i, tabelas = 1, 0, 0

    def titulo(n, conteudo):
        base = slug(conteudo) or "secao"
        ids[base] = ids.get(base, 0) + 1
        ident = base if ids[base] == 1 else f"{base}-{ids[base]}"
        titulos.append((n, ident, conteudo))
        saida.append(f'<h{n} id="{ident}">{conteudo}</h{n}>')

    def comeca_bloco(l):
        return not l.strip() or ITEM.match(l) or l.startswith(("#", "|"))

    while i < len(linhas):
        l = linhas[i]
        if not l.strip():
            i += 1
        elif m := re.match(r"^(#{1,4}) +(.*)$", l):
            nivel = len(m[1]) - desloca
            titulo(nivel, inline(m[2].strip()))
            i += 1
        elif l.startswith(("```", ">", "![")):
            raise Erro(f"construção de Markdown que o gerador não entende: {l!r}")
        elif l.startswith("|"):
            bloco = []
            while i < len(linhas) and linhas[i].startswith("|"):
                bloco.append(celulas(linhas[i]))
                i += 1
            if len(bloco) < 3 or not all(re.fullmatch(r":?-+:?", c) for c in bloco[1]):
                raise Erro(f"tabela sem cabeçalho: {bloco[0]}")
            if any(len(r) != len(bloco[0]) for r in bloco):
                raise Erro(f"tabela com número de colunas diferente: {bloco[0]}")
            tabelas += 1
            nome = html.escape(f"Tabela {tabelas}: " + ", ".join(bloco[0]).replace("*", ""))
            cab = "".join(f'<th scope="col">{inline(c)}</th>' for c in bloco[0])
            corpo = "".join("<tr>" + "".join(f"<td>{inline(c)}</td>" for c in r) + "</tr>\n" for r in bloco[2:])
            saida.append(f'<div class="tabela c{len(bloco[0])}" role="region" aria-label="{nome}" tabindex="0">'
                         f"<table>\n<thead><tr>{cab}</tr></thead>\n<tbody>\n{corpo}</tbody>\n</table></div>")
        elif ITEM.match(l):
            pilha = []  # (recuo, tag)
            while i < len(linhas) and (m := ITEM.match(linhas[i])):
                recuo, tag = len(m[1]), "ol" if m[2][0].isdigit() else "ul"
                while pilha and recuo < pilha[-1][0]:
                    saida.append(f"</li></{pilha.pop()[1]}>")
                if not pilha or recuo > pilha[-1][0]:
                    pilha.append((recuo, tag))
                    saida.append(f"<{tag}>")
                else:
                    saida.append("</li>")
                saida.append(f"<li>{inline(m[3].strip())}")
                i += 1
            while pilha:
                saida.append(f"</li></{pilha.pop()[1]}>")
        else:
            # Linha toda em negrito seguida de texto ou lista: é um subtítulo (FAQ, "Como pedir").
            if (re.fullmatch(r"\*\*[^*]+\*\*", l.strip()) and i + 1 < len(linhas) and linhas[i + 1].strip()):
                titulo(min(nivel + 1, 4), inline(l.strip()[2:-2]))
                i += 1
                continue
            par = [l.strip()]
            i += 1
            while i < len(linhas) and not comeca_bloco(linhas[i]):
                par.append(linhas[i].strip())
                i += 1
            saida.append(f"<p>{inline(' '.join(par))}</p>")
    return "\n".join(saida), titulos


# --- Páginas ------------------------------------------------------------------

def ler(nome):
    return (DOCS / nome).read_text(encoding="utf-8")


def pagina(caminho, titulo, corpo, classe="doc", noindex=False):
    atual = ' aria-current="page"'
    menu = "\n".join(f'<li><a href="{u}"{atual if u == caminho else ""}>{n}</a></li>' for u, n in MENU)
    robots = '<meta name="robots" content="noindex">\n' if noindex else ""
    canonico = f'<link rel="canonical" href="{ENDERECO}{caminho}">\n' if caminho else ""
    return f"""<!DOCTYPE html>
<!-- Gerado por site/build.py a partir de docs/release/. Não edite à mão. -->
<html lang="pt-BR">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'self'; img-src 'self'; font-src 'self'; base-uri 'none'; form-action 'none'">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="referrer" content="no-referrer">
<meta name="color-scheme" content="dark">
<meta name="theme-color" content="#061610">
<title>{titulo}</title>
{robots}{canonico}<link rel="icon" href="/assets/icone.png" type="image/png">
<link rel="stylesheet" href="/assets/site.css">
</head>
<body class="pagina-{classe}">
<a class="pular" href="#conteudo">Pular para o conteúdo</a>
<header>
<div class="barra">
<a class="marca" href="/"><img src="/assets/limiar.png" width="96" height="24" alt="Limiar, página inicial"></a>
<nav aria-label="Principal">
<ul>
{menu}
</ul>
</nav>
</div>
</header>
<main id="conteudo" class="{classe}">
{corpo}
</main>
<footer>
<div class="rodape">
<p>Limiar · Mast Studio · Só para maiores de 18 anos.</p>
<p>Este site não usa cookies, análise de acesso nem recursos de outros sites.</p>
</div>
</footer>
</body>
</html>
"""


def sumario(titulos):
    itens = "\n".join(f'<li><a href="#{i}">{t}</a></li>' for n, i, t in titulos if n == 2)
    return f'<nav class="sumario" aria-label="Nesta página">\n<ul>\n{itens}\n</ul>\n</nav>'


def documento(caminho, arquivo, titulo):
    corpo, titulos = markdown(ler(arquivo))
    corte = corpo.index("<h2 ")
    return pagina(caminho, titulo, f"{corpo[:corte]}{sumario(titulos)}\n{corpo[corte:]}")


def secao(texto, cabecalho, arquivo):
    """Do título `cabecalho` até o próximo título de nível igual ou superior."""
    linhas = texto.split("\n")
    if cabecalho not in linhas:
        raise Erro(f"{arquivo}: não achei a seção {cabecalho!r}")
    ini = linhas.index(cabecalho)
    nivel = len(cabecalho) - len(cabecalho.lstrip("#"))
    fim = next((j for j in range(ini + 1, len(linhas)) if re.match(rf"^#{{1,{nivel}}} ", linhas[j])), len(linhas))
    return "\n".join(linhas[ini:fim])


def inicio():
    bloco = secao(ler("ficha-da-loja.md"), "## Descrição longa", "ficha-da-loja.md")
    citado = [l[1:].removeprefix(" ") for l in bloco.split("\n") if l.startswith(">")]
    if not citado or not (m := re.fullmatch(r"\*\*(.+)\*\*", citado[0])):
        raise Erro("ficha-da-loja.md: a Descrição longa mudou de forma (citação com a chamada em negrito)")
    # Cada **título** abre uma seção; as linhas "•" viram lista.
    md = [f"## {r[1]}" if (r := re.fullmatch(r"\*\*(.+)\*\*", l)) else l for l in citado[1:]]
    corpo, _ = markdown("\n".join(md))
    partes = re.split(r"(?=<h2 )", corpo)
    abertura = partes[0].strip() if partes and not partes[0].startswith("<h2 ") else ""
    secoes_ficha = partes[1:] if abertura else partes

    cartas = "".join(
        f'<img src="/assets/carta-{v}.png" width="112" height="160" alt="Carta {n}">'
        for v, n in (("m1", "menos 1: eclipse"), ("3", "3: meia-lua"), ("7", "7: lua cheia")))
    topo = (
        '<section class="topo" aria-labelledby="titulo-inicio">\n'
        '<div class="topo-conteudo">\n'
        '<img class="logo-topo" src="/assets/limiar.png" width="96" height="24" alt="">\n'
        f'<div class="cartas">{cartas}</div>\n'
        f'<h1 id="titulo-inicio">{inline(m[1])}</h1>\n'
        + (f'<div class="abertura">\n{abertura}\n</div>\n' if abertura else "")
        + '</div>\n'
        '</section>'
    )

    itens_telas = "\n".join(
        '<figure class="tela">\n'
        f'<div class="moldura-tela"><img src="/assets/{arq}" width="540" height="960" loading="lazy" alt="{html.escape(alt)}"></div>\n'
        f'<figcaption>{html.escape(legenda)}</figcaption>\n'
        '</figure>'
        for arq, alt, legenda in TELAS
    )
    conheca = (
        '<section class="secao-inicio secao-telas" aria-labelledby="conheca-o-jogo">\n'
        '<h2 id="conheca-o-jogo">Conheça o jogo</h2>\n'
        f'<div class="telas">\n{itens_telas}\n</div>\n'
        '</section>'
    )

    itens_guardioes = "\n".join(
        '<li class="guardiao">\n'
        f'<div class="retrato"><img src="/assets/{arq}" width="64" height="64" loading="lazy" alt="{html.escape(alt)}"></div>\n'
        f'<span class="nome-guardiao">{html.escape(nome)}</span>\n'
        '</li>'
        for arq, nome, alt in GUARDIOES
    )
    guardioes = (
        '<section class="secao-inicio secao-guardioes" aria-labelledby="os-guardioes">\n'
        '<h2 id="os-guardioes">Os guardiões</h2>\n'
        f'<ul class="guardioes">\n{itens_guardioes}\n</ul>\n'
        '</section>'
    )

    blocos = "\n".join(f'<section class="bloco">\n{s.strip()}\n</section>' for s in secoes_ficha if s.strip())
    descricao = f'<div class="ficha-blocos">\n{blocos}\n</div>' if blocos else ""

    return pagina(
        "/",
        "Limiar: jogo de cartas online, só para maiores de 18",
        f"{topo}\n{conheca}\n{guardioes}\n{descricao}",
        "inicio",
    )


def excluir_conta():
    trecho = secao(ler("politica-de-privacidade.md"), "### Excluir a conta", "politica-de-privacidade.md")
    corpo, _ = markdown(trecho, desloca=2)
    contato = email()
    aviso = (
        '<p class="nota">Este é o trecho “Excluir a conta” da <a href="/privacidade/">Política de Privacidade</a>. '
        'As seções citadas com “seção” são dela; “Termos §” são os <a href="/termos/">Termos de Uso</a>.</p>\n'
        f'<p><a class="botao" href="mailto:{contato}?subject=Excluir%20conta%20do%20Limiar">Pedir por e-mail</a></p>')
    fim_h1 = corpo.index("</h1>") + len("</h1>")
    return pagina("/excluir-conta/", "Excluir a conta · Limiar", f"{corpo[:fim_h1]}\n{aviso}{corpo[fim_h1:]}")


def abertura_dos_termos():
    linhas = sem_comentarios(ler("termos.md")).split("\n")
    par = [l for l in linhas if "Contato:" in l and "Mast Studio" in l]
    if not par:
        raise Erro("termos.md: não achei a abertura com o nome do estúdio e o contato")
    return par[0]


def email():
    return re.search(r"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", abertura_dos_termos())[0].rstrip(".")


def contato():
    corpo = (f"<h1>Contato</h1>\n<p>{inline(abertura_dos_termos())}</p>\n"
             f'<p><a class="botao" href="mailto:{email()}">Escrever e-mail</a></p>\n'
             '<ul>\n<li><a href="/faq/">Perguntas frequentes</a></li>\n'
             '<li><a href="/excluir-conta/">Como excluir a conta</a></li>\n'
             '<li><a href="/privacidade/">Política de Privacidade</a></li>\n</ul>')
    return pagina("/contato/", "Contato · Limiar", corpo)


def convite(caminho, titulo, h1, introducao, exemplo_prefixo, exemplo_codigo, titulo_passos, passos, avisos):
    itens_passos = "\n".join(f"<li>{p}</li>" for p in passos)
    itens_avisos = "\n".join(f"<li>{a}</li>" for a in avisos)
    corpo = (
        f"<h1>{h1}</h1>\n"
        f"<p>{introducao}</p>\n"
        '<section class="painel-convite" aria-labelledby="onde-esta-o-codigo">\n'
        '<h2 id="onde-esta-o-codigo">Onde está o código</h2>\n'
        "<p>O código de 10 letras e números está no final do endereço desta página, logo depois do sinal <code>#</code>:</p>\n"
        f'<p class="exemplo-link"><code>{exemplo_prefixo}#<wbr><strong>{exemplo_codigo}</strong></code></p>\n'
        "<p class=\"nota\">Tudo o que vem depois do <code>#</code> fica só no seu navegador e nunca chega ao nosso servidor. "
        "Esta página não usa JavaScript, não lê o código e não pede nenhum dado seu.</p>\n"
        "</section>\n"
        f'<h2 id="como-usar">{titulo_passos}</h2>\n'
        f"<ol>\n{itens_passos}\n</ol>\n"
        '<h2 id="bom-saber">Bom saber</h2>\n'
        f"<ul>\n{itens_avisos}\n</ul>\n"
        '<p class="acoes-convite"><a class="botao" href="/">Conhecer o Limiar</a></p>\n'
        "<ul>\n"
        '<li><a href="/faq/">Perguntas frequentes</a></li>\n'
        '<li><a href="/privacidade/">Política de Privacidade</a></li>\n'
        '<li><a href="/termos/">Termos de Uso</a></li>\n'
        "</ul>"
    )
    return pagina(caminho, titulo, corpo, noindex=True)


def convite_amigo():
    return convite(
        "/amigo/",
        "Convite de amizade · Limiar",
        "Convite de amizade no Limiar",
        "Alguém compartilhou este link para adicionar você em <strong>Amigos</strong> no Limiar. "
        "Este convite vale quando o recurso Amigos estiver disponível no seu app.",
        f"{ENDERECO}/amigo",
        "K7Q2M9XR4T",
        "Como usar no app",
        [
            "Instale o <strong>Limiar</strong> no seu celular (só para maiores de 18 anos): "
            "procure <strong>Limiar</strong> no Google Play (Android) ou "
            "<strong>Limiar: Pare no Limite</strong> na App Store (iPhone e iPad).",
            "Abra o app e toque em <strong>Amigos</strong>. Se ainda não tiver escolhido um nick, "
            "o app leva você ao Perfil para definir o seu e aceitar as regras de conduta.",
            "Toque em <strong>Adicionar</strong>, digite ou cole o código que está depois do <code>#</code> "
            "no link que você recebeu e confirme o pedido.",
        ],
        [
            "Abrir um link nunca envia o pedido sozinho: o app sempre pede a sua confirmação antes.",
            "Se a pessoa trocar o código de amizade, o link antigo deixa de valer.",
            "O seu nick aparece no lobby, no Perfil e para os seus amigos; na mesa pública continua o nome gerado pelo jogo.",
        ],
    )


def convite_sala():
    return convite(
        "/sala/",
        "Convite para sala privada · Limiar",
        "Convite para sala privada no Limiar",
        "Alguém compartilhou este link para você entrar numa <strong>sala privada</strong> no Limiar. "
        "Este convite vale quando a sala privada estiver disponível no seu app.",
        f"{ENDERECO}/sala",
        "M4P8W2VN6R",
        "Como entrar no app",
        [
            "Instale o <strong>Limiar</strong> no seu celular (só para maiores de 18 anos): "
            "procure <strong>Limiar</strong> no Google Play (Android) ou "
            "<strong>Limiar: Pare no Limite</strong> na App Store (iPhone e iPad).",
            "Abra o app e toque em <strong>Amigos</strong>. Para entrar numa sala privada, "
            "é preciso escolher um nick no Perfil e aceitar as regras de conduta.",
            "Use a opção de entrar por código em <strong>Amigos</strong>, digite ou cole o código que está "
            "depois do <code>#</code> no link que você recebeu e confirme a entrada.",
        ],
        [
            "Abrir o link nunca coloca você na sala nem na mesa sozinho: o app mostra a sala e pede a sua confirmação antes.",
            "Na sala privada, todos os participantes veem o nick e o avatar uns dos outros, mesmo sem serem amigos.",
            "O link da sala tem prazo e deixa de valer se a sala encerrar ou se quem criou a sala trocar ou cancelar o link.",
            "Pessoas da mesma casa podem jogar juntas em aparelhos diferentes, mas duas contas no mesmo aparelho não entram na mesma sala.",
        ],
    )


def nao_encontrada():
    return pagina("", "Página não encontrada · Limiar",
                  '<h1>Página não encontrada</h1>\n<p><a href="/">Voltar ao início</a></p>')


def assetlinks():
    return json.dumps(
        [
            {
                "relation": ["delegate_permission/common.handle_all_urls"],
                "target": {
                    "namespace": "android_app",
                    "package_name": "tech.mastsoft.limiar",
                    "sha256_cert_fingerprints": ["{{ANDROID_APP_LINKS_SHA256}}"],
                },
            }
        ],
        indent=2,
    ) + "\n"


def apple_app_site_association():
    return json.dumps(
        {
            "applinks": {
                "details": [
                    {
                        "appIDs": ["{{APPLE_TEAM_ID}}.tech.mastsoft.limiar"],
                        "components": [
                            {"/": "/amigo"},
                            {"/": "/amigo/"},
                            {"/": "/sala"},
                            {"/": "/sala/"},
                        ],
                    }
                ]
            }
        },
        indent=2,
    ) + "\n"


def gerar():
    """{caminho relativo em public/: bytes}"""
    paginas = {
        "index.html": inicio(),
        "termos/index.html": documento("/termos/", "termos.md", "Termos de Uso · Limiar"),
        "privacidade/index.html": documento("/privacidade/", "politica-de-privacidade.md",
                                            "Política de Privacidade · Limiar"),
        "faq/index.html": documento("/faq/", "faq.md", "Perguntas frequentes · Limiar"),
        "excluir-conta/index.html": excluir_conta(),
        "contato/index.html": contato(),
        "amigo/index.html": convite_amigo(),
        "sala/index.html": convite_sala(),
        "404.html": nao_encontrada(),
        # Formato do Google: https://support.google.com/admob/answer/9363762
        "app-ads.txt": "google.com, {{ID_DO_EDITOR_ADMOB}}, DIRECT, f08c47fec0942fa0\n",
        # App Links (Android) e Universal Links (iOS): só vão ao ar se preenchidos (S1-T9b).
        ".well-known/assetlinks.json": assetlinks(),
        ".well-known/apple-app-site-association": apple_app_site_association(),
    }
    arquivos = {k: v.encode("utf-8") for k, v in paginas.items()}
    for destino, origem in COPIAS.items():
        caminho = RAIZ / origem
        if not caminho.is_file():
            raise Erro(f"arquivo de asset não encontrado: {origem}")
        arquivos[f"assets/{destino}"] = caminho.read_bytes()
    return arquivos


def no_disco(pasta):
    if not pasta.is_dir():
        return {}
    return {p.relative_to(pasta).as_posix(): p.read_bytes() for p in pasta.rglob("*") if p.is_file()}


def desatualizados(esperado, pasta):
    atual = no_disco(pasta)
    return sorted(k for k in esperado.keys() | atual.keys() if esperado.get(k) != atual.get(k))


def main(argv):
    try:
        esperado = gerar()
    except Erro as e:
        print(f"ERRO: {e}", file=sys.stderr)
        return 1
    if argv == ["--check"]:
        velhos = desatualizados(esperado, PUBLIC)
        if velhos:
            print("ERRO: site/public/ desatualizado (rode `python3 site/build.py`):", *velhos,
                  sep="\n  ", file=sys.stderr)
            return 1
        falhas = verificar.verificar(PUBLIC, publicacao=False)
        if falhas:
            print("ERRO:", *falhas, sep="\n  ", file=sys.stderr)
            return 1
        print(f"OK: {len(esperado)} arquivos em dia com docs/release/, sem link quebrado.")
        return 0
    if argv:
        print(__doc__, file=sys.stderr)
        return 2
    for k in set(no_disco(PUBLIC)) - set(esperado):
        (PUBLIC / k).unlink()
    for k, v in esperado.items():
        (PUBLIC / k).parent.mkdir(parents=True, exist_ok=True)
        (PUBLIC / k).write_bytes(v)
    print(f"{len(esperado)} arquivos gravados em {PUBLIC.relative_to(RAIZ)}/")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
