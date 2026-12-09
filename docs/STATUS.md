# STATUS — Estado vivo do projeto Limiar

> **Dono:** Orquestrador. Este arquivo responde "em que etapa estamos?" sem ninguém precisar ler código. O **plano** (tasks, dependências, DoD) continua em `docs/06-backlog-and-milestones.md`; aqui fica só o **estado**. Em caso de dúvida entre os dois sobre o que está fechado, vale o GitHub: PR mergeado na `main` = task fechada (`AGENTS.md` §8.3).
>
> **Atualizado em:** 2026-12-09 · **Base:** `main` em `9e83be3` (último merge: #56)

## 1. Onde estamos

| | |
|---|---|
| **Milestone atual** | **M3** — App Flutter conectado + design system + shaders + animações (gate M2 passou com o merge do #53) |
| **Gate M2** | ✅ **Passado** (#53: staging no ar, `smoke.sh` 8/8, 90 min de headless sem erro) |
| **Em andamento** | nada aberto. Feitas no M3: T1 (#54) e T14 (#55). Próxima: M3-T3 (§4) |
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
| M3-T2 | Design tokens, `PixelGrid`, fontes | MOB | em andamento | pronta na branch `claude/ecstatic-ritchie-yaj90p` (PR a abrir): tokens, `PixelGrid`/`PixelSnap`/`PixelPanel`/`PixelDigits`, fontes no `pubspec.yaml`, goldens em `artScale` 3/4/6. Achou o P-19 (contraste); spec `05` §2.3 mudou (D-036) |
| M3-T3 | DTOs Dart dos schemas | MOB | em andamento | pronta na branch `claude/ecstatic-ritchie-yaj90p` (PR a abrir): `tools/gen_contracts.sh` + `contracts.g.dart`; 945 eventos e 21 acks das fixtures leem e reserializam iguais; `--check` no CI |
| M3-T4 | `HubClient` + `ServerClock` | MOB | bloqueada | aguarda M3-T3. |
| M3-T5 | `TableStore` | MOB | bloqueada | aguarda M3-T3, T4. |
| M3-T6 | Layout da mesa | MOB | bloqueada | aguarda M3-T2, T5. |
| M3-T7 | `CardWidget` | MOB | bloqueada | aguarda M3-T2. |
| M3-T8 | Barra de ações, sheet de aposta | MOB | bloqueada | aguarda M3-T5, T6. |
| M3-T9 | Shader `felt_waves` | MOB | bloqueada | aguarda M3-T2. |
| M3-T10 | Juice (animações, haptics, SFX) | MOB | bloqueada | aguarda M3-T7, T8. |
| M3-T11 | Lobby | MOB | bloqueada | aguarda M3-T4. |
| M3-T12 | Ciclo de vida e reconexão | MOB | bloqueada | aguarda M3-T4, T5. |
| M3-T13 | Sprites pixel art (42 faltantes) | MOB | bloqueada | aguarda M3-T2. 🎨 **decisão do PO antes de iniciar** (P-12) |
| M3-T14 | SFX (15 arquivos) | MOB | fechada | #55 · GPU do PO (P-12): Stable Audio 3 Small-SFX + `tools/sfx-pipeline/`; 15 `.ogg` (104 KB) escolhidos pelo PO, origem em `mobile/assets/sfx/sources.json`. Registrar no `pubspec.yaml` fica com a M3-T10 |
| M3-T15 | Playtest guiado em staging | QA | bloqueada | aguarda M3-T6..T12 |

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
| M4-T16 | Checklist de release `04` A6 | SEC | aguarda gate | A6: **3 de 8 itens marcados** |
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
| P-12 | **Assets:** M3-T13 (42 sprites): GPU do PO, IA ou placeholders. **M3-T14 decidida: GPU do PO** (Stable Audio 3, `tools/sfx-pipeline/`). **M3-T2 (fontes) decidida: o agente baixa** Pixelify Sans e Silkscreen (OFL, arquivos prontos, nada gerado) | `AGENTS.md` §4 regra 13 | PO | **PO** | M3-T13 | aberta só para a T13 |
| P-13 | **A6:** 5 itens abertos (`CHECK`/UNIQUE na migração, SSV, logs de produção, TLS-only no staging, `/admin/*` só na rede interna) | `docs/04-security-and-qa.md` | — | SEC (M4-T16) | release | aberta, por natureza só fecha no M4 |
| P-14 | **SEC-H40-03** (mensagem que falha no binding não conta no rate limit) e resíduos Info do #46: **SEC-H46-01** (o 4108 duplica o `ErrorDispatchingHubEvent` do SignalR; comentários do filtro e do teste errados), **SEC-H46-02** (4107/4108 gravam a exceção inteira: exceção que sobe do hub não pode montar mensagem com valor do cliente; conferir na amostragem do A6) e **SEC-H46-03** (teste `…_limit_and_filter_live_in_the_global_hub_options` não confere o filtro) | `docs/reviews/fix-hub-hardening-security-review.md`, `docs/reviews/pos-merge-46-47-49-security-review.md` | Info | BE | — | **SEC-H40-01 e SEC-H40-02 fechados**: #46 revisado pós-merge pelo Security (PR #52, §3). O H40-03 vai com a P-03; H46-01/03 entram no mesmo PR que mexer no hub; H46-02 fica na M4-T16 (A6) |
| P-16 | **SEC-I49-01**: a `edge-limiar` (`infra/proxy/docker-compose.yml`) não tem `ip_range`, então o IP fixo do Caddy (`.2`) fica no intervalo dinâmico. Se a api ganhar o `.2` (Caddy recriado enquanto ela reinicia, ou ordem de subida no reboot), o Caddy não sobe e a borda de **todos** os projetos da VPS cai. Sem efeito na confiança do `X-Forwarded-For`: o SEC-T12-06 está **fechado** | `docs/reviews/pos-merge-46-47-49-security-review.md` §5 (PR #52) | Info (disponibilidade) | BE | — | **sem task**. **O staging subiu sem o `ip_range`** (P-10): hoje o Caddy tem o `.2` e a api outro IP, mas o risco vale a partir do primeiro reboot ou recriação do Caddy. Proposta: `chore/proxy-ip-range` (`ip_range: 10.89.10.128/25`, 1 linha) e reaplicar na VPS (recria o Caddy: fora do horário de jogo), antes de pôr outro projeto na VPS |
| P-17 | `infra/smoke.sh`: os checks "negotiate chega na api" e "Upgrade WebSocket chega na api" só conferem `$e == -` (sem cabeçalho da borda), então passam com status `000` (borda inalcançável). Visto na 1ª execução do P-10, antes do certificado sair | `docs/reports/p10-staging/README.md` §2 | Baixo (QA) | BE / QA | — | **sem task**. Correção de 1 linha por check: exigir também `$s != 000` (`fix/smoke-status-000`) |
| P-18 | **Registro comercial na Stability AI** (https://stability.ai/community-license), exigido pela §3 da Stability AI Community License para uso comercial do Stable Audio 3 nos SFX. Licença lida: as saídas são do usuário e não são "Derivative Work" (§4.c.iii, §5), então o app não precisa de NOTICE nem de "Powered by Stability AI"; vale enquanto a receita anual for < US$ 1 milhão | M3-T14 (#55) | PO | **PO** | publicação (não o merge) | aberta: termos aceitos no Hugging Face como uso comercial; falta o registro no site da Stability |
| P-19 | **Contraste abaixo de AA em 3 usos da paleta** (`docs/05` §2.1): `crimson300` ("texto de perigo") sobre `felt900`/`graphite800` dá 4,10:1/3,81:1 e `paper300` ("texto sobre carmesim") sobre `crimson500` dá 3,76:1. Passam só como texto grande (≥ 24 dp, ou ≥ 18,66 dp em negrito: 3:1). O `tokens_test.dart` exige só 3:1 para esses 3 pares e 7:1/4,5:1 para o resto. Nos chips e botões de perigo a UI usa `text100` sobre `crimson500` (5,47:1, `PixelPanelStyle.danger.onFill`) | M3-T2 | Baixo (a11y) | ORQ (aprova mudança de paleta) / MOB | uso do `crimson300` em texto pequeno nas M3-T6/T8 | aberta. Opções: clarear o `crimson300` (ex.: `#E4606F` dá 5,22:1/4,85:1) e trocar o `paper300` do carmesim por `text100`, ou manter a paleta e limitar esses usos a texto grande + ícone |

## 4. Próximo lote

*Regerado pelo Orquestrador em 2026-12-09, depois da decisão das fontes (P-12). Segue `AGENTS.md` §7.4.*

| # | Task | Agente | Modelo · effort | Por que pode rodar junto |
|---|---|---|---|---|
| 1 | M3-T2 — Design tokens, `PixelGrid`/`PixelPanel`/`PixelDigits`, fontes | MOB | Sonnet 5.5 · high | Destrava T6, T7, T9 e T13. Fontes já no repo; lógica densa (goldens, contraste, largura fixa). Escreve em `mobile/lib/app/theme/*`, `mobile/lib/core/pixel/*` e `pubspec.yaml` (bloco `fonts`) |
| 2 | M3-T3 — DTOs Dart dos schemas | MOB | Sonnet 5.5 · low | Destrava T4 → T5 (caminho crítico). Escreve em `mobile/lib/contracts/*` e `tools/gen_contracts.sh`: sem sobreposição com a T2. Se as duas mexerem no `pubspec.yaml`, o conflito é de linhas diferentes (a T2 em `fonts`, a T3 em `dependencies`) |

**Motivo de ter menos de 3:** as demais tasks do M3 dependem da T2 (T6, T7, T9, T13), da T3 (T4) ou de ambas. Só a T2 e a T3 têm dependências fechadas.
**Orquestrador recomendado para este lote:** Sonnet 5.5 · medium (só tasks mecânicas, sem gate, segurança nem mudança de spec, §7.2).
**Assets a decidir:** M3-T13 (42 sprites), P-12. Só importa quando a T2 fechar.
**Bloqueadas:** T4 (T3); T5 (T3, T4); T6 (T2, T5); T7 e T9 (T2); T8 (T5, T6); T10 (T7, T8); T11 (T4); T12 (T4, T5); T13 (T2 e decisão do PO); T15; M4 inteiro.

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
