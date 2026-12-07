# M2-T8 — Revisão de segurança pós-merge: sair, recompra, AFK e cash-out (#35) + transporte e segredo do staging (#34)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-06
**Base revisada:** `main` em `950c2d8`. Os números de linha deste documento se referem a esse commit. O PR #40, mergeado depois, desloca linhas de `Matchmaker.cs`, `TableActor.cs` e `TableHub.cs`, mas não muda nenhum dos trechos citados nos findings.
- PR #35 (M2-T8), revisão pós-merge: `git diff ab2b1f7..3d21359 -- backend/` (commits `e940de8`, `d9bd7c6`, `df79732`, `e5f32ab`; 5 arquivos, +1047/−10).
- PR #36 (D-028): lido para não duplicar o que já virou M4-T18..T20.
- PR #34: `git diff ab2b1f7^1 ab2b1f7` (5 arquivos, +47/−4).
- **Verificação do PR #41** (SEC-T8-01/02, D-030): §7. Base: `main` em `df48ce5`, com `backend/src` idêntico ao merge `10cdadc` (`git diff 10cdadc^1 10cdadc -- backend/ docs/`). As linhas citadas em §7 se referem a esse commit.

**Critérios:** regras de ouro 1, 5 e 6; `04` A1 (autoridade), A2 (visibilidade), A4 (rate limit e idempotência) e A6 item 7; `03` §3.1, §3.3 e §5. Também foram analisadas as corridas pedidas no ticket: cash-out × fim de mão, recompra concorrente, AFK × Leave e reconexão.

## 1. Resumo

| Severidade | Quantidade |
|---|---|
| Crítico | **0** |
| Alto | **0** |
| Médio | 2 (SEC-T8-01, SEC-T8-02) |
| Baixo | 3 (SEC-T8-03, SEC-T8-04; SEC-T8-07 na verificação do #41) |
| Info | 3 (SEC-T8-05, SEC-T8-06; SEC-T8-08 na verificação do #41) |

**Sem veto para o gate M2.** Nenhum finding dá fichas, saldo ou informação oculta a um cliente **pelo fio** no código de hoje.

O SEC-T8-01 merece atenção. Ele cria fichas sem débito, e isso foi reproduzido em teste (Apêndice A). Hoje só se chega a ele chamando `Matchmaker.RebuyAsync` com uma chave não nula, e o hub sempre passa `null`. Mas a M4-T18, do jeito que está escrita (D-028), liga o `commandId` do cliente a essa chave. Se for implementada sem a correção, o finding passa a **Crítico explorável por qualquer cliente**. Por isso o Security **veta antecipadamente o merge da M4-T18**, e de qualquer PR que passe chave de recompra não nula, até a correção proposta em `fix/recompra-replay-sem-debito`.

> **Atualização (verificação do #41, §7):** SEC-T8-01 e SEC-T8-02 **corrigidos e verificados**. O veto à M4-T18 foi **retirado com condições de aceite** (§7.4), que entram no DoD dela por mudança de spec (pendência para o Orquestrador). Findings novos: SEC-T8-07 (Baixo) e SEC-T8-08 (Info).

Sobre o PR #34:
- **Fecha SEC-T12-02 e SEC-T12-05**, conferidos na prática (§4).
- O **item 7 do A6 continua desmarcado**. A metade "WebSocket sem fallback" está comprovada na API e na borda. A metade "TLS somente" está configurada, mas só pode ser comprovada contra o staging no ar (§4.3).

## 2. Escopo

| Área | Arquivos | Observação |
|---|---|---|
| Mesa | `Tables/TableActor.Cash.cs` (novo), `Tables/TableActor.cs` (`partial`, chamada a `Account`) | Comandos condicionais ao ocupante, pré-checagem da recompra, livro de fichas (INV-02 da mesa) |
| Matchmaker | `Matchmaking/Matchmaker.cs` (`LeaveCoreAsync`, `RebuyCoreAsync`, `TopUpAndSubmitAsync`, `OnPlayerRemovedAsync`, `OnHandSettledAsync`) | Ordem débito → mesa → estorno; cash-out por `PlayerRemoved` |
| Carteira (leitura) | `Wallet/InMemoryWalletService.cs`, `Wallet/InMemoryEscrowStore.cs`, `Wallet/IWalletService.cs` | Não mudaram no #35, mas são o ledger que o #35 movimenta |
| Hub (leitura) | `Hubs/TableGateway.cs:48-56`, `Hubs/TableHub.cs:109-115, 163-167`, `Hubs/CommandIdempotencyCache.cs` | Caminho de `LeaveTable`/`Rebuy` até o Matchmaker; SEC-T12-04/07 **não reavaliados aqui**: foram corrigidos pelo PR #40 (`fix/hub-hardening`, mergeado na `main` em `5a11bc6`, depois desta base) e aguardam a verificação do Security |
| Motor (leitura) | `Limiar.Engine/Table/TableEngine.cs:56-91` (saída e `DoRebuy`) | Validação de valor e fase |
| Testes | `Tables/CashFlowHubTests.cs`, `Tables/TableActorCashTests.cs` | AFK-03, CASH-01..04, INV-02 |
| Infra (#34) | `Hubs/HubServiceCollectionExtensions.cs:98-99`, `Security/WebSocketOnlyTransportTests.cs`, `infra/docker-compose.yml`, `infra/.env.example`, `infra/README.md` | |

### Já registrado em D-028, não duplicado aqui

- **M4-T18:** a recompra repetida depois da janela de 60 s do `CommandIdempotencyCache` (ou depois de reconectar) gera **2 débitos legítimos**. Isso é cobrança em dobro, não criação de fichas. O motivo é que o gateway gera um `Guid` novo como chave (`TableGateway.cs:55` → `Matchmaker.cs:439`). O SEC-T8-01 abaixo é um risco **diferente**, que aparece justamente ao implementar a M4-T18.
- **M4-T19:** `TableActor.SubmitAsync(Rebuy)` público (recompra sem débito por fora do Matchmaker).
- **M4-T20:** reação à violação da INV-02 (hoje só `LogCritical`). O SEC-T8-02 trata de outra coisa: **o que** o detector consegue ver.

## 3. Findings

| ID | Sev. | Local | Achado | Cenário de abuso | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-T8-01 | **Médio** (latente; vira **Crítico** com a M4-T18 como escrita) | `Wallet/InMemoryWalletService.cs:93` (replay de `TopUpAsync` devolve `Success` igual ao de um débito novo); `:112-130` (o estorno grava `revert:<chave>`, mas a chave original continua `Ok` em `_applied`); `Matchmaking/Matchmaker.cs:439` (chave `rebuy:{tableId}:{seat}:{key}`), `:449-466` (`TopUpAndSubmitAsync` trata qualquer `debit.Ok` como débito feito e manda `Rebuy` à mesa) | A idempotência da recompra fica **só no débito**, não na operação inteira. Repetir uma chave já usada devolve `Ok` **sem debitar** e a mesa **aplica a recompra de novo**. O resultado são fichas criadas sem débito, violando as regras de ouro 5 e 6. O livro da mesa não acusa nada (SEC-T8-02). | **Hoje:** só por quem chama `Matchmaker.RebuyAsync(userId, amount, key)` com `key` não nula, o que hoje só acontece em testes. Apêndice A: 2 recompras de 100 com a chave `cmd-1` deixam o stack em 600 com o escrow em 500 e só 500 debitados. Depois de uma mão, o escrow passa a 590 e a saída credita **+100 fichas do nada** (`ChipsInSystem` 100100 ≠ `Granted` 100000). Sem mão no meio, o cash-out de 600 falha contra o escrow de 500 (ver SEC-T8-03). **Com a M4-T18** (chave `rebuy:{userId}:{commandId}`), qualquer cliente faz `Rebuy` com `commandId = X`, espera > 60 s e reenvia `X` na próxima oportunidade de recompra: ganha `amount` fichas por repetição, até o máximo do buy-in. Também funciona assim: `X` é recusado pela mesa depois do débito (fase mudou entre a pré-checagem e o `Rebuy`) e é estornado; o reenvio de `X` encontra a chave `Ok` e credita sem débito. | Ticket **`fix/recompra-replay-sem-debito`** (BE, Opus · high), **antes ou dentro da M4-T18**: (1) `WalletResult` ganha `Replayed` (ou `IWalletService` devolve o resultado gravado com essa marca). O Matchmaker **nunca** manda `Rebuy` à mesa num replay: devolve o desfecho gravado da operação inteira (`aplicada v=N` / `recusada CODE`), guardado junto com a chave. (2) O estorno marca a chave original como "estornada", e reusar a chave devolve a recusa original. (3) A chave fica presa ao conteúdo `(userId, tableId, seat, amount)`: mesma chave com outro conteúdo dá `INVALID_AMOUNT`/conflito, como faz o `UNIQUE` do ledger no M4. (4) Os testes do Apêndice A passam a ser de regressão (LED-01/INV-02). (5) DoD da M4-T18 acrescido de "mesma chave depois de recusa+estorno" e "mesma chave com outro `amount`". | Gate M2: **não** (sem caminho pelo fio). **Veto do Security ao merge da M4-T18**, e de qualquer PR que passe chave não nula, sem a correção. · itens (1)–(5) corrigidos em `fix/recompra-replay-sem-debito` (#41, D-030) · **verificado pelo Security** (§7.1). Veto da M4-T18 **retirado com condições** (§7.4) |
| SEC-T8-02 | Médio | `Tables/TableActor.Cash.cs:29-43` (`TableCashBook.With`), `:143-152` (`Account`) | O "INV-02 da mesa" é **autorreferente**: compara `ChipsOnTable` com um livro montado só com os eventos da própria mesa (`PlayerSeated`, `PlayerRebought`, `PlayerRemoved`). Ele pega bug do engine que mexa em stack sem evento, mas **não pega divergência mesa ↔ ledger/escrow**, que é a classe de bug que importa para a regra de ouro 6. A conferência global (carteiras + bancas + mesas = concedido) só existe nos testes (`CashFlowHubTests.cs:717`, `MatchmakerHarness.ChipsInSystem`). | No Apêndice A, com 100 fichas criadas, `ConservationViolations = 0` e `ReadCashAsync().Conserved = true`. Em produção, uma criação de fichas como a do SEC-T8-01 ou um estorno perdido passa sem log `INV-02`, e o `LogCritical` só aparece mais tarde, no cash-out (quando aparece). Quem lê "INV-02 conferida a cada lote" (changelog do `03`) tem uma falsa garantia. | Conferir a mesa contra o escrow em cada fim de mão, no Matchmaker, depois do `PersistHandAsync` em `OnHandSettledAsync`: `Σ escrow(tableId) == Σ PotsAwarded.Stacks + Σ PendingTopUps`. Conferir também o ledger por mesa: `Σ débitos(table_buyin/bot_*, refId = tableId) − Σ estornos − Σ cash-outs == book.Expected`. Divergência gera `INV-02-LEDGER` crítico. Incluir na spec da **M4-T20** (a reação vale para os dois detectores) e no checklist A6. | não · detector corrigido em `fix/recompra-replay-sem-debito` (#41, D-030) · **verificado pelo Security** (§7.2); reação e item A6 ficam na M4-T20 |
| SEC-T8-03 | Baixo | `Matchmaking/Matchmaker.cs:506-536` (`OnPlayerRemovedAsync`) | Quando o `CashOutAsync` falha (`INVALID_AMOUNT`: valor acima do escrow; `NOT_SEATED`: sem escrow), o Matchmaker só grava `LogCritical` e segue em frente: tira o usuário do registro e chama `OnUnseated(..., cashOut)`. O escrow fica **órfão** e as fichas, presas nele. Como o `BuyInAsync` recusa o usuário que tem escrow, ele fica **preso em `ALREADY_SEATED`** até o processo reiniciar (na memória, perde tudo; no M4 o crash recovery leria esse escrow de novo). | Só acontece depois de outro bug (SEC-T8-01, engine, estorno perdido), então não é explorável sozinho. Apêndice A, teste `a`: depois da saída, a carteira continua em 99500, o escrow órfão em 500 e o `rejoin` volta `Rejected ALREADY_SEATED`. Em dinheiro, a falha é segura (não cria fichas), mas o usuário perde acesso e não há reconciliação. | Na falha: deixar o escrow em quarentena (`status = 'disputed'`), não chamar `OnUnseated` com um `cashOut` que não aconteceu, gerar alerta e permitir novo buy-in só depois de reconciliar. Reconciliação no job de crash recovery do M4 (escrow sem mesa viva → cash-out pelo `stack` gravado). Pode ir junto com a M4-T20. | não |
| SEC-T8-04 | Baixo | `Matchmaking/Matchmaker.cs:172-185` (leitor único global), `:421`, `:435`, `:455` (o loop espera a fila da mesa: `LeaveAsync`, `CheckRebuyAsync`, `RebuyAsync`); `Hubs/TableHub.cs:163-167` (limite por conexão, igual para todos os comandos) | O Matchmaker é um actor **global**, e para cada `LeaveTable`/`Rebuy` ele espera **dentro do próprio loop** a fila de uma mesa: duas idas na recompra (pré-checagem e aplicação), uma na saída. O padrão já existia antes do #35; a pré-checagem acrescenta uma ida. `Rebuy`/`LeaveTable` usam o mesmo orçamento de 10 cmd/s por conexão dos comandos de jogo, sem limite próprio de carteira. | Combinado com o SEC-T12-03(b) (fila da mesa ilimitada, inchada por reconexões em laço), um usuário atrasa a mesa dele e, com um `Rebuy` por vez, prende o Matchmaker. Enquanto isso **todas** as mesas esperam: cash-out de quem sai, buy-in de quem entra e troca bot → humano. Nenhuma ficha se perde (a fila só atrasa), mas o efeito de uma mesa vira efeito global. | Timeout nas chamadas do Matchmaker à mesa (ex.: 2 s → `WRONG_PHASE`, e no estorno de recompra já debitada o resultado continua sendo esperado fora do loop). Ou serializar por mesa em vez de globalmente. Limite por usuário para comandos de carteira (ex.: `Rebuy` 1/s, 10/min), junto com a correção do SEC-T12-03. Registrar em `04` A4. | não |
| SEC-T8-05 | Info (#34) | `Hubs/HubServiceCollectionExtensions.cs:98-99`; `Security/WebSocketOnlyTransportTests.cs` | A rota de **envio** do long polling (`POST /hubs/table?id=<connectionToken>`) responde `200` enquanto o WebSocket daquela conexão ainda não abriu (o transporte ainda não está definido). Ela exige o mesmo usuário: `401` sem token, `403` "The user associated with this connection changed" com token de outro usuário, `405` depois de o WebSocket abrir. Não é fallback, porque não existe canal de recebimento: GET e SSE dão `404`. Na borda, o Caddy só deixa passar o `POST …/negotiate`. Os testes do #34 só cobrem o GET. | Nenhum ganho: os bytes entram na própria conexão do usuário e passam pelo mesmo parser e pelo mesmo `Guard()` quando o WebSocket abre. Fica o token na query de mais uma requisição HTTP, o que só importa sem o Caddy. | Acrescentar ao `WebSocketOnlyTransportTests` os casos `POST ?id=` (esperar `≠ 200`, ou documentar o `200` pré-WebSocket como aceito), SSE (`Accept: text/event-stream` → `404`) e `negotiateVersion=0`. Não muda código de produção. | não |
| SEC-T8-06 | Info | vários | Pontos conferidos **sem achado** (ver §3.1) | — | — | — |

### 3.1 Pontos conferidos sem achado (SEC-T8-06)

| Tema | Verificação | Evidência |
|---|---|---|
| Comando atrasado atinge o próximo ocupante | `Owned(seat, playerId)` na thread da mesa recusa (`NOT_SEATED`, sem efeito) se o assento mudou de dono ou está `Leaving`. Fecha, para `LeaveTable`/`Rebuy`, o TOCTOU registrado na M2-T6. | `TableActor.Cash.cs:126-134`; `TableActorCashTests` (`NOT_SEATED` para outro `playerId` e assento reocupado) |
| AFK × Leave, saída dupla, reconexão | A fila da mesa serializa os dois caminhos. O segundo encontra `Leaving`/vazio, então há **um** `PlayerRemoved` e **um** cash-out. A chave `cashout:{tableId}:{seat}:{stateVersion}` é única na mesa. O registro é por `userId`, então a reconexão não cria um segundo caminho. | `CashFlowHubTests`: `AFK_timeout_racing_the_players_own_leave_…` (seeds), `Leaving_between_hands_twice_concurrently_and_after_reconnecting_…` |
| Cash-out × fim de mão | `PotsAwarded` e `PlayerRemoved` chegam ao Matchmaker na ordem da mesa, então o escrow já está com o stack da mão quando o cash-out chega. O `PlayerRemoved` no meio da mão leva `CashOut` ≤ stack do fim da mão anterior ≤ escrow. A carteira recusa `Amount > escrow` (`InMemoryWalletService.cs:141`). | `CASH_01_leaving_mid_hand_…`; `INV_02_holds_across_many_hands_…` (seeds) |
| Recompra concorrente / no meio da mão | O Matchmaker processa uma mensagem por vez. A segunda recompra faz a pré-checagem sobre o estado com a primeira já aplicada, então o máximo do buy-in vale. Quem está na mão em curso recebe `WRONG_PHASE` (`TableEngine.cs:73-74`). Se a fase muda entre a pré-checagem e o `Rebuy`, há estorno, e o escrow ainda existe nesse momento porque o `PlayerRemoved` concorrente espera na fila do Matchmaker. | `CASH_02_…`, `TableActorCashTests` |
| Autoridade do servidor | O `amount` do cliente é só intenção: `≤ 0` é recusado no Matchmaker, mín/máx no engine, saldo na carteira. O valor do cash-out é decidido pela mesa (`PlayerRemoved.CashOut`) e limitado ao escrow. Overflow em `seat.Stack + cmd.Amount` não passa: com `Stack ≥ 0` e `Amount ≤ 2⁶³−1`, o overflow dá negativo, que cai em `< MinBuyIn` → `INVALID_AMOUNT`. | `TableEngine.cs:76-78` |
| Saldo nunca negativo | `MoveUser` lança em `after < 0`; o débito confere saldo antes, sob o mesmo lock do escrow. | `InMemoryWalletService.cs:75, 100, 187-190` |
| Pré-checagem sem efeito colateral | Roda `TableEngine.Apply` (puro) sobre `_current.State` e descarta o resultado. O `NoRandomness` impede que ela consuma o RNG do jogo. Se o engine chamasse o RNG, a exceção iria para o `reply` de `InvokeAsync` (`TableActor.cs:131-133`) sem derrubar a mesa. | `TableActor.Cash.cs:106-123` |
| Recompra de bot | Chave `botrebuy:{tableId}:{seat}:{handNumber}`: um `PotsAwarded` por mão, sem reuso. A recompra de bot não tem pré-checagem: uma recusa gera débito e estorno na banca, sem efeito líquido. | `Matchmaker.cs:561` |
| Visibilidade | O #35 não cria evento nem campo de contrato ("sem mudança no contrato SignalR"). `PlayerRebought {amount, stack}` e `PlayerRemoved.cashOut` são públicos por desenho (o stack é público). `RebuyOffer.walletBalance` só vai ao dono (regra já coberta pela M2-T4/PROJ). O log `INV-02` não traz carta nem token. | `03` §3.6; `TableActor.Cash.cs:149-151` |

## 4. PR #34 — SEC-T12-02, SEC-T12-05 e A6 item 7

### 4.1 SEC-T12-02 (hub aceitava LongPolling/SSE na API) → **corrigido**

`MapHub<TableHub>(Path, o => o.Transports = HttpTransportType.WebSockets)` (`HubServiceCollectionExtensions.cs:98-99`). Conferido com o servidor real (Kestrel, `Development`, `http://127.0.0.1:5099`, token de `/dev/token`) sobre a `main` `950c2d8`:

| Requisição | Resultado |
|---|---|
| `POST /hubs/table/negotiate?negotiateVersion=1` | `availableTransports = [WebSockets (Text, Binary)]` |
| `POST …/negotiate?negotiateVersion=0` | `[WebSockets]` |
| `POST …/negotiate` sem token | `401` |
| `GET /hubs/table?id=…` (long polling) | `404` "LongPolling transport not supported by this end point type" |
| `GET /hubs/table?id=…` com `Accept: text/event-stream` | `404` "ServerSentEvents transport not supported…" |
| Upgrade WebSocket com token | `101 Switching Protocols` |
| `POST /hubs/table?id=…` antes do WebSocket abrir | `200`, mesmo usuário (ver SEC-T8-05) |

Os testes `Security/WebSocketOnlyTransportTests` (2) estão verdes na suíte (§5).

### 4.2 SEC-T12-05 (segredo do `PlayerDirectory` ausente no compose) → **corrigido**

- `docker-compose.yml`: `PlayerDirectory__Secret: "${PLAYER_DIRECTORY_SECRET:?…}"`.
- `.env.example`: a variável, com a instrução `openssl rand -base64 32`.
- `README`: passo de geração com `sed` e `chmod 600 .env`.
- O `.env` está no `infra/.gitignore`.

Conferido com `docker compose config`:
- sem a variável, falha com `required variable PLAYER_DIRECTORY_SECRET is missing a value`;
- com ela, gera a configuração.

O `openssl rand -base64 32` dá 44 bytes ASCII, acima dos 32 que o `PlayerDirectorySecret.Read` exige (`Program.cs:100-106`; ele confere o tamanho dos bytes UTF-8 da string). Assim ninguém precisa "consertar" o deploy com um segredo no `appsettings.json`.

### 4.3 A6 item 7: **continua desmarcado**, com nota

| Parte do item | Estado | Evidência / pendência |
|---|---|---|
| "WebSocket sem fallback para long polling (`HttpTransportType.WebSockets`)" | **Comprovado** | API: §4.1. Borda: o `Caddyfile` responde `403 transport-blocked` para tudo em `/hubs/*` que não seja `POST …/negotiate` nem Upgrade WebSocket |
| "TLS somente" | **Configurado, não comprovado** | Configuração conferida: a API só usa `expose: 8080` na rede interna, sem `ports`; só o Caddy publica 80/443, com HTTPS automático (Let's Encrypt), redirecionamento 80 → 443 e `Strict-Transport-Security`. A prova depende do staging no ar: falta rodar `infra/smoke.sh` (TLS válido, HTTP → HTTPS e bloqueios na borda) contra o domínio real e anexar a saída. Nesta sessão não há staging nem domínio. |

**Decisão:** não marcar. O A6 é o checklist de release e o item é uma frase só: marcar metade dele esconderia a parte que falta comprovar. O item é marcado quando a saída do `smoke.sh` verde contra o staging (gate M2, "staging no ar", M2-T13) for anexada. O próximo dono do item é quem fizer o deploy de staging, com a revisão do Security.

## 5. Execução dos testes

Na branch `docs/revisao-security-m2-t8` (= `main` `950c2d8` + só docs): `dotnet build -c Release` e `dotnet test -c Release` em `backend/`. Resultado em §5.1.

O teste de reprodução do Apêndice A rodou **temporariamente** em `backend/tests/Limiar.Server.Tests/Matchmaking/` e foi apagado antes do commit (esta task não altera código).

### 5.1 Resultado

`dotnet build -c Release`: 0 erros. `dotnet test -c Release`: **todos verdes**, sem o teste temporário.

| Projeto | Passaram |
|---|---|
| Contracts | 68 |
| Bots | 82 |
| Simulator | 12 |
| Server | 258 (inclui `Security/WebSocketOnlyTransportTests` 2/2 e `Tables/CashFlowHubTests`) |
| Engine | 200 |

Os testes existentes passam porque nenhum deles repete uma chave de recompra. O SEC-T8-01 só aparece com o Apêndice A.

## 6. Tickets propostos

| Ticket | Agente · modelo | Conteúdo | Prioridade |
|---|---|---|---|
| `fix/recompra-replay-sem-debito` | BE · Opus · high | SEC-T8-01, itens (1)–(5). Pode ser absorvido pela M4-T18, desde que o DoD dela inclua os testes do Apêndice A | Antes da M4-T18, ou dentro dela |
| (spec da M4-T20) | SEC | SEC-T8-02 (detector mesa ↔ escrow/ledger) e SEC-T8-03 (quarentena do escrow quando o cash-out falha) na mesma regra de reação | M4 |
| (junto da correção do SEC-T12-03) | BE | SEC-T8-04: timeout nas chamadas do Matchmaker à mesa e limite por usuário para `Rebuy` | M4 |
| (teste) | QA/SEC | SEC-T8-05: casos `POST ?id=`, SSE e `negotiateVersion=0` no `WebSocketOnlyTransportTests` | Baixa |

## 7. Verificação do #41 (D-030)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-06 · **Pendência:** P-01 de `docs/STATUS.md`.
**Base:** `main` em `df48ce5` (o `backend/src` é igual ao merge `10cdadc` do #41). Lido: `git diff 10cdadc^1 10cdadc -- backend/ docs/` (11 arquivos, +625/−55).
**Critérios:** regras de ouro 5 e 6; `04` A1 e A4; `03` §5, regras 5 e 6 (D-030); DoD da M4-T18 alterado na D-030.

### 7.1 SEC-T8-01 → **corrigido e verificado**

| Item da correção | Onde | Verificação |
|---|---|---|
| (1) Replay marcado e nunca reaplicado na mesa | `Wallet/IWalletService.cs:26` (`WalletResult.Replayed`); `Wallet/InMemoryWalletService.cs:252-255` (`Replay`: desfecho gravado `with { Replayed = true }`); `Matchmaking/Matchmaker.cs:501-502` (com chave, o desfecho gravado é consultado **antes** da pré-checagem e devolvido sem ir à mesa); `:533-539` (segunda barreira: `debit.Replayed` nunca chega ao `Actor.RebuyAsync`) | Apêndice A rodado de novo, sem mudança, contra esta base: `A: r1=True r2=True stack=500 escrow=500 wallet=99500 wallet+house+mesa=100000 granted=100000`; `A: leave=True wallet=100000 escrowOrfao= unseated=500`; `A: rejoin=Seated`; `B: stackAntesDeSair=490 wallet=99990 escrow= ChipsInSystem=100000 granted=100000`. **Nenhuma ficha criada**, sem escrow órfão, `rejoin` volta a funcionar (o SEC-T8-03 deixa de ser alcançável por esse caminho). O teste foi apagado depois (já existe como regressão em `Matchmaking/RebuyReplayTests.cs:26-79`) |
| (2) Estorno grava a recusa na chave original | `InMemoryWalletService.cs:139` (só estorna débito `Ok` com o mesmo conteúdo), `:149` (a chave original passa a `Fail(refusalCode)`), sob o mesmo `lock` do débito e do escrow | `RebuyReplayTests.cs:85-150` (recusa da mesa depois do débito → repetição devolve `WRONG_PHASE` sem lançamento; chave estornada reenviada quando a recompra valeria → recusada, stack 400) |
| (3) Chave presa ao conteúdo | `InMemoryWalletService.cs:260` (`topup\|mesa\|assento\|valor`), `:252-255` (outro conteúdo → `INVALID_AMOUNT` marcado como replay); a chave do Matchmaker é `rebuy:{userId}:{key}` (`Matchmaker.cs:500`), então o usuário entra pela chave | `RebuyReplayTests.cs:152-170`; `InMemoryWalletTests.Top_up_key_is_bound_to_its_content` |
| (4) Apêndice A como regressão | `RebuyReplayTests.cs:26-79` | verdes |
| (5) DoD da M4-T18 | `docs/06` linha M4-T18 (D-030) | conferido: inclui recusa+estorno, outro `amount`, `RebuyReplayTests`, `INV-02-LEDGER` e LED-01. **Faltam** as condições de §7.4 |
| Buy-in (mesmo padrão) | `Matchmaker.cs:373` (replay de buy-in nunca manda `SitDown`), `:738` (bot) | `RebuyReplayTests.Repeated_buy_in_key_never_seats_again` |

**Caminhos alternativos** (pensando na chave controlada pelo cliente da M4-T18), cobertos por testes novos em `backend/tests/Limiar.Server.Tests/Security/RebuyKeyAbuseSecurityTests.cs`:

| Caminho | Resultado | Teste |
|---|---|---|
| Mesma chave com outro valor | `INVALID_AMOUNT`, sem lançamento | `RebuyReplayTests.Same_key_with_another_amount…` e o teste de estadia anterior abaixo |
| Mesma chave 16× em paralelo | o Matchmaker é leitor único (`Matchmaker.cs:196-209`) e a 1ª recompra termina inteira (débito → mesa → resposta) antes da 2ª: 16 respostas `Ok`, **1** débito, **1** `PlayerRebought`, stack 500 | `Same_key_fired_concurrently_debits_and_applies_once` |
| 10 chaves distintas em paralelo (buy-in 700, máx. 1000) | 3 aplicadas, 7 `INVALID_AMOUNT` na pré-checagem; débitos = aplicações; stack = escrow = 1000 | `Distinct_keys_fired_concurrently_respect_the_max_buy_in_and_debit_once_each` |
| Replay depois de cash-out/`PlayerRemoved` e volta ao **mesmo** assento | conteúdo igual → devolve o desfecho gravado ("aplicada", desfecho da estadia anterior), **sem débito e sem ir à mesa**; outro valor → `INVALID_AMOUNT`. Stack e escrow da estadia nova intactos (ver SEC-T8-08 c) | `Key_from_a_previous_sitting_replayed_after_cash_out_and_rejoin_changes_nothing` |
| Replay noutra mesa | `INVALID_AMOUNT`, sem efeito | `Key_replayed_at_another_table_is_invalid_amount_without_effect` |
| Recompra e replay durante o drain | o drain tira quem está fora de mão (cash-out pelo `PlayerRemoved`); depois disso as duas dão `NOT_SEATED` antes de tocar na carteira (`Matchmaker.cs:495-496`); tudo volta à carteira, sem escrow | `Replay_and_new_rebuy_during_drain_mint_nothing` |
| Falha no meio: débito → mesa recusa → estorno **falha** | sem criação de fichas; o replay não debita nem vai à mesa; a `INV-02-LEDGER` acusa. Mas a chave fica "aplicada" e as fichas debitadas somem no cash-out: **SEC-T8-07** | `Debit_then_table_refusal_then_failed_revert_mints_nothing_and_is_flagged_by_INV_02_ledger` |
| Colisão de chave entre usuários | `rebuy:{userId}:{commandId}` só é injetiva se o `commandId` não tiver `:`; no fio ele é `Guid` tipado (`TableHub.cs:166-171`), então hoje é. O conteúdo da recompra não inclui o dono (SEC-T8-08 a) | análise |
| Débito duplo pela janela de 60 s / reconexão | a carteira guarda o desfecho sem prazo (`_applied`), independente do `CommandIdempotencyCache`; a chave é por `userId`, não por conexão | `RebuyReplayTests` (com a chave do cliente ligada pela M4-T18, o DoD dela cobre o `FakeClock` + reconexão) |
| Escrow órfão por chave do cliente | nenhum caminho de replay toca no escrow (`Replay` retorna antes de qualquer `_escrow.*`) | todos os testes acima terminam com `Escrow.FindByUserAsync("a") == null` depois da saída e `ChipsInSystem == Granted` |

**Conclusão SEC-T8-01:** com a chave controlada pelo cliente, não há caminho que crie fichas nem que debite duas vezes a mesma chave. O caminho de estorno que falha (SEC-T8-07) não cria fichas, mas responde "aplicada" ao replay e perde as fichas do usuário. Hoje esse caminho é inalcançável na memória; no M4, com o banco, deixa de ser.

### 7.2 SEC-T8-02 → **corrigido e verificado**

- **Fontes independentes.** O livro da mesa é refeito pelo Matchmaker com os eventos publicados (`Matchmaker.cs:567`, `TableCashBook.With`). O lado do ledger é `GetTableNetAsync` (`IWalletService.cs:75`), somado lançamento a lançamento pela carteira (`InMemoryWalletService.cs:238`, `refId = tableId`), sem ler a mesa. A comparação é `ledger == livro + pendentes && Σ escrow == livro + pendentes` (`Matchmaker.cs:678-694`, `:686`), feita a cada `PotsAwarded`, **depois** do `PersistHandAsync` (`:649-650`).
- **Ressalva (sem finding):** o `PersistHandAsync` acabou de reescrever o escrow de quem jogou a mão com o stack da mesa. Para esses assentos, o lado do escrow fica quase autorreferente: só pega divergência em quem não jogou a mão ou em pendentes. **A independência vem do lado do ledger**, e é ela que pega os dois sentidos.
- **Testes que quebram se mesa e ledger divergirem:**
  - mesa > ledger (recompra aplicada sem débito): `RebuyReplayTests.INV_02_ledger_flags_chips_the_table_has_but_the_ledger_never_debited` (`:227-243`). A INV-02 da mesa fica em 0 e a `INV-02-LEDGER` acusa.
  - ledger > mesa (débito que a mesa nunca recebeu, estorno perdido): `RebuyKeyAbuseSecurityTests.Debit_then_table_refusal_then_failed_revert…` (novo). A INV-02 da mesa fica em 0, `LedgerViolations ≥ 1` e o log `Critical` traz `INV-02-LEDGER`.
- **Falso positivo:** o `MatchmakerHarness.DisposeAsync` falha qualquer teste do Matchmaker que termine com violação sem `ExpectLedgerViolations`, e o `CashChecks.AssertConservedAsync` (`CashFlowHubTests.cs:715`) exige `LedgerViolations == 0` nos cenários de corrida e de várias mãos. Suíte verde (§7.5).
- **Fica para a M4-T20:** a reação (hoje só `LogCritical` + contador) e o item do A6.

### 7.3 Regressões do #41 (regras de ouro 5 e 6, `04` A1/A4)

| Ponto | Verificação |
|---|---|
| Regra 5 (todo movimento pelo ledger, com chave; saldo ≥ 0) | O estorno lança com `revert:<chave>` (`InMemoryWalletService.cs:144-147`); o `MoveUser` continua recusando saldo negativo; replay e conteúdo diferente não lançam nada. As operações que falham não gravam a chave (`InMemoryWalletTests.Failed_operations_record_nothing…`), então a recompra recusada por saldo pode ser tentada de novo sem débito duplo |
| Regra 6 (conservação) | Cash-out continua limitado ao escrow (`:164`). Replay não move fichas. Os testes novos fecham `ChipsInSystem == Granted` em todo caminho, exceto no estorno que falha (SEC-T8-07: perde, nunca cria) |
| A1 (autoridade) | O `amount` continua sendo só intenção: `≤ 0` (`Matchmaker.cs:497-498`), mín/máx na pré-checagem e na mesa, saldo na carteira. O replay devolve o desfecho **gravado pelo servidor**, nunca um valor do cliente |
| A4 (idempotência) | Agora vale na operação inteira. A janela do hub (60 s) e a da carteira (sem prazo) não se contradizem: dentro dos 60 s, o hub devolve o mesmo ack; depois, a carteira devolve o mesmo desfecho. **Rate limit:** sem mudança (SEC-T8-04 continua aberto) |
| Buy-in | O replay da chave de buy-in passou a recusar (`ALREADY_SEATED`) em vez de sentar sem débito (`Matchmaker.cs:373-379`). Hoje o hub não passa chave de buy-in, então não muda nada pelo fio |
| Visibilidade (A2) | Sem campo novo no contrato. O `WalletResult.Balance` de um replay com outro conteúdo é o saldo gravado da 1ª operação. O Matchmaker não o repassa (SEC-T8-08 b) |

Sem regressão.

### 7.4 Veredito do veto da M4-T18: **retirado com condições de aceite**

O veto (§1) existia porque a M4-T18 ligaria o `commandId` do cliente a uma chave cujo replay criava fichas. O #41 fecha isso. O veto a "qualquer PR que passe chave de recompra não nula" cai junto. A M4-T18 pode ser mergeada quando o DoD dela incluir as condições abaixo. Entram por mudança de spec no `06` (dono: Orquestrador; pendência **P-15**). O Security **não** editou o `06`.

| # | Condição de aceite (DoD da M4-T18) | Por quê |
|---|---|---|
| C1 | A chave da recompra é montada no servidor a partir do `commandId` **tipado `Guid`** do hub (`rebuy:{userId}:{commandId:D}`), nunca de uma string livre, e nunca é nula para uma recompra de cliente. Teste do gateway mostra o `commandId` chegando ao `RebuyAsync` | Injetividade da chave por usuário (SEC-T8-08 a) |
| C2 | `RebuyReplayTests`, `RebuyKeyAbuseSecurityTests` e os testes de carteira do #41 (`InMemoryWalletTests`: replay marcado, chave presa ao conteúdo, estorno que grava a recusa, falha que não grava, `GetTableNetAsync`) verdes. **Os de carteira também contra o `PgWalletService` da M4-T2** (mesma suíte de contrato para as duas implementações), com estorno e reescrita do desfecho da chave na **mesma transação** | No M4, a idempotência sai da memória e vai para o `UNIQUE` do ledger. A semântica do `03` §5 regra 5 precisa sobreviver à troca |
| C3 | SEC-T8-07: com o estorno falhando (resultado `Fail` **e** exceção), a repetição do mesmo `commandId` **não** responde "aplicada" e não debita de novo. A reação (quarentena/alerta/estorno reprocessado) pode ficar na M4-T20, mas o teste do desfecho fica na M4-T18 | É a M4-T18 que dá ao cliente a chave para repetir. Com o banco, o estorno pode falhar (erro transitório), e o `CommandIdempotencyCache` não guarda falha (`CommandIdempotencyCache.cs:76`): o cliente repete e ouve "aplicada" |
| C4 | Revisão do Security no PR da M4-T18 (Hub + Ledger, obrigatória pelo `AGENTS.md` §3) | — |

### 7.5 Findings novos

| ID | Sev. | Local | Achado | Cenário | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-T8-07 | Baixo | `Matchmaking/Matchmaker.cs:551-554` (estorno que falha só gera `LogCritical`); `Wallet/InMemoryWalletService.cs:139-149` (a chave só vira "recusa" se o estorno der certo), `:164-169` (cash-out apaga o escrow inteiro e credita só o valor da mesa) | Débito → mesa recusa → estorno **falha** (no M4: erro de banco, timeout, ou exceção que não seja `ObjectDisposedException` em `Actor.RebuyAsync`, `:543`). A chave continua com o desfecho "débito feito". O escrow fica com `amount` a mais que a mesa, e essas fichas **somem** no próximo `PersistHandAsync` de uma mão que o jogador jogue ou no cash-out. A repetição do `commandId` responde "aplicada" sem nada aplicado | Teste novo: repetição `ok=True`; `INV-02-LEDGER` acusa (1 violação); depois da saída, escrow apagado e `ChipsInSystem` 199890 < 200000 (com a mão em curso). **Não cria fichas**: perde as do usuário e é detectado. Não é explorável pelo cliente (ele não provoca a falha do estorno). Hoje é inalcançável na memória (o estorno roda sob o mesmo lock, com o escrow garantido pelo leitor único) | (a) Na falha do estorno, gravar na chave um desfecho "estorno pendente" que o replay devolve como recusa (nunca `Ok`). (b) Reprocessar o estorno fora do loop até dar certo, ou quarentena do escrow como no SEC-T8-03. (c) No Pg, débito, estorno e reescrita da chave em transação. Teste: condição C3 da M4-T18; reação na M4-T20 | **Condição C3** do DoD da M4-T18; não bloqueia o gate M2 |
| SEC-T8-08 | Info | `InMemoryWalletService.cs:252-255, 260`; `Matchmaker.cs:500, 678-694` | Defesa em profundidade para a M4-T2/M4-T18: (a) o conteúdo da recompra não inclui o dono, porque o usuário só entra pelo prefixo da chave; (b) um replay com outro conteúdo devolve o `Balance` gravado da 1ª operação; (c) uma chave de uma estadia anterior no mesmo assento responde "aplicada" (desfecho velho, sem efeito em fichas); (d) a `INV-02-LEDGER` faz 1 soma do ledger + 6 leituras de escrow por fim de mão dentro do loop global do Matchmaker, e no Pg isso é I/O de banco no loop (agrava o SEC-T8-04) | Nenhum ganho hoje: (a) depende de `userId` com `:` e de `commandId` não-`Guid`; (b) o Matchmaker não repassa o saldo; (c) é a própria chave do cliente | (a) Condição C1, e o `PgWalletService` prende a chave à conta. (b) Manter o saldo fora das respostas de replay. (c) Aceito. (d) Na M4-T2: índice `chip_ledger(ref_id)` e uma consulta só, ou auditoria fora do loop | não |

### 7.6 Execução dos testes

Na branch `docs/verificacao-security-recompra` (= `main` `df48ce5` + este documento + 1 arquivo de teste novo), em `backend/`:
- `dotnet build -c Release`: 0 avisos, 0 erros.
- `dotnet test -c Release`: **todos verdes**. Contracts 68, Bots 82, Engine 200, **Server 293** (287 da rodada do #41 + 6 novos em `Security/RebuyKeyAbuseSecurityTests.cs`), Simulator 12.
- Apêndice A: rodado temporariamente em `Matchmaking/` (saída em §7.1) e apagado antes do commit.

## Apêndice A — Reprodução do SEC-T8-01 (seed 1 do `MatchmakerHarness`)

Copiar para `backend/tests/Limiar.Server.Tests/Matchmaking/` e rodar:

`dotnet test tests/Limiar.Server.Tests -c Release --filter "FullyQualifiedName~ZzSecT8" --logger "console;verbosity=detailed"`

Saída na `main` `950c2d8`:

```
A: r1=True r2=True stack=600 escrow=500 wallet=99500 wallet+house+mesa=100100 granted=100000
A: violacoesINV02Mesa=0 livro=True
A: leave=True wallet=99500 escrowOrfao=500 unseated=600
A: rejoin=Rejected ALREADY_SEATED
B: hand=1 escrowDepoisDaMao=590
B: stackAntesDeSair=590 wallet=100090 escrow= ChipsInSystem=100100 granted=100000
   → Assert.Equal() Failure: Expected 100000, Actual 100100   (teste b falha = bug reproduzido)
```

```csharp
using Limiar.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace Limiar.Server.Tests.Matchmaking;

// Reprodução do SEC-T8-01/02/03 (revisão Security M2-T8). Depois da correção, o teste b deve passar
// e o a deve virar asserção (r2 sem nova aplicação na mesa; stack == escrow; rejoin Seated).
public sealed class ZzSecT8ReproTests(ITestOutputHelper output)
{
    private static long OnTables(MatchmakerHarness h, string tableId) => h.StateOf(tableId).Seats.Sum(x => x?.Stack ?? 0);

    [Fact]
    public async Task SEC_T8_01_a_repeated_rebuy_key_without_a_hand_orphans_the_escrow()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        var r1 = await h.Matchmaker.RebuyAsync("a", 100, "cmd-1");
        await h.SettleAsync();
        var r2 = await h.Matchmaker.RebuyAsync("a", 100, "cmd-1");
        await h.SettleAsync();
        output.WriteLine($"A: r1={r1.Ok} r2={r2.Ok} stack={h.StateOf(seat.TableId).Seats[seat.Seat]!.Stack} escrow={(await h.Escrow.FindByUserAsync("a"))!.Stack} wallet={await h.Wallet.GetBalanceAsync("a")} wallet+house+mesa={h.Wallet.TotalUserBalance + h.Wallet.TotalHouseBalance + OnTables(h, seat.TableId)} granted={h.Granted}");
        output.WriteLine($"A: violacoesINV02Mesa={h.Table(seat.TableId).Actor.ConservationViolations} livro={(await h.Table(seat.TableId).Actor.ReadCashAsync()).Conserved}");
        var leave = await h.Matchmaker.LeaveAsync("a");
        await h.SettleAsync();
        output.WriteLine($"A: leave={leave.Ok} wallet={await h.Wallet.GetBalanceAsync("a")} escrowOrfao={(await h.Escrow.FindByUserAsync("a"))?.Stack} unseated={string.Join(",", h.Listener.Unseated.Select(u => u.CashOut))}");
        var rejoin = await h.JoinAsync(h.User("a", null, null), 400);
        output.WriteLine($"A: rejoin={rejoin.Status} {rejoin.ErrorCode}");
    }

    [Fact]
    public async Task SEC_T8_01_b_a_repeated_rebuy_key_followed_by_a_hand_mints_chips_into_the_wallet()
    {
        await using var h = new MatchmakerHarness();
        h.HumansPlay = false;
        var seat = await h.SeatAsync("a", buyIn: 400);
        await h.Matchmaker.RebuyAsync("a", 100, "cmd-1");
        await h.SettleAsync();
        await h.Matchmaker.RebuyAsync("a", 100, "cmd-1");
        await h.SettleAsync();
        h.HumansPlay = true;
        await h.AdvanceUntilAsync(() => h.Escrow.FindByUserAsync("a").Result is { HandNumber: > 0 });
        output.WriteLine($"B: hand={h.StateOf(seat.TableId).HandNumber} escrowDepoisDaMao={(await h.Escrow.FindByUserAsync("a"))?.Stack}");
        await h.SettleAsync();
        var stack = h.StateOf(seat.TableId).Seats[seat.Seat]?.Stack;
        await h.Matchmaker.LeaveAsync("a");
        await h.AdvanceUntilAsync(() => !h.Registry.TryGetSeat("a", out _));
        await h.SettleAsync();
        output.WriteLine($"B: stackAntesDeSair={stack} wallet={await h.Wallet.GetBalanceAsync("a")} escrow={(await h.Escrow.FindByUserAsync("a"))?.Stack} ChipsInSystem={h.ChipsInSystem} granted={h.Granted}");
        Assert.Equal(h.Granted, h.ChipsInSystem);
    }
}
```

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-06 | M2-T8 | Revisão pós-merge do #35 e do #34 (SEC-T8-01..06) | Security |
| 2026-12-06 | D-030 | verificação do #41: SEC-T8-01/02 corrigidos e verificados (§7); veto da M4-T18 retirado com condições C1–C4 (§7.4); SEC-T8-07 (Baixo) e SEC-T8-08 (Info) | Security |
| 2026-12-07 | P-01 | SEC-T8-01/02 verificados (#43) após a correção do #41; P-01 sai do `docs/STATUS.md` | Orquestrador |
