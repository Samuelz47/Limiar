# 06 — Backlog e Milestones (MVP v1.0)

> Dono: **Orquestrador**. Cada task é atômica: 1 agente responsável, 1 modelo sugerido, arquivos delimitados e um DoD verificável (de preferência um ID de teste de `04`). Uma task só fecha com o DoD **todo** verde no CI ou com evidência anexada.

**Legenda de agentes** (`AGENTS.md` §2): `ORQ` Orquestrador · `GD` Game Designer & Economista · `BE` Backend & Engine Dev · `MOB` Mobile & Game Feel Dev · `QA` QA & Simulador · `SEC` Security & Anti-Cheat.

**Modelo · effort**: sugestão inicial conforme `AGENTS.md` §7.3 (Opus/Sonnet = Claude Opus 5.5 / Sonnet 5.5; Fable não é usado). Subtarefas de leitura (buscar arquivos, rodar testes, ler logs) vão para subagentes Haiku 5.5 dentro da task. Se precisar escalonar, siga a escada de §7.3 e registre no Relatório de Fechamento (§7.4).

**Regras do backlog:**
1. Milestones são **sequenciais**. Um milestone só começa quando o gate do anterior estiver verde. Dentro dele, tasks sem dependência entre si podem rodar em paralelo.
2. A coluna "Depende de" lista dependências **dentro** do milestone. Toda task depende implicitamente do gate anterior.
3. "Arquivos" indica a área de escrita da task. Duas tasks paralelas nunca escrevem nos mesmos arquivos.
4. Uma task que exige mudança de spec para antes e segue o fluxo de `AGENTS.md` §6.
5. Toda task começa numa branch criada a partir da `main` e termina num PR para o PO aprovar (`AGENTS.md` §8). Uma dependência só conta como fechada depois do merge.
6. Ao fechar qualquer task, o Orquestrador publica o Relatório de Fechamento (`AGENTS.md` §7.4) com até 3 tasks paralelas e o modelo do Orquestrador para o lote.
7. **Assets (`AGENTS.md` §4, regra 13):** task que gere ou altere imagem, sprite, ícone, áudio/SFX, fonte ou outro asset binário (hoje: M3-T2 fontes, M3-T13, M3-T14 e qualquer task com arte nova) só inicia depois de o PO decidir como produzi-lo: GPU dele, IA ou placeholders. O agente pergunta antes de começar.
8. **Plano × estado:** este arquivo é o **plano** e não registra o que já foi feito. O estado (task `fechada`/`em PR`/`a iniciar`, gates e pendências abertas) vive em `docs/STATUS.md`, atualizado em todo PR de task (`AGENTS.md` §8). Uma pendência de `STATUS.md` que bloqueia uma task tira a task do próximo lote.

```
M1 Motor puro ──gate──► M2 Servidor tempo-real ──gate──► M3 App Flutter ──gate──► M4 Persistência, contas, economia, release
(sem rede, sem banco)    (carteira/auth em memória)     (contra staging do M2)    (troca memória → PostgreSQL)
```

---

## M1 — Motor C# puro + Side Pots + Bots + Testes

**Objetivo:** `Limiar.Engine` e `Limiar.Bots` completos, determinísticos e provados pelo simulador. Sem ASP.NET, sem banco, sem rede.

| ID | Agente | Modelo · effort | Task | Arquivos | Depende de | Critério de aceitação (DoD) |
|---|---|---|---|---|---|---|
| M1-T1 | BE | Sonnet · low | Scaffold da solution e do CI | `backend/Limiar.sln`, `backend/Directory.Build.props`, `backend/src/Limiar.Engine/`, `backend/src/Limiar.Bots/`, `backend/tests/Limiar.Engine.Testing/`, `backend/tests/Limiar.Engine.Tests/`, `backend/tests/Limiar.Bots.Tests/`, `.github/workflows/ci-backend.yml` | — | `dotnet build` e `dotnet test` verdes no CI; net10.0, `Nullable` e `TreatWarningsAsErrors` ligados; teste de arquitetura: `Limiar.Engine` com zero `PackageReference` |
| M1-T2 | BE | Sonnet · medium | Cartas, baralho e RNG | `Engine/Cards/*`, `Engine/Rng/*`, `Engine.Testing/SeededRandomSource.cs`, `Engine.Testing/RiggedDeckProvider.cs` | T1 | DECK-01, DECK-02, LIM-01 verdes; `SeededRandomSource` existe **só** em `Engine.Testing` |
| M1-T3 | BE | Opus · medium | `HandState`, comandos, eventos e fase `Dealing` (ante, limite, distribuição, escolha da revelada com timeout) | `Engine/Hand/*`, `Engine/Events/*` | T2 | DEAL-01, REV-01, REV-02, REV-03, BET-10 (parte do ante) verdes; `Apply` é puro (o mesmo input dá o mesmo output, teste com 1.000 seeds) |
| M1-T4 | BE | Opus · high | Rodadas de aposta no-limit (`LegalActions`, `BettingRound`, aposta não paga, rodada pulada) | `Engine/Betting/*` | T3 | BET-01..BET-09 verdes; 100% de cobertura de linhas em `Betting/` |
| M1-T5 | BE | Sonnet · high | Fase `HitOrStay` (voltas, all-in participa, baralho vazio) | `Engine/Hand/HitOrStayPhase.cs` | T3 | HIT-01..HIT-05 verdes |
| M1-T6 | BE | Opus · high | `PotBuilder` e `PotDistributor` (níveis de all-in, merge, ficha ímpar) | `Engine/Pots/*` | T1 | POT-01..POT-06 verdes (exemplos de `01` §10 literais); 100% de cobertura em `Pots/` |
| M1-T7 | BE | Sonnet · medium | `HandRanker` e showdown (válida > estourada; maior soma; mais cartas; divide) | `Engine/Showdown/*` | T1 | RANK-01..RANK-05 verdes, incluindo a regra D-004 revisada (todos estourados → maior soma) |
| M1-T8 | BE | Opus · high | `TableEngine` puro: assentos, botão, mínimo de 4, strikes AFK atravessando mãos, entrar/sair/recompra, cleanup | `Engine/Table/*` | T3, T4, T5 | AFK-01..AFK-05 e CASH-01..CASH-04 verdes no nível do engine (sem rede) |
| M1-T9 | BE | Opus · high | `SeatView`: projeção pura por assento (base dos bots e do Projector) | `Engine/Projection/*` | T3 | Teste: para todo estado gerado por 10.000 seeds, a `SeatView` do assento S não contém valor de carta fechada de outro assento |
| M1-T10 | GD | Sonnet · medium | Parâmetros dos bots | `backend/src/Limiar.Server/config/bots.json` (esquema + valores de `01` §9.3) | — | JSON validado por schema; os valores batem 1:1 com as tabelas de `01` §9.3 (revisado por QA) |
| M1-T11 | BE | Opus · medium | `BotPolicy.Decide` stateless (3 perfis, `P_bust`, `H`, ε) | `Limiar.Bots/*` | T9, T10 | BOT-01..BOT-04 verdes; política lê os parâmetros de `bots.json` |
| M1-T12 | QA | Opus · medium | Simulador bot-vs-bot com invariantes INV-01..INV-11 e `sim-report.json` | `backend/tests/Limiar.Simulator/*` | T6, T7, T8, T11 | 10.000 mãos × 5 seeds com 0 violações e `chips.delta = 0` em < 60 s no CI; mesma seed → relatório idêntico byte a byte; falha grava `failure-<seed>-<hand>.json` |
| M1-T13 | QA | Sonnet · high | Testes de propriedade (FsCheck): sequências aleatórias de ações legais e ilegais | `backend/tests/Limiar.Engine.Tests/Properties/*` | T4, T5, T6 | 10.000 casos por propriedade; ação ilegal nunca altera o estado; INV-01/03/04 sempre válidas |
| M1-T14 | GD | Sonnet · medium | Balanceamento dos perfis pelo simulador | `config/bots.json`, `docs/01-game-design.md` (se mudar threshold) | T12 | `|netPerHandInAntes|` ≤ 1,5 para os 3 perfis na média de 5 seeds (D-022); mudanças registradas no changelog de `01` |
| M1-T15 | SEC | Opus · high | Revisão do engine (RNG, `SeatView`, ausência de dados ocultos em eventos públicos) | — (review) | T2, T9 | Findings Crítico/Alto = 0; aprovação registrada no PR |

**Gate M1:** T1–T15 fechadas; CI do backend verde; cobertura do engine ≥ 90% (100% em `Betting/`, `Pots/`, `Showdown/`).

---

## M2 — SignalR + Gerenciador de Mesas + Timer/AFK

**Objetivo:** servidor tempo-real jogável por clientes headless. A carteira e a autenticação são **em memória / dev** atrás de interfaces (`IWalletService`, `IEscrowStore`, `ITokenIssuer`), trocadas por PostgreSQL no M4 sem mudar o hub.

| ID | Agente | Modelo · effort | Task | Arquivos | Depende de | Critério de aceitação (DoD) |
|---|---|---|---|---|---|---|
| M2-T1 | BE | Sonnet · medium | Scaffold do `Limiar.Server`: DI, loaders de `economy.json` e `bots.json`, `/health`, Dockerfile, token de dev (`POST /dev/token`, só no ambiente `Development`) | `backend/src/Limiar.Server/Program.cs`, `Server/config/*`, `backend/Dockerfile` | — | Container sobe com < 150 MB de RSS ocioso; `/dev/token` retorna 404 fora de `Development` (teste) |
| M2-T2 | BE | Sonnet · medium | `Limiar.Contracts`: DTOs públicos/privados, envelope, `CommandAck`, códigos de erro, geração de JSON Schema | `backend/src/Limiar.Contracts/**` | — | Schemas gerados em `Contracts/schemas/*.json` no build; teste de arquitetura `Public` ↛ `Private`; `HiddenCardDto` sem propriedade `Value` (reflexão) |
| M2-T3 | BE | Opus · high | `TableActor` (Channel com leitor único), `TurnScheduler` (timeout por `turnId`), agendamento de bots (2–4 s), `IClock` | `Server/Tables/*` | T1 | Com `FakeClock`: timeout dispara em 10.000 ms; `TurnTimeout` antigo é ignorado (AFK-05); bot age entre 2.000 e 4.000 ms; 0 locks no estado da mesa |
| M2-T4 | BE | Opus · high | `Projector` + `EventRouting` (grupo × individual por tipo de evento) | `Server/Projections/*` | T2, T3 | PROJ-01..PROJ-05 verdes no nível de frame serializado (JSON exato que iria para o fio, 6 assentos via `TableActor`); tabela `EventRouting` coberta por teste (todo tipo de evento mapeado); `ProjectingEventSink : ITableEventSink` entrega frames a `IFrameDispatcher` (D-023) |
| M2-T5 | BE | Opus · medium | `TableHub`: comandos, ack, idempotência por `commandId` (60 s), validação estrita de JSON, rate limit, `pv` | `Server/Hubs/*` | T2, T3 | HUB-01, HUB-02, HUB-03 verdes; `CLIENT_OUTDATED` testado. Hub fala com mesas/matchmaking só pela porta `ITableGateway` (em `Hubs/`, fake nos testes; D-023) |
| M2-T6 | BE | Opus · medium | `ConnectionRegistry`, snapshot automático na reconexão, `SessionReplaced` | `Server/Hubs/ConnectionRegistry.cs`, `Server/Hubs/SignalRFrameDispatcher.cs`, `Server/Hubs/TableGateway.cs`, `Server/Tables/SnapshotBuilder.cs`, `Program.cs` | T4, T5, T7 | PROJ-06 e HUB-04 verdes; integração (D-023): `IFrameDispatcher` sobre SignalR, `ITableGateway` sobre `Matchmaker`/`TableRegistry`, DI em `Program.cs`; PROJ-01 e PROJ-02 repetidos ponta a ponta com 6 clientes SignalR reais |
| M2-T7 | BE | Opus · medium | `Matchmaker` (salas, preenchimento com bots após 10 s até 4, nunca 5ª/6ª vaga, troca bot → humano no cleanup, exclusão por `device_hash`/IP) com `InMemoryWalletService` e `InMemoryEscrowStore` | `Server/Matchmaking/*`, `Server/Wallet/InMemory*.cs` | T3 | Testes de integração: 1 humano → +3 bots em 10 s ± 100 ms; mesa com 4 humanos não recebe bot; 2 contas com mesmo `device_hash` não sentam juntas |
| M2-T8 | BE | Opus · high | Fluxos de sair, recompra, remoção AFK com cash-out para a carteira em memória | `Server/Tables/TableActor.Cash.cs` | T6, T7 | AFK-03 e CASH-01..04 verdes via hub; INV-02 válida com a carteira em memória |
| M2-T9 | BE | Sonnet · low | Modo drain (`POST /admin/drain`, só na rede interna) | `Server/Api/AdminEndpoints.cs` | T7 | Teste: após o drain, nenhum novo assento; mesas fecham no próximo cleanup; todos recebem `ServerNotice DRAINING` |
| M2-T10 | QA | Sonnet · medium | Cliente headless (`Limiar.HeadlessClient`, joga com `BotPolicy` via SignalR) + INV-12 no simulador | `backend/tests/Limiar.HeadlessClient/*`, `Simulator/ProjectionChecks.cs` | T6, T14 | 50 clientes headless jogam 500 mãos em staging local sem erro; INV-12 verde em 10.000 mãos |
| M2-T11 | QA | Sonnet · low | Gravação de fixtures de frames (`.jsonl` por assento) de 20 mãos variadas para o Mobile | `backend/tests/fixtures/frames/*.jsonl` | T10 | Cobre W.O., side pot, estouro, todos estourados, baralho vazio, AFK, reconexão; documentado em `fixtures/README.md` |
| M2-T12 | SEC | Opus · high | Revisão de Projections, Hub e rate limit + captura manual de frames por fase | — (review) | T4, T5, T6, T14 | Findings Crítico/Alto = 0; os 3 primeiros itens do checklist `04` A6 marcados (o 4º, `CHECK (balance >= 0)` na migração, só existe com PostgreSQL e fica na M4-T16; D-026) |
| M2-T13 | BE | Sonnet · medium | `infra/docker-compose.yml` (api + caddy), deploy em staging na VPS | `infra/docker-compose.yml`, `infra/Caddyfile` | T1 | `wss://staging.<dominio>/hubs/table` acessível com TLS; só WebSocket (sem long polling) |
| M2-T14 | BE | Opus · high | Código da D-024: `AllInAmount` `long?`, `TableSnapshot.reveal` (`RevealWindowDto`/`RevealChoiceDto`), schemas regenerados, `Projector` sem `?? 0` e montando `reveal` | `backend/src/Limiar.Contracts/**`, `Server/Projections/*`, `Server/Tables/SnapshotBuilder.cs` | T6, D-024 | PROJ-07 verde; caso BET-05 projeta `allInAmount: null`; `SchemaTests`/`RoundTripTests` verdes; PROJ-01..06 continuam verdes |

**Gate M2:** T1–T14 fechadas; PROJ-01..07 e HUB-01..04 verdes; staging no ar com clientes headless jogando 1 h sem erro.

---

## M3 — App Flutter conectado ao SignalR, com Design System, Shaders e Animações

**Objetivo:** mesa jogável de ponta a ponta contra bots no staging do M2, já com a identidade visual e o game feel de `05`. O lobby usa a lista de salas fixa do `economy.json` (endpoint REST real no M4).

| ID | Agente | Modelo · effort | Task | Arquivos | Depende de | Critério de aceitação (DoD) |
|---|---|---|---|---|---|---|
| M3-T1 | MOB | Sonnet · low | Scaffold: Flutter stable, retrato travado, flavors `dev`/`staging`/`prod`, lints, CI | `mobile/pubspec.yaml`, `mobile/lib/main.dart`, `mobile/analysis_options.yaml`, `.github/workflows/ci-mobile.yml` | — | `flutter analyze` sem warnings e `flutter test` verde no CI; o app não gira para paisagem |
| M3-T2 | MOB | Sonnet · high | Design tokens + `PixelGrid`/`PixelSnap` + `PixelPanel` + `PixelDigits` + fontes empacotadas | `mobile/lib/app/theme/*`, `mobile/lib/core/pixel/*`, `mobile/assets/fonts/*` | T1 | Goldens de `PixelPanel`/`PixelDigits` em `artScale` 3, 4 e 6; contraste dos pares de `05` §2.1 validado por teste; `PixelDigits` com largura fixa |
| M3-T3 | MOB | Sonnet · low | DTOs Dart gerados dos JSON Schemas do M2 | `mobile/lib/contracts/*`, `tools/gen_contracts.sh` | T1 | Todos os payloads de `03` §3 desserializam as fixtures do M2-T11 sem erro |
| M3-T4 | MOB | Opus · medium | `HubClient` (conexão com JWT de dev, backoff, envelope, gap → `Resync`) + `ServerClock` | `mobile/lib/core/net/hub_client.dart`, `mobile/lib/core/time/server_clock.dart`, `mobile/lib/app/flavor.dart` | T3 | MOB-01 e MOB-02 verdes; o JWT vem de `--dart-define=ACCESS_TOKEN` (token de tester da M3-T16) e **só os flavors `dev` e `staging` o leem**: o `prod` o ignora (teste) |
| M3-T5 | MOB | Opus · medium | `TableStore` (Riverpod): aplica eventos sobre o snapshot, seletores por assento | `mobile/lib/features/table/state/*` | T3, T4 | Reproduz as 20 fixtures `.jsonl` e chega a um estado igual ao snapshot final de cada uma |
| M3-T6 | MOB | Sonnet · high | Layout da mesa (wireframe de `05` §4) para 4/5/6 jogadores, safe areas | `mobile/lib/features/table/layout/*` | T2, T5 | MOB-03 verde (goldens 360×640 e 430×932, escala de texto 1,0 e 1,3); botões nos 35% inferiores |
| M3-T7 | MOB | Opus · medium | `CardWidget`: face e verso em sprite HD (`05` §2.4 e §3.3, D-019; mini com `PixelDigits` no canto), idle, mola, flip, seleção e tilt `Matrix4` | `mobile/lib/features/table/widgets/card_*.dart` | T2 | Parâmetros idênticos a `05` §5.1 (constantes em `motion.dart`); goldens da carta em `artScale` 4, 6 e 8 (decide a escala não inteira de `05` §2.4); 60 fps em profile mode com 6 jogadores × 5 cartas no aparelho de referência |
| M3-T8 | MOB | Sonnet · high | Barra de ações por fase + sheet de aposta + escolha da revelada + Puxar/Parar | `mobile/lib/features/table/widgets/action_bar*.dart`, `bet_sheet.dart` | T5, T6 | Botões habilitados só pelo `legal` do servidor (teste com `legal: null` → nada habilitado); MOB-07 verde |
| M3-T9 | MOB | Opus · medium | Shader `felt_waves.frag` + temas por uniforms + fallback | `mobile/shaders/felt_waves.frag`, `mobile/lib/features/table/background/*` | T2 | ≤ 3 ms de GPU no aparelho de referência (DevTools); para em background; fallback testado forçando falha de carregamento |
| M3-T10 | MOB | Opus · medium | Juice: fila de animação com fast-forward, pop numérico, fichas voando, screen shake, partículas, haptics, `SfxService` | `mobile/lib/features/table/fx/*`, `mobile/lib/core/audio/sfx_service.dart` | T7, T8 | Fast-forward > 1,5 s testado; "Reduzir movimento" e "Vibração" desligam o que `05` §5.5 manda; os 15 SFX tocam nos gatilhos de `05` §6 |
| M3-T11 | MOB | Sonnet · medium | Lobby (salas do `economy.json`), entrar/cancelar matchmaking, sair da mesa | `mobile/lib/features/lobby/*` | T4 | Fluxo Lobby → mesa → sair funciona no staging; erros `INSUFFICIENT_BALANCE`, `INVALID_BUYIN` exibidos |
| M3-T12 | MOB | Sonnet · high | Ciclo de vida: background/foreground, banner "reconectando", snapshot | `mobile/lib/core/lifecycle/*` | T4, T5 | MOB-04 e MOB-05 verdes |
| M3-T13 | MOB | Sonnet · medium | Sprites pixel art (72 arquivos de `05` §3.3) + `palette.gpl` + validador. **Já no repo (D-019):** 16 faces, 6 versos (`constellation`, `stained_glass`, `matte_gold` + mini) e 8 avatares. Faltam 42: versos `plain`, `diamonds`, `waves` (+ mini), fichas, ícones, borda da mesa, partículas e marca. O agente entrega placeholders válidos + validador; a arte final pode exigir artista humano | `art/*`, `mobile/assets/sprites/**`, `mobile/assets/palette.gpl`, `tools/check_sprites.py`, `mobile/assets/LICENSES.md` | T2 | `check_sprites.py` verde no CI (paleta, dimensões, alpha binário, nomes = SKUs); < 600 KB no total |
| M3-T14 | MOB | Sonnet · low | SFX originais (15 arquivos). Decisão do PO (P-12): gerados na GPU do PO com Stable Audio 3 Small-SFX pelo pipeline `tools/sfx-pipeline/` (prompts, seeds e commit do modelo versionados); a curadoria final é humana | `tools/sfx-pipeline/**`, `mobile/assets/sfx/*`, `mobile/assets/LICENSES.md` | — | Formato e tamanhos de `05` §6; origem de cada arquivo registrada |
| M3-T15 | QA | Opus · medium | Playtest guiado em staging (Android + iOS) | `docs/qa/m3-playtest.md` | T6–T12 | 50 mãos completas sem dessincronizar (snapshot do app = snapshot do servidor ao fim de cada mão); bugs com `handId` |
| M3-T16 | BE | Opus · high | Token de tester para o staging (P-20): ferramenta `Limiar.MintToken` que emite um JWT HS256 de vida limitada com o `Jwt__Key` do staging, reaproveitando o `DevTokenIssuer` (mesmos `iss`/`aud`/claims). O app o recebe por `--dart-define=ACCESS_TOKEN` nos flavors `dev`/`staging` (a leitura no app é da T4). **Revisão obrigatória do Security** (auth) | `backend/tools/Limiar.MintToken/*`, `backend/tests/Limiar.Server.Tests/MintTokenTests.cs`, `infra/README.md`, `docs/04` A6 | — | (1) o token emitido passa no `JwtBearer` do servidor e o hub o aceita (teste no `TestServer`); com outro `Jwt__Key` é recusado; (2) a chave só entra por variável de ambiente ou stdin, nunca por argumento, e não aparece na saída, em log nem em mensagem de erro (teste); (3) `sub` = `tester_<nome>`, `exp` explícito, padrão 24 h e **máximo 30 dias** (acima disso a ferramenta recusa); (4) nada no repositório carrega token nem chave; (5) `infra/README.md` explica o uso (a chave vem da VPS direto para a variável de ambiente, como no P-10); (6) `04` A6 ganha o item "tokens de tester: vida ≤ 30 dias, rotacionar o `Jwt__Key` revoga todos, nenhum no repositório" (changelog + aprovação do Security, `AGENTS.md` §6); (7) `ACCESS_TOKEN=<jwt> infra/smoke.sh` devolve `101` no staging |

**Gate M3:** T1–T16 fechadas; MOB-01..05 e MOB-07 verdes; playtest aprovado pelo ORQ e pelo GD (sensação de jogo).

---

## M4 — PostgreSQL + Auth Guest + Login Diário + Cosméticos + AdMob (+ hardening e release)

**Objetivo:** trocar as implementações em memória por PostgreSQL, ligar contas guest, economia e anúncios, e fechar o checklist de release.

| ID | Agente | Modelo · effort | Task | Arquivos | Depende de | Critério de aceitação (DoD) |
|---|---|---|---|---|---|---|
| M4-T1 | BE | Sonnet · medium | `Limiar.Persistence`: EF Core + Npgsql, migração inicial = DDL de `03` §5 | `backend/src/Limiar.Persistence/**`, `backend/tests/Limiar.Persistence.Tests/*` | — | Testcontainers: migração aplica do zero; todos os CHECK/UNIQUE de `03` §5 e `02` §7 existem (consulta em `pg_constraint`) |
| M4-T2 | BE | Opus · high | `LedgerService` + `PgWalletService` + `PgEscrowStore` + `PersistenceWorker` + crash recovery | `Persistence/Ledger*.cs`, `Server/Wallet/Pg*.cs`, `Server/Persistence/PersistenceWorker.cs` | T1 | LED-01 e LED-05 verdes; INV-02 conferida no banco após 1.000 mãos headless; a suíte de contrato da carteira (`InMemoryWalletTests` do #41) roda contra as duas implementações, `InMemory` e `Pg`, e a idempotência da chave (`03` §5 regras 5 e 6) vem do `UNIQUE` do ledger, com a chave presa à conta (SEC-T8-08 a; base da condição C2 da M4-T18); a `INV-02-LEDGER` no Pg faz uma consulta só por fim de mão, com índice em `chip_ledger(ref_id)`, ou roda fora do loop do Matchmaker (SEC-T8-08 d) |
| M4-T3 | BE | Opus · high | Auth guest (`/api/auth/guest`, `/refresh`, rotação, detecção de reuso, `link` = 501); remove `/dev/token` de staging/prod | `Server/Api/AuthEndpoints.cs`, `Persistence/Auth*.cs` | T1 | Testes: reuso de refresh revogado → todos os tokens revogados; bônus de cadastro 1× por `device_hash`; máx. 3 guests/IP/24 h |
| M4-T4 | MOB | Sonnet · high | Fluxo guest-first: conta criada em silêncio no 1º acesso, `flutter_secure_storage`, interceptor de refresh | `mobile/lib/core/auth/*` | T3 | 1º acesso sem nenhuma tela de login; app fechado e reaberto mantém a conta; refresh expirado → novo guest só com aviso ao usuário |
| M4-T5 | BE | Sonnet · medium | Login diário (`/api/rewards/status`, `/daily-login/claim`) | `Server/Api/RewardsEndpoints.cs` | T2 | LED-04 verde; sequência de 7 dias e reset ao pular dia testados com relógio fake |
| M4-T6 | MOB | Sonnet · medium | Tela de Recompensas (calendário, resgate, contagem até `nextResetUtc`) | `mobile/lib/features/rewards/*` | T4, T5 | Golden da tela; pop numérico do saldo ao resgatar |
| M4-T7 | BE | Opus · high | `/api/ads/session` + `/api/ads/admob/ssv` (ECDSA, chaves do Google em cache, nonce, UNIQUE) | `Server/Api/AdsEndpoints.cs`, `Server/Ads/SsvVerifier.cs` | T2 | LED-02, LED-03 verdes; testes com assinatura válida, inválida, replay, nonce expirado e usuário sentado (`409 SEATED`) |
| M4-T8 | MOB | Sonnet · high | AdMob Rewarded com SSV (`userId`, `customData = nonce`), polling do status | `mobile/lib/core/ads/rewarded_service.dart` | T4, T7 | MOB-06 verde; IDs de teste do AdMob em dev/staging; nenhum banner ou intersticial no binário (busca por classes no build) |
| M4-T9 | BE | Sonnet · medium | Loja: catálogo, compra atômica, equipar, seed dos 18 cosméticos | `Server/Api/ShopEndpoints.cs`, `Persistence/Seed/cosmetics.sql` | T2 | LED-01 verde; `ALREADY_OWNED` sem débito; itens grátis concedidos no cadastro |
| M4-T10 | MOB | Sonnet · medium | Loja e Perfil; aplicar cosméticos (verso visível para a mesa via `cardBackSku`, tema via uniforms) | `mobile/lib/features/shop/*`, `mobile/lib/features/profile/*` | T4, T9 | Comprar → equipar → entrar na mesa: verso aparece para o outro cliente (teste com 2 clientes) |
| M4-T11 | BE | Sonnet · low | Lobby real: `/api/rooms` com jogadores online; `/api/me`, `/api/wallet` | `Server/Api/LobbyEndpoints.cs` | T2 | Contagem online confere com o `TableRegistry` (teste de integração) |
| M4-T12 | GD | Sonnet · medium | Valores finais de `economy.json` + consultas SQL do painel de saúde (`02` §5) | `config/economy.json`, `docs/qa/economy-queries.sql` | T2, T5, T9 | As 5 métricas de `02` §5 calculáveis por SQL sobre os dados de staging |
| M4-T13 | SEC | Opus · medium | Jobs anti-colusão/anti-farming (`04` A5) + revisão de rate limits REST | `Server/Security/Jobs/*` | T2, T3 | Cada regra de A5 gera flag nos fixtures sintéticos; nenhum ban automático |
| M4-T14 | QA | Opus · medium | Teste de carga (`04` B4) + caos (`docker kill api`) | `backend/tests/Limiar.LoadTest/*`, `docs/qa/load-report.md` | T2, T11 | 1.000 conexões / 250 mesas / 30 min: p95 < 150 ms, RSS < 800 MB estável, 0 erros 5xx; LED-05 verde após o kill |
| M4-T15 | BE | Sonnet · medium | Infra de produção: compose com PostgreSQL, limites de memória (`03` §7), backup diário fora da VPS | `infra/docker-compose.yml`, `infra/backup/pg_dump.sh` | T1 | Restauração de backup testada em máquina limpa; limites de memória aplicados (`docker stats`) |
| M4-T16 | SEC | Opus · high | Checklist de release `04` A6 | — (review) | T7, T13, T14, T15, T18, T19, T20 | 100% marcado, com evidências linkadas |
| M4-T17 | ORQ | Sonnet · medium | Busca de marca "Limiar", revisão de originalidade (textos, arte, SFX, ficha da loja), Termos/FAQ (inclui aviso de jogadores controlados pelo sistema) | `docs/release/*` | — | Busca INPI/USPTO/lojas sem conflito impeditivo; nenhum termo de terceiros nos textos; Termos publicados |
| M4-T18 | BE | Opus · high | Recompra idempotente de ponta a ponta (pendência da M2-T8): o `commandId` vai do hub ao ledger (chave `rebuy:{userId}:{commandId}`) e o resultado fica gravado, sem depender do cache de 60 s do hub | `Server/Hubs/TableGateway.cs`, `Server/Hubs/TableHub.cs`, `Server/Matchmaking/Matchmaker.cs`, `Server/Wallet/*WalletService.cs` | T2 | Recompra repetida com o mesmo `commandId` depois de 61 s (`FakeClock`), inclusive após reconectar: 1 débito e 1 aplicação na mesa; mesma chave depois de recusa+estorno devolve a recusa sem débito; mesma chave com outro `amount` dá `INVALID_AMOUNT` sem efeito (SEC-T8-01); `RebuyReplayTests`, INV-02, `INV-02-LEDGER` e LED-01 verdes. **Condições do Security** (`docs/reviews/m2-t8-security-review.md` §7.4, D-032): **C1** a chave é montada no servidor a partir do `commandId` tipado `Guid` do hub (`rebuy:{userId}:{commandId:D}`), nunca de string livre, e nunca é nula para recompra de cliente; teste do gateway mostra o `commandId` chegando ao `RebuyAsync`. **C2** `RebuyReplayTests`, `RebuyKeyAbuseSecurityTests` e os testes de carteira do #41 (`InMemoryWalletTests`: replay marcado, chave presa ao conteúdo, estorno que grava a recusa, falha que não grava, `GetTableNetAsync`) verdes, os de carteira **também contra o `PgWalletService`** (mesma suíte de contrato nas duas implementações, entregue pela M4-T2), com estorno e reescrita do desfecho da chave na mesma transação. **C3** (SEC-T8-07) com o estorno falhando (resultado `Fail` **e** exceção), repetir o mesmo `commandId` **não** responde "aplicada" e não debita de novo (desfecho "estorno pendente" na chave, devolvido como recusa); a reação (reprocessar o estorno, quarentena, alerta) é da M4-T20, o teste do desfecho é desta task. **C4** revisão do Security no PR (Hub + Ledger, `AGENTS.md` §3) |
| M4-T19 | BE | Opus · high | Fechar a recompra sem débito: `TableActor.SubmitAsync(Rebuy)` deixa de ser porta pública (recompra só por `Matchmaker` → `RebuyAsync`); fixtures de `Projections` migrados (pendência da M2-T8) | `Server/Tables/TableActor*.cs`, `backend/tests/Limiar.Server.Tests/Projections/*` | — | Teste de arquitetura: nenhum caminho fora do `Matchmaker` envia `Rebuy` à mesa; PROJ-01..07 continuam verdes |
| M4-T20 | SEC | Opus · high | Reação à violação da INV-02 em produção (pendência da M2-T8): spec em `04` primeiro (pausar a mesa? bloquear novas mãos? alerta), depois o código. Vale para os dois detectores: o livro de fichas da mesa e a `INV-02-LEDGER` do Matchmaker (SEC-T8-02, D-030); inclui a quarentena do escrow quando o cash-out falha (SEC-T8-03) e a reação ao estorno de recompra que falha: reprocessar o estorno fora do loop ou pôr o escrow em quarentena (SEC-T8-07; o teste do desfecho da chave é a condição C3 da M4-T18) | `docs/04-security-and-qa.md`, `Server/Tables/TableActor.Cash.cs`, `Server/Matchmaking/Matchmaker.cs` | T2 | Regra aprovada em `04` com `D-xxx`; teste com violação injetada mostra a reação definida e o alerta; item no checklist A6 |

**Gate M4 (release fechado):** T1–T17 fechadas; checklist `04` A6 100%; build de produção enviado para teste fechado nas duas lojas.

---

## Definition of Done global (vale para toda task)
- Código revisado por pelo menos 1 agente diferente do autor. PRs que tocam as áreas de `04` (cabeçalho) também passam pelo SEC.
- Os testes citados no DoD estão automatizados no CI (não manuais), salvo playtest e revisões.
- Nenhum `TODO` sem ticket; nenhum teste em `Skip` sem ticket.
- Se mudou contrato, regra ou número: o doc correspondente foi atualizado **antes**, com linha no changelog.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-013 | Backlog inicial M1–M4 (60 tasks) | Orquestrador |
| 2026-12-03 | D-014 | Coluna Modelo · effort em todas as tasks; regra do Relatório de Fechamento | Orquestrador |
| 2026-12-05 | D-019 | M3-T7: face em sprite + goldens de escala; M3-T13: 72 sprites, 30 já entregues | PO + Claude |
| 2026-12-05 | D-021 | Regra 7: tasks com asset exigem decisão do PO antes de iniciar | Orquestrador |
| 2026-12-05 | D-023 | M2-T4/T5/T7 em paralelo: costura por interfaces (`IFrameDispatcher` dono T4, `ITableGateway` dono T5, `TableRegistry` dono T7); T6 passa a depender de T7 e faz a integração + PROJ-01/02 ponta a ponta com SignalR | Orquestrador |
| 2026-12-05 | D-025 | M2-T14 (código da D-024, depois da T6); T10 passa a depender da T14; gate M2 com PROJ-01..07 | Orquestrador |
| 2026-12-05 | D-026 | M2-T12: DoD cobre os 3 primeiros itens de `04` A6 (o item da migração PostgreSQL fica na M4-T16) e passa a depender da T14 (PROJ-07, D-025). A T12 pode começar em paralelo com a T14 (Hub, rate limit, conexões), mas só fecha depois do merge da T14 | Orquestrador |
| 2026-12-06 | D-028 | Pendências da M2-T8 aprovadas pelo PO: M4-T18 (recompra idempotente até o ledger), M4-T19 (fechar `SubmitAsync(Rebuy)` sem débito) e M4-T20 (reação à violação da INV-02), as três entram nas dependências da M4-T16; linha da M2-T8 no changelog de `03` | Orquestrador |
| 2026-12-06 | D-030 | `fix/recompra-replay-sem-debito` (SEC-T8-01/02, revisão M2-T8): DoD da M4-T18 ganha "mesma chave depois de recusa+estorno" e "mesma chave com outro `amount`" (item 5 da correção); M4-T20 cobre também a `INV-02-LEDGER` do Matchmaker e o SEC-T8-03 | Orquestrador |
| 2026-12-06 | D-031 | Regra 8: o estado das tasks e as pendências ficam em `docs/STATUS.md`, não aqui | Orquestrador |
| 2026-12-06 | D-032 | P-15: condições C1–C4 do Security (`docs/reviews/m2-t8-security-review.md` §7.4, veto retirado no #43) entram no DoD da M4-T18, que passa a listar `Server/Wallet/*WalletService.cs` nos arquivos; M4-T2 entrega a suíte de contrato da carteira nas duas implementações e a `INV-02-LEDGER` sem I/O repetido no loop (SEC-T8-08 a, d); M4-T20 inclui a reação ao estorno que falha (SEC-T8-07). Aprovação do Security pedida no PR (toca o ledger, `AGENTS.md` §6) | Orquestrador |
| 2026-12-09 | D-038 | P-20: nasce a M3-T16 (token de tester para o staging, com revisão do Security) e entra no gate M3; a M3-T4 passa a ler `ACCESS_TOKEN` por `--dart-define` só em `dev`/`staging` | Orquestrador |
