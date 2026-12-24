# Site do Limiar (`limiar.mastsoft.tech`)

Páginas estáticas em HTML e CSS (M4-T31): sem JavaScript, cookie, análise de acesso nem recurso de outro site. Precisa só de `python3` (biblioteca padrão).

```bash
python3 site/build.py                          # regrava site/public/ a partir de docs/release/
python3 site/build.py --check                  # acusa página desatualizada ou link quebrado
python3 -m unittest discover -s site/tests     # testes do gerador e do verificador
```

**Mudou um documento em `docs/release/`?** Rode `build.py` e faça o commit de `site/public/` junto. Nunca edite `site/public/` à mão.

| Página | De onde sai |
|---|---|
| `/` | `ficha-da-loja.md`, "Descrição longa" |
| `/termos/` | `termos.md` |
| `/privacidade/` | `politica-de-privacidade.md` |
| `/faq/` | `faq.md` |
| `/excluir-conta/` | `politica-de-privacidade.md`, "Excluir a conta" (§11) |
| `/contato/` | `termos.md`, abertura (nome e e-mail) |
| `/app-ads.txt` | `build.py` |

Imagens e fontes são cópias das que o app já usa (`mobile/assets/`, licenças em `mobile/assets/LICENSES.md`).

## Marcadores (preencher só na VPS)

A lista, com o formato de cada um, está **num lugar só**: [`marcadores.json`](marcadores.json). O repositório é público: os valores **nunca** entram em arquivo dele, commit, PR ou mensagem.

## Publicar (M4-T41)

1. Na VPS, fora da pasta do repositório, criar `~/limiar-site.env` (`chmod 600`) com uma linha `CHAVE=valor` por marcador.
2. `python3 site/preencher.py --valores ~/limiar-site.env --saida /srv/limiar-site/<versão>`
   Só cria a pasta se ela passar no verificador: nada de marcador ou `[PO]` sobrando, `app-ads.txt` no formato do Google, sem link quebrado. A pasta da versão anterior fica intacta, para voltar.
3. Servir essa pasta. Para conferir uma pasta já pronta: `python3 site/verificar.py <pasta>`.

**Nunca servir `site/public/` direto:** ele ainda tem os marcadores.

O que o servidor precisa fazer:
- `/termos` (sem barra) abrir `termos/index.html`, de preferência sem redirecionar (`try_files {path} {path}/index.html`); idem para as outras.
- `404.html` para endereço desconhecido.
- `app-ads.txt` como `text/plain` na raiz.
- Cabeçalhos de segurança: `Strict-Transport-Security`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` e `Content-Security-Policy: default-src 'none'; style-src 'self'; img-src 'self'; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'`.

Antes de publicar, ler também o que `docs/release/README.md` pede (bucket da cópia externa, P-98; P-569).
