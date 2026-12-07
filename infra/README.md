# infra — staging na VPS (M2-T13, proxy compartilhado D-033)

A borda é um **proxy compartilhado da VPS** (`proxy/`): um Caddy só, que publica 80/443 e serve todos os projetos
da máquina. O Limiar sobe só a `api` (`Limiar.Server`). O `postgres` entra no M4 (docs/03 §7).

```
Internet ──► proxy (Caddy, /srv/proxy, 80/443)
               ├─ rede edge-limiar ──► limiar-api:8080   (este compose, /srv/limiar/infra)
               └─ rede edge-<outro> ──► <outro projeto>   (cada projeto na sua rede)
```

Cada projeto fica numa rede própria com o proxy: a api do Limiar não enxerga os containers dos outros projetos, nem
eles a enxergam. Por isso `/admin/*` (drain) continua alcançável só por dentro, e a api aceita `X-Forwarded-For` só
do IP fixo do proxy na `edge-limiar` (`10.89.10.2`, SEC-T12-06).

| Arquivo | Para quê |
|---|---|
| `proxy/docker-compose.yml` | O Caddy compartilhado, as redes `edge-<projeto>` (sub-rede e IP do proxy fixos) e o volume dos certificados |
| `proxy/Caddyfile` | Opções globais (e-mail ACME, admin só no localhost do container, h1/h2) e `import` dos sites |
| `proxy/.env.example` | `ACME_EMAIL` |
| `docker-compose.yml` | A api do Limiar: limites de memória (03 §7), healthcheck, rotação de logs, redes `internal` e `edge-limiar` |
| `limiar.caddy` | O site do Limiar: TLS, hub **só WebSocket**, `/admin/*` fechado na borda. É modelo: `__LIMIAR_DOMAIN__` |
| `install-site.sh` | Gera o site com o `LIMIAR_DOMAIN`, instala em `/srv/proxy/sites/`, valida e recarrega o Caddy |
| `.env.example` | Variáveis do Limiar (`LIMIAR_DOMAIN`, `JWT_KEY`, `PLAYER_DIRECTORY_SECRET`). O `.env` nunca vai para o git |
| `smoke.sh` | Verifica TLS, redirecionamento, bloqueio de long polling/SSE, negotiate e Upgrade WebSocket |

## Primeiro deploy (VPS Ubuntu 24.04/Debian 12, x86)

1. **DNS:** registro `A` (e `AAAA`, se houver IPv6) de `staging.<dominio>` para o IP da VPS.
2. **Firewall:** liberar só 22, 80 e 443/TCP (por exemplo `ufw allow OpenSSH && ufw allow 80,443/tcp && ufw enable`).
   Se o painel do provedor tiver firewall próprio (a Hostinger tem), libere as mesmas portas lá.
3. **Docker:** `curl -fsSL https://get.docker.com | sh` (traz o plugin `docker compose`).
4. **Swap** (o `--build` compila o .NET na VPS e tem pico de memória):
   ```bash
   fallocate -l 2G /swapfile && chmod 600 /swapfile && mkswap /swapfile && swapon /swapfile
   echo '/swapfile none swap sw 0 0' >> /etc/fstab
   ```
5. **Código:** `git clone https://github.com/Samuelz47/Limiar.git /srv/limiar`
6. **Proxy compartilhado** (uma vez por VPS):
   ```bash
   cp -r /srv/limiar/infra/proxy /srv/proxy && cd /srv/proxy
   cp .env.example .env && chmod 600 .env    # edite ACME_EMAIL
   docker compose up -d                       # cria a rede edge-limiar
   ```
7. **Limiar:**
   ```bash
   cd /srv/limiar/infra
   cp .env.example .env
   sed -i "s|^JWT_KEY=.*|JWT_KEY=$(openssl rand -base64 48)|" .env
   sed -i "s|^PLAYER_DIRECTORY_SECRET=.*|PLAYER_DIRECTORY_SECRET=$(openssl rand -base64 32)|" .env   # depois edite LIMIAR_DOMAIN
   chmod 600 .env
   docker compose up -d --build
   ./install-site.sh      # o Caddy emite o certificado no primeiro acesso, o que leva alguns segundos
   ```
8. **Verificar:** `./smoke.sh`. Com um token válido, `ACCESS_TOKEN=<jwt> ./smoke.sh` exige `101 Switching Protocols`
   em `wss://staging.<dominio>/hubs/table`.

Memória: o padrão do `.env` é o perfil de 2 GB do `03` §7 (api com 900 MB, heap de 768 MB), **mesmo numa VPS
maior**. Não aumente: a meta de capacidade e o teste de carga (M4-T14) medem esse teto, e ele protege os outros
projetos da máquina. Perfil de 1 GB: `API_HEAP_LIMIT=0x1C200000` e `API_MEM_LIMIT=600m`.

## Outro projeto na mesma VPS

1. No `/srv/proxy/docker-compose.yml`, acrescente a rede `edge-<projeto>` (em `networks:` e no serviço `caddy`, com
   sub-rede e IP fixos que não colidam: por exemplo `10.89.11.0/24` e `10.89.11.2`) e rode `docker compose up -d`.
   **Isso recria o Caddy**: as conexões WebSocket abertas do Limiar caem por alguns segundos (os clientes reconectam
   e fazem `Resync`). Faça fora do horário de jogo.
2. O compose do projeto entra na rede como `external: true`, com um alias único (como o `limiar-api`), e não publica porta.
3. O site do projeto vai num arquivo em `/srv/proxy/sites/<projeto>.caddy`; depois
   `docker compose -f /srv/proxy/docker-compose.yml exec caddy caddy reload --config /etc/caddy/Caddyfile`.
4. Cada projeto tem o próprio `.env`, os próprios segredos e o próprio banco. Nada de `log` global no proxy (o JWT
   do Limiar vai na query do WebSocket).

Se os arquivos de `infra/proxy/` mudarem no repositório, copie de novo **só** `docker-compose.yml` e `Caddyfile`
para `/srv/proxy` (o `.env` e o `sites/` são da VPS) e rode `docker compose up -d` lá.

## Atualizar

```bash
cd /srv/limiar/infra && git pull --ff-only && docker compose up -d --build api
./install-site.sh    # só se o limiar.caddy mudou; recarrega o Caddy sem derrubar conexões
```
Enquanto o drain (M2-T9) não existe, trocar a api derruba as mesas em curso. A partir do M2-T9: `POST /admin/drain`
pela rede interna (`docker compose exec api wget -qO- --post-data= http://127.0.0.1:8080/admin/drain`), esperar as
mesas fecharem (máx. 5 min) e só então trocar o container (03 §7).

## Decisões de borda
- **Só WebSocket:** a borda deixa passar só `POST /hubs/*/negotiate` e requisições com `Upgrade: websocket`. Long polling
  e Server-Sent Events recebem `403` com `X-Limiar-Edge: transport-blocked`. A api também precisa restringir o transporte
  (`HttpTransportType.WebSockets` no `MapHub`, M2-T5).
- **Sem access log no Caddy:** o JWT vai na query string do WebSocket (`?access_token=`, 03 §3.1).
- **Reload do Caddy** (`install-site.sh`, ou um site de outro projeto) mantém as conexões WebSocket abertas por até
  5 min (`stream_close_delay`). Recriar o container do Caddy (mudar a lista de redes) derruba as conexões.
- **IP real do cliente:** a api aceita `X-Forwarded-For`/`X-Forwarded-Proto` só do IP fixo do proxy
  (`ForwardedHeaders__KnownProxies__0`, `ProxyTrust` no `Program`). O `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, que
  confiava em qualquer remetente, saiu (SEC-T12-06).
- `caddy_data` (volume do proxy) guarda os certificados de todos os domínios: não apague (há limite de emissões no
  Let's Encrypt).
