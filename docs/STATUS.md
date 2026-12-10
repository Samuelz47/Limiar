# STATUS — Estado vivo do projeto Limiar

> **Dono:** Orquestrador. Este arquivo responde "em que etapa estamos?" sem ninguém precisar ler código. O **plano** (tasks, dependências, DoD) continua em `docs/06-backlog-and-milestones.md`; aqui fica só o **estado**. Em caso de dúvida entre os dois sobre o que está fechado, vale o GitHub: PR mergeado na `main` = task fechada (`AGENTS.md` §8.3).
>
> **Atualizado em:** 2026-12-10 · **Base:** `main` em `cbdf35c` (último merge: #67)

## 1. Onde estamos

| | |
|---|---|
| **Milestone atual** | **M3** — App Flutter conectado + design system + shaders + animações (gate M2 passou com o merge do #53) |
| **Gate M2** | ✅ **Passado** (#53: staging no ar, `smoke.sh` 8/8, 90 min de headless sem erro) |
| **Em andamento** | lote **T8 (#68) + T9 (#69) + T13 fechamento (#70)** em PR. **Ordem de merge recomendada: T8 → T9 → T13** (a T13 muda o verso padrão das cartas e precisa regenerar os 22 goldens da barra da T8 depois do merge dela). Feitas no M3: T1 (#54), T14 (#55), T2 e T3 (#58), T4, T7 e T16 (#60), T5 e T11 (#61), T12 (#62), T6 (#63). Sprites da T13 entregues pelo PO (#67) |
| **Veto do Security ativo** | nenhum. O veto à **M4-T18** foi **retirado com condições** (C1–C4, `docs/reviews/m2-t8-security-review.md` §7.4), que precisam entrar no DoD dela antes do merge (P-15) |

### Gate M2 (`06`)

| Critério | Situação |
|---|---|
| T1–T14 fechadas | ✅ **14 de 14** (M2-T11 no #45) |
| PROJ-01..07 verdes | ✅ suíte do Server verde na `main` (287 testes na rodada do #41) |
| HUB-01..04 verdes | ✅ idem |
| Staging no ar, clientes headless jogando 1 h sem erro | ✅ `https://staging.limiar.mastsoft.tech` (deploy de `a628506`), `smoke.sh` 8/8, 50 clientes headless por 90 min: 0 erros, 0 dessincronizações, 0 `BOT_FALLBACK`, 0 quedas não provocadas (`docs/reports/p10-staging/`) |

## 2. Tasks

**Status:** `fechada` = PR mergeado · `em PR` = PR aberto aguardando o PO · `em andamento` · `a iniciar` = dependências fechadas, pode começar · `bloqueada` = espera outra task · `aguarda gate` = espera o gate do milestone anterior.

### M1 — Motor puro · ✅ gate passado

| ID | Task | Ag. | Status | PR |
|---|---|---|---|---|
| M1-T1 | Scaffold da solution e do CI | BE | fechada | commit `a9527aa` (antes do fluxo de PR) |
| M1-T2 | Cartas, baralho e RNG | BE | fechada | #2 |
| M1-T3 | `HandState`, comandos, eventos, `Dealing` | BE | fechada | #5 |
| M1-T4 | Rodadas de aposta no-limit | BE | fechada | #10 |
| M1-T5 | Fase `HitOrStay` | BE | fechada | #8 |
| M1-T6 | Potes (`PotBuilder`/`PotDistributor`) | BE | fechada | #4 |
| M1-T7 | `HandRanker` e showdown | BE | fechada | #3 |
| M1-T8 | `TableEngine` puro | BE | fechada | #12 |
| M1-T9 | `SeatView` | BE | fechada | #9 |
| M1-T10 | Parâmetros dos bots (`bots.json`) | GD | fechada | #6 |
| M1-T11 | `BotPolicy.Decide` | BE | fechada | #11 |
| M1-T12 | Simulador bot-vs-bot | QA | fechada | #15 |
| M1-T13 | Testes de propriedade (FsCheck) | QA | fechada | #13 |
| M1-T14 | Balanceamento dos perfis | GD | fechada | #18 |
| M1-T15 | Revisão do engine | SEC | fechada | #14 |

### M2 — Servidor tempo-real · ✅ gate passado

| ID | Task | Ag. | Status | PR / nota |
|---|---|---|---|---|
| M2-T1 | Scaffold do `Limiar.Server` | BE | fechada | #20 |
| M2-T2 | `Limiar.Contracts` | BE | fechada | #21 |
| M2-T3 | `TableActor`, `TurnScheduler`, `IClock` | BE | fechada | #22 |
| M2-T4 | `Projector` + `EventRouting` | BE | fechada | #26 |
| M2-T5 | `TableHub` | BE | fechada | #25 |
| M2-T6 | `ConnectionRegistry`, snapshot na reconexão, `SessionReplaced` | BE | fechada | #30 |
| M2-T7 | `Matchmaker` + carteira/escrow em memória | BE | fechada | #27 |
| M2-T8 | Sair, recompra, AFK e cash-out | BE | fechada | #35 · correções: #34, #36, #41 |
| M2-T9 | Modo drain | BE | fechada | #38 |
| M2-T10 | Cliente headless + INV-12 | QA | fechada | #37 |
| M2-T11 | Fixtures de frames (`.jsonl`, 20 mãos) | QA | fechada | #45 |
| M2-T12 | Revisão de segurança (Projections, Hub, rate limit) | SEC | fechada | #33 · correções: #34, #40 · revisão pós-merge da T8: #39 |
| M2-T13 | `docker-compose` + staging | BE | fechada | #23 · deploy na VPS confirmado (P-10, `docs/reports/p10-staging/`) |
| M2-T14 | Código da D-024 (`allInAmount`, `TableSnapshot.reveal`) | BE | fechada | #32 |

### M3 — App Flutter · ⏳ em curso

Dentro do milestone, a ordem segue a coluna "Depende de" do `06`. `aguarda T-x` = dependência ainda não fechada.

| ID | Task | Ag. | Status | Nota |
|---|---|---|---|---|
| M3-T1 | Scaffold Flutter | MOB | fechada | #54 · flavors por `--dart-define` (nativos pendentes) |
| M3-T2 | Design tokens, `PixelGrid`, fontes | MOB | fechada | #58 (junto com a T3) · tokens, `PixelGrid`/`PixelSnap`/`PixelPanel`/`PixelDigits`, fontes no `pubspec.yaml`, goldens em `artScale` 3/4/6. Achou o P-19 (contraste, aprovado pelo PO na D-037); `05` §2.3 mudou (D-036) |
| M3-T3 | DTOs Dart dos schemas | MOB | fechada | #58 · `tools/gen_contracts.sh` + `contracts.g.dart`; as 20 fixtures leem e reserializam iguais; `--check` no CI |
| M3-T4 | `HubClient` + `ServerClock` | MOB | fechada | #60 · `signalr_netcore` (WebSocket, sem negociação), backoff `[0,1,2,5,10]` s → 10 s, `EventSequencer` (gap → `Resync`, buffer), `ServerClock` (mediana de 5, `deadline − serverNow`); MOB-01 (inclui replay das 20 fixtures) e MOB-02 verdes; `ACCESS_TOKEN` só em `dev`/`staging`, o `prod` o zera em tempo de compilação (teste) |
| M3-T5 | `TableStore` | MOB | fechada | #61 · `flutter_riverpod` 3.5; `TableState` = o próprio DTO do snapshot + o que o fio traz e o snapshot não (showdown, prêmios, `nextHandAt`, oferta de recompra); `reduceTable` puro; seletores por assento (`seatProvider(i)` notifica só o assento que mudou) e da mesa. **As 20 fixtures chegam ao snapshot final** (e os snapshots do meio da 19 e da 20); 52 testes novos. Achou P-28..P-30 (contrato). Opus 5.5 · medium |
| M3-T6 | Layout da mesa | MOB | fechada | #63 · `features/table/layout/*`: geometria pura (regiões de `05` §4 com mínimos para tela curta, posições do arco para 4/5/6, assentos giram), `TableLayout` com slots, `TableScreen` ligada ao `TableStore`, assento de oponente (avatar + anel `deadline − serverNow` + minis + stack), centro (limite, baralho, potes), leque com alvo de toque ≥ 48 dp (metade da P-23; resta a T8), tira do turno; slot da barra de ações reservado nos 35% inferiores para a T8. Substitui o `TablePlaceholder` do lobby (P-31). MOB-03: 12 goldens (4/5/6 × 360×640 e 430×932 × texto 1,0/1,3); 62 testes novos. Sonnet 5.5 · high |
| M3-T7 | `CardWidget` | MOB | fechada | #60 · `CardWidget` (face/verso em sprite HD, mini com `PixelDigits` no canto, idle, voo com mola, flip, seleção/escurecer, tilt `Matrix4` com brilho, "Reduzir movimento") e `CardMotion` em `app/theme/motion.dart`, testado contra `05` §5.1; goldens em `artScale` 4/6/8 decidem a escala não inteira (D-039: mantém o tamanho do layout, sem `floor`). `back_plain`/`diamonds`/`waves` caem num verso desenhado em código até a T13 (P-22). **60 fps aguardam a medição do PO** no aparelho de referência (P-21; cenário `card_benchmark.dart`) |
| M3-T8 | Barra de ações, sheet de aposta | MOB | em PR #68 | branch `m3-t8-barra-de-acoes` · `ActionBar` por fase (`05` §4.1), `BetSheet` e `RebuySheet`, `PixelSlider`, `ActionController` (um `commandId` por toque, um comando por vez, toast PT-BR por código de erro) e `TableCommands` pelo `CommandOutbox` (reenvio com o mesmo `commandId` testado). `legal: null` ou do tipo errado → nada habilitado; MOB-07 verde; P-23 fechada (toque na escolha da revelada testado). 22 goldens novos; os MOB-03 não mudaram. ½ POTE/POTE desabilitados (P-40). 512 testes. Sonnet 5.5 · high |
| M3-T9 | Shader `felt_waves` | MOB | em PR #69 | branch `m3-t9-shader-felt-waves` · `felt_waves.frag` (esboço de `05` §3.2: grade por ap, Bayer 4×4, 3 tons, vinheta, `uPulse`), `FeltBackground` com os 4 temas por uniforms, para em background e com "Reduzir movimento", fallback `ColoredBox` testado com loader que falha, `RasterBudgetMonitor` (> 12 ms médios congela o tempo). Goldens dos 4 temas com o pixel real do `.frag`; MOB-03 sem mudança. **Falta o PO:** aprovar o visual (P-42) e medir ≤ 3 ms de GPU (`felt_benchmark.dart`). 454 testes. Opus 5.5 · medium |
| M3-T10 | Juice (animações, haptics, SFX) | MOB | bloqueada | aguarda o merge da M3-T8. Inclui os botões de som e ajustes da barra superior da mesa (o `TableTopBar` da T6 tem o parâmetro `trailing` reservado; ficaram de fora para não nascerem mortos) |
| M3-T11 | Lobby | MOB | fechada | #61 · 3 salas (constante espelhando o `economy.json`, teste de paridade), buy-in MÍN/MEIO/MÁX, JOGAR/CANCELAR/SAIR pelo `HubClient`, erros do ack em PT-BR (`INSUFFICIENT_BALANCE`, `INVALID_BUYIN` e outros), mesa provisória até a T6; `main.dart` só cria o hub em `dev`/`staging` com token. 9 testes novos. Fluxo no staging visto pelo PO em 2026-12-10 no iPhone (lobby → JOGAR → mesa; sem botões de ação até a M3-T8). Sonnet 5.5 · medium |
| M3-T12 | Ciclo de vida e reconexão | MOB | fechada | #62 · `core/lifecycle/`: `LifecycleController` (volta de `paused`/`hidden`: `Resync` da mesa como sonda com prazo de 4 s, sem resposta → `reconnectNow`; relógio renovado com `refreshClock`), banner "Reconectando…" desenhado em código (até o snapshot; volta saudável não pisca; sem ícone, o `wifi_off` é asset), `CommandOutbox` (reenvia o **mesmo `commandId`** dentro dos 60 s), `LifecycleHost` ligado em `limiar_app.dart`. `HubClient` ganhou `reconnectNow()` e `refreshClock()` (aditivos). **MOB-04 e MOB-05 verdes** (servidor falso, tempo falso) + 27 testes novos. **Falta testar em aparelho pelo PO** (P-35). Sonnet 5.5 · high |
| M3-T13 | Sprites pixel art (72) + validador | MOB | em PR #70 | 42 sprites entregues pelo PO (#67). Fechamento na branch `m3-t13-fechamento-sprites`: `tools/check_sprites.py` (stdlib, 72 PNGs, 311 KB, 0 erro; `--self-test`; exceções aprovadas no 27cd6ef: ícones 64×64 e `app_icon_32`) no CI, `palette.gpl` (30 cores), `LICENSES.md`, diretórios no `pubspec.yaml`, P-22 (versos `plain`/`diamonds`/`waves` em `shippedBacks`; goldens da carta e os 12 MOB-03 regenerados). **Mesclar depois da T8** e regenerar os 22 goldens da barra (o verso mudou). Sonnet 5.5 · low |
| M3-T14 | SFX (15 arquivos) | MOB | fechada | #55 · GPU do PO (P-12): Stable Audio 3 Small-SFX + `tools/sfx-pipeline/`; 15 `.ogg` (104 KB) escolhidos pelo PO, origem em `mobile/assets/sfx/sources.json`. Registrar no `pubspec.yaml` fica com a M3-T10 |
| M3-T15 | Playtest guiado em staging | QA | bloqueada | aguarda M3-T8, T9, T10 (a T6, a T11, a T12 e a T16 já fecharam; a P-24 fechou em 2026-12-10) |
| M3-T16 | Token de tester para o staging (`Limiar.MintToken`) | BE | fechada | #60 · P-20, D-038. **Revisão do Security: aprovada, sem veto** (`docs/reviews/m3-t16-security-review.md`; 3 Baixo, 5 Info → P-25..P-27), item do `04` A6 aprovado (D-040, SEC-T16-05). Smoke com token no staging **8/8** em 2026-12-10 (`wss /hubs/table com token: 101`, `Tudo ok.`; P-24 fechada). Opus 5.5 · high |

### M4 — Persistência, contas, economia, release · 🔒 aguarda gate M3 (M3-T1 e T14 fechadas; o gate exige as demais)

Todas `aguarda gate M3`, **exceto o que está anotado**. As três últimas vieram da D-028 (pendências da M2-T8).

| ID | Task | Ag. | Status | Nota |
|---|---|---|---|---|
| M4-T1 | `Limiar.Persistence` (EF Core + Npgsql) | BE | aguarda gate | |
| M4-T2 | Ledger, `PgWalletService`, `PgEscrowStore`, crash recovery | BE | aguarda gate | |
| M4-T3 | Auth guest | BE | aguarda gate | |
| M4-T4 | Fluxo guest-first no app | MOB | aguarda gate | |
| M4-T5 | Login diário | BE | aguarda gate | |
| M4-T6 | Tela de Recompensas | MOB | aguarda gate | |
| M4-T7 | `/api/ads/*` + SSV | BE | aguarda gate | |
| M4-T8 | AdMob Rewarded | MOB | aguarda gate | |
| M4-T9 | Loja | BE | aguarda gate | |
| M4-T10 | Loja e Perfil no app | MOB | aguarda gate | |
| M4-T11 | Lobby real (`/api/rooms`, `/api/me`) | BE | aguarda gate | |
| M4-T12 | Valores finais de `economy.json` | GD | aguarda gate | |
| M4-T13 | Jobs anti-colusão/anti-farming | SEC | aguarda gate | |
| M4-T14 | Teste de carga e caos | QA | aguarda gate | |
| M4-T15 | Infra de produção (PostgreSQL, backup) | BE | aguarda gate | |
| M4-T16 | Checklist de release `04` A6 | SEC | aguarda gate | A6: **3 de 10 itens marcados** (o 9º veio do SEC-T12-08, #51; o 10º da M3-T16, D-040) |
| M4-T17 | Busca de marca, originalidade, Termos/FAQ | ORQ | aguarda gate | **busca de marca é obrigatória antes de publicar** (P-11) |
| M4-T18 | Recompra idempotente até o ledger | BE | aguarda gate | veto do Security **retirado com condições** C1–C4 (P-01 verificada); as condições estão no DoD pela D-032 (#47), **aprovada pelo Security** no PR #52 (P-15). A C4 é a revisão do Security no PR desta task |
| M4-T19 | Fechar `SubmitAsync(Rebuy)` sem débito | BE | aguarda gate | |
| M4-T20 | Reação à violação da INV-02 / `INV-02-LEDGER` | SEC | aguarda gate | spec em `04` primeiro. Absorve SEC-T8-03 (P-07) |

## 3. Pendências abertas

Tudo o que foi achado e **ainda não está fechado**: findings do Security, bugs, decisões do PO. O Orquestrador lê esta tabela antes de montar cada lote: pendência que **bloqueia** uma task tira a task das candidatas.

**Sev.:** Crítico · Alto · Médio · Baixo · Info (findings), ou `PO` quando a decisão é sua. **Situação:** `aberta` · `corrigida, aguarda verificação` · `sem task` (existe e ninguém tem a tarefa de resolver).

| # | O quê | Origem | Sev. | Dono | Bloqueia | Situação |
|---|---|---|---|---|---|---|
| P-03 | **SEC-T12-03**: limite de taxa por `userId`/IP, teto da inbox da mesa e do `CommandIdempotencyCache` | idem | Médio | BE | — | **sem task** no `06`. A revisão sugere resolver junto com o SEC-T8-04 (timeout do Matchmaker na mesa, limite por usuário no `Rebuy`) |
| P-04 | **SEC-T12-01**: Hub referencia `Engine.Hand` (traduz Contrato → Engine) | idem | Médio | BE | — | **sem task.** Travado por `ArchitectureSecurityTests` (tipo novo quebra o teste). Mover a tradução para `Tables/` ou registrar `D-xxx` mudando o A2.2 item 3 |
| P-05 | **SEC-T12-06** (`FORWARDEDHEADERS` no compose), **SEC-T12-08** (`/dev/token` sem flag explícita; entra no A6) | idem | Baixo | BE / SEC | — | **SEC-T12-06 fechado no #49** (sai o `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, a api confia só no IP fixo do proxy; verificação do Security em PR paralelo). **SEC-T12-08 mergeado no #51**: `/dev/token` exige `Development` + `DevAuth:Enabled`, a flag fora de Development falha a partida e o A6 ganhou item; **falta a verificação do Security** (não foi coberta pelo #52) |
| P-06 | **SEC-T12-09**: atraso dos bots 2–4 s e preenchimento a 10 s distinguem bot de humano por tempo | idem | Baixo/Info | GD avalia | — | aberta, não bloqueia |
| P-07 | **SEC-T8-03** (cash-out que falha deixa escrow órfão) | `docs/reviews/m2-t8-security-review.md` | Baixo | SEC | — | vai para a **M4-T20** |
| P-08 | **SEC-T8-04** (Matchmaker espera a fila da mesa dentro do próprio loop) e **SEC-T8-05** (casos extras em `WebSocketOnlyTransportTests`) | idem | Baixo / Info | BE / QA | — | **sem task** (T8-04 junto com P-03; T8-05 baixa prioridade) |
| P-09 | Resíduos Info da confirmação do Security (PR #48; SEC-M1-01/02/03/06/07 **fechados**): SEC-P09-01 (`secret` opcional em `BotSeed.Compute`), SEC-P09-02 (`01` §9.1 e `04` A3 divergem do código), SEC-P09-03 (`BOT_FALLBACK` grava a intenção do bot em Warning) | `docs/security/m1-t15-engine-review.md` | Info | BE / GD (texto do `01`) | — | **sem task**: o Orquestrador propõe ao PO uma task de limpeza no M4 (junto com a P-04) |
| P-11 | **Busca de marca** "Limiar" (INPI, USPTO, lojas) antes de publicar | `AGENTS.md` (nome) | PO | ORQ (M4-T17) | publicação | aberta |
| P-13 | **A6:** 7 itens abertos (`CHECK`/UNIQUE na migração, SSV, logs de produção, TLS-only no staging, `/admin/*` só na rede interna, `DevAuth` desligado fora de Development, tokens de tester da M3-T16) | `docs/04-security-and-qa.md` | — | SEC (M4-T16) | release | aberta, por natureza só fecha no M4 |
| P-14 | **SEC-H40-03** (mensagem que falha no binding não conta no rate limit) e resíduos Info do #46: **SEC-H46-01** (o 4108 duplica o `ErrorDispatchingHubEvent` do SignalR; comentários do filtro e do teste errados), **SEC-H46-02** (4107/4108 gravam a exceção inteira: exceção que sobe do hub não pode montar mensagem com valor do cliente; conferir na amostragem do A6) e **SEC-H46-03** (teste `…_limit_and_filter_live_in_the_global_hub_options` não confere o filtro) | `docs/reviews/fix-hub-hardening-security-review.md`, `docs/reviews/pos-merge-46-47-49-security-review.md` | Info | BE | — | **SEC-H40-01 e SEC-H40-02 fechados**: #46 revisado pós-merge pelo Security (PR #52, §3). O H40-03 vai com a P-03; H46-01/03 entram no mesmo PR que mexer no hub; H46-02 fica na M4-T16 (A6) |
| P-16 | **SEC-I49-01**: a `edge-limiar` (`infra/proxy/docker-compose.yml`) não tem `ip_range`, então o IP fixo do Caddy (`.2`) fica no intervalo dinâmico. Se a api ganhar o `.2` (Caddy recriado enquanto ela reinicia, ou ordem de subida no reboot), o Caddy não sobe e a borda de **todos** os projetos da VPS cai. Sem efeito na confiança do `X-Forwarded-For`: o SEC-T12-06 está **fechado** | `docs/reviews/pos-merge-46-47-49-security-review.md` §5 (PR #52) | Info (disponibilidade) | BE | — | **corrigida (#62)** (`chore/proxy-ip-range`, `ip_range: 10.89.10.128/25`); **falta o PO reaplicar na VPS fora do horário de jogo** (roteiro em `infra/README.md`, "Reaplicar o `ip_range`"). **O staging subiu sem o `ip_range`** (P-10): hoje o Caddy tem o `.2` e a api outro IP, mas o risco vale a partir do primeiro reboot ou recriação do Caddy. Proposta: `chore/proxy-ip-range` (`ip_range: 10.89.10.128/25`, 1 linha) e reaplicar na VPS (recria o Caddy: fora do horário de jogo), antes de pôr outro projeto na VPS. **2026-12-10:** a api do Limiar estava com o `.2` (o proxy do Limiar tinha parado, ver P-39); o `.2` voltou para o Caddy e a api ficou no `.3`. O `ip_range` **continua sem aplicar** na VPS |
| P-18 | **Registro comercial na Stability AI** (https://stability.ai/community-license), exigido pela §3 da Stability AI Community License para uso comercial do Stable Audio 3 nos SFX. Licença lida: as saídas são do usuário e não são "Derivative Work" (§4.c.iii, §5), então o app não precisa de NOTICE nem de "Powered by Stability AI"; vale enquanto a receita anual for < US$ 1 milhão | M3-T14 (#55) | PO | **PO** | publicação (não o merge) | aberta: termos aceitos no Hugging Face como uso comercial; falta o registro no site da Stability |
| P-21 | M3-T7: medir os **60 fps** (p95 de build e raster ≤ 16 ms em profile mode) com 6 jogadores × 5 cartas no aparelho de referência (`05` §7). Cenário e roteiro: `flutter run --profile -t lib/features/table/widgets/card_benchmark.dart` (roteiro no topo do arquivo) | DoD da M3-T7 | PO | **PO** | fechar o DoD da M3-T7 | aberta. A M3-T6 não trouxe cenário próprio de benchmark: a **mesa cheia** (6 jogadores) em profile mode fica para a M3-T15 (`05` §7) |
| P-25 | **SEC-T16-01**: o servidor não impõe o teto de 30 dias dos tokens de tester nem restringe o `sub` `tester_` ao staging (só a ferramenta garante a vida ≤ 30 d). Correção: `LifetimeValidator` que exige `nbf`/`exp` e recusa `exp − nbf > 30 d`; `tester_` recusado quando `Auth:TesterTokens:Enabled` = `false` (padrão; o staging liga no compose; ligada fora de Staging/Development derruba a partida) | `docs/reviews/m3-t16-security-review.md` §5 | Baixo | BE | — | aberta, vai com a **M4-T3** (auth no `Program`) |
| P-26 | **SEC-T16-02 corrigida no PR do lote** (regex do `--name` aceita `\n` final: trocar `$` por `\z` em `MintTokenCli.cs:45` e `:47`, com casos de teste), **SEC-T16-03** (`infra/smoke.sh:57` põe o token no argv do `curl`, visível no `ps`: passar a URL por `curl -K -`), e os Info **SEC-T16-06** (chave posicional ou com `--help` sem aviso de rotação) e **SEC-T16-07** (chave no stdin com espaço, aspas ou BOM falha sem explicação) | idem | Baixo / Info | BE | — | SEC-T16-02 **fechada** (#60). SEC-T16-03 **corrigida (#61)** (o `probe` manda a URL com o token por `curl -K -`; argv sem o token, conferido com um wrapper do `curl`), aguarda a verificação do Security. Os Info T16-06/07 continuam abertos, sem task |
| P-27 | **SEC-T16-04**: `FLAVOR` desconhecido (`Prod`, `production`, ausente) cai em `dev` e mantém o `ACCESS_TOKEN` no binário (só `'prod'` exato zera). Correção: `FLAVOR` fora de `dev`/`staging`/`prod` = erro de build e o release confere `FLAVOR=prod` sem `ACCESS_TOKEN`. **SEC-T16-08 (corrigida, #61)**: o comentário do `hub_transport.dart` diz `?access_token=`, mas no Android/iOS o `signalr_netcore` manda `Authorization: Bearer` (o servidor aceita os dois) | idem | Info | MOB | — | aberta, vai com a **M4-T4** (o auth guest substitui o `ACCESS_TOKEN`) |
| P-28 | M3-T5: o contrato não traz os valores finais de fichas em `AntesPosted` (sem `stack`/`handContrib`), `BetPlaced` (sem `handContrib`) e no `uncalledReturned` (sem `stack`/`handContrib`/`status`). O `TableStore` aplica a diferença que o evento traz (`amount`, `chipsAdded`). Não calcula resultado, mas é aritmética de fichas no cliente (regra de ouro 1): o Security deve dizer se aceita. Proposta: os payloads trazerem os valores finais (ou o `Seat` público) e o cliente só copiar | M3-T5 | Baixo | BE (`03`) + SEC | — | aberta, **sem task** (mudança de contrato: `03` antes, `protocolVersion` se quebrar) |
| P-29 | M3-T5: o fim da mão não tem evento: a volta a `WaitingForPlayers` (cartas, potes e limite zerados) só aparece porque o `handId` do envelope muda, e o store usa esse sinal. Proposta: evento ou campo explícito de `HandCleanup` | M3-T5 | Médio | BE (`03`) | — | aberta, **sem task** (junto com a P-28) |
| P-30 | M3-T5: `Showdown` → `Payout` no snapshot depende só do tempo (`nextHandAt − 2 s`, `PhaseOf`) e não sai em evento; o store fica em `Showdown` e a UI usa `HandEnded.nextHandAt` com o `ServerClock` | M3-T5 | Baixo | BE + MOB | — | aberta, **sem task** (junto com a P-28) |
| P-31 | M3-T11: provisórios do lobby. `kRooms` espelha o `economy.json` à mão (teste de paridade protege) até `/api/rooms` (M4-T11); ~~`TablePlaceholder` sai na M3-T6~~ (**feito na M3-T6**: o `LobbyFlow` mostra a `TableScreen`); o `LobbyController` (`ChangeNotifier`) pode migrar para o Riverpod da T5 | M3-T11 | Info | MOB | — | aberta, **resta** o `/api/rooms` (M4-T11) e a migração do `LobbyController` |
| P-32 | M3-T12: **tela parada em `SessionReplaced`/`ClientOutdated`**. Com `HubStatus.closed` o hub para de vez e o app não mostra nada (o `LifecycleController` não age em `closed`). O `03` só diz "fecha e não reconecta"; o `05` não define a mensagem nem a ação. Proposta: definir em `05` os dois textos em PT-BR ("sessão aberta em outro aparelho", "atualize o app") e a tela ou o toast, e ligar na `LifecycleHost` | M3-T12 | Médio | MOB (UX) + ORQ (texto em `05`) | M3-T15 | aberta, **sem task** (proposta: M3-T17, §4) |
| P-33 | M3-T12: **`NOT_SEATED` no `Resync` deixa a UI na mesa velha**. Se o jogador saiu da mesa (AFK, sem fichas) enquanto estava offline, o `PlayerRemoved` se perdeu; o `Resync` volta `NOT_SEATED`, o `HubClient` zera o sequenciador e não emite nada, e o `TableStore` e o `LobbyController` ficam na mesa antiga. Proposta: o `HubClient` publicar o "não está mais sentado" (em `notices` ou num stream próprio) e o `LobbyController` e o `TableStore.clear()` reagirem | M3-T12 | Médio | MOB (`core/net` + lobby) | M3-T15 | aberta, **sem task** (proposta: M3-T17) |
| P-34 | M3-T6: a `TableScreen` só mostra a mesa se o `TableSnapshot` chegar depois de o `LobbyFlow` montar o store. Se o snapshot vier antes de a tela existir, ela fica em "Sincronizando a mesa..." **sem chamar `Resync`** | M3-T6 | Baixo | MOB | — | aberta, **sem task**, junto com a P-33 (proposta: M3-T17) |
| P-35 | M3-T12: **validar em aparelho** (flavor `dev`/`staging` com token, depois da P-24). Roteiro: (1) no seu turno, minimizar 8 s e voltar: anel com o tempo certo, mesa atualizada, sem banner se a rede estava boa; (2) o mesmo com modo avião ligado antes de minimizar e desligado antes de voltar: o banner "Reconectando…" aparece e some depois do snapshot; (3) no turno, modo avião por 20 s: reconecta, snapshot, timer sem salto; (4) cortar a rede no instante de um toque: a ação não duplica (**só vale na UI depois da M3-T8**, que liga o `CommandOutbox`); (5) mesmo usuário em 2º aparelho: o 1º recebe `SessionReplaced` e fica parado (P-32); (6) fonte do sistema em 130%: o banner não corta o texto. **Rodada 1 (2026-12-10, iPhone 17, iOS 27, release `staging` com token, PR #65):** passo (1) **ok fora do turno** (mesa atualizada, sem banner). Passo (2) com modo avião curto não mostrou o banner, o que é esperado (o WebSocket sobrevive abaixo dos 30 s do `ClientTimeoutInterval` e a volta saudável não pisca): refazer com ~40 s. **Os passos (1)–(3) no turno, (2) com 40 s e (4) esperam a M3-T8**: sem botões o PO leva 2 strikes e sai por AFK (`01` §7) antes de completar. (6) fica para o playtest da M3-T15 | DoD da M3-T12 (MOB-04 e MOB-05 automáticos passam) | PO | **PO** | fechar o gate M3 | aberta, a rodada 2 pode rodar **depois do merge da M3-T8** (junto com a P-41) |
| P-36 | M3-T6: **stack do oponente em escala 1, não 2** (`05` §2.3 e §4). No arco de 5 colunas (36 ap em 180 ap), 3 dígitos em escala 2 ocupam 34 ap e os vizinhos encostam (visto no golden). O stack do jogador local segue em escala 2. Proposta: emendar `05` §2.3/§4 para "stack do oponente em escala 1" (D-xxx, fluxo da §6). O documento vence até a emenda | M3-T6 | Baixo | PO decide, ORQ + MOB emendam o `05` | — | aberta |
| P-37 | M3-T6: as posições dos oponentes com **menos de 4 sentados** (mesa esperando jogadores) não estão em `05` §4. Implementado: 1 oponente → topo centro; 2 → topo esquerda e direita; de 3 em diante vale a tabela. Proposta: registrar na tabela de `05` §4 | M3-T6 | Info | MOB + GD | — | aberta |
| P-38 | `chore/ios-runner`: o app ganhou o projeto iOS (`mobile/ios`, bundle `tech.mastsoft.limiar`; `com.limiar.app` já estava registrado na Apple). (a) **Ícone e tela de abertura são os padrões do Flutter (placeholder, regra 13)**: a arte final é decisão do PO; (b) o caminho `Hit, Stay` (vírgula) quebra o script de build do Flutter (`Improperly formatted define flag`): compilar a partir de uma cópia ou worktree sem vírgula; (c) o time de assinatura fica em `ios/Flutter/Signing.xcconfig` (fora do git, cada dev cria o seu); (d) o Android (`mobile/android`) ainda não existe e a M3-T15 pede Android + iOS | `chore/ios-runner` | PO | MOB | (a) release; (d) M3-T15 no Android | aberta |
| P-39 | **A borda da VPS não é mais o `infra/proxy` do Limiar.** Em 2026-12-08 ~23h o OMNI-Bar subiu o próprio proxy em `/opt/proxy` (projeto `vps-proxy`), que tomou 80/443; o `proxy-caddy-1` do Limiar (`/srv/proxy`) parou e o staging ficou ~26 h sem TLS (`tlsv1 alert internal error`). **Correção em 2026-12-10 (com OK do PO):** `limiar.caddy` copiado para `/opt/proxy/sites/`, o Caddy do `vps-proxy` entrou na `edge-limiar` com o `10.89.10.2` (o `KnownProxies` da api), certificado novo emitido, `smoke.sh` 8/8, OMNI-Bar de volta. Backup em `/home/deploy/backup-proxy-20261210-005035`. **Pendente:** (a) a D-033, a regra de ouro 11 e o `infra/README.md` ainda descrevem `/srv/proxy`; decidir qual proxy é o dono da borda e atualizar; (b) o `proxy-caddy-1` parado em `/srv/proxy` disputa 80/443 se alguém subir; (c) `install-site.sh` grava em `/srv/proxy/sites/`. Acesso: SSH como `deploy` (root bloqueado por `00-hardening.conf`) | VPS, 2026-12-10 | Alto (disponibilidade) | Orquestrador + BE | deploys do staging pelo roteiro do `infra/README.md` | aberta |
| P-40 | M3-T8: atalhos **½ POTE / POTE** do sheet de aposta ficam desabilitados: o `Legal` (`03` §3.5) não traz esses valores e o cliente não calcula pote (regra de ouro 1). Opções: o servidor enviar `halfPotTo`/`potTo` no `Legal` (contrato: `03`, schemas, `protocolVersion` se quebrar) ou emendar `05` §4.1 para só ALL-IN. O `BetSheet` já aceita os valores prontos | `03` §3.5, `05` §4.1 | Baixo | BE + ORQ decidem; MOB liga | — | aberta, **sem task** |
| P-41 | M3-T8: validar no aparelho com a rodada 2 da P-35: barra por fase, sheet de aposta **subindo do pé da tela sobre um véu** (cobre a mão: ~270 dp em 360×640 não cabem acima da barra), alvo de toque da revelada, PAGAR/AUMENTAR, recompra, reenvio sem duplicar com a rede cortada. Ícones da barra (`fold`, `check`, `hit`, `stay`, `reveal`, `allin`) ficam para depois do merge da T13 (hoje só texto) | `05` §4.1 | PO | **PO** | gate M3 | aberta |
| P-42 | M3-T9: **aprovação visual do shader** (4 goldens em `mobile/test/features/table/background/goldens/`). Notas do agente: com intensidade 0,35 o tom `deep` quase não aparece (fundo ~`#16302A`); a vinheta fica fraca em retrato (~8% nos cantos); moiré leve do Bayer no `copper`. Ajuste é 1–2 linhas do `.frag` + nota em `05`. Divergência menor: `05` §3.2 pede fallback com `RadialGradient` de vinheta; foi feito `ColoredBox` liso para os goldens MOB-03 não mudarem (emendar `05` ou acrescentar depois). Os goldens do shader dependem do rasterizador de software do `flutter test` (CI Linux = container) | `05` §3.2 | PO | **PO** | merge da M3-T9 | aberta |
| P-43 | M3-T8 (observação sobre a M3-T12): se a reconexão termina antes do `Future.delayed(zero)` do `catch HubInvokeException` no `CommandOutbox`, o erro é relançado em vez de reenviado; a UI mostra "Sem conexão" e o toque pode ter sido aplicado. Ações de jogo se protegem com `STALE_TURN`; o `Rebuy` não tem `turnId` | M3-T12 | Baixo | MOB | — | observação, sem bug visto em aparelho; entra na M3-T17 se o PO aprovar |

## 4. Próximo lote

*Regerado pelo Orquestrador em 2026-12-10, com o lote T8 + T9 + T13 em PR. Vale depois do merge da T8. Segue `AGENTS.md` §7.4.*

| # | Task | Agente | Modelo · effort | Arquivos | Por que pode rodar junto |
|---|---|---|---|---|---|
| 1 | M3-T10: Juice (animações, haptics, SFX) | MOB | Opus 5.5 · medium | `features/table/fx/*`, `core/audio/sfx_service.dart`, `pubspec.yaml` (registro dos SFX) | Caminho crítico: destrava a T15. Depende de T7 (fechada) e T8 (em PR). Se a T13 já estiver na `main`, liga também os ícones da barra (P-41) |
| 2 | M3-T17: Estados terminais e dessincronia (**se o PO aprovar**) | MOB | Sonnet 5.5 · high | `core/lifecycle/*`, `core/net/hub_client.dart` (aditivo), `features/lobby/*`, `features/table/state/*` | Resolve P-32, P-33, P-34 (e olha a P-43); bloqueia a T15. Sem sobreposição com os arquivos da T10. Precisa do OK do PO para entrar no `06` (texto dos estados entra no `05` antes do código) |

**Menos de 3:** só a T10 está no `06` com dependências satisfeitas depois da T8; a T17 aguarda o OK do PO; a T15 depende de T8, T9, T10 e da T17; o M4 aguarda o gate M3.

**Orquestrador recomendado para o próximo lote:** Opus 5.5 · medium (sem gate, sem task de segurança, §7.2).
**Assets a decidir:** nenhum (os 15 SFX da T14 já estão no repo; partículas e fichas vieram no #67).
**Medição do PO:** ≤ 3 ms de GPU do shader (T9) e aprovação visual (P-42); 60 fps da carta (P-21); rodada 2 da P-35 com a P-41.
**Bloqueadas:** T10 (merge da T8); T15 (T8, T9, T10, P-32 e P-33); M4 inteiro.

## 5. Como manter (resumo; a regra completa está em `AGENTS.md` §7.4 e §8)

1. **Todo PR de task** muda a **própria linha** em §2 para `em PR` e acrescenta o número do PR num commit seguinte, na mesma branch. Só a própria linha: PRs paralelos não colidem.
2. **Quem acha uma pendência** (finding do Security, bug do QA, decisão do PO, dívida técnica) acrescenta uma linha em §3 **no PR em que a achou**. Sem PR, é o Orquestrador, no passo 3.
3. **Reconciliação, no início de cada lote**, num PR `chore/status-<AAAA-MM-DD>`:
   - confere o GitHub (`gh api "repos/Samuelz47/Limiar/pulls?state=all&per_page=100"`): PR mergeado → `fechada`;
   - fecha as pendências resolvidas (apaga a linha e cita o PR no changelog do doc de origem);
   - atualiza §1, §4 e a data/base do cabeçalho.
4. Task só vira `fechada` depois do **merge**. `em PR` não destrava dependência (`AGENTS.md` §8.3).
5. Pendência que bloqueia uma task aparece na coluna "Bloqueia" **e** na nota da task em §2.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-06 | D-031 | Criação do `STATUS.md`, com o estado reconstruído a partir dos PRs #1–#41 e dos documentos de revisão | Orquestrador |
| 2026-12-07 | D-031 | Reconciliação: M2-T11 fechada (#45); P-01 sai (#43), P-02 sai (#44, resto em P-14), P-09 fica só com os resíduos (#48); P-10 destravada pelo #49; próximo lote | Orquestrador |
| 2026-12-07 | D-034 | P-10 resolvida: staging no ar (`a628506`), `smoke.sh` 8/8, headless 90 min sem erro (`docs/reports/p10-staging/`); gate M2 verde (passa com o merge); P-16 anotada (deploy sem `ip_range`); P-17 nova (`smoke.sh` aceita `000`) | Orquestrador |
| 2026-12-09 | D-031 | Reconciliação: gate M2 passado (#53); M3-T1 (#54) e M3-T14 (#55) fechadas; P-10 e P-15 saem; P-05 só aguarda verificação do Security; P-18 reduzida (#56); status das tasks M3 refeito; próximo lote | Orquestrador |
| 2026-12-09 | D-035 | P-12 para M3-T2: PO manda o agente baixar as fontes (Pixelify Sans, Silkscreen; OFL 1.1) para `mobile/assets/fonts/`; T2 passa a `a iniciar`; lote T2 + T3 | Orquestrador |
| 2026-12-09 | D-031 | Reconciliação: M3-T2 e M3-T3 fechadas (#58, as duas num PR só); T4, T7, T9 e T13 passam a `a iniciar`; P-12 inclui o shader da T9; P-20 nova (app sem JWT no staging); próximo lote T4 + T7 + T13 | Orquestrador |
| 2026-12-09 | D-037 | P-19 fechada: o PO aprova manter `crimson300`/`paper300` nos usos da tabela mesmo abaixo de AA (piso 3:1; `docs/05` §2.1) | Orquestrador (decisão do PO) |
| 2026-12-09 | D-038 | P-20 vira a M3-T16 (token de tester, revisão do Security) e entra no gate M3; próximo lote T4 + T7 + T16, com a T13 aguardando os sprites do PO | Orquestrador |
| 2026-12-09 | D-031 | Lote T4 + T7 + T16 junto num PR; P-21..P-23 (T7) e P-24 (T16, renumerada de P-21 na junção); contagem do A6 corrigida (3 de 10); próximo lote T5 + T11 + `fix/smoke-status-000` | Orquestrador |
| 2026-12-09 | D-031 | Reconciliação: M3-T4, T7 e T16 fechadas (#60); P-20 sai; lote T5 + T11 + `fix/smoke-status-000` num PR (P-17 e SEC-T16-03 corrigidas); P-28..P-31 novas; próximo lote T6 + T12 + `chore/proxy-ip-range` | Orquestrador |
| 2026-12-09 | D-031 | Reconciliação do #61 e do #62 (T5, T11 e T12 fechadas, P-17 sai, P-16 corrigida: falta o PO reaplicar na VPS); T6 em PR; P-23 e P-31 reduzidas; P-32..P-37 novas; próximo lote T8, com a M3-T17 proposta ao PO | Orquestrador |
| 2026-12-09 | D-041 | Reconciliação do #63 (M3-T6 fechada, T8 passa a `a iniciar`). **P-12 decidida para a M3-T9: a IA escreve o shader**; o PO só aprova o visual e mede a GPU. T9 entra no `06` com a coluna "Arquivos" completa; próximo lote T8 + T9 | Orquestrador (decisão do PO) |
| 2026-12-10 | D-031 | P-24 fechada (smoke com token 8/8 no staging); P-35 rodada 1 (passo 1 ok, resto aguarda M3-T8); P-16 atualizada; P-39 nova (a borda da VPS passou para o `/opt/proxy` do OMNI-Bar) | Orquestrador |
| 2026-12-10 | D-031 | Lote T8 + T9 + T13 (fechamento) em PR (um por task; STATUS do lote atualizado só no PR da T8 para não colidir); P-12, P-22 e P-23 saem; P-40..P-43 novas; ordem de merge T8 → T9 → T13; próximo lote T10 (+ T17 se aprovada) | Orquestrador |
