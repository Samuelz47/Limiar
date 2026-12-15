# STATUS — Estado vivo do projeto Limiar

> **Dono:** Orquestrador. Este arquivo responde "em que etapa estamos?" sem ninguém precisar ler código. O **plano** (tasks, dependências, DoD) continua em `docs/06-backlog-and-milestones.md`; aqui fica só o **estado**. Em caso de dúvida entre os dois sobre o que está fechado, vale o GitHub: PR mergeado na `main` = task fechada (`AGENTS.md` §8.3).
>
> **Atualizado em:** 2026-12-10 · **Base:** `main` em `63e08b5` (último merge: #76)

## 1. Onde estamos

| | |
|---|---|
| **Milestone atual** | **M3** — App Flutter conectado + design system + shaders + animações (gate M2 passou com o merge do #53) |
| **Gate M2** | ✅ **Passado** (#53: staging no ar, `smoke.sh` 8/8, 90 min de headless sem erro) |
| **Em andamento** | **M3-T15 em PR, aguarda o PO no aparelho** (roteiro em `docs/qa/m3-playtest.md`). Feitas no M3: T1 (#54), T14 (#55), T2 e T3 (#58), T4, T7 e T16 (#60), T5 e T11 (#61), T12 (#62), T6 (#63), T8 (#68), T9 (#69), T13 (#70), T17 (#72), T10 (#74), T18 (#76). Resta a T15 (playtest) |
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
| M3-T8 | Barra de ações, sheet de aposta | MOB | fechada | #68 · `ActionBar` por fase (`05` §4.1), `BetSheet` e `RebuySheet`, `PixelSlider`, `ActionController` (um `commandId` por toque, um comando por vez, toast PT-BR por código de erro) e `TableCommands` pelo `CommandOutbox` (reenvio com o mesmo `commandId` testado). `legal: null` ou do tipo errado → nada habilitado; MOB-07 verde; P-23 fechada (toque na escolha da revelada testado). 22 goldens novos; os MOB-03 não mudaram. ½ POTE/POTE desabilitados (P-40). 512 testes. Sonnet 5.5 · high |
| M3-T9 | Shader `felt_waves` | MOB | fechada | #69 · `felt_waves.frag` (esboço de `05` §3.2: grade por ap, Bayer 4×4, 3 tons, vinheta, `uPulse`), `FeltBackground` com os 4 temas por uniforms, para em background e com "Reduzir movimento", fallback `ColoredBox` testado com loader que falha, `RasterBudgetMonitor` (> 12 ms médios congela o tempo). Goldens dos 4 temas com o pixel real do `.frag`; MOB-03 sem mudança. Visual aprovado no merge (P-42 sai). **Falta o PO** medir ≤ 3 ms de GPU (`felt_benchmark.dart`). 454 testes. Opus 5.5 · medium |
| M3-T10 | Juice (animações, haptics, SFX) | MOB | fechada (#74) | branch `m3-t10-juice` · `SfxService` (`audioplayers`, 15 SFX no `pubspec.yaml`), `features/table/fx/*`: `AnimationQueue` (fast-forward > 1,5 s, snapshot limpa sem animar, seu turno fura a fila), `beatFor` puro (gatilhos de `05` §6 conferidos nas 20 fixtures), shake, `uPulse`, fichas voando, faíscas, pop numérico, sorteio do limite, ticks pelo `ServerClock`; ajustes Som/Vibração/Reduzir movimento; ícones da barra (P-41) e botões de som/ajustes no `TableTopBar`. 34 goldens regenerados (12 MOB-03 + 22 da barra, só pelos ícones). 590 testes, CI verde. Pendências P-45..P-50. Opus 5.5 · medium, sem escalonar |
| M3-T11 | Lobby | MOB | fechada | #61 · 3 salas (constante espelhando o `economy.json`, teste de paridade), buy-in MÍN/MEIO/MÁX, JOGAR/CANCELAR/SAIR pelo `HubClient`, erros do ack em PT-BR (`INSUFFICIENT_BALANCE`, `INVALID_BUYIN` e outros), mesa provisória até a T6; `main.dart` só cria o hub em `dev`/`staging` com token. 9 testes novos. Fluxo no staging visto pelo PO em 2026-12-10 no iPhone (lobby → JOGAR → mesa; sem botões de ação até a M3-T8). Sonnet 5.5 · medium |
| M3-T12 | Ciclo de vida e reconexão | MOB | fechada | #62 · `core/lifecycle/`: `LifecycleController` (volta de `paused`/`hidden`: `Resync` da mesa como sonda com prazo de 4 s, sem resposta → `reconnectNow`; relógio renovado com `refreshClock`), banner "Reconectando…" desenhado em código (até o snapshot; volta saudável não pisca; sem ícone, o `wifi_off` é asset), `CommandOutbox` (reenvia o **mesmo `commandId`** dentro dos 60 s), `LifecycleHost` ligado em `limiar_app.dart`. `HubClient` ganhou `reconnectNow()` e `refreshClock()` (aditivos). **MOB-04 e MOB-05 verdes** (servidor falso, tempo falso) + 27 testes novos. **Falta testar em aparelho pelo PO** (P-35). Sonnet 5.5 · high |
| M3-T13 | Sprites pixel art (72) + validador | MOB | fechada | 42 sprites entregues pelo PO (#67). Fechamento no #70: `tools/check_sprites.py` (stdlib, 72 PNGs, 311 KB, 0 erro; `--self-test`; exceções aprovadas no 27cd6ef: ícones 64×64 e `app_icon_32`) no CI, `palette.gpl` (30 cores), `LICENSES.md`, diretórios no `pubspec.yaml`, P-22 (versos `plain`/`diamonds`/`waves` em `shippedBacks`; goldens da carta e os 12 MOB-03 regenerados). Sonnet 5.5 · low |
| M3-T14 | SFX (15 arquivos) | MOB | fechada | #55 · GPU do PO (P-12): Stable Audio 3 Small-SFX + `tools/sfx-pipeline/`; 15 `.ogg` (104 KB) escolhidos pelo PO, origem em `mobile/assets/sfx/sources.json`. Registrar no `pubspec.yaml` fica com a M3-T10 |
| M3-T15 | Playtest guiado em staging | QA | em andamento: **DoD das 50 mãos ✅** (53 `✓`, 0 `✗`, iOS, 2026-12-14/15); faltam os blocos D, F e G do PO e a §6 (o B foi dispensado pelo PO, D-045) | roteiro e registro em `docs/qa/m3-playtest.md`; sonda de sincronia (`SYNC_PROBE=true`, nunca em `prod`) compara o cache com o `Resync` a cada `HandEnded` e mostra `SYNC ✓ ✗ ~` na mesa (`sync_probe.dart`, `HubClient.peekSnapshot`, selo no `lobby_flow.dart`). Fecha quando o PO preencher a §5 e o QA o veredito da §6. Rodada 1 só iOS (P-53) |
| M3-T16 | Token de tester para o staging (`Limiar.MintToken`) | BE | fechada | #60 · P-20, D-038. **Revisão do Security: aprovada, sem veto** (`docs/reviews/m3-t16-security-review.md`; 3 Baixo, 5 Info → P-25..P-27), item do `04` A6 aprovado (D-040, SEC-T16-05). Smoke com token no staging **8/8** em 2026-12-10 (`wss /hubs/table com token: 101`, `Tudo ok.`; P-24 fechada). Opus 5.5 · high |
| M3-T17 | Estados terminais e dessincronia | MOB | fechada | #72 · `05` §4.3 (D-043): `SessionReplaced` e `ClientOutdated` em tela cheia (`TerminalScreen`, só código), `JOGAR AQUI` só por toque (nunca reconecta sozinho), `ClientOutdated` sem botão até haver loja (P-44); `HubClient.notSeated` + `LobbyController` voltam ao lobby com "Você não está mais nessa mesa." (P-33); `LobbyFlow` pede `Resync` quando a mesa não tem snapshot (P-34); `connectionEpoch` no `CommandOutbox` reenvia em vez de relançar quando a conexão foi trocada (P-43). Revisão do Orquestrador pós-merge: regra 1 ok, arquivos dentro do combinado. CI da `main` verde depois do #73. Sonnet 5.5 · high, sem escalonar |
| M3-T18 | Coreografia das cartas | MOB | fechada (#76) | P-48, D-044. `CardWidget` ganha `folded`, `flipDelay`, `bestHand` e `CardOutlinePainter`; `fx/card_choreography.dart`; `fx/saved_glow.dart`; `ringPulseScale` no `TimerRing`; minis do oponente passam a `CardWidget`. Aguarda aparelho (P-51) |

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
| P-35 | M3-T12: **validar em aparelho** (flavor `dev`/`staging` com token, depois da P-24). Roteiro: (1) no seu turno, minimizar 8 s e voltar: anel com o tempo certo, mesa atualizada, sem banner se a rede estava boa; (2) o mesmo com modo avião ligado antes de minimizar e desligado antes de voltar: o banner "Reconectando…" aparece e some depois do snapshot; (3) no turno, modo avião por 20 s: reconecta, snapshot, timer sem salto; (4) cortar a rede no instante de um toque: a ação não duplica (**só vale na UI depois da M3-T8**, que liga o `CommandOutbox`); (5) mesmo usuário em 2º aparelho: o 1º mostra a tela "Sessão em outro aparelho" e só volta com `JOGAR AQUI` (M3-T17, `05` §4.3); (6) fonte do sistema em 130%: o banner não corta o texto. **Rodada 1 (2026-12-10, iPhone 17, iOS 27, release `staging` com token, PR #65):** passo (1) **ok fora do turno** (mesa atualizada, sem banner). Passo (2) com modo avião curto não mostrou o banner, o que é esperado (o WebSocket sobrevive abaixo dos 30 s do `ClientTimeoutInterval` e a volta saudável não pisca): refazer com ~40 s. **Os passos (1)–(3) no turno, (2) com 40 s e (4) esperam a M3-T8**: sem botões o PO leva 2 strikes e sai por AFK (`01` §7) antes de completar. (6) fica para o playtest da M3-T15 | DoD da M3-T12 (MOB-04 e MOB-05 automáticos passam) | PO | **PO** | fechar o gate M3 | aberta, a rodada 2 já pode rodar (M3-T8 na `main`, #68), junto com a P-41 |
| P-36 | M3-T6: **stack do oponente em escala 1, não 2** (`05` §2.3 e §4). No arco de 5 colunas (36 ap em 180 ap), 3 dígitos em escala 2 ocupam 34 ap e os vizinhos encostam (visto no golden). O stack do jogador local segue em escala 2. Proposta: emendar `05` §2.3/§4 para "stack do oponente em escala 1" (D-xxx, fluxo da §6). O documento vence até a emenda | M3-T6 | Baixo | PO decide, ORQ + MOB emendam o `05` | — | aberta |
| P-37 | M3-T6: as posições dos oponentes com **menos de 4 sentados** (mesa esperando jogadores) não estão em `05` §4. Implementado: 1 oponente → topo centro; 2 → topo esquerda e direita; de 3 em diante vale a tabela. Proposta: registrar na tabela de `05` §4 | M3-T6 | Info | MOB + GD | — | aberta |
| P-38 | `chore/ios-runner`: o app ganhou o projeto iOS (`mobile/ios`, bundle `tech.mastsoft.limiar`; `com.limiar.app` já estava registrado na Apple). (a) **Ícone e tela de abertura são os padrões do Flutter (placeholder, regra 13)**: a arte final é decisão do PO; (b) o caminho `Hit, Stay` (vírgula) quebra o script de build do Flutter (`Improperly formatted define flag`): compilar a partir de uma cópia ou worktree sem vírgula; (c) o time de assinatura fica em `ios/Flutter/Signing.xcconfig` (fora do git, cada dev cria o seu); (d) o Android (`mobile/android`) ainda não existe e a M3-T15 pede Android + iOS | `chore/ios-runner` | PO | MOB | (a) release; (d) M3-T15 no Android | aberta |
| P-39 | **A borda da VPS não é mais o `infra/proxy` do Limiar.** Em 2026-12-08 ~23h o OMNI-Bar subiu o próprio proxy em `/opt/proxy` (projeto `vps-proxy`), que tomou 80/443; o `proxy-caddy-1` do Limiar (`/srv/proxy`) parou e o staging ficou ~26 h sem TLS (`tlsv1 alert internal error`). **Correção em 2026-12-10 (com OK do PO):** `limiar.caddy` copiado para `/opt/proxy/sites/`, o Caddy do `vps-proxy` entrou na `edge-limiar` com o `10.89.10.2` (o `KnownProxies` da api), certificado novo emitido, `smoke.sh` 8/8, OMNI-Bar de volta. Backup em `/home/deploy/backup-proxy-20261210-005035`. **Pendente:** (a) a D-033, a regra de ouro 11 e o `infra/README.md` ainda descrevem `/srv/proxy`; decidir qual proxy é o dono da borda e atualizar; (b) o `proxy-caddy-1` parado em `/srv/proxy` disputa 80/443 se alguém subir; (c) `install-site.sh` grava em `/srv/proxy/sites/`. Acesso: SSH como `deploy` (root bloqueado por `00-hardening.conf`) | VPS, 2026-12-10 | Alto (disponibilidade) | Orquestrador + BE | deploys do staging pelo roteiro do `infra/README.md` | aberta |
| P-40 | M3-T8: atalhos **½ POTE / POTE** do sheet de aposta ficam desabilitados: o `Legal` (`03` §3.5) não traz esses valores e o cliente não calcula pote (regra de ouro 1). Opções: o servidor enviar `halfPotTo`/`potTo` no `Legal` (contrato: `03`, schemas, `protocolVersion` se quebrar) ou emendar `05` §4.1 para só ALL-IN. O `BetSheet` já aceita os valores prontos | `03` §3.5, `05` §4.1 | Baixo | BE + ORQ decidem; MOB liga | — | aberta, **sem task** |
| P-41 | M3-T8: validar no aparelho com a rodada 2 da P-35: barra por fase, sheet de aposta **subindo do pé da tela sobre um véu** (cobre a mão: ~270 dp em 360×640 não cabem acima da barra), alvo de toque da revelada, PAGAR/AUMENTAR, recompra, reenvio sem duplicar com a rede cortada. Ícones da barra (`fold`, `check`, `hit`, `stay`, `reveal`, `allin`) entraram na M3-T10 (#74); legibilidade em 12/16 ap fica na P-49 | `05` §4.1 | PO | **PO** | gate M3 | aberta, a rodada 2 já pode rodar (T8 na `main`) |
| P-44 | M3-T17: a tela de `ClientOutdated` não tem botão (`05` §4.3): o app ainda não tem link de loja. Quando houver listagem nas lojas, ganha `ATUALIZAR` (abre a loja) | `05` §4.3 | Info | MOB | release (publicação nas lojas) | aberta, sem task (entra junto da publicação) |
| P-45 | M3-T10: os ajustes **Som / Vibração / Reduzir movimento não persistem** entre aberturas do app (ficam em memória; nenhum pacote de persistência entrou sem decisão). Opções: `shared_preferences` no app ou o perfil do servidor (M4) | #74 | Baixo | ORQ decide, MOB liga | — (decidir antes da M4) | aberta, sem task |
| P-46 | M3-T10: `sfx_ui` só toca nos botões de som e ajustes da mesa; falta ligar nos botões do lobby (`features/lobby/*` era da T17 no lote). O `SfxService` já está pronto para isso | #74 | Info | MOB | — | aberta, sem task (cabe em qualquer task do lobby) |
| P-47 | M3-T10: `sfx_purchase` registrado e testado, mas o gatilho (loja e recompensas) só nasce na M4 | #74 | Info | MOB | — | aberta, entra na task da loja/recompensas da M4 |
| P-49 | M3-T10: **validar no aparelho** (junto com a rodada 2 da P-35/P-41): SFX no Android e no iOS (modo silencioso respeitado, música de outro app não pausa), pitch por `setPlaybackRate` natural nos dois, latência do `lowLatency`, intensidade dos haptics, legibilidade dos ícones de 64 px reduzidos a 12/16 ap | #74 | PO | **PO** | gate M3 | aberta |
| P-50 | M3-T10: o shake e o som de estouro e o "SALVO!" disparam pela **soma local da própria mão** contra `L` (`05` §5.2 manda assim: "sua soma local > L"), não por um campo do servidor. É só cosmético (o resultado do estouro continua vindo do servidor no showdown), mas a regra de ouro 1 lista "estouro" entre o que o cliente não calcula. O Security deve dizer se aceita ou se o servidor manda um sinal explícito (junto com a P-28) | #74, `05` §5.2 | Info | SEC + BE (`03`) | — | aberta, sem task |
| P-51 | M3-T18: **validar a coreografia no aparelho** (junto da rodada 2 da P-35/P-41/P-49): desistir (deslize + apagar), flip escalonado na revelação e no showdown, borda dourada e subida da melhor mão, contorno do "SALVO!" e pulso do anel nos 3 s finais; 60 fps com 6 jogadores × 5 cartas agora que os minis são `CardWidget` (5 controllers por carta; mede junto da P-21); o `Transform.scale` do anel com `FilterQuality.none` mantém o pixel nítido? | #T18 | PO | **PO** | gate M3 | aberta |
| P-52 | M3-T18: o **anel do timer não segue `05` §5.2** em dois pontos (fora do escopo da T18, só o pulso entrou): as cores saem por fração do turno (`gold300` → `amber500` em ≤ 3 s → `crimson300` em ≤ 1,5 s de uma janela de 10 s) e não por segundos (≤ 5 s `amber500`; ≤ 3 s `crimson500`), e o anel é o perímetro em pixels, não "24 segmentos". Decidir: corrigir o código ou emendar `05` §5.2 (D-xxx) | M3-T18 | Baixo | MOB + PO | — | aberta, **sem task** (cabe na T15 se o playtest incomodar) |
| P-53 | M3-T15: o `06` pede o playtest em **Android + iOS**, mas `mobile/android` não existe (P-38d). Criar o runner (`flutter create --platforms=android`) gera ícone e tela de abertura padrão do Flutter, que são asset (regra de ouro 13). **PO decide:** (a) placeholder padrão, como no iOS (P-38a); (b) arte própria (GPU do PO ou IA); depois o MOB cria o runner e a rodada 2 do `docs/qa/m3-playtest.md` roda no Android | `06` M3-T15, P-38d | Médio (gate M3) | **PO** decide, MOB cria | parte Android da M3-T15 (gate M3) | aberta, **sem task** (cabe num `chore/android-runner`) |
| P-54 | M3-T15 (bug 1): **SAIR DA MESA ocupa a barra de ações inteira** fora da mão (depois de desistir, fim da mão, esperando jogadores), no lugar de DESISTIR/PAGAR e sem confirmação. Um toque atrasado ou repetido tira o jogador da mesa (aconteceu no playtest). Proposta: botão menor fora da zona da barra, ou confirmação (`05` §4.1) | `docs/qa/m3-playtest.md` §5.4 | Médio | MOB (UX) + ORQ (`05`) | — | aberta, sem task |
| P-55 | M3-T15 (bug 2): na escolha da carta revelada a tira de status diz "AGUARDANDO OS OUTROS JOGADORES" enquanto é o próprio jogador quem precisa escolher; MOSTRAR fica apagado sem dica de tocar numa carta | `docs/qa/m3-playtest.md` §5.4 | Baixo | MOB | — | aberta, sem task |
| P-56 | M3-T15 (bug 3, G5): na sala Novato os bots vão **all-in em quase toda mão** (potes de 1000–5000 com ante 10). Rodar o simulador e revisar os perfis em `bots.json` | `docs/qa/m3-playtest.md` §5.4 | Médio (balanceamento) | GD | sensação de jogo (G5) | aberta, sem task |
| P-57 | **Assets (playtest, D-045): ícones dos botões, o PO gera na própria GPU.** Novos (64×64, pixel art, paleta `palette.gpl`, fundo transparente, como os da M3-T13): `bet` (APOSTAR/AUMENTAR), `call` (PAGAR), `leave` (SAIR DA MESA/SAIR), `confirm` (CONFIRMAR), `rebuy` (RECOMPRAR), `half_pot` (½ POTE), `pot` (POTE). Refazer: `settings`, `fold` (hoje parece um verso de carta), `reveal`, `check` (PASSAR). Total: 11 PNGs em `mobile/assets/sprites/icons/` | anotações do PO (playtest) | Baixo | **PO** entrega, MOB integra | M3-T19 (parte dos ícones) | aberta, aguarda os arquivos |
| P-58 | **Assets (D-045): ícone do app e tela de abertura no iOS e no Android, o PO gera.** Entregar 1 PNG mestre 1024×1024 sem transparência (ícone; pode ser o `brand/app_icon_32.png` refeito/ampliado) + 1 PNG 432×432 com transparência (primeiro plano do ícone adaptativo do Android, arte dentro do círculo central de 288 px) + cor de fundo (hex da paleta) para o adaptativo e para a tela de abertura. O MOB gera os tamanhos (`AppIcon.appiconset`, `mipmap-*`), cria o runner Android e a tela de abertura. Substitui P-38a e P-53 | P-38a, P-53 | Médio (gate M3: Android) | **PO** entrega, MOB integra | parte Android da M3-T15 | aberta, aguarda os arquivos |
| P-59 | Playtest: **separar as cartas à mostra das cartas na mão** do jogador local (hoje a revelada só ganha um ponto embaixo). Emendar `05` §4 antes do código | anotações do PO | Médio | MOB + ORQ (`05`) | — | aberta → M3-T19 |
| P-60 | Playtest: **mostrar quanto cada um apostou na rodada** junto do assento. Sem mudança de contrato: o `Seat` já traz `roundContrib` (o cliente só exibe, não calcula). Emendar `05` §4 | anotações do PO | Médio | MOB + ORQ (`05`) | — | aberta → M3-T19 |
| P-61 | Playtest: **destaque visual do vencedor da mão além das moedas** (hoje: melhor mão sobe 4 ap com borda dourada, E4). Ex.: brilho/coroa (`icons/crown`) no avatar e o valor ganho em destaque. Emendar `05` §5 | anotações do PO | Baixo | MOB + ORQ (`05`) | — | aberta → M3-T19 |

## 4. Próximo lote

*Regerado em 2026-12-10, com a T18 fechada (#76) e a T15 em PR. Segue `AGENTS.md` §7.4.*

Nenhuma task de código candidata: a T15 (última do M3) espera o **PO no aparelho** (`docs/qa/m3-playtest.md`) e o M4 inteiro espera o gate M3.

| # | Item | Quem | Modelo · effort | Arquivos | Nota |
|---|---|---|---|---|---|
| 1 | Playtest rodada 1 (iOS): blocos A–G do `docs/qa/m3-playtest.md` | **PO** (+ ORQ e GD no bloco G) | — | `docs/qa/m3-playtest.md` §5 | Fecha P-21, P-35, P-41, P-49 e P-51 junto |
| 2 | `chore/android-runner` (P-53) | MOB | Sonnet 5.5 · low | `mobile/android/**` | Só depois da decisão de asset do PO (regra 13) |

**Orquestrador recomendado para o próximo lote:** Opus 5.5 · high (fechamento da T15 = gate M3, §7.2).
**Assets a decidir:** P-53 (ícone e tela de abertura do Android: placeholder padrão do Flutter, GPU do PO ou IA).
**Bloqueadas:** M4 inteiro (gate M3).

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
| 2026-12-10 | D-031 | Reconciliação: M3-T8 (#68), T9 (#69) e T13 (#70) fechadas; P-42 sai (visual aprovado no merge); M3-T17 aprovada pelo PO (D-042) e entra; P-32..P-34 e P-43 na T17; lote T10 + T17 em andamento | Orquestrador |
| 2026-12-10 | D-031 | Reconciliação: #73 (goldens da barra depois do #70) e M3-T17 (#72) fechadas; P-32, P-33, P-34 e P-43 saem; P-44 nova (`ClientOutdated` sem botão até haver loja); P-35 passo 5 atualizado; a T15 só aguarda a T10 | Orquestrador |
| 2026-12-10 | D-031 | M3-T10 em PR (#74, CI verde); P-41 reduzida; P-45..P-50 novas (ajustes sem persistência, `sfx_ui` no lobby, `sfx_purchase` na M4, coreografia das cartas, validação no aparelho, estouro cosmético pela soma local); próximo lote: M3-T18 proposta ao PO, depois a T15 | Orquestrador |
| 2026-12-10 | D-031 | M3-T18 aprovada pelo PO e pronta na branch (D-044, P-48 corrigida); P-51 (validar no aparelho) e P-52 (cores do anel × `05` §5.2) novas; a T15 passa a depender da T18 | Orquestrador |
| 2026-12-10 | D-031 | M3-T18 fechada (#76, P-48 sai); M3-T15 em PR (roteiro + sonda de sincronia), aguarda o PO no aparelho; P-53 nova (runner Android = decisão de asset); próximo lote | QA & Simulador |
| 2026-12-15 | D-031 | M3-T15 rodada 1 (iOS): DoD das 50 mãos verde (53 `✓`, 0 `✗`); P-54..P-56 novas; faltam os blocos B, D, F e G do PO | Orquestrador |
| 2026-12-15 | D-045 | Decisões do PO depois do playtest: bloco B (reconexão em aparelho, P-35) dispensado do gate M3, fica a cobertura do MOB-04/05; ícones dos botões e ícone/tela de abertura do app (iOS e Android) produzidos pelo PO (P-57, P-58; P-38a e P-53 passam a eles); anotações do playtest viram P-59..P-61; task proposta M3-T19 | Orquestrador (decisão do PO) |
