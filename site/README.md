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
| `/` | `ficha-da-loja.md`, "Descrição longa" + cena da floresta, telas do app (`art/loja/site/`) e avatares (`mobile/assets/clareira/`) |
| `/termos/` | `termos.md` |
| `/privacidade/` | `politica-de-privacidade.md` |
| `/faq/` | `faq.md` |
| `/excluir-conta/` | `politica-de-privacidade.md`, "Excluir a conta" (§11) |
| `/contato/` | `termos.md`, abertura (nome e e-mail) |
| `/amigo/` | `build.py` (página de destino para link de amizade, `noindex`) |
| `/sala/` | `build.py` (página de destino para link de sala privada, `noindex`) |
| `/app-ads.txt` | `build.py` |

Imagens e fontes são cópias das que o app já usa (`mobile/assets/`, licenças em `mobile/assets/LICENSES.md`) e das capturas em `art/loja/site/`.

## Marcadores (preencher só na VPS)

A lista, com o formato de cada um, está **num lugar só**: [`marcadores.json`](marcadores.json). O repositório é público: os valores **nunca** entram em arquivo dele, commit, PR ou mensagem.

## Publicar

O roteiro da VPS, passo a passo, está em [`infra/README.md`](../infra/README.md), "Site público": `infra/site/publicar.sh` põe uma
versão no ar ou volta à anterior, e `infra/smoke-site.sh` confere. Por baixo:

1. Os valores ficam na VPS, fora da pasta do repositório, em `~/limiar-site.env` (`chmod 600`), uma linha `CHAVE=valor` por marcador.
2. `site/preencher.py` só cria a pasta da versão se ela passar no verificador: nada de marcador ou `[PO]` sobrando, `app-ads.txt` no
   formato do Google, sem link quebrado. Para conferir uma pasta já pronta: `python3 site/verificar.py <pasta>`.

**Nunca servir `site/public/` direto:** ele ainda tem os marcadores.

O que o servidor faz (`infra/site/Caddyfile` e `infra/traefik/limiar-site.yaml`; o `smoke-site.sh` confere):
- `/termos` (sem barra) abre `termos/index.html` sem redirecionar; idem para as outras.
- `404.html`, com status 404, para endereço desconhecido.
- `app-ads.txt` como `text/plain` na raiz.
- Cabeçalhos de segurança: `Strict-Transport-Security`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` e `Content-Security-Policy: default-src 'none'; style-src 'self'; img-src 'self'; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'`. Página que passe a precisar de outro recurso muda a rota e o smoke junto.

Antes de publicar, ler também o que `docs/release/README.md` pede (bucket da cópia externa, P-98; P-569).
