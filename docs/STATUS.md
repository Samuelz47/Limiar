# STATUS — Estado vivo do projeto Limiar

> **Dono:** Orquestrador. Este arquivo responde "em que etapa estamos?" sem ninguém precisar ler código. O **plano** (tasks, dependências, DoD) continua em `docs/06-backlog-and-milestones.md`; aqui fica só o **estado**. Em caso de dúvida entre os dois sobre o que está fechado, vale o GitHub: PR mergeado na `main` = task fechada (`AGENTS.md` §8.3).
>
> **Atualizado em:** 2026-12-07 · **Base:** `main` em `a628506` (último merge: #52)

## 1. Onde estamos

| | |
|---|---|
| **Milestone atual** | **M2** — SignalR + gerenciador de mesas + timer/AFK |
| **Gate M2** | **Todos os critérios verdes** (P-10 fechada neste PR: staging no ar, `smoke.sh` ok, 90 min de headless sem erro). Passa com o merge; aí o M3 e o M4 abrem |
| **Em andamento** | revisão pós-merge do Security do #46/#47/#49 (`docs/revisao-security-46-47`) e SEC-T12-08 (`fix/proxy-e-dev-token`) |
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

### M2 — Servidor tempo-real · ⏳ em curso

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

### M3 — App Flutter · 🔒 aguarda gate M2

Todas `aguarda gate M2`. Dentro do milestone, a ordem segue a coluna "Depende de" do `06`.

| ID | Task | Ag. | Status | Nota |
|---|---|---|---|---|
| M3-T1 | Scaffold Flutter | MOB | em PR | flavors por `--dart-define` (nativos pendentes), sem rodar Flutter local |
| M3-T2 | Design tokens, `PixelGrid`, fontes | MOB | aguarda gate | 🎨 **fontes: decisão do PO antes de iniciar** (P-12) |
| M3-T3 | DTOs Dart dos schemas | MOB | aguarda gate | precisa das fixtures da M2-T11 |
| M3-T4 | `HubClient` + `ServerClock` | MOB | aguarda gate | |
| M3-T5 | `TableStore` | MOB | aguarda gate | |
| M3-T6 | Layout da mesa | MOB | aguarda gate | |
| M3-T7 | `CardWidget` | MOB | aguarda gate | |
| M3-T8 | Barra de ações, sheet de aposta | MOB | aguarda gate | |
| M3-T9 | Shader `felt_waves` | MOB | aguarda gate | |
| M3-T10 | Juice (animações, haptics, SFX) | MOB | aguarda gate | |
| M3-T11 | Lobby | MOB | aguarda gate | |
| M3-T12 | Ciclo de vida e reconexão | MOB | aguarda gate | |
| M3-T13 | Sprites pixel art (42 faltantes) | MOB | aguarda gate | 🎨 **decisão do PO antes de iniciar** (P-12) |
| M3-T14 | SFX (15 arquivos) | MOB | em PR | #55 · GPU do PO (P-12): Stable Audio 3 Small-SFX + `tools/sfx-pipeline/`; 15 `.ogg` (104 KB) escolhidos pelo PO, origem em `mobile/assets/sfx/sources.json`. Registrar no `pubspec.yaml` fica com a M3-T10 |
| M3-T15 | Playtest guiado em staging | QA | aguarda gate | |

### M4 — Persistência, contas, economia, release · 🔒 aguarda gate M3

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
| P-05 | **SEC-T12-06** (`FORWARDEDHEADERS` no compose), **SEC-T12-08** (`/dev/token` sem flag explícita; entra no A6) | idem | Baixo | BE / SEC | — | **SEC-T12-06 fechado no #49** (sai o `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, a api confia só no IP fixo do proxy; verificação do Security em PR paralelo). **SEC-T12-08 no PR #51**: `/dev/token` exige `Development` + `DevAuth:Enabled`, a flag fora de Development falha a partida e o A6 ganhou item; aguarda o Security |
| P-06 | **SEC-T12-09**: atraso dos bots 2–4 s e preenchimento a 10 s distinguem bot de humano por tempo | idem | Baixo/Info | GD avalia | — | aberta, não bloqueia |
| P-07 | **SEC-T8-03** (cash-out que falha deixa escrow órfão) | `docs/reviews/m2-t8-security-review.md` | Baixo | SEC | — | vai para a **M4-T20** |
| P-08 | **SEC-T8-04** (Matchmaker espera a fila da mesa dentro do próprio loop) e **SEC-T8-05** (casos extras em `WebSocketOnlyTransportTests`) | idem | Baixo / Info | BE / QA | — | **sem task** (T8-04 junto com P-03; T8-05 baixa prioridade) |
| P-09 | Resíduos Info da confirmação do Security (PR #48; SEC-M1-01/02/03/06/07 **fechados**): SEC-P09-01 (`secret` opcional em `BotSeed.Compute`), SEC-P09-02 (`01` §9.1 e `04` A3 divergem do código), SEC-P09-03 (`BOT_FALLBACK` grava a intenção do bot em Warning) | `docs/security/m1-t15-engine-review.md` | Info | BE / GD (texto do `01`) | — | **sem task**: o Orquestrador propõe ao PO uma task de limpeza no M4 (junto com a P-04) |
| P-10 | Confirmar **deploy do staging na VPS**, rodar `smoke.sh` e a rodada de 1 h com clientes headless | gate M2 | PO | **PO** | **gate M2** | **resolvida neste PR** (`docs/reports/p10-staging/README.md`): deploy de `a628506` em `staging.limiar.mastsoft.tech` (proxy compartilhado, D-033), `smoke.sh` 8/8, 90 min de headless sem erro. **Sai da tabela na próxima reconciliação** |
| P-11 | **Busca de marca** "Limiar" (INPI, USPTO, lojas) antes de publicar | `AGENTS.md` (nome) | PO | ORQ (M4-T17) | publicação | aberta |
| P-12 | **Assets:** M3-T2 (fontes), M3-T13 (42 sprites): GPU do PO, IA ou placeholders. **M3-T14 decidida: GPU do PO** (Stable Audio 3, `tools/sfx-pipeline/`) | `AGENTS.md` §4 regra 13 | PO | **PO** | M3-T2, T13 | aberta para T2 e T13 |
| P-13 | **A6:** 5 itens abertos (`CHECK`/UNIQUE na migração, SSV, logs de produção, TLS-only no staging, `/admin/*` só na rede interna) | `docs/04-security-and-qa.md` | — | SEC (M4-T16) | release | aberta, por natureza só fecha no M4 |
| P-14 | **SEC-H40-03** (mensagem que falha no binding não conta no rate limit) e resíduos Info do #46: **SEC-H46-01** (o 4108 duplica o `ErrorDispatchingHubEvent` do SignalR; comentários do filtro e do teste errados), **SEC-H46-02** (4107/4108 gravam a exceção inteira: exceção que sobe do hub não pode montar mensagem com valor do cliente; conferir na amostragem do A6) e **SEC-H46-03** (teste `…_limit_and_filter_live_in_the_global_hub_options` não confere o filtro) | `docs/reviews/fix-hub-hardening-security-review.md`, `docs/reviews/pos-merge-46-47-49-security-review.md` | Info | BE | — | **SEC-H40-01 e SEC-H40-02 fechados**: #46 revisado pós-merge pelo Security (PR #52, §3). O H40-03 vai com a P-03; H46-01/03 entram no mesmo PR que mexer no hub; H46-02 fica na M4-T16 (A6) |
| P-15 | **SEC-T8-07** e **SEC-T8-08**: condições **C1–C4** do Security no DoD da M4-T18 (D-032, #47) | `docs/reviews/m2-t8-security-review.md` §7.4–7.5 | Baixo / Info | ORQ | — | **aprovada pelo Security** (PR #52, `docs/reviews/pos-merge-46-47-49-security-review.md` §4): C1–C4 estão no DoD da M4-T18, a reação ao SEC-T8-07 está na M4-T20 e o SEC-T8-08 (a, d) está na M4-T2. O SEC-T8-08 (b) fica para a revisão C4 (SEC-D47-01, sem pendência). **Sai da tabela na próxima reconciliação** |
| P-16 | **SEC-I49-01**: a `edge-limiar` (`infra/proxy/docker-compose.yml`) não tem `ip_range`, então o IP fixo do Caddy (`.2`) fica no intervalo dinâmico. Se a api ganhar o `.2` (Caddy recriado enquanto ela reinicia, ou ordem de subida no reboot), o Caddy não sobe e a borda de **todos** os projetos da VPS cai. Sem efeito na confiança do `X-Forwarded-For`: o SEC-T12-06 está **fechado** | `docs/reviews/pos-merge-46-47-49-security-review.md` §5 (PR #52) | Info (disponibilidade) | BE | — | **sem task**. **O staging subiu sem o `ip_range`** (P-10): hoje o Caddy tem o `.2` e a api outro IP, mas o risco vale a partir do primeiro reboot ou recriação do Caddy. Proposta: `chore/proxy-ip-range` (`ip_range: 10.89.10.128/25`, 1 linha) e reaplicar na VPS (recria o Caddy: fora do horário de jogo), antes de pôr outro projeto na VPS |
| P-17 | `infra/smoke.sh`: os checks "negotiate chega na api" e "Upgrade WebSocket chega na api" só conferem `$e == -` (sem cabeçalho da borda), então passam com status `000` (borda inalcançável). Visto na 1ª execução do P-10, antes do certificado sair | `docs/reports/p10-staging/README.md` §2 | Baixo (QA) | BE / QA | — | **sem task**. Correção de 1 linha por check: exigir também `$s != 000` (`fix/smoke-status-000`) |
| P-18 | **Registro comercial na Stability AI** (https://stability.ai/community-license), exigido pela §3 da Stability AI Community License para uso comercial do Stable Audio 3 nos SFX. Licença lida: as saídas são do usuário e não são "Derivative Work" (§4.c.iii, §5), então o app não precisa de NOTICE nem de "Powered by Stability AI"; vale enquanto a receita anual for < US$ 1 milhão | M3-T14 (#55) | PO | **PO** | publicação (não o merge) | aberta: termos aceitos no Hugging Face como uso comercial; falta o registro no site da Stability |

## 4. Próximo lote

*Regerado pelo Orquestrador na reconciliação (§5). Segue `AGENTS.md` §7.4.*

| # | Task | Agente | Modelo · effort | Por que pode rodar junto |
|---|---|---|---|---|
| 1 | Revisão pós-merge do Security do #46 (P-14) e do #49 (SEC-T12-06) + aprovação do #47 (P-15) | SEC | Opus 5.5 · high | Revisão obrigatória (Hub e ledger), mergeados sem ela. Escreve em arquivo novo em `docs/reviews/` e só nas linhas P-14/P-15 e na nota da M4-T18 |
| 2 | `fix/proxy-e-dev-token` — P-05: SEC-T12-08 (`/dev/token` só com `DevAuth:Enabled` e só em Development). O SEC-T12-06 já saiu no #49 | BE | Sonnet 5.5 · low | Sem dependências; escreve em `Program.cs`, appsettings, testes do Server, `04` A6 e só na linha P-05 |

**Motivo de ter menos de 3:** o M2 não tem mais tasks; o M3 e as tasks do M4 aguardam o gate M2 (P-10). As pendências sem task (P-03, P-04, P-08, P-09) só entram depois que o PO aprovar uma task no `06`.
**Orquestrador recomendado para este lote:** Opus 5.5 · high (tem revisão do Security, §7.2).
**Assets a decidir:** nenhum. **Bloqueadas:** M3 inteiro até o merge deste PR (gate M2, P-10); M4-T18 (merge depende de C1–C4, P-15).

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
