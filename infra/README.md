# infra — staging na VPS (M2-T13)

Stack do M2: `caddy` (TLS automático, borda) → `api` (`Limiar.Server`). O `postgres` entra no M4 (docs/03 §7).
Só o Caddy publica portas (80/443). A api fica na rede interna do compose.

| Arquivo | Para quê |
|---|---|
| `docker-compose.yml` | Serviços, limites de memória (03 §7), healthcheck, rotação de logs |
| `Caddyfile` | TLS (Let's Encrypt), hub **só WebSocket**, `/admin/*` fechado na borda |
| `.env.example` | Variáveis obrigatórias (`LIMIAR_DOMAIN`, `ACME_EMAIL`, `JWT_KEY`, `PLAYER_DIRECTORY_SECRET`). O `.env` nunca vai para o git |
| `smoke.sh` | Verifica TLS, redirecionamento, bloqueio de long polling/SSE, negotiate e Upgrade WebSocket |

## Primeiro deploy (VPS Ubuntu/Debian, 1–2 GB)

1. **DNS:** registro `A` (e `AAAA`, se houver IPv6) de `staging.<dominio>` para o IP da VPS.
2. **Firewall:** liberar só 22, 80 e 443/TCP (por exemplo `ufw allow OpenSSH && ufw allow 80,443/tcp && ufw enable`).
3. **Docker:** `curl -fsSL https://get.docker.com | sh` (traz o plugin `docker compose`).
4. **Código e segredos:**
   ```bash
   git clone https://github.com/Samuelz47/Limiar.git && cd Limiar/infra
   cp .env.example .env
   sed -i "s|^JWT_KEY=.*|JWT_KEY=$(openssl rand -base64 48)|" .env
   sed -i "s|^PLAYER_DIRECTORY_SECRET=.*|PLAYER_DIRECTORY_SECRET=$(openssl rand -base64 32)|" .env   # depois edite LIMIAR_DOMAIN e ACME_EMAIL
   chmod 600 .env
   ```
5. **Subir:** `docker compose up -d --build`. O Caddy emite o certificado no primeiro acesso, o que leva alguns segundos.
6. **Verificar:** `./smoke.sh`. Com o hub do M2-T5 no ar e um token válido, `ACCESS_TOKEN=<jwt> ./smoke.sh` exige `101 Switching Protocols` em `wss://staging.<dominio>/hubs/table`.

Na VPS de 1 GB, acrescente ao `.env`: `API_HEAP_LIMIT=0x1C200000` e `API_MEM_LIMIT=600m` (03 §7).

## Atualizar

```bash
git pull --ff-only && docker compose up -d --build api
```
Enquanto o drain (M2-T9) não existe, trocar a api derruba as mesas em curso. A partir do M2-T9: `POST /admin/drain`
pela rede interna (`docker compose exec api wget -qO- --post-data= http://127.0.0.1:8080/admin/drain`), esperar as
mesas fecharem (máx. 5 min) e só então trocar o container (03 §7).

## Decisões de borda
- **Só WebSocket:** a borda deixa passar só `POST /hubs/*/negotiate` e requisições com `Upgrade: websocket`. Long polling
  e Server-Sent Events recebem `403` com `X-Limiar-Edge: transport-blocked`. A api também precisa restringir o transporte
  (`HttpTransportType.WebSockets` no `MapHub`, M2-T5).
- **Sem access log no Caddy:** o JWT vai na query string do WebSocket (`?access_token=`, 03 §3.1).
- **Reload do Caddy** mantém as conexões WebSocket abertas por até 5 min (`stream_close_delay`).
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` faz a api usar o IP real do cliente (`X-Forwarded-For`), o que é seguro
  porque a api só é alcançável pelo Caddy.
- `caddy_data` guarda os certificados: não apague o volume (há limite de emissões no Let's Encrypt).
