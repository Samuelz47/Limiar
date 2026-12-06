# M2-T12 — Revisão de segurança: Projections, Hub e rate limit + captura de frames

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-06
**Base revisada:** `main` em `469a759` (já com o PR #32, M2-T14, mergeado). A revisão do código da T14 é pós-merge: `git diff 5f37742..469a759 -- backend/` (§4). A árvore de `469a759` é idêntica à do `15b162a` revisado antes do merge (`git diff 15b162a 469a759 -- backend/ docs/` vazio).
**Critérios:** `04` A1, A2.1–A2.3, A3, rate limit/idempotência (`03` §3.1, `04` A4) e concorrência.

## 1. Resumo

| Severidade | Quantidade |
|---|---|
| Crítico | **0** |
| Alto | **0** |
| Médio | 5 (SEC-T12-01..05) |
| Baixo | 3 (SEC-T12-06..08) |
| Info | 4 (SEC-T12-09..12) |

Nenhum frame capturado vaza carta fechada, escolha de revelação, `legal` de outro assento, identidade de bot ou id interno. Os findings Médio/Baixo são de defesa em profundidade, operação e arquitetura. Nenhum dá informação oculta nem fichas a um jogador. Pelo AGENTS §2.6 eles não bloqueiam o gate M2, mas o SEC-T12-05 impede o staging de subir (ver §3) e precisa ser corrigido antes do gate.

## 2. Escopo

| Área | Arquivos | Observação |
|---|---|---|
| Hub | `backend/src/Limiar.Server/Hubs/*` (TableHub, TableGateway, ConnectionRegistry, ClientConnection, SignalRFrameDispatcher, TableSubscriptions, CommandIdempotencyCache, ConnectionRateLimiter, HubLog, HubServiceCollectionExtensions) | |
| Auth | `backend/src/Limiar.Server/Auth/*`, `Program.cs` | JWT HS256, `?access_token=` só no path do hub, `ProxyTrust`, `/dev/token` |
| Projeção | `Projections/Projector.cs`, `EventRouting.cs`, `ProjectingEventSink.cs`, `PlayerDirectory`, `SnapshotBuilder.cs` | Projector e SnapshotBuilder revistos de novo depois do merge do #32 (antes marcados "rever após T14") |
| Mesas | `Tables/TableActor.cs`, `TableActorServices.cs`, `Matchmaking/*` | RNG, semente de bot, AFK |
| Infra | `infra/Caddyfile`, `infra/docker-compose.yml`, `infra/.env.example` | só o que afeta transporte, proxy e segredos |
| Motor (leitura) | `Limiar.Engine/Hand/RevealPhase.cs`, `Projection/SeatViewProjector.cs` | base da projeção |

## 3. Findings

| ID | Sev. | Local | Achado | Cenário de exploração | Correção sugerida (Backend) | Rever após T14? |
|---|---|---|---|---|---|---|
| SEC-T12-01 | Médio | `Hubs/TableHub.cs:13-15` (aliases `Engine.Hand`), `:118-126`; `Hubs/TableGateway.cs:124` (`state.Hand?.HandId`) | O namespace `Limiar.Server.Hubs` referencia `Limiar.Engine.Hand` (`EngineCommand`, `ChooseReveal`, `HitOrStay`, `HitDecision`, `HandState`), o que contraria o A2.2 item 3. Nenhum teste de arquitetura pegava isso. | Hoje nenhum: nenhum desses tipos vai para o fio. O risco é de regressão: com `HandState` acessível no hub, um `return state.Hand.Players[...]` ou `PlayerHand` num ack passa a compilar. | Mover a tradução Contrato→Engine e a checagem de `STALE_TURN` para `Tables/` (ex.: `ITableCommands.Submit(seat, ContractCommand)`), ou registrar uma `D-xxx` que ajuste o A2.2 item 3 para a regra "Hubs não referencia `Engine.Cards`/`Engine.Projection`/`PlayerHand`". Até lá, `Security/ArchitectureSecurityTests` trava a lista: tipo novo de `Engine.Hand` no hub quebra o teste. | não |
| SEC-T12-02 | Médio | `Hubs/HubServiceCollectionExtensions.cs:97` (`MapHub<TableHub>` sem `Transports`) | A API aceita LongPolling e ServerSentEvents: o `negotiate` os oferece. Hoje só o `Caddyfile` bloqueia esses transportes, o que contraria o A6 item 7 (`HttpTransportType.WebSockets`). | Quem acessa a API sem passar pelo Caddy (porta exposta por engano, outro proxy, staging mal configurado) cai em long polling, com o token na query de várias requisições HTTP (vai para logs de acesso) e sem o limite por conexão do WebSocket. | `MapHub<TableHub>(Path, o => o.Transports = HttpTransportType.WebSockets)` e um teste que garanta que `negotiate` só ofereça `WebSockets`. Fecha o A6 item 7. | não · **corrigido pelo #34** (verificado em `docs/reviews/m2-t8-security-review.md` §4.1) |
| SEC-T12-03 | Médio | `Hubs/TableHub.cs:65`, `:171-185` (`ConnectionRateLimiter` em `Context.Items`); `Hubs/CommandIdempotencyCache.cs`; `Tables/TableActor.cs:53` (`CreateUnbounded`) | (a) O rate limit é por conexão e zera a cada reconexão. (b) Cada reconexão gera um snapshot montado na thread da mesa, cuja fila é ilimitada. (c) O cache de idempotência não tem teto de entradas. | Um usuário autenticado reconecta em laço. A cada conexão manda 10 cmd/s e força o `Attach` com snapshot. A fila do `TableActor` cresce, os turnos dos outros 5 assentos atrasam e o `deadline` vence: o servidor decide timeout correto, mas a experiência degrada. Com vários tokens guest (M4), o mesmo esquema vira pressão de memória no cache. | Limite por `userId` (token bucket compartilhado entre conexões do mesmo usuário) e limite de reconexões/min por usuário e por IP. `BoundedChannel` (ou contagem de `Attach` pendentes) na inbox da mesa. Teto de entradas no `CommandIdempotencyCache` (LRU por usuário). Registrar em `04` A4. | não |
| SEC-T12-04 | Médio | `Hubs/TableHub.cs:133`, `:145`, `:165` (`throw Invalid(...)` **antes** de `Guard()`), `:237-239`; `Hubs/HubLog.cs:30` (`InvalidCommand`, nível Information); `HubLog.cs:14` (`TableMismatch` com `tableId` do cliente) | Comando malformado (payload nulo, `commandId` vazio) lança `HubException` e grava log **sem passar pelo rate limit**. O `TableMismatch` grava em Warning o `tableId` vindo do cliente, sem limite de tamanho além dos 4 KB da mensagem. | Um cliente manda milhares de `LeaveTable` com `commandId = Guid.Empty` por segundo. Cada um vira uma linha de log, nenhum conta no limitador e a conexão não cai. Os logs de segurança (4101/4102) rodam para fora da retenção e a auditoria perde a janela do ataque. Com `tableId` grande o volume por linha cresce. | Chamar `Guard()` antes da validação (comando inválido também consome token e conta excesso). Rebaixar `InvalidCommand` para Debug ou amostrar. Truncar ou fazer hash do `tableId` do cliente no log. | não · corrigido em `fix/hub-hardening`, aguarda verificação do Security |
| SEC-T12-05 | Médio (infra) | `infra/docker-compose.yml:17-25`, `infra/.env.example`; `Program.cs:48` (`PlayerDirectorySecret.Read`) | O compose não define `PlayerDirectory__Secret` e o `.env.example` não o cita. Em Staging/Production o `Program` falha na partida (fail-fast correto). | Não é exploração: o staging não sobe e alguém "conserta" pondo o segredo em `appsettings.json` ou um valor fraco. Com segredo fraco ou vazado, o `playerId` opaco (`p_<12 hex>`) volta a ser ligável ao usuário. | `PlayerDirectory__Secret: "${PLAYER_DIRECTORY_SECRET:?...32 bytes}"` no compose e a linha no `.env.example` com instrução de gerar com `openssl rand -base64 32`. **Bloqueia "staging no ar" do gate M2.** | não · **corrigido pelo #34** (verificado em `docs/reviews/m2-t8-security-review.md` §4.2) |
| SEC-T12-06 | Baixo (infra) | `infra/docker-compose.yml:25` (`ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"`) | Essa variável liga o middleware de forwarded headers do próprio ASP.NET aceitando `X-Forwarded-For` de **qualquer** origem, sem passar pelo `ProxyTrust` do `Program`. | Se a porta da API ficar acessível fora da rede do Docker, o cliente escolhe o próprio IP (`X-Forwarded-For: 1.2.3.4`). Isso anula os limites e heurísticas por IP (A4, futuras regras de farming). Atrás do Caddy, na rede interna, não é explorável. | Tirar a variável do compose e deixar só o `ProxyTrust` (KnownProxies/KnownNetworks da rede do Caddy). | não |
| SEC-T12-07 | Baixo | `Hubs/ClientConnection.cs:106-117` (`Replace`) e `:131-145` (`PumpAsync`) | A conexão substituída só é abortada depois que o `send` do `SessionReplaced` termina, e não há timeout duro. Numa janela curta a conexão velha ainda pode receber o ack de um `Resync` que estava em andamento. | Um socket velho travado (TCP sem ACK) mantém a conexão viva até o keep-alive do SignalR derrubá-la. O ack vai para o **mesmo usuário** e reflete o estado dele, então não há vazamento entre usuários. | Chamar `_abort` também por timer (ex.: 5 s após `Replace`) e recusar `Resync` em conexão no estado "substituída". | não · corrigido em `fix/hub-hardening`, aguarda verificação do Security |
| SEC-T12-08 | Baixo | `Program.cs:80-88` (`/dev/token` quando `IsDevelopment()`) | Emite JWT para qualquer `userId` quando o ambiente é Development. | Um deploy com `ASPNETCORE_ENVIRONMENT=Development` (o compose aceita via `.env`) dá personificação de qualquer usuário. | Exigir também uma flag explícita (`DevAuth:Enabled`) e falhar a partida se ela estiver ligada fora de Development. Incluir no checklist de release. | não |
| SEC-T12-09 | Baixo / Info | `Tables/TableActor.cs` (atraso de bot 2–4 s), `Matchmaking` (preenchimento com bots após 10 s) | O bot é indistinguível **no fio**: os frames do cenário B têm a mesma forma de assento, o mesmo formato de nome e nenhum `isBot`. Por comportamento ainda dá para inferir (não recebe AFK, sempre leva 2–4 s, entra 10 s depois de a mesa abrir). | Um jogador atento infere quais assentos são bots e ajusta a estratégia. É inerente à v1.0 e não vaza informação oculta. | Avaliar com o Game Designer: variar a distribuição do atraso, simular AFK raro e variar o tempo de preenchimento. Não bloqueia. | não |
| SEC-T12-10 | Info | `Matchmaking/MatchmakingServiceCollectionExtensions.cs:51` | O `BotSecret` é `RandomNumberGenerator.GetBytes(32)` novo a cada processo, e não vem de configuração como sugere o texto do A3. | Nenhum: é **mais** forte (ninguém conhece o segredo). Efeito colateral: depois de um restart, uma mão não é reproduzível a partir do log. Coberto por `Production_wiring_uses_the_crypto_rng_and_a_32_byte_bot_secret`. | Ajustar a redação do A3 ou ler de config com fallback aleatório. Decisão do Backend. | não |
| SEC-T12-11 | Info | `Hubs/TableGateway.cs` (`ChooseReveal`/`STALE_TURN`) | Analisei o TOCTOU entre ler `HandState.HandId` e enfileirar o comando na mesa. | Não explorável: o motor revalida `HandId`/`TurnId` na thread da mesa, e um comando atrasado vira `STALE_TURN`/`NOT_YOUR_TURN` sem efeito. | Nenhuma. | não |
| SEC-T12-12 | Info | `Projections/Projector.cs`, `Projections/SnapshotBuilder.cs` | Os pontos "rever após T14" foram resolvidos pelo #32: `allInAmount` passou a `long?` sem `?? 0`; `reveal` no snapshot vem de `Projector.RevealWindow` com `yourChoice` só do destinatário; o stub `WithRevealPhase` saiu. | — | — | **resolvido pelo #32** |

Reprodução: não há Crítico/Alto, então nenhuma reprodução é obrigatória. Os Médios podem ser conferidos lendo as linhas citadas. Exemplos: o `negotiate` em `/hubs/table/negotiate?negotiateVersion=1` lista `LongPolling` e `ServerSentEvents` (SEC-T12-02), e `LeaveTable` com `commandId = 00000000-…` em laço não derruba a conexão (SEC-T12-04).

## 4. Revisão pós-merge do PR #32 (M2-T14)

Diff `5f37742..469a759 -- backend/` (commits `229650f`, `c8bdbdc` e `15b162a`; 14 arquivos, +525/−38). Achados: **nenhum**.

- `BettingLegalDto.AllInAmount` é `long?`. O `Projector` não usa mais `?? 0`. O `legal` só sai para o assento do turno: em `A__u3-c1:7` o u3 recebe `legal` com `allInAmount: 590`, e no mesmo turno `A__u0-c1:15` traz `legal: null`.
- `RevealChoiceDto(int? Slot)` e `RevealWindowDto(Deadline, ReadySeats, YourChoice)` ficam em `Contracts.Private`, como tipos distintos dos públicos (A2.2). `readySeats` só traz o assento. `yourChoice` é montado por destinatário.
- `TableSnapshotPayload.Reveal` só vem preenchido em `ChoosingReveal`. Os frames mostram `reveal: null` em `WaitingForPlayers` e nas outras fases.
- `RevealSnapshotTests` (PROJ-07a/b/c, `readySeats`, fora da janela) e o BET-05 projetado cobrem o contrato novo.
- A nota do Backend de que um assento em `Leaving` não recebe snapshot está correta por desenho: `A__u3-c1:65` (`PlayerRemoved` "left") é o último frame que o jogador que saiu recebe.

## 5. Captura de frames (A6 item 3)

**Onde e como foi gerada:** os frames foram gravados por `Security/FrameCaptureTests.cs` **nesta branch, sobre a `main` em `469a759`** (com a T14), rodando com `LIMIAR_FRAME_CAPTURE_DIR` definida. O transporte é WebSocket SignalR real do `TestServer`, com `?access_token=…&pv=1` e `FakeClock`. Sem a variável o teste roda igual e não grava arquivo. Uma captura anterior, feita no `15b162a` antes do merge, é equivalente frame a frame. Normalizados os ids aleatórios, nome e avatar (derivados do `playerId`), as únicas diferenças são três:
- o `serverTime` do `SessionReplaced` (relógio real, não o `FakeClock`);
- o stack sorteado dos bots;
- a intercalação de `seq`.

No cenário B o número de frames também varia, porque os bots decidem de outro jeito em cada execução.

Os `.jsonl` em `docs/reviews/m2-t12/frames/` têm uma linha por frame (`{"seq","to","kind","frame"}`). `seq` é a ordem global de chegada e varia entre execuções; por isso a tabela abaixo cita **arquivo:linha**. `*__verdade.json` guarda as cartas reais do servidor para conferência.

| Arquivo | Conexão | Frames | Conteúdo |
|---|---|---|---|
| `A__u0-c1.jsonl` | u0 | 79 | mão 1 completa até o showdown, `Resync` de quem desistiu (v56), mão 2 até o W.O. e `Resync` do vencedor (v77) |
| `A__u1-c1.jsonl` → `A__u1-c2.jsonl` | u1 | 66 + 16 | troca de escolha na janela com 2 `Resync` (v11), reconexão na janela da mão 2 (`SessionReplaced` → snapshot com `reveal.yourChoice`) e `Resync` no meio da aposta (v69, assento do turno) |
| `A__u2-c1.jsonl` → `c2` → `c3` | u2 | 64 + 17 + 1 | 2 `Resync` idênticos byte a byte (PROJ-07 no fio), reconexão na janela, `Resync` no meio da aposta sem `legal` e reconexão em `Payout` depois do W.O. |
| `A__u3-c1.jsonl` | u3 | 65 | entra com a janela de revelação aberta (snapshot com `reveal`), timeout (auto + `AfkStrike`), sai da mesa na mão 2 (`SeatChanged` → `PlayerRemoved` "left") |
| `B__h0-c1.jsonl`, `B__h1-c1.jsonl` | h0, h1 | 56, 54 | mesa com 2 humanos + 2 bots, uma mão até o showdown (as decisões dos bots variam entre execuções: `BotSecret` aleatório por processo, SEC-T12-10) |

### Revisão manual, 1 por fase

| Fase | Frames conferidos (arquivo:linha) | Resultado |
|---|---|---|
| Entrada / `WaitingForPlayers` | `A__u0-c1:1`, `A__u1-c1:1`, `A__u2-c1:1` | OK: `reveal: null`, sem cartas, `playerId` opaco `p_<12 hex>`, nome `Jogador_NNN` |
| `HandStarted` / antes / limite | `A__u0-c1:5-7` | OK: só dados públicos |
| `CardsDealt` | `A__u0-c1:8`, `A__u1-c1:7` | OK: cada destinatário recebe só `yourCards` próprias, com `slot`, e nada das cartas alheias. Os valores batem com `A__verdade.json`. |
| `ChoosingReveal`: snapshot com `reveal` | `A__u3-c1:1` (entrada com a janela aberta) | OK: `step: ChoosingReveal`, `reveal {deadline, readySeats: [], yourChoice: {slot: null}}`; as cartas dos outros só trazem `faceUp: false` |
| `ChoosingReveal`: eventos e `Resync` | `A__u0-c1:9-12`; `A__u1-c1:11-12`; `A__u2-c1:10-11` | OK: `RevealPhaseStarted` só traz `deadline` e `PlayerReady` só o assento. O u1 vê `yourChoice {slot: 0}` e, depois da troca, `{slot: 1}`. O u2 vê `readySeats [0, 1]` e `{slot: null}` nos dois acks, que são idênticos byte a byte (a troca do u1 não aparece para ele). |
| `CardsRevealed` | `A__u0-c1:13`, `A__u3-c1:5` | OK: `slot` só na entrada do destinatário; `auto: true` para o u3 (timeout) |
| AFK | `A__u0-c1:14,16,19` | OK: `SeatChanged` com `afkStrikes 1`, `AfkStrike` só para o assento do u3, zerado depois da ação voluntária |
| Aposta 1 | `A__u3-c1:7` × `A__u0-c1:15`; `A__u0-c1:15-27` | OK: `legal` (com `allInAmount`) só para o assento do turno, `legal: null` para os outros; `BetPlaced` bet/raise/call; `BettingRoundEnded` |
| Puxar/Parar | `A__u0-c1:28-44` | OK: `PlayerHit` traz a carta puxada (pública por regra); `legal {canHit, canStay}` só para o dono do turno; `HitPhaseEnded allStayed` |
| Aposta 2 + fold | `A__u0-c1:45-53` | OK: depois do fold, as cartas fechadas de quem desistiu continuam ocultas para os outros |
| Showdown | `A__u0-c1:54`, `A__u1-c1:55`, `A__u2-c1:54`, `A__u3-c1:46` | OK: `ShowdownRevealed` inclui só os assentos 3, 1 e 2 (o 0 desistiu). Ordem: fechadas → revelada → puxadas, sem `slot`. `total/busted/rank` só aparecem aqui. |
| `PotsAwarded` / `HandEnded` | `A__u0-c1:55-56` | OK |
| Snapshot pós-showdown | `A__u0-c1:57` (quem desistiu), `A__u1-c1:58` | OK: quem desistiu vê as próprias fechadas com `slot`; o u1 vê o assento 0 como `[oculta, oculta, revelada, puxada]` |
| Reconexão na janela | `A__u1-c2:1`, `A__u2-c2:1` | OK: `SessionReplaced` é o último frame da conexão velha (`A__u1-c1:66`, `A__u2-c1:64`). O snapshot novo traz `reveal.yourChoice` só do próprio (u1 `{slot: 1}`, u2 `{slot: null}`), com `readySeats [0, 1]`. |
| `Resync` no meio da aposta | `A__u1-c2:8` (turno), `A__u2-c2:8` | OK: `legal` só para o assento do turno |
| Saída da mesa | `A__u3-c1:64-65` | OK: `SeatChanged` (desistiu, stack 0) e `PlayerRemoved` "left". Nada depois disso. |
| W.O. | `A__u0-c1:75-78`, `A__u2-c2:13-16` | OK: sem `ShowdownRevealed`; `BettingRoundEnded` devolve os 10 não pagos; `PotsAwarded byForfeit: true` |
| Snapshot em `Payout` | `A__u2-c3:1`, `A__u0-c1:79` | OK: o perdedor vê as cartas do vencedor como `[oculta, oculta, revelada]`; o vencedor vê as próprias fechadas com `slot` |
| Bots (cenário B) | `B__h0-c1`, `B__h1-c1` | OK: os assentos de bot têm o mesmo conjunto de chaves e o mesmo formato de nome dos humanos; nenhum `bot`/`isBot` no JSON (ver SEC-T12-09 sobre comportamento) |

Além da leitura manual, o teste confere automaticamente cada frame:

- `stateVersion` contíguo por conexão;
- `slot` só nas próprias cartas;
- `origin: showdown` só em `ShowdownRevealed`/`TableSnapshot`;
- nenhum id interno nem a palavra `bot`;
- `CardsDealt` igual à verdade do servidor;
- cada evento passa pelo validador de contrato (`FrameChecks.AssertMatchesContract`).

## 6. Testes novos (`backend/tests/Limiar.Server.Tests/Security/`)

| Arquivo | Teste | Cobre |
|---|---|---|
| `FrameCaptureTests.cs` | `Captura_A_showdown_e_WO_com_quatro_humanos`, `Captura_B_mao_com_bots_indistinguiveis` | A6 item 3; A2.1 no fio; PROJ-07 no fio (acks do u2 idênticos, `yourChoice` do u1 0 → 1, `readySeats` sem slot, `reveal` de todo snapshot conferido contra o estado e `null` fora da janela; ≥ 3 conexões com snapshot na janela); reconexão; W.O.; saída |
| `FrameCapture.cs` | (gravador) | grava `.jsonl` quando `LIMIAR_FRAME_CAPTURE_DIR` está definida |
| `ArchitectureSecurityTests.cs` | `Hubs_never_reference_Engine_Cards`, `Hubs_reference_Engine_Hand_only_through_the_known_exceptions`, `Hubs_never_reference_the_projection_shapes_of_the_engine`, `Server_never_references_the_seeded_rng_or_the_testing_assembly`, `Self_check_the_IL_scanner_sees_member_access_inside_async_methods`, `Production_wiring_uses_the_crypto_rng_and_a_32_byte_bot_secret` | A6 item 2; A2.2 item 3 (com a exceção SEC-T12-01 travada); A3 |

As referências são lidas do IL: assinaturas, locais e operandos, inclusive lambdas e máquinas de estado `async`. Não foi adicionado nenhum pacote.

## 7. Status do `04` A6

| Item | Status | Evidência |
|---|---|---|
| 1. PROJ-01..PROJ-07 verdes | **[x]** | CI `build-test` verde na `main` em `469a759`; `dotnet test -c Release` verde nesta branch. PROJ-01/02: `Integration/EndToEndTests` (6 clientes SignalR reais) e `Projections/ProjectionLeakTests` via `FrameChecks`; PROJ-03/04: `Projections/ProjectionLeakTests` (+ `Engine.Tests/Security/PublicEventLeakTests`); PROJ-05: `Projections/LegalProjectionTests`; PROJ-06: `Integration/EndToEndTests`; PROJ-07: `Projections/RevealSnapshotTests`. Reforço no fio: `Security/FrameCaptureTests` (acks de `Resync` idênticos na janela). |
| 2. Teste de arquitetura verde | **[x]** | `Limiar.Contracts.Tests` (ArchitectureTests: tipos públicos e privados distintos) + `Security/ArchitectureSecurityTests` (6 verdes; exceção SEC-T12-01 registrada) |
| 3. Captura de frames revisada (1 por fase) | **[x]** | §5 deste documento + `docs/reviews/m2-t12/frames/` (gerados nesta branch sobre `469a759`) |
| 4. `CHECK (balance >= 0)` | [ ] | M4-T16 (D-026) |
| 7. Só WebSocket | [ ] | aberto, ver SEC-T12-02 |

## 8. Execução dos testes e observação para o QA

`dotnet build -c Release` sem warnings. `dotnet test -c Release` nesta branch: Contracts 68, Bots 82, Server 227 (9 em `Security/`), Engine 200, todos verdes.

Fora do escopo de segurança: `Projections/ProjectingEventSinkTests.Table_keeps_playing_when_the_dispatcher_throws` (código da `main`, não desta task) falhou uma vez em 5 execuções da suíte completa e passou nas outras 4 e em 8 execuções isoladas. Parece intermitente sob carga (laço de até 5.000 `InvokeAsync` com `FakeClock`). Fica registrado para o QA.
