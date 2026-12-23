# Teste de carga e caos — M4-T14 (refeito na P-363)

> **Dono:** QA & Simulador. **Spec:** `docs/04-security-and-qa.md` B4 (carga) e B2 LED-05; `docs/03-architecture-and-protocol.md` §3.1 e §3.3 (limites do D-136) e §7 (limites do compose).
> **Ferramenta:** `backend/tests/Limiar.LoadTest` (console, fora do `dotnet test`) + `loadtest.sh`.
> **Situação:** rodadas no container do agente refeitas em 2026-12-23 com os limites novos do #176. A **medida cheia na VPS de staging fica com o PO (P-128)**; sem ela o DoD da M4-T14 não está verde. Nada aqui é afirmação sobre a VPS.

## 1. Resultado

| Critério (`04` B4 / DoD da M4-T14) | Exigido | Container, 2026-12-18 (antes do D-136) | Container, 2026-12-23 (com o D-136, §4) | VPS de staging |
|---|---|---|---|---|
| Conexões simultâneas | 1.000 | 1.000 | **1.000** | P-128 |
| Mesas | 250 | 167 (P-129) | **167** (P-129) | P-128 |
| Duração | 30 min | 38 min | **38 min** (≈ 2,5 min de rampa) | P-128 |
| p95 comando→evento | < 150 ms | 2,01 ms (p99 3,50; n = 239.131) | **1,93 ms** (p99 3,58; n = 242.065) | P-128 |
| RSS da api | < 800 MB, ≤ 5% nos últimos 15 min | máx. 265 MB; +0,61% | **máx. 267 MB; +0,92%** | P-128 |
| Erros 5xx | 0 | 0 em 11.407 GETs | **0** em 11.401 GETs | P-128 |
| Recusas a quem joga (`RATE_LIMITED`, `429`, fechamento por excesso) | 0 no regime | não medido | **0 / 0 / 0** | P-128 |
| INV-02 via banco no fim | ok | ok | **ok** em todas as rodadas | P-128 |
| Caos: `docker kill api` → LED-05 | verde | verde | **verde** nas duas rodadas (§5) | P-128 |

## 2. Como rodar (roteiro do PO na VPS)

Roda num **projeto compose isolado** (`-p limiar-load`): api + postgres com os **mesmos limites** do `infra/docker-compose.yml` (api 900 MB, heap 768 MB, `gcServer=0`, `GCConserveMemory=5`; postgres 512 MB, `max_connections=30`, pool 20), banco e rede próprios. Não toca no staging, no volume dele nem no proxy. O override `compose.loadtest.yml` muda só quatro coisas, todas para a medição:

- a api publica `127.0.0.1:18080` (o gerador roda no mesmo host, sem TLS nem proxy: mede o servidor, não a internet);
- `Matchmaking:ExcludeSameNetwork=false`: as 1.000 conexões saem do mesmo IP, e a exclusão por rede /24 (`02` §7, `03` §4) não as deixaria sentar juntas;
- `Hub:ConnectsPerMinutePerIp=100000` (produção: 600): pelo mesmo motivo. Na volta em massa, o limite por IP barraria o gerador, o que não acontece com jogadores em redes diferentes. `LOAD_CONNECTS_PER_IP=600` põe o valor de produção (passos 3 e 4);
- a rede `edge` vira local do projeto.

**Todos os outros limites do D-136 ficam com os valores de produção** (comandos por conexão e por usuário, `Rebuy`, conexões por usuário, idempotência, fila da mesa, mensagens fora do hub).

```bash
# na VPS, na raiz do repositório, com a main que vai ser medida
docker build -t limiar-api:load -f backend/Dockerfile backend                       # tag própria: não troca a do staging
docker build -t limiar-migrate:load -f infra/postgres/migrate/Dockerfile \
  --build-context infra=infra/postgres backend
cd backend/tests/Limiar.LoadTest
export LOAD_WORK=$HOME/limiar-load           # .env com segredos gerados (só na 1ª vez), users.txt, relatórios
./loadtest.sh up                             # postgres → migrate → api; espera o /health
./loadtest.sh seed 1000                      # 1.000 usuários com 100.000 fichas (admin_adjust)

# 1) a medida de B4: ≈ 2,5–5 min de rampa + ≥ 30 min de regime
./loadtest.sh load --clients 1000 --duration-min 38
cp $LOAD_WORK/load-report.json $LOAD_WORK/1-carga.json

# 2) LED-05: docker kill aos 10 min, mais 3 min de carga depois do boot
./loadtest.sh chaos --clients 1000
cp $LOAD_WORK/chaos-report.json $LOAD_WORK/2-caos.json; cp $LOAD_WORK/chaos-summary.json $LOAD_WORK/2-caos-led05.json

# 3) opcional: a volta em massa depois do kill, todos no mesmo IP, com o limite de produção
LOAD_CONNECTS_PER_IP=600 ./loadtest.sh chaos --clients 1000 --expect-429
cp $LOAD_WORK/chaos-report.json $LOAD_WORK/3-caos-ip.json

# 4) opcional: corte de rede aos 5 min com a api no ar (sem as duas opções de IP, é o controle)
LOAD_CONNECTS_PER_IP=600 ./loadtest.sh load --clients 1000 --duration-min 9 --drop-all-at-min 5 --expect-429
cp $LOAD_WORK/load-report.json $LOAD_WORK/4-corte.json

# 5) opcional: abuso (20 contas no limite de comandos e 10 acima dele, do min 6 ao 11)
./loadtest.sh seed 1030
./loadtest.sh load --clients 1000 --duration-min 14 --abusers 20 --flooders 10 --abuse-from-min 6 --abuse-to-min 11
cp $LOAD_WORK/load-report.json $LOAD_WORK/5-abuso.json

./loadtest.sh down                           # apaga o projeto e o volume
```

Cada `load`/`chaos` sai com `0` quando os critérios passam **e** a conservação no banco fecha depois da carga. O relatório é sobrescrito a cada execução (por isso os `cp`); as conferências do banco ficam em `$LOAD_WORK/conservation-*.txt`. Anexar os JSON ao PR que fechar a P-128, com o `nproc` e a memória livre da VPS.

**Conferido (2026-12-23, container do agente):** os passos 1–5 e o `down` rodaram em sequência, no mesmo banco, com 100 clientes e tempos curtos; todos saíram com 0, com o LED-05 verde. Os dois `docker build` do bloco rodaram com o CA do proxy do container (§4), então não foram conferidos na forma exata.

**Requisitos:** docker compose, .NET 10 SDK, `openssl`, `curl`; ≈ 2 GB de RAM livres além do staging (api até 900 MB + postgres 512 MB + o gerador, ≈ 0,5 GB). O gerador de 1.000 clientes roda no mesmo host e disputa CPU com a api numa VPS de 2 vCPU. A porta `18080` precisa estar livre em `127.0.0.1`. O `$LOAD_WORK/.env` guarda as tags das imagens e a porta da 1ª execução: para trocá-las, apagar o `.env` depois do `down`.

**O que o `Limiar.LoadTest` faz:** reaproveita o cliente headless da M2-T10 (`HeadlessRunner`/`HeadlessPlayer`, BotPolicy da produção, só a projeção recebida) com usuários reais do banco (JWT assinado com o `Jwt__Key` do projeto, `sub` = uuid do `users.txt`) e um atraso de "pensar" de 800–2.500 ms por ação, como uma pessoa. Mede:

- **comando→evento**: do envio de cada ação (`PlaceBet`, `HitOrStay`, `ChooseReveal`) até o evento público que a aplica no próprio assento (`BetPlaced`/`PlayerHit`/`PlayerStayed`/`PlayerReady`); também comando→ack;
- **RSS**: `VmRSS` do processo da api (`docker exec <api> cat /proc/1/status`) a cada 5 s; estabilidade = maior leitura dos últimos 15 min sobre a média do 1º minuto dessa janela;
- **5xx**: sonda de 5 GETs/s em `/health`, `/api/rooms`, `/api/wallet` e `/api/me` com o JWT de um usuário sorteado (só leitura e sem rate limit por usuário: a loja e as recompensas ficam de fora, P-116/P-117);
- **headless**: erros de comando, `BOT_FALLBACK`, dessincronias e quedas não provocadas reprovam;
- **recusas** (P-363): acks `RATE_LIMITED` de qualquer método, `429` na abertura do WebSocket e fechamentos por excesso (log 4102 da api) reprovam no regime normal (`--expect-429` libera o `429` nos cenários de um IP só).

A **conservação no banco** (`sql/conservation.sql`) confere `Σ carteiras + Σ escrow + Σ bancas = Σ chip_ledger` de entrada e saída do sistema (`signup_grant`, `admin_adjust`, `daily_login`, `ad_reward` e `shop_purchase`, como pede a P-103), toda carteira = Σ do seu `chip_ledger`, toda banca = Σ do seu `house_ledger`, nenhuma carteira negativa. **Só vale em repouso**: durante uma mão, as fichas no pote de quem saiu no meio dela ficam só na memória da mesa até o fim da mão (o escrow é gravado por mão). Numa leitura no meio da carga, a diferença é transitória (ex.: 70 fichas com 45 escrows abertos), e some quando as mesas fecham. O script espera o escrow esvaziar antes da conferência final.

## 3. Rodadas no container do agente antes do D-136 (2026-12-18)

**Ambiente:** container Linux, 4 vCPU, 16 GB, cgroup v1, Docker 29.9; gerador e api no mesmo host (loopback). Servidor = `main` em `d4846f2` nas rodadas 1 e 2 e no 1º caos, e `main` em `b14a347` (depois do merge de #105–#107) na repetição do caos (§7.0); a branch só muda `backend/tests/**` e docs, publicado no host e empacotado no estágio `runtime` do `backend/Dockerfile` (o build dentro do Docker não confia no CA do proxy do container; na VPS o `docker compose build` normal serve). Migração: o script idempotente com o `;` que falta (P-127) corrigido à mão **só na imagem local**.

### 3.1 Rodada 1 — 1.000 clientes, 30 min (harness antigo)

| | |
|---|---|
| Rampa | sequencial: 146 s até as 1.000 conectarem e entrarem na fila (`Start` + `JoinMatchmaking`, 20 ms entre clientes); 1.000 sentadas no min 5 |
| Mesas / mãos | 167 / 9.998 (o banco tem 10.077, contando as que fecharam no fim) |
| Decisões / eventos recebidos | 187.598 / 2.845.418 |
| comando→evento | p50 1,06 · **p95 1,90** · p99 3,29 · máx 122 ms (n = 187.460) |
| comando→ack | p50 1,04 · p95 1,88 · p99 3,27 · máx 185 ms |
| RSS (`VmRSS`) | 252 MB no min 5 → 254 MB no min 15 → **265 MB máx.**; crescimento 4,36% na 2ª metade (a amostragem começa depois da rampa, e 27,5 min de amostras não cobrem 2 × 15 min: por isso a rodada 2 tem 38 min) |
| Memória do container (`docker stats`) | ≈ 180 MiB / 900 MiB |
| HTTP | 9.003 GETs, **0 5xx**, 0 falhas de conexão |
| Recompras | 7.520; 0 `BOT_FALLBACK`, 0 dessincronias, 0 `Resync`, 0 quedas |
| Conservação depois (em repouso) | system = external = 100.000.000; 0 divergências por conta |
| Veredito do harness | reprovado por 7 `STALE_TURN` do encerramento (§7.1), corrigido para a rodada 2 |

### 3.2 Rodada 2 — 1.000 clientes, 38 min (harness corrigido)

| | |
|---|---|
| Veredito do `Limiar.LoadTest` | **`ok: true`**, `failures: []` (saída 0); conservação depois da carga `ok=true` |
| Rampa | 146,9 s até as 1.000 conectarem e entrarem na fila |
| Mesas / mãos | 167 / 12.669 nesta rodada (26.967 no banco, somando as anteriores) |
| Decisões / eventos recebidos | 239.288 / 3.625.342 (≈ 105 ações/s e ≈ 1.590 eventos/s entregues) |
| comando→evento | p50 1,17 · **p95 2,01** · p99 3,50 · máx 139 ms (n = 239.131); p95 por minuto entre 1,7 e 2,9 ms |
| comando→ack | p50 1,15 · p95 1,97 · p99 3,46 · máx 210 ms |
| RSS (`VmRSS`) | 251 MB no min 2 → 257 MB no min 13 → 263 MB no min 23 → **265 MB máx.**; janela dos últimos 15 min completa (900 s): 263,4 → 265,0 MB = **+0,61%** |
| HTTP | 11.407 GETs (`/health`, `/api/rooms`, `/api/wallet`, `/api/me`), **0 5xx**, 0 4xx, 0 falhas de conexão |
| Headless | 0 erros, 0 `BOT_FALLBACK`, 0 dessincronias, 0 `Resync`, 0 quedas, 9.554 recompras. No encerramento (todos saindo), 8 `STALE_TURN` e 6 `NOT_SEATED` ficaram em `rejectedByCode` sem contar como erro (§7.1) |
| Conservação depois (em repouso) | Σ carteiras + escrow + bancas = Σ entradas = 100.000.000; 0 carteiras ≠ Σ ledger; 0 bancas ≠ Σ `house_ledger`; 0 negativas |

Depois desta rodada, a suíte inteira (`dotnet test -c Release`, 1.092 testes) rodou com uma carga de 500 clientes ao lado, que foi interrompida com `kill` no meio: com humanos sumindo e bots completando as mesas, o banco levou 50 s para esvaziar o escrow e fechou exato de novo, agora com a banca no meio (bancas +570, carteiras −570; Σ = 100.000.000).

## 4. Rodadas com os limites do D-136 (2026-12-23)

**Ambiente:** o mesmo tamanho do anterior (container Linux, 4 vCPU, 16 GB, cgroup v1, Docker 29.10), gerador e api no mesmo host. Servidor = `main` em `e8d14fe` (a branch só muda `backend/tests/Limiar.LoadTest/` e docs). Imagens construídas pelos `Dockerfile` do repositório, com duas linhas a mais (só no container do agente) para o build confiar no CA do proxy. Cada cenário rodou num banco novo. Os `bots.json` mudaram desde a rodada anterior (M4-T22), então recompras e mãos não se comparam uma a uma.

**Limites:** todos os de produção, menos o de conexões por IP (`100000` em vez de 600), porque as 1.000 conexões saem de um IP só. Onde a tabela diz "600/min", vale também o de produção.

### 4.1 Carga de 38 min

| | |
|---|---|
| Veredito | `ok: true`, `failures: []`; conservação depois da carga `ok=true` |
| Rampa / mesas / mãos | 147,8 s / 167 / 10.954 |
| Decisões / eventos recebidos | 242.239 / 3.384.312 (≈ 106 ações/s e ≈ 1.480 eventos/s entregues) |
| comando→evento | p50 1,22 · **p95 1,93** · p99 3,58 · máx 155 ms; p95 por minuto entre 1,7 e 3,7 ms |
| comando→ack | p50 1,20 · p95 1,88 · p99 3,56 · máx 316 ms |
| RSS | **máx. 267 MB**; últimos 15 min: 264,2 → 266,6 MB = **+0,92%** |
| HTTP | 11.401 GETs, 0 4xx, **0 5xx** |
| Recusas | **0** acks `RATE_LIMITED`, **0** `429`, **0** conexões fechadas por excesso (log 4102), 0 quedas |
| Headless | 0 erros, 0 `BOT_FALLBACK`, 0 dessincronias, 3.233 recompras; no encerramento, 21 recusas de fim de execução (§7.1) |
| Conservação | system = external = 100.000.000; 0 divergências por conta |
| CPU e memória | api ≈ 24% de um núcleo; gerador ≈ 19%, 330 MB |

### 4.2 Cenário de abuso: poucas contas insistindo

`--abusers 20 --flooders 10`, do minuto 6 ao 11 de uma carga de 14 min com 1.000 jogadores.

- **No limite (20 contas):** ≈ 9,2 chamadas/s cada (abaixo de 10/s por conexão e por usuário): `Resync`, `PlaceBet` fora de hora e `JoinMatchmaking` com `commandId` novo, `SyncClock` e um `Rebuy` a cada 6 s.
- **Acima do limite (10 contas):** `Resync` sem espera; conexão fechada é reaberta em 100 ms.

| Os 1.000 jogadores | Antes (min 3–6) | Durante (min 6–11) | Depois |
|---|---|---|---|
| p95 comando→evento | 1,30 ms | **2,02 ms** | 1,54 ms |
| p99 | 1,94 ms | 3,64 ms | 2,58 ms |
| RSS da api (média / máx.) | 249,9 / 252,5 MB | 260,6 / 266,4 MB | 266,2 / 266,7 MB |
| Recusas, quedas, erros | 0 | **0** | 0 |

| Abusadores (5 min) | No limite | Acima |
|---|---|---|
| Chamadas | 55.313 (184/s no total) | 12.677 |
| `RATE_LIMITED` | 0 | 2.380 |
| Conexões fechadas por excesso | 0 | 1.190 (≈ 24/min por conta) |
| `429` na conexão | 0 | 28.289 |

Os limites fazem o que `03` §3.3 diz: quem fica dentro não é barrado, e quem passa é fechado no 3º excesso e depois segurado pelo `429` por usuário. 0 5xx em 4.205 GETs e conservação exata (103.000.000, banca +1.330). O RSS sobe ≈ 14 MB e não volta; a rodada de 38 min sem abuso termina no mesmo patamar (267 MB), então parte é aquecimento.

## 5. Caos, volta em massa e corte de rede

### 5.1 `docker kill` da api (LED-05)

`./loadtest.sh chaos --clients 1000` (kill aos 600 s, mais 180 s de carga), duas vezes.

| | Limite por IP folgado | **600/min** (produção), todos no mesmo IP | Antes do D-136 (2026-12-18) |
|---|---|---|---|
| Na hora do kill | 167 mesas, 1.000 escrows, 738.000 fichas | 167 mesas, 1.000 escrows, 739.000 fichas | 167 mesas, 1.000 escrows, 1.053.800 |
| Boot até o `/health` | 8 s | 6 s | 6 s |
| Operações `crash` / devolvido / sobras | 1.000 / 738.000 / 0 | 1.000 / 739.000 / 0 | 1.000 / 1.053.800 / 0 |
| **LED-05** | **verde** | **verde** | verde |
| p95 comando→evento / RSS máx. | 2,00 ms / 256 MB | 1,86 ms / 259 MB | 2,45 ms / 286 MB |
| 5xx | 0 | 0 | 0 |
| Conservação no fim | ok | ok | ok |

**Volta em massa** (contada a partir do 1º WebSocket aceito depois da queda, ≈ 18 s depois do kill, o que inclui as esperas do próprio script):

| Todos os 1.000 reconectando | Folgado | 600/min |
|---|---|---|
| De volta em 1 s / 10 s / 20 s / 30 s / 60 s | 1.000 em 0,8 s | 610 / 610 / 710 / 810 / 1.000 |
| Última conexão | 0,8 s | **41 s** |
| `429` / usuários recusados / máximo por usuário | 0 | **960** / 390 / 4 |

A rajada **é** barrada pelo limite de produção quando todos saem do mesmo IP: passam 600 (mais os 10/s de reposição) e o resto volta em ondas do backoff de 10 s. Numa queda real da api **isso não custa fichas**: o boot já devolveu os escrows e não há assento a perder, só a espera para voltar à fila.

**Repetição sobre a `main` em `a90d05c`** (entraram o #180, que mexe no buy-in que a carga usa, e o #179, o #181 e o #182): mesmo caos com o limite por IP folgado. **LED-05 verde**: 1.000 escrows com 745.400 fichas, boot de 6 s, 1.000 operações `crash`, 0 sobras; 1.000 reconexões em 0,7 s; p95 1,75 ms, RSS máx. 258 MB, 0 5xx, 0 recusas a quem joga; conservação exata. A suíte inteira (`dotnet test -c Release`, 1.374 testes) passou nessa árvore. A carga de 38 min e os demais cenários não foram repetidos nela.

### 5.2 Corte de rede com a api no ar (queda do proxy, NAT ou Wi-Fi compartilhado)

`--drop-all-at-min 5`: as 1.000 conexões são cortadas de uma vez e os assentos continuam ocupados, com o turno de 10 s correndo. 2 estouros seguidos removem o jogador (`01` §7).

| | Limite por IP folgado (controle) | **600/min**, todos no mesmo IP |
|---|---|---|
| De volta em 1 s / 10 s / 20 s / 30 s / 60 s | 1.000 em 0,9 s | 603 / 685 / 786 / 886 / 1.000 |
| Última conexão | 0,9 s | **49 s** |
| `429` / usuários recusados / máximo por usuário | 0 | **1.806** / 397 / 7 |
| Ações automáticas por estouro de turno (`AutoActionTaken`) | **0** | **350** |
| Removidos por AFK | **0** | **84** |
| Conservação no fim | ok | ok (banca −170: bots cobriram as vagas) |
| 5xx / p95 comando→evento / RSS máx. | 0 / 1,59 ms / 287 MB | 0 / 1,68 ms / 286 MB |

Com o limite por IP fora do caminho, o corte não custa nem um turno. Com 600/min e todos no mesmo IP, a espera passa dos 10 s do turno e 84 jogadores perdem o assento (as fichas voltam à carteira). As ações automáticas foram contadas no `hand_history`. O harness reprovou a rodada de 600/min por 1 `NOT_SEATED` de um jogador já removido por AFK, que é a resposta certa do servidor. O máximo de latência dessas duas rodadas (39 s e 1 s) é do harness: a ação enviada antes do corte é medida contra o 1º evento do assento depois da volta; p95 e p99 não mudam.

## 6. Achados

### 6.1 Ritmo normal não bate em nenhum limite

Em todas as rodadas, quem joga teve **0** acks `RATE_LIMITED` e **0** fechamentos por excesso, inclusive com o abuso ao lado. Os `429` só apareceram no cenário de 600/min com todos no mesmo IP. O cliente headless se limita a ≈ 9 chamadas/s, e os bots pensam de 0,8 a 2,5 s por ação.

### 6.2 Volta em massa atrás de um IP só (P-392)

O limite de 600 conexões/min por IP (`03` §3.1) só aparece quando mais de 600 conexões do **mesmo IP** voltam juntas. Numa queda da api, custa até ≈ 40 s de espera. Numa queda de rede com a api no ar, custa turnos e assentos (§5.2). Com 1.000 jogadores em operadoras e redes diferentes não é o caso; é preciso um IP com centenas de jogadores. Decidir se a v1.0 aceita o risco.

### 6.3 Se a api não enxergar o IP do cliente, o limite vira global (P-393)

A api só aceita `X-Forwarded-For` do IP em `ForwardedHeaders:KnownProxies` (`10.89.10.2`). Se o Caddy ganhar outro IP (P-16, P-39), todos os jogadores passam a ter o IP do proxy, e os limites por IP valem para o servidor inteiro: os 600/min deste relatório e os 10/min do `/api/auth/*` (`03` §3.7). Conferir na VPS antes da medida e do release, por exemplo com `SELECT count(*), count(DISTINCT signup_ip_hash) FROM users;` depois de cadastros de redes diferentes.

### 6.4 Roteiro (corrigido nesta task)

- `./loadtest.sh chaos` sem variáveis matava a api aos 90 s, no meio da rampa de 1.000 (≈ 150 s), e a carga era abortada. Os padrões agora são 600 s e 180 s.
- O roteiro construía `limiar-api:local`, a tag que o staging usa. As tags da carga agora são `limiar-api:load` e `limiar-migrate:load`.
- A api só pegava um `LOAD_CONNECTS_PER_IP` novo no `up` de depois do kill; `load` e `chaos` agora fazem o `up` antes de medir.

### 6.5 Observação sobre o log

Cada fechamento por excesso gera uma linha 4102 sem limitação (as de `429`, 4109, são 1 por minuto e por chave). Com 10 contas abusando foram ≈ 240 linhas/min. Cabe na rotação do compose (3 × 10 MB) por algumas horas; só importaria com muitas contas ao mesmo tempo.

## 7. Caos e achados da medida de 2026-12-18

### 7.0 Caos: `docker kill` da api no meio da carga (LED-05)

`./loadtest.sh chaos --clients 1000` com `CHAOS_KILL_AFTER_SEC=600` (depois da rampa) e `CHAOS_AFTER_SEC=180`. O script tira o reinício automático do container, dá `docker kill` (SIGKILL, sem drain nem cash-out), lê o banco parado, sobe a api (`up -d`) e compara.

| | |
|---|---|
| Na hora do kill | **167 mesas ativas**, 1.000 escrows (só humanos; a carga não chama bots) com 1.053.800 fichas; Σ carteiras + escrow + bancas = 100.000.000 |
| Boot | **6 s** até o `/health`; log: `Crash recovery: 1000 escrows devolvidos (1053800 fichas para carteiras, 0 para a banca), 0 pulados` |
| Depois do boot | escrow vazio; **1.000 operações `crash`** (uma por escrow); `crash_refund` = **1.053.800** = o escrow da queda; **0 escrows da queda sobrando**; Σ = 100.000.000 (igual à hora do kill); toda carteira = Σ do seu ledger |
| **LED-05** | **verde** |
| Carga depois do boot | as 1.000 conexões caíram (`WebSocketException`) e **reconectaram** sozinhas (backoff 0/1/2/5/10 s), voltaram à fila e jogaram: 4.221 mãos no total da rodada, 334 ids de mesa (167 antes + 167 depois), p95 comando→evento **2,45 ms**, RSS 286 MB e estável, **0 5xx** (64 GETs sem conexão durante a queda, esperado) |
| Conservação final (em repouso) | system = external = 100.000.000 depois de 14.298 mãos no banco; 0 divergências |
| Comandos em voo para a mesa morta | 3 `NOT_SEATED` do processo novo (a mesa não existe mais): resposta certa, contada em `observations` só na janela de caos |

**Repetição sobre a `main` em `b14a347`** (com o #106, rate limit e `playersOnline`, e o #107, buy-in sem replay incerto, que mexe no caminho de buy-in que a carga usa): mesma rodada com o kill aos 7 min. **LED-05 verde de novo**: 167 mesas ativas, 1.000 escrows com 896.400 fichas, boot de 6 s, 1.000 operações `crash`, 896.400 devolvidas, 0 sobras, Σ = 100.000.000 antes e depois; carga depois do boot com 1.000 reconexões, p95 comando→evento 2,18 ms, RSS máx. 254 MB, 0 5xx, 0 problemas contados; conservação em repouso exata depois de 31.092 mãos no banco. (O RSS "cresceu 19%" na janela final porque a janela contém o reinício: o processo novo começa do zero. Na janela de caos o crescimento não é critério; o teto de 800 MB continua.)

A leitura "na hora do kill" é a que importa para o LED-05 ("valor antes da 1ª mão anulada"): com a api morta, o banco fica parado, então ela é o estado exato da queda. A carga continua depois do boot, por isso a comparação usa as linhas de escrow da queda (`mesa:assento:mão:dono:stack`), não o escrow total.

### 7.1 `STALE_TURN` no fim da carga (harness, corrigido)

7 em 187.598 decisões na rodada 1 e 10 no caos, todos com 7–9 s ainda de prazo. O `hand_history` de uma delas (`97064215-abb2-4a06-9aa5-05a3dbb3922a`, mesa `t2eaaef74122c`) mostra a causa: no `TurnStarted` 101 do assento 4, os assentos 5 e 3 saem (`PlayerRemoved reason=Left`) porque o harness estava encerrando, a mão acaba por W.O. e o `HitOrStay` do assento 4 chega para uma mão fechada. O servidor responde certo. Correção no harness: `HeadlessPlayer.BeginStop()` em todos antes de qualquer `LeaveTable`, e rejeição durante o encerramento não conta como erro.

### 7.2 Script de migração quebrado (P-127, corrigido no #110)

`dotnet ef migrations script --idempotent` (o passo `migrate` do deploy, M4-T15) gera um `DO $EF$ … END $EF$` em que o `UPDATE refresh_tokens …` da migração `20261216130005_RefreshReuseWindow` fica **sem `;`**, e o `psql` para com `syntax error at or near "END"` (linha 535 do script). Num banco vazio ou já migrado, o `migrate` falha do mesmo jeito: **ligar o PostgreSQL pelo roteiro do `infra/README.md` não funcionava.** Correção sugerida à época: `;` no fim da string de `migrationBuilder.Sql(…)` (não muda o esquema) e um teste que aplique o script idempotente com o `psql` num container (o `DbRolesTests` aplica as migrações pelo EF, não pelo script). Não corrigido aqui (código de produção).

### 7.3 250 mesas (P-129, Orquestrador + GD)

Com 1.000 humanos, o matchmaker enche cada mesa até 6 (`economy.json`, `maxSeats: 6`) e forma 167 mesas. As 250 de B4 (4 por mesa) não saem do lado do cliente. 167 mesas de 6 é o caso mais pesado de fan-out (cada ação vai para 6 conexões em vez de 4), e o actor por mesa não pesou (RSS 265 MB). Decidir se o critério é "1.000 conexões" (e as mesas que saírem) ou se a medida exige 250 mesas (ex.: com mesas de 4 por configuração de teste).

### 7.4 P-82: `CashFlowHubTests.INV_02_holds_across_many_hands_with_joins_leaves_and_rebuys(seed: 6)`

Rodei o teste (as duas seeds da `Theory`, 5 e 6) **40 vezes seguidas**, a maior parte com a carga de caos rodando no mesmo host (1.000 clientes, api e postgres sob carga, 4 vCPU): **40 de 40 verdes**. Depois, a suíte inteira (`dotnet test -c Release`, onde a falha apareceu) com 500 clientes de carga ao lado: **verde** (Server.Tests 643/643). Nenhuma violação de conservação. Não reproduziu; sem seed nem `handId` de falha, não há bug de conservação a abrir. A P-82 segue como instabilidade de tempo da suíte (segue `sem task`, com QA + BE).

## 8. Arquivos

| Arquivo | O quê |
|---|---|
| `backend/tests/Limiar.LoadTest/Program.cs` | console: opções, amostragem, relatório JSON, critérios |
| `backend/tests/Limiar.LoadTest/LoadMetrics.cs` | percentil, janela de RSS, critérios de B4 (testados em `Limiar.Server.Tests/Headless/LoadMetricsTests.cs`) |
| `backend/tests/Limiar.LoadTest/Probes.cs` | RSS (`/proc/<pid>/status`) e sonda HTTP de 5xx |
| `backend/tests/Limiar.LoadTest/Refusals.cs` | conexão que conta `RATE_LIMITED`, `429` e quedas; volta em massa; corte de todas as conexões |
| `backend/tests/Limiar.LoadTest/Abuse.cs` | cenário de abuso (no limite e acima dele) |
| `backend/tests/Limiar.LoadTest/ServerLog.cs` | contagem no log da api (4102, 4109, erros) |
| `backend/tests/Limiar.LoadTest/loadtest.sh` | `up`, `seed`, `check`, `load`, `chaos`, `down` |
| `backend/tests/Limiar.LoadTest/compose.loadtest.yml` | override do compose (porta local, `ExcludeSameNetwork=false`, limite de conexões por IP, rede própria) |
| `backend/tests/Limiar.LoadTest/sql/*.sql` | seed dos usuários e conservação no banco |
| `backend/tests/Limiar.HeadlessClient/*` | aditivo: gancho `OnLatency`, `Duration`/`UserIdFor`/`OnTick` no `RunOptions`, `BeginStop`, mão/turno/prazo na mensagem de erro de comando |
