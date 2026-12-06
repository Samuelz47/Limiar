# fix/hub-hardening (#40) — Revisão de segurança pós-merge: SEC-T12-04, SEC-T12-07 e `IHubFilter` para erro de binding

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-06
**Base revisada:** `main` em `df48ce5`. O #40 foi mergeado em `5a11bc6`. Diff revisado: `git diff 5a11bc6^1 5a11bc6 -- backend/` (commits `37ea62a`, `9517ca7`, `a99c49d`; 10 arquivos, +356/−16, dos quais 4 de produção, +118/−12). `backend/src/Limiar.Server/Hubs/` e o `appsettings.json` não mudaram entre `5a11bc6` e `df48ce5`, então os números de linha deste documento valem para os dois commits.
**Critérios:** regras de ouro 1, 3 e 4; `04` A1 (regras do hub), A2 (em especial A2.3, erros genéricos) e A4 (rate limit, sessão); `03` §3.1 e §3.3. Pendência de origem: **P-02** (`docs/STATUS.md`).

## 1. Resumo

| Severidade | Quantidade |
|---|---|
| Crítico | **0** |
| Alto | **0** |
| Médio | 1 (SEC-H40-01) |
| Baixo | 1 (SEC-H40-02) |
| Info | 3 (SEC-H40-03..05) |

| Item | Veredito |
|---|---|
| **SEC-T12-07** (conexão substituída sem prazo duro) | **Fechado** (§4) |
| **SEC-T12-04** (comando inválido sem rate limit; `tableId` do cliente no log) | **Parcialmente fechado** (§3). As três correções pedidas estão feitas e testadas. Mas o objetivo do finding, "não gravar uma linha de log por comando inválido", não foi atingido: o próprio SignalR grava 1 linha **Error** com pilha por comando inválido, e o filtro de produção deixa passar. O resíduo vira **SEC-H40-01** (Médio) |
| **`IHubFilter` para erro de binding do JSON** | **Desnecessário, e não funcionaria** (§5). Um payload que falha no binding não chega ao hub nem a um `IHubFilter` (provado em teste). Também não passa pelo rate limit, mas é barato e silencioso. O resíduo, "mensagem que não chega ao hub não conta no limite", fica como **SEC-H40-03** (Info), adiado para junto da P-03 |
| Regressões do #40 contra A1, A2, A4 e regras 1, 3, 4 | **Nenhuma** (§7, SEC-H40-05) |

**Sem veto.** Nenhum finding dá fichas, saldo ou informação oculta a um cliente, nem quebra autoridade do servidor. Pelo AGENTS §2.6, Médio e Baixo não bloqueiam o gate M2. O SEC-H40-01 deve ser corrigido antes do release (`04` A6, "logs de produção amostrados"). O SEC-H40-02 é um achado **pré-existente** (M2-T5, #25), não uma regressão do #40: apareceu quando montei o teste do `IHubFilter`.

## 2. Escopo

| Área | Arquivos (em `df48ce5`) | Observação |
|---|---|---|
| Hub | `Hubs/TableHub.cs:131-151` (`Resync`, `SyncClock`), `:166-173` (`RunIdempotent`), `:176-191` (`Guard`), `:197-203` (`RefuseIfReplaced`), `:206-212` (`FindSeatOrLogAsync`), `:254-258` (`Invalid`) | Ordem Guard → validação; recusa de `Resync` na conexão substituída |
| Log | `Hubs/HubLog.cs:16-38` (`TableMismatch` com `ClientValue`), `:54` (4105 em Debug), `:58` (4106 novo, Debug) | |
| Conexão | `Hubs/ClientConnection.cs:27` (prazo de 5 s), `:101` (`IsReplaced`), `:131-146` (`Replace` arma o timer), `:177-183` (`OnReplacedTimeout`), `:186-197` (`AbortOnce`) | |
| Registro | `Hubs/ConnectionRegistry.cs:51-53` (`IsCurrent`), `:62` (`ForHub` com o `TimeProvider`) | |
| Leitura (não mudou) | `Hubs/HubServiceCollectionExtensions.cs:63-72`, `appsettings.json` (`Microsoft.AspNetCore: Warning`), `infra/docker-compose.yml:48-52` (`json-file`, 10 MB × 3) | Contexto de SEC-H40-01/02 |
| Testes do #40 | `Hubs/TableHubTests.cs` (3 novos), `Hubs/ConnectionLayerTests.cs` (3 novos), `Hubs/TimerTimeProvider.cs`, `Hubs/FakeTableGateway.cs`, `Hubs/HubTestHost.cs`, `Integration/EndToEndTests.cs` | |
| Testes desta revisão | `backend/tests/Limiar.Server.Tests/Security/HubHardeningVerificationTests.cs` (novo: 5 verdes e 2 `Skip` com ticket P-14) | Só testes. Nenhum código de produção foi alterado |

## 3. SEC-T12-04 → **parcialmente fechado**

| Ponto do finding | Correção no #40 | Prova | Veredito |
|---|---|---|---|
| Comando malformado não passava pelo rate limit | `Guard()` antes da validação em `RunIdempotent` (`TableHub.cs:170-171`), `Resync` (`:134-135`) e `SyncClock` (`:148-149`). A recusa por limite devolve `commandId ?? Guid.Empty` e não entra no cache de idempotência | Teste do PR `SEC_T12_04_malformed_commands_count_in_the_rate_limit_…` (só `LeaveTable`). Teste novo **`SEC_T12_04_null_payload_on_every_hub_method_consumes_the_rate_limit`**: payload nulo nos **9** métodos, com o relógio parado. Exatamente 10 chegam à validação (um de cada método e mais um), os seguintes recebem `RATE_LIMITED`, o 3º excesso fecha a conexão e o gateway não é chamado | **Fechado** |
| `InvalidCommand` em Information, 1 linha por comando | 4105 rebaixado para Debug (`HubLog.cs:54`) | O mesmo teste novo mostra que, na categoria `TableHub`, o único log em Information+ é o 4102 | **Fechado na categoria do hub**, mas veja a linha abaixo |
| (objetivo do finding) Nenhuma linha por comando inválido nos logs de produção | — | O mesmo teste conta **1 `FailedInvokingHubMethod` em Error** na categoria `Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher` para **cada** inválido que passou do Guard. Cada linha leva a pilha da `HubException`: medi ≈ 0,9 KB (mensagem de 41 caracteres e `ex.ToString()` de 840). O `appsettings.json` filtra `Microsoft.AspNetCore` em **Warning**, então o Error passa. O teste `SEC_H40_01_invalid_command_writes_no_line_at_Warning_or_above` (`Skip`, P-14) falha quando o `Skip` é retirado | **Aberto → SEC-H40-01** |
| `tableId` do cliente gravado literalmente no 4101 | `HubLog.ClientValue` (`HubLog.cs:32-38`): até 64 caracteres de `[A-Za-z0-9_-]` sai como está; o resto vira `sha256:<16 hex>(len=N)` | Teste do PR com 3 KB via `LeaveTable`. Teste novo **`SEC_T12_04_short_tableId_with_control_chars_is_hashed_in_the_Resync_security_log`**: cobre o caminho do `Resync`, um `tableId` **curto** com CR/LF e uma linha de log forjada (vira hash, sem `\r`/`\n`), e as bordas (64 caracteres literais; 65, não-ASCII, `{UserId}` e 4000 caracteres viram hash; `null` → `(null)`) | **Fechado** |

**Volume que ainda dá para gerar (SEC-H40-01).** Agora o volume tem teto **por conexão**, mas não some. Um cliente que manda exatamente 10 comandos inválidos por segundo nunca excede o limite, então nunca é desconectado nem gera o 4102. Isso dá ≈ 10 KB/s de Error. Com o `json-file` de 10 MB × 3 do compose, uma única conexão roda os 30 MB de retenção em cerca de 50 min. Seis conexões (seis usuários, porque o limite é por conexão: SEC-T12-03/P-03) fazem isso em menos de 10 min. É o mesmo cenário de abuso do SEC-T12-04: os 4101/4102 saem da retenção. Além disso, qualquer cliente dispara alertas de "Error" quando quer.

## 4. SEC-T12-07 → **fechado**

| Ponto do finding | Correção no #40 | Prova | Veredito |
|---|---|---|---|
| Sem prazo duro: a conexão velha com o socket travado só caía pelo keep-alive (30 s) | `Replace` arma `TimeProvider.CreateTimer(5 s)` (`ClientConnection.cs:27`, `:141-143`). `OnReplacedTimeout` descarta a fila (`_state = 2`) e aborta (`:177-183`). `AbortOnce` garante **uma** chamada a `_abort` e descarta o timer (`:186-197`). A corrida timer × fim do envio está coberta: se o envio termina antes de o timer existir, `Replace` descarta o timer (`:146`) | Testes do PR: `SEC_T12_07_replaced_connection_is_aborted_by_the_hard_timeout_even_if_send_hangs` (aborta aos 5000 ms, não aos 4999 ms, e o `SessionReplaced` pendente não sai) e `…_normal_replace_aborts_once_and_cancels_the_timer`. Testes novos: **`SEC_T12_07_production_wiring_aborts_a_stuck_replaced_connection_after_5_s`** (caminho real `ConnectionRegistry.Register(HubCallerContext)` → `ForHub`: o timer usa o `TimeProvider` do registro, `:62`, e o `HubCallerContext.Abort` da conexão velha é chamado aos 5 s com o envio do `IHubContext` travado) e **`SEC_T12_07_replace_after_overflow_is_marked_replaced_aborts_once_and_arms_no_timer`** (`IsReplaced` vale mesmo com a fila já estourada, `:136`; nenhum timer é armado; aborta 1 vez) | **Fechado** |
| A conexão velha podia receber o ack de um `Resync` em andamento | `RefuseIfReplaced` antes e **depois** de ler o snapshot (`TableHub.cs:136`, `:140`). Ele usa `ConnectionRegistry.IsCurrent(userId, connectionId)` (`:51-53`: a conexão atual, aberta e não substituída), aborta a conexão e lança uma `HubException` genérica ("Sessão substituída.") | Teste do PR `SEC_T12_07_Resync_in_flight_on_a_replaced_connection_is_refused` (snapshot preso num gate, substituição, ack não chega, 4106 gravado, conexão velha `Disconnected`). Teste do PR `SEC_T12_07_registry_does_not_treat_the_replaced_connection_as_current` | **Fechado** |

O timer do `TimeProvider.System` fica enraizado enquanto está agendado, então o GC não o perde mesmo que a `ClientConnection` saia do registro. Ele segura a conexão velha por no máximo 5 s. Numa reconexão em laço há no máximo um timer por substituição, e o limite disso é o mesmo da P-03.

## 5. `IHubFilter` para erro de binding do JSON → **desnecessário (e ineficaz)**

**Pergunta (P-02):** um payload que falha na desserialização ou no binding do SignalR passa pelo caminho de rate limit e log de comando inválido?

**Resposta: não, e nem um `IHubFilter` veria esse payload.** Teste **`SEC_H40_03_binding_failures_bypass_hub_filters_and_the_rate_limit_but_are_cheap_and_quiet`**: host igual ao `HubTestHost`, com um `IHubFilter` contador registrado no `HubOptions` global. O teste manda 60 invocações com campo extra (`seat`), `commandId` que não é `Guid`, `tableId` numérico e método inexistente, e mais um `PlaceBet` com enum numérico (`action: 4`). Resultado:

| Observação | Valor |
|---|---|
| `IHubFilter.InvokeMethodAsync` chamado | **0** vezes (só passa a contar com os `SyncClock` válidos: 11) |
| Rate limit consumido | **Nenhum**: depois das 61 falhas, no mesmo segundo, ainda há 10 `SyncClock` aceitos, e o 11º recebe `RATE_LIMITED` |
| Conexão | continua `Connected` |
| Gateway / mesa | 0 chamadas |
| Log em Information+ (todas as categorias) | **nenhum** (o SignalR grava em Debug) |
| Mensagem de erro ao cliente | genérica (`Failed to invoke '…' due to an error on the server.`), sem nome de campo nem detalhe do JSON. Atende `04` A2.3 (`EnableDetailedErrors = false`) |

**Por quê:** o `DefaultHubDispatcher` trata `InvocationBindingFailureMessage` (e o método desconhecido) respondendo com uma completion de erro **antes** de montar o pipeline de filtros e de instanciar o hub. O `Guard()` mora no método do hub. Um filtro só vê invocações que já passaram do binding, então não resolveria o caso.

**Decisão:**
- **`IHubFilter` para binding: desnecessário.** Ele não intercepta o caso, e o caso não tem o problema que motivou o SEC-T12-04: não há log em Information+, não há trabalho de mesa e não sobra estado. O custo por mensagem é o parse (≤ 32 KB hoje, ≤ 4 KB depois do SEC-H40-02) e uma resposta curta. É o mesmo custo de qualquer mensagem que nunca chega a um método: ping, `CancelInvocation` de id desconhecido, método inexistente.
- **Resíduo registrado como SEC-H40-03 (Info), adiado.** Limitar *mensagens* (e não só *comandos*) por conexão exige contar na camada de protocolo ou de conexão: um wrapper de `IHubProtocol.TryParseMessage`, middleware de conexão, ou limite na borda. Isso pertence ao mesmo trabalho da **P-03** (limite por `userId`/IP, SEC-T12-03), onde fica registrado. Não vale uma task sozinho.
- **Onde um `IHubFilter` é útil:** na correção do SEC-H40-01 (§6). Ali ele registra só as exceções **inesperadas** dos métodos do hub, numa categoria `Limiar.*`, e isso permite silenciar a categoria `DefaultHubDispatcher` sem perder erro real.

## 6. Findings

| ID | Sev. | Local | Achado | Cenário de abuso | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-H40-01 | Médio | `TableHub.cs:171`, `:135`, `:149`, `:251`, `:254-258` (`throw Invalid(...)` → `HubException`); categoria `Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher` (`FailedInvokingHubMethod`, **Error**, com exceção); `appsettings.json` (`Microsoft.AspNetCore: Warning`); `infra/docker-compose.yml:48-52` | Resíduo do SEC-T12-04. O 4105 foi para Debug, mas toda `HubException` lançada por um método do hub também gera 1 linha **Error** do SignalR com a pilha (≈ 0,9 KB). O filtro de produção deixa passar. O teste do #40 só olhava a categoria `TableHub`. O `RefuseIfReplaced` gera a mesma linha, mas só 1 vez por conexão substituída | §3: 10 inválidos/s por conexão não excedem o limite nem derrubam a conexão. Com 1 conexão, os 30 MB de log rodam em ≈ 50 min; com 6 usuários, em < 10 min. Os 4101/4102 saem da retenção (A6, "logs amostrados") e o atacante dispara alertas de Error quando quer | (a) `appsettings.json`: `"Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher": "Critical"`. (b) Um `IHubFilter` (ex.: `HubExceptionLogFilter`, registrado no `HubOptions` **global**, veja o SEC-H40-02) que deixa a `HubException` passar sem log e registra qualquer outra exceção em Error numa categoria `Limiar.Server.Hubs`, sem dado do cliente. Também precisa cobrir `OnConnectedAsync`/`OnDisconnectedAsync`. (c) Tirar o `Skip` de `SEC_H40_01_invalid_command_writes_no_line_at_Warning_or_above`. **Não** baixar `Microsoft.AspNetCore` para Information (veja o SEC-H40-04) | Gate M2: não. Release: sim (A6) |
| SEC-H40-02 | Baixo (pré-existente, M2-T5) | `HubServiceCollectionExtensions.cs:71-72` | O limite de 4 KB (`LimiarHubOptions.MaximumReceiveMessageSize`, changelog M2-T5 do `03`) vai para `HubOptions<TableHub>` com `AddOptions<…>().Configure(...)`. Esse caminho não marca `UserHasSetValues`, então o `HubConnectionHandler` ignora o `HubOptions<TableHub>` **inteiro** e usa o global (**32 KB**). Conferido: `IOptions<HubOptions<TableHub>>` vale 4096 e o global vale 32768. Uma `LeaveTable` de 8 KB é aceita e chega ao hub (4101 gravado). Um `IHubFilter` posto em `HubOptions<TableHub>` também é ignorado | Sem vazamento nem efeito em fichas. O parse por mensagem e o buffer por conexão podem ser 8 vezes maiores que o especificado, o que conta na meta de memória de `03` (≈ 40 KB por conexão) e no SEC-H40-03. A revisão M2-T12 assumiu "4 KB" ao classificar o SEC-T12-04 | Configurar o tamanho no `HubOptions` global (`AddOptions<HubOptions>().Configure<IOptions<LimiarHubOptions>>(…)`) ou usar `AddSignalR().AddHubOptions<TableHub>(…)`, que marca `UserHasSetValues` e copia o global. Tirar o `Skip` de `SEC_H40_02_message_above_4_KB_closes_the_connection` | não |
| SEC-H40-03 | Info | `DefaultHubDispatcher` (binding failure, método inexistente), `ConnectionRateLimiter` (só conta chamadas de método) | Mensagem que não chega a um método do hub não consome o rate limit e não é vista por `IHubFilter` (§5) | Flood de mensagens inválidas em uma conexão: só custa CPU de parse e banda de resposta. Não grava log em Information+, não gera trabalho de mesa e não deixa estado | Adiado para o trabalho da **P-03**: contar mensagens por conexão na camada de protocolo/conexão ou na borda. **Não** usar `IHubFilter` | não |
| SEC-H40-04 | Info | `Microsoft.AspNetCore.Hosting.Diagnostics` ("Request starting … `?access_token=<JWT>`", Information) | O JWT vai na query do WebSocket (`03` §3.1), e o log de início de requisição do ASP.NET o grava inteiro em Information. Hoje isso **só** fica fora dos logs porque o `appsettings.json` põe `Microsoft.AspNetCore` em Warning | Quem baixar esse nível para depurar (inclusive ao corrigir o SEC-H40-01) põe tokens de 15 min nos logs | Entra no item de `04` A6 "logs de produção amostrados: nenhum token". Ao corrigir o SEC-H40-01, mexer só na categoria `DefaultHubDispatcher`. Opcional: um teste que trave `Microsoft.AspNetCore.Hosting.Diagnostics` ≥ Warning na configuração de produção | não |
| SEC-H40-05 | Info | vários | Pontos conferidos **sem achado** (§7) | — | — | — |

## 7. Regressões do #40 (SEC-H40-05): nenhuma

| Critério | Verificação | Evidência |
|---|---|---|
| Regra 1 / `04` A1 regra 1 (identidade = `sub`) | `RefuseIfReplaced` usa `UserId` (claim) + `ConnectionId` só para saber **qual** conexão do mesmo usuário é a atual. O `ConnectionId` continua sendo endereço, não identidade | `TableHub.cs:199`, `ConnectionRegistry.cs:51-53` |
| `04` A1 regra 2 (`tableId` ≠ assento → `NOT_SEATED` + log suspeito) | Continua: `NOT_SEATED` e 4101 em Warning. Só o valor do cliente passa a ser saneado, e o hash é determinístico, então ainda dá para correlacionar as linhas | `TableHub.cs:206-212`; testes de §3 |
| `04` A1 regra 4 (JSON estrito) | Não mudou. Campo extra, tipo errado e enum numérico continuam recusados no binding | `SEC_H40_03_…` |
| Regra 3 / `04` A2 (visibilidade) | O #40 só **reduz** a saída: `Resync` recusado na conexão substituída, fila descartada no prazo duro (`_state = 2`). Nenhum DTO ou campo novo. As mensagens novas ("Sessão substituída.") são genéricas (A2.3) | `ClientConnection.cs:181`; `TableHub.cs:202` |
| Regra 4 (servidor é dono do tempo) | O prazo duro usa o `TimeProvider` injetado (`TimeProvider.System` em produção), sem relógio do cliente. Deadlines e timeouts de turno não mudaram | `ConnectionRegistry.cs:62`; `SEC_T12_07_production_wiring_…` |
| `04` A4 / `03` §3.3 (rate limit e idempotência) | 10/s por conexão, 3 excessos em 60 s → fecha (HUB-03 verde). A recusa por limite continua fora do cache de idempotência. O replay idempotente continua consumindo token, como antes | `TableHub.cs:166-173`; suíte do Server verde |
| Concorrência | `_replaced` é gravado sob o `_gate` antes do `IsOpen`. `AbortOnce` é idempotente por `Interlocked`. O timer é descartado nos dois lados da corrida com o fim do envio. Exceção do `_abort` é engolida com log em Debug | `ClientConnection.cs:131-146`, `:186-197` |
| Comandos de jogo na conexão substituída | Na janela de ≤ 5 s, `PlaceBet`/`HitOrStay`/etc. da conexão velha ainda são aceitos. É o **mesmo** usuário e passa pela mesma validação da mesa, então não há escalada. O finding só pedia o `Resync`. Fica anotado, sem ação | `TableHub.cs:155-164` |
| Log por substituição | `ConnectionRegistry.cs:75` grava 1 Information por substituição. Já existia antes do #40. Reconexão em laço fica na P-03 | — |

## 8. Execução dos testes

Na branch `docs/revisao-security-hub-hardening` (= `main` `df48ce5` + este documento + `Security/HubHardeningVerificationTests.cs`), em `backend/`:

- `dotnet build -c Release`: 0 erros, 0 avisos.
- `dotnet test -c Release`: **todos verdes**.

| Projeto | Passaram | Ignorados |
|---|---|---|
| Contracts | 68 | 0 |
| Bots | 82 | 0 |
| Simulator | 12 | 0 |
| Server | **292** (287 da `main` + 5 desta revisão) | **2** (`SEC_H40_01_…`, `SEC_H40_02_…`: `Skip` com ticket P-14) |
| Engine | 200 | 0 |

Os 2 testes com `Skip` foram rodados sem o `Skip` e **falham** na `df48ce5`, o que reproduz os findings:
- `SEC_H40_01_invalid_command_writes_no_line_at_Warning_or_above` → `Assert.DoesNotContain() Failure: Filter matched in collection` (`FailedInvokingHubMethod`, Error);
- `SEC_H40_02_message_above_4_KB_closes_the_connection` → `TimeoutException` (a conexão não fecha: a mensagem de 8 KB é processada).

Quem corrigir tira o `Skip` no mesmo PR.

## 9. Tickets propostos

| Ticket | Agente · modelo | Conteúdo | Prioridade |
|---|---|---|---|
| `fix/hub-log-e-tamanho` | BE · Sonnet 5.5 · medium | SEC-H40-01 (categoria do dispatcher + `IHubFilter` de exceções inesperadas no `HubOptions` global) e SEC-H40-02 (4 KB no `HubOptions` global ou `AddHubOptions`). DoD: os 2 testes sem `Skip`, verdes; HUB-01..04 verdes; revisão do Security | Antes do release (A6). Barato, então pode ir antes do gate M3 |
| (junto da P-03) | BE | SEC-H40-03: limite de **mensagens** por conexão na camada de protocolo/conexão | M4 |
| (A6) | SEC | SEC-H40-04: ao amostrar os logs de produção, conferir que não há `access_token` | Release |

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-06 | SEC-P02 | Revisão pós-merge do #40: SEC-T12-07 fechado; SEC-T12-04 parcialmente fechado (resíduo SEC-H40-01); `IHubFilter` para binding desnecessário (SEC-H40-03); SEC-H40-02 pré-existente (4 KB não aplicado); sem regressões; sem veto | Security & Anti-Cheat |
