# P-10 — Deploy do staging e rodada de 1 h com clientes headless (gate M2)

**Data:** 2026-12-07 · **Commit implantado:** `main` em `a628506` (#52) · **URL:** `https://staging.limiar.mastsoft.tech`

## 1. Deploy (`infra/README.md`, "Primeiro deploy")

| Passo | Resultado |
|---|---|
| VPS | Hostinger KVM 2, Ubuntu 24.04.5, 2 vCPU, 8 GB, IPv4 + IPv6. Firewall do painel: nenhum |
| DNS | `A` e `AAAA` de `staging.limiar.mastsoft.tech` apontando para a VPS |
| Firewall | `ufw` ativo: só 22, 80 e 443/TCP (v4 e v6) |
| Docker | 29.10.1, Compose v5.8.1 |
| Swap | 2 GB em `/swapfile`, no `fstab` |
| Proxy compartilhado (D-033) | `/srv/proxy`, rede `edge-limiar` (`10.89.10.0/24`, Caddy em `.2`), 80/443 conferidos livres antes com `ss -tlnp` |
| Limiar | `/srv/limiar/infra`, `.env` com segredos gerados na VPS (`openssl rand`, `chmod 600`), perfil padrão de 2 GB (api 900 MB). A api não publica porta |
| Certificado | Let's Encrypt (HTTP-01), emitido no primeiro acesso |

## 2. `smoke.sh`

Rodado na VPS e de fora (rede doméstica), mesmo resultado:

```
Smoke de https://staging.limiar.mastsoft.tech
  ok    TLS válido + GET /health                            200 (borda: -)
  ok    HTTP redireciona para HTTPS                          308 (borda: -)
  ok    long polling GET bloqueado na borda                  403 (borda: transport-blocked)
  ok    long polling POST bloqueado na borda                 403 (borda: transport-blocked)
  ok    Server-Sent Events bloqueado na borda                403 (borda: transport-blocked)
  ok    negotiate chega na api                               401 (borda: -)
  ok    rotas /admin fechadas na borda                       404 (borda: admin-blocked)
  ok    Upgrade WebSocket chega na api                       401 (borda: -)
Tudo ok.
```

A primeira execução, segundos antes de o certificado sair, deu 5 falhas com status `000`. Nela, os checks
"negotiate chega na api" e "Upgrade WebSocket chega na api" deram **`ok` com `000`** (borda inalcançável): ver P-17
no `STATUS.md`.

## 3. Rodada headless (`Limiar.HeadlessClient`, M2-T10)

De fora da VPS, por `wss://staging.limiar.mastsoft.tech/hubs/table`, com tokens assinados com o `Jwt__Key` do staging
(lido da VPS direto para a variável de ambiente, sem passar por arquivo):

```
--clients 50 --hands 4000 --timeout-sec 5400 --think-ms 300-1500 --verify-every 10 --chaos-every-sec 60 --seed 42
```

| Métrica | Valor |
|---|---|
| Duração | **5.400 s (90 min)** |
| Mãos terminadas / mesas | 2.124 / 35 |
| Decisões / eventos recebidos | 7.709 / 78.800 |
| **Erros de comando** | **0** |
| **Dessincronizações** (544 comparações com `Resync`, 0 puladas) | **0** |
| **`BOT_FALLBACK`** | **0** |
| **Quedas de conexão não provocadas** | **0** |
| Quedas provocadas (caos, 1/min) → reconexões | 56 → 56 |
| Recompras / voltas à mesa | 237 / 33 |
| Rejeições por código | nenhuma |

**Saída 1 do cliente = só a meta de mãos** (`meta não atingida: 2124/4000`), que foi superdimensionada de propósito
para a rodada durar o tempo inteiro. O único item em `problems` é esse.

**Por que o ritmo caiu** (50 → 17 clientes sentados a partir de ~25 min): 33 clientes quebraram. A carteira de dev é
finita e sem faucet no M2. Com a mesa completada pelos bots do servidor, eles saem do assento, tentam voltar
(`rejoins` = 33) e recebem `INSUFFICIENT_BALANCE` no `JoinMatchmaking`, o que é o comportamento esperado.
Os 17 restantes jogaram até o fim.

Calibração antes da rodada: 3 min, mesmos parâmetros (`verify-every 20`), 166 mãos, 0 erros
(`headless-calibracao-3min.json`).

## 4. Saúde da VPS durante a rodada (`vps-stats.log`, amostra a cada 5 min)

| | Início | Fim |
|---|---|---|
| `limiar-api` memória (limite 900 MB) | 54 MiB | 60 MiB (estável desde ~25 min) |
| `limiar-api` CPU | 0,2–3 % | |
| `proxy-caddy` memória (limite 128 MB) | 17 MiB | 20 MiB |
| VPS: RAM usada / swap | ~640 MB / 0 | |

API: 0 restarts, `healthy` o tempo todo. Logs: só os 4 `warn` de partida (Data Protection efêmero, porta por `URLS`);
nenhum `fail`/`crit`.

## 5. Arquivos

- `headless-1h.json`: relatório da rodada de 90 min
- `headless-calibracao-3min.json`: calibração
- `vps-stats.log`: `docker stats` e `free -m` a cada 5 min
