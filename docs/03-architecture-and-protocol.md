# 03 — Arquitetura e Protocolo

> Dono: **Backend & Engine Dev**. Revisão obrigatória do **Security** para §3 (contrato) e §5 (persistência de fichas). `protocolVersion` atual: **1**.

---

## 1. Visão de arquitetura

```
┌──────────── Flutter (retrato) ───────────┐
│ UI ◄── Store (cache de snapshot) ◄── HubClient (SignalR/WebSocket, JSON)
│              │                      ApiClient (HTTPS/REST)
└──────────────┼─────────────────────────────┘
               │ wss://api.<dominio>/hubs/table?access_token=…&pv=1
               ▼
┌──────────────────────── 1 VPS (Docker) ─────────────────────────┐
│ Borda da VPS (TLS): Traefik do Coolify ou Caddy (D-181)          │
│   └─ rede edge-limiar ──► Limiar.Server (ASP.NET Core, .NET 10)  │
│                  ├─ TableHub (SignalR)  ── só traduz comando ↔ mensagem
│                  ├─ Matchmaker (actor único)                    │
│                  ├─ TableActor × N (1 por mesa, Channel<T>, single-thread)
│                  │     └─ Limiar.Engine (C# puro) + Limiar.Bots │
│                  ├─ Projector (filtro de visibilidade por assento)│
│                  ├─ PersistenceWorker (fila → PostgreSQL)        │
│                  └─ REST: Auth, Wallet, Rewards, Ads SSV, Shop    │
│                PostgreSQL 17                                     │
└──────────────────────────────────────────────────────────────────┘
```

Princípios:
- **Server-authoritative**: o estado da mesa existe só na memória do `TableActor`. O cliente mantém apenas um cache do último snapshot.
- **Single-thread por mesa**: cada `TableActor` consome uma `Channel<TableMessage>` com um único leitor. Não há locks no estado da mesa.
- **Motor puro**: `HandEngine.Apply(HandState, EngineCommand) → (HandState, IReadOnlyList<DomainEvent>)`. Sem I/O, sem relógio, sem RNG global. Timeout é um comando (`TurnTimeout(turnId)`).
- **Instância única**: sem backplane do SignalR e sem Redis na v1.0.

---

## 2. Máquina de estados da mesa

### 2.1 Diagrama

```
                  ┌────────────────────────────────────────────────────────────┐
                  │                                                            │
                  ▼                                                            │
        ┌───────────────────┐  ≥4 prontos (humanos+bots)                       │
 ──────►│ WaitingForPlayers │─────────────────────────────┐                    │
        └───────────────────┘  (após 3 s sem humanos     │                    │
                  ▲             suficientes: Matchmaker   ▼                    │
                  │             completa com bots)  ┌──────────────┐           │
                  │                                  │   Dealing    │           │
                  │                                  │ PostingAntes │           │
                  │                                  │ RollingLimit │           │
                  │                                  │ DealingCards │           │
                  │                                  │ChoosingReveal│ (10 s)    │
                  │                                  └──────┬───────┘           │
                  │                                         ▼                   │
                  │      só 1 restante            ┌──────────────────┐          │
                  │   ┌───────────────────────────│   Betting (r=1)  │          │
                  │   │                           └────────┬─────────┘          │
                  │   │                     apostas iguais ▼ (ou rodada pulada) │
                  │   │                           ┌──────────────────┐          │
                  │   │                           │    HitOrStay     │          │
                  │   │                           └────────┬─────────┘          │
                  │   │           todos Stay ou baralho vazio ▼                 │
                  │   │      só 1 restante        ┌──────────────────┐          │
                  │   ├───────────────────────────│   Betting (r=2)  │          │
                  │   │                           └────────┬─────────┘          │
                  │   │                                    ▼                    │
                  │   │                           ┌──────────────────┐          │
                  │   │                           │     Showdown     │ (3 s)    │
                  │   │                           └────────┬─────────┘          │
                  │   ▼                                    ▼                    │
                  │  ┌─────────────────────────────────────────────┐            │
                  └──│ Payout (3 s) → HandCleanup                   │────────────┘
       <4 prontos    └─────────────────────────────────────────────┘  ≥4 prontos
                                                                        → Dealing
```

### 2.2 Tabela de transições

| De | Evento/guarda | Para | Ações |
|---|---|---|---|
| `WaitingForPlayers` | `readySeats ≥ 4` | `Dealing` | Gera `handId`, avança o botão |
| `WaitingForPlayers` | 3 s desde o 1º humano sentado e `readySeats < 4` | `WaitingForPlayers` | Matchmaker adiciona bots até 4 |
| `WaitingForPlayers` | 0 humanos sentados | (mesa destruída) | Bots devolvem stack à `house` |
| `Dealing.PostingAntes` | automático | `RollingLimit` | Debita antes; all-in se stack < ante |
| `Dealing.RollingLimit` | automático | `DealingCards` | `L = 5 + rng(0..7)` |
| `Dealing.DealingCards` | automático | `ChoosingReveal` | 3 cartas por jogador, na ordem de ação |
| `Dealing.ChoosingReveal` | todos escolheram **ou** deadline | `Betting(1)` | Revela todas as escolhas juntas; aleatória para quem não escolheu (+1 strike) |
| `Betting(r)` | `toAct == null` (rodada fechada) | `HitOrStay` (r=1) / `Showdown` (r=2) | Devolve aposta não paga, `BuildPots` |
| `Betting(r)` | não desistentes == 1 | `Payout` | Vitória por W.O. (sem mostrar cartas) |
| `Betting(r)` | ≤1 jogador com fichas para agir no início | próximo estado | Rodada pulada |
| `Betting(r)` | `TurnTimeout(turnId)` | `Betting(r)` | Check ou Fold automático, +1 strike |
| `HitOrStay` | todos parados **ou** baralho vazio | `Betting(2)` | — |
| `HitOrStay` | `TurnTimeout(turnId)` | `HitOrStay` | Stay automático, +1 strike |
| `Showdown` | automático (3 s de contagem) | `Payout` | Exibe o resultado já liquidado (`01` §5.4 e §6) |
| `Payout` | automático (3 s de resultado) | `HandCleanup` | Efetiva as saídas ao fim antes do próximo ante |
| `HandCleanup` | — | `Dealing` ou `WaitingForPlayers` | Remove quem saiu/AFK, oferece recompra a quem zerou, troca bot por humano da fila, preenche com bots |

Timeout de turno: **10.000 ms**. O `TableActor` agenda `TurnTimeout(turnId)`. Se o turno já mudou, o timeout é descartado (comparação por `turnId`).

### 2.3 Estado em memória (resumo)

```csharp
public sealed record TableState(
    string TableId, RoomTier Tier, long Ante, long StateVersion,
    TablePhase Phase, DealingStep? Step, int ButtonSeat,
    SeatState?[] Seats /* 6 */, HandState? Hand);

public sealed record HandState(
    Guid HandId, long HandNumber, long Ante, int ButtonSeat, int Limit,
    ImmutableArray<Card> Deck /* restante, [0] = topo */, ImmutableArray<int> ActionOrder,
    ImmutableDictionary<int, PlayerHand> Players, HandPhase Phase, int? BettingRound,
    int? ToActSeat, long TurnId, long TurnDeadlineMs);
    // + init: BettingState? Betting (só em Betting) e ImmutableArray<Pot> Pots (último BuildPots)

public sealed record BettingState(long CurrentBet, long MinRaiseIncrement /* começa no ante */,
    ImmutableSortedSet<int> Acted /* agiram desde o último aumento completo */);

public sealed record PlayerHand(
    int Seat, long Stack, ImmutableArray<Card> Initial /* 3 */, int? ChosenSlot /* pendente */,
    int? RevealedSlot, bool RevealAuto, ImmutableArray<Card> Hits, bool Folded, bool Stayed, bool AllIn,
    long HandContrib, long RoundContrib);

// Engine: HandEngine.Start(HandSetup, EngineContext) executa Dealing inteiro (antes → limite → cartas)
// e abre ChoosingReveal; HandEngine.Apply(HandState, EngineCommand, EngineContext) → EngineResult.
// EngineContext = (IRandomSource, IDeckProvider, long NowMs); o relógio entra como dado: HandSetup.NowMs
// em Start e EngineContext.NowMs em Apply. Todo prazo de turno aberto por um comando é NowMs + 10.000.
// HitOrStay: comando HitOrStay(Seat, TurnId, Hit|Stay); um TurnStarted por turno (1 assento por vez),
// próximo = primeiro elegível (não desistiu, não parou) depois de quem agiu, em ordem circular.
// Betting: comando PlaceBet(Seat, TurnId, action, amount?) (amount = total na rodada, só em bet/raise);
// legalidade em BettingRules.Legal(state, seat) → LegalActions (= objeto Legal de §3.5, montado pela projeção).
// Fim de Betting(1) → HitOrStayPhase.Begin; fim das compras → BettingRound.Begin(2); W.O. → Payout.

public readonly record struct Card(sbyte Value); // −1..7. Sem id: cartas iguais são indistinguíveis.
```

---

## 3. Contrato SignalR

### 3.1 Conexão
- Endpoint: `wss://<host>/hubs/table?access_token=<JWT>&pv=1`.
- Formato: JSON (`System.Text.Json`, camelCase). Inteiros de fichas cabem em `int64`. Nenhum valor de ficha usa ponto flutuante.
- `pv < minProtocolVersion` → a conexão é aceita, recebe `Event{type:"ClientOutdated"}` e é fechada.
- Nova conexão do mesmo `userId` substitui a anterior (a antiga recebe `SessionReplaced` e é fechada).
- `OnConnectedAsync`: se o usuário está sentado, o servidor envia `TableSnapshot` automaticamente (reconexão transparente).
- Keep-alive do SignalR: `KeepAliveInterval = 10s`, `ClientTimeoutInterval = 30s`. No Flutter, reconexão automática com backoff de `[0, 1, 2, 5, 10]` s e depois a cada 10 s.
- A conexão fecha no `exp` do access JWT (`CloseOnAuthenticationExpiration`, 04 A4, SEC-M4L-04; D-057). O app renova o token antes do `exp` e, se a conexão cair por isso, reconecta com o token novo (o assento continua; snapshot na reconexão). Conta banida ou com os refresh revogados não consegue token novo e sai.
- **Conexões por minuto** (P-03, D-136; seção `Hub`): **20 por usuário** (20 seguidas, depois 1 a cada 3 s) e **600 por IP** (600 seguidas, depois 10/s; IPv4 inteiro, IPv6 por /64). Acima disso, HTTP **`429`** com `{ "error": { "code": "RATE_LIMITED", … } }` e `Retry-After`, **antes** do WebSocket: nada chega ao hub, à mesa nem ao snapshot, e a conexão em uso não é substituída. Para o app é uma falha de conexão comum: o backoff segue crescendo (abrir e derrubar depois do handshake o zeraria). O backoff faz no máximo 9 tentativas no 1º minuto, então a reconexão normal não chega ao limite. O do IP é folgado porque operadora móvel e Wi-Fi compartilhado põem muitos jogadores no mesmo IP; o IP é o que o `ForwardedHeaders` resolve. O limite do usuário é conferido primeiro, para quem o estourou não gastar o do IP.
- Mensagem que não chega a um método do hub (argumento inválido, método inexistente, ping, cancelamento): mais de **30 por minuto** na conexão → conexão fechada (SEC-H40-03, D-136). O app manda só o ping do keep-alive.

### 3.2 Envelope dos eventos (Servidor → Cliente)
Todos os eventos chegam no **único** método de cliente `Event`:

```json
{
  "type": "TurnStarted",
  "tableId": "tbl_8f3k2q",
  "handId": "6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f",
  "stateVersion": 1842,
  "serverTime": 1796320800123,
  "payload": { }
}
```

- `stateVersion` aumenta 1 por evento de domínio da mesa. **Todo** destinatário recebe todos os versions (eventos com dado privado são projetados por destinatário). Regra do cliente: `v == last+1` → aplica; `v ≤ last` → ignora; `v > last+1` → chama `Resync`.
- `serverTime` e todo `deadline` estão em epoch ms UTC. O cliente calcula `offset = serverTime − localNow` (mediana das últimas 5 amostras).

### 3.3 Comandos (Cliente → Servidor)
Métodos do hub, chamados com `InvokeAsync`. Todos devolvem `CommandAck`. `commandId` (UUID v4) é idempotente por 60 s: repetir devolve o mesmo ack.

```json
// CommandAck
{ "ok": true,  "commandId": "e1c…", "stateVersion": 1843 }
{ "ok": false, "commandId": "e1c…", "error": { "code": "STALE_TURN", "message": "Turno encerrado." } }
```

| Método | Payload | Quando é válido |
|---|---|---|
| `JoinMatchmaking` | `{ "commandId", "tier": "rookie", "buyIn": 600 }` | Não sentado, saldo ≥ exigido, `min ≤ buyIn ≤ max` |
| `CancelMatchmaking` | `{ "commandId" }` | Na fila |
| `LeaveTable` | `{ "commandId", "tableId" }` | Sentado. Saída confirmada de sempre, com desistência se ainda estiver na mão |
| `SetLeaveAfterHand` | `{ "commandId", "tableId", "handId", "enabled": true }` | Ocupante autenticado da mão identificada. Agenda ou cancela a saída. |
| `LeaveSettledHand` | `{ "commandId", "tableId", "handId" }` | Saída imediata só no intervalo da mão identificada |
| `ChooseReveal` | `{ "commandId", "tableId", "handId", "slot": 2 }` | `Dealing.ChoosingReveal`, `slot ∈ {0,1,2}` |
| `PlaceBet` | `{ "commandId", "tableId", "handId", "turnId": 57, "action": "raise", "amount": 120 }` | `Betting`, é o turno do jogador |
| `HitOrStay` | `{ "commandId", "tableId", "handId", "turnId": 63, "decision": "hit" }` | `HitOrStay`, é o turno do jogador |
| `Rebuy` | `{ "commandId", "tableId", "amount": 400 }` | Entre mãos, stack + amount ≤ máx. da sala. Idempotente **até o ledger**, sem prazo (§5 regra 5, D-075): o mesmo `commandId` depois dos 60 s, ou de reconectar, devolve o desfecho gravado (aplicada ou a recusa) sem débito novo; com outro `amount`, `INVALID_AMOUNT` |
| `Resync` | `{ "tableId" }` | Sempre. Ack com `payload` = `TableSnapshot` |
| `SyncClock` | `{ "clientTime": 1796320800000 }` | Sempre. Ack `{ "serverTime": … }` |

`PlaceBet.action` ∈ `check | call | bet | raise | allIn | fold`. `amount`:
- `bet` / `raise`: valor **total** da aposta do jogador na rodada ("aumentar para").
- `check` / `call` / `allIn` / `fold`: omitido. O servidor calcula.

**Saída protegida (D-305, `01` §8).** Em `SetLeaveAfterHand`, `enabled: true` agenda e `enabled: false` cancela, durante a mão ou no intervalo. A operação define um estado e repeti-la não o inverte. `LeaveSettledHand` passa pelo Matchmaker e só vale em `HandComplete`. Mão errada ou já limpa dá `STALE_TURN`, mão ainda em curso dá `WRONG_PHASE` e ocupante ausente ou saindo dá `NOT_SEATED`. O app só confirma a alteração depois do ack de sucesso. Rejeição ou perda do ack não dispara `LeaveTable` como alternativa. Ao ressincronizar, vale a opção do snapshot, inclusive contra um ack anterior que chegue depois. Sem o campo de suporte do servidor, manter a saída legada com confirmação.

O actor confere na mesma operação a mesa, o ocupante, a participação, a mão e a fase. Rejeita comando obsoleto ou inválido sem efeito. A marca é privada e vinculada ao ocupante e àquela mão. Não interfere nas decisões, no AFK ou na liquidação. O actor processa as saídas marcadas no fim do intervalo, antes de oferecer recompra ou iniciar outra mão, pelo fluxo normal de `PlayerRemoved` e cash-out (§5), inclusive com stack zero. Saída anterior, troca de ocupante e limpeza invalidam a marca. A fila do actor ordena o cancelamento e a limpeza. Uma saída que perdeu essa corrida nunca dá fold na mão seguinte. Aplicam-se a idempotência e os limites de comandos da conexão e do usuário.

Rate limit: 10 comandos/s por conexão (excesso → `RATE_LIMITED`; 3 excessos em 60 s → conexão fechada).

Limites por usuário (P-03, P-08, D-136): valem somados entre as conexões, não zeram na reconexão e respondem `RATE_LIMITED` sem efeito. Os números ficam na seção `Hub`.

| Limite | Valor | Observação |
|---|---|---|
| Comandos do usuário | 20 de uma vez, 10/s sustentados | Uma conexão dentro do próprio limite nunca chega aqui. Conta como excesso da conexão |
| `Rebuy` do usuário | 1/s e 10/min (10 seguidos, depois 1 a cada 6 s) | Só o `Rebuy` que vai executar conta: repetir o `commandId` devolve o ack da 1ª vez |
| Comandos guardados na idempotência | 300 por usuário; 50.000 na área comum e mais 100.000 só para reservas de 100 por usuário (no máximo 150.000) | Com a área comum cheia, só quem tem menos de 100 guarda comando novo, então poucas contas não travam as outras (SEC-R176-01). No teto, comando **novo** é recusado; nenhuma entrada viva sai antes dos 60 s, e a repetição dela continua respondida |
| Pedidos na fila da mesa | 16 por jogador, 128 por mesa | Só o que vem do cliente (jogada, inscrição da conexão, `Resync`). Mensagem interna (timers, drain, troca de bot, entrada, saída, recompra) nunca é recusada nem descartada. Inscrição recusada fecha a conexão, e o app reconecta |

A recusa `RATE_LIMITED` não fica guardada na idempotência: o mesmo `commandId` pode ser tentado de novo. O estado por usuário e por IP tem teto de 20.000 chaves por limite e varredura a cada 10 s; no teto, chave nova é recusada.

### 3.4 Códigos de erro

| Código | Significado |
|---|---|
| `NOT_SEATED` / `ALREADY_SEATED` | Estado de assento incompatível |
| `INSUFFICIENT_BALANCE` | Saldo da carteira menor que o buy-in ou a recompra |
| `INVALID_BUYIN` | Fora de `[min,max]` da sala |
| `WRONG_PHASE` | Comando não aceito na fase atual. Também `LeaveTable`/`Rebuy` que a mesa não respondeu a tempo (§4), sem efeito |
| `NOT_YOUR_TURN` / `STALE_TURN` | Não é seu turno / `turnId` diferente do atual |
| `ILLEGAL_ACTION` | Ação fora de `legal` (ex.: fold com check possível) |
| `INVALID_AMOUNT` | Valor abaixo do mínimo, acima do stack ou não inteiro |
| `RATE_LIMITED` | Excesso de comandos ou de conexões (§3.1, §3.3), ou fila da mesa cheia; sem efeito |
| `CLIENT_OUTDATED` | `pv` abaixo do mínimo |
| `ENTRY_NOT_ALLOWED` / `STORE_ACCOUNT_REQUIRED` / `CHIP_DEBT` / `PRIVATE_LOSS_LIMIT` | Recompra recusada pela conferência da partida privada (§3.12.3); só para a própria pessoa. O primeiro não diz o motivo |
| `SERVER_DRAINING` | Deploy em andamento; não aceita novos assentos. Também é a recusa genérica do assento quando a carteira falhou no buy-in (fila, P-95 a; buy-in incerto, §5 regra 7) ou a mesa não respondeu a tempo (§4), e da entrada e da recompra enquanto a api está sem a trava de instância (§5 regra 4; passa quando ela é retomada) |

**`error.reason`** (D-228): campo opcional ao lado de `code` e `message`, só quando o código sozinho não diz a verdade ao jogador. O código não muda, então o app que não conhece o motivo segue funcionando; motivo desconhecido se ignora.

| `reason` | Quando | O que dizer ao jogador |
|---|---|---|
| `REBUY_PENDING` | `Rebuy` cuja carteira não confirmou o débito ou o estorno (§5 regra 7), a repetição dele, ou outra recompra no mesmo assento enquanto isso não se resolve | A recompra não entrou na mesa. Se o valor saiu da carteira, ele volta sozinho. Não é manutenção do servidor |
| `TABLE_SUSPENDED` | `Rebuy` numa mesa suspensa (`04` A7.2) | A mesa vai encerrar no fim da mão; não há recompra nela |

Depois que o estorno se resolve, a repetição do mesmo `commandId` devolve só a recusa gravada, sem `reason`.

### 3.5 Objetos comuns

```json
// Card — 3 formas possíveis, conforme o destinatário
{ "faceUp": false }                                       // carta fechada de outro jogador (SEM value)
{ "faceUp": false, "value": 4, "slot": 1 }                // carta fechada SUA (só no seu payload)
{ "faceUp": true,  "value": 3, "origin": "reveal" }       // aberta: origin = reveal | hit | showdown

// Seat
{
  "seat": 2, "playerId": "p_Q7x1", "displayName": "Sagaz_Corvo_221", "avatarSku": "avatar_owl",
  "cardBackSku": "back_waves", "stack": 540, "status": "active",
  "roundContrib": 20, "handContrib": 30, "afkStrikes": 0, "isYou": false,
  "cards": [ { "faceUp": false }, { "faceUp": false }, { "faceUp": true, "value": 5, "origin": "reveal" } ]
}
// status ∈ empty | waiting | active | folded | stayed | allIn | sittingOut
// playerId é um id público opaco por mesa (≠ userId). Bots e humanos têm o mesmo formato.
// Partida privada: displayName é o nick (ou apelido comum, no bot), nunca o nome gerado (§3.12.6).
// Assento vazio traz só "seat" e "status". "isYou" e "cards" só existem no TableSnapshot (ver §3.6, SeatChanged).

// Pot
{ "index": 0, "amount": 205, "eligibleSeats": [0, 1, 2, 3] }

// Legal de Betting (só no payload do jogador da vez; os outros recebem "legal": null)
{ "canCheck": true, "callAmount": 0, "canFold": false,
  "minBet": 10, "minRaiseTo": null, "maxRaiseTo": 540, "allInAmount": 540, "halfPotTo": 20, "potTo": 40 }

// Legal de HitOrStay
{ "canHit": true, "canStay": true }
```

**`playerId`** (D-024): string opaca. O cliente não interpreta o conteúdo, só compara igualdade. É estável enquanto o jogador fica na mesma mesa, muda de uma mesa para outra e não permite chegar ao `userId` nem saber se o assento é bot (`04` A2.1). Implementação atual: `"p_"` + 12 hex de `HMAC-SHA256(segredo do servidor, tableId ‖ id interno do assento)`. `avatarSku` e `cardBackSku` ainda são placeholders derivados do mesmo HMAC, iguais para bots e humanos.

**`displayName`** (D-178): nome do assento, sempre no formato do nome gerado da conta (`Adjetivo_Animal_NNN`, ≤ 20 caracteres, §5), igual para bots e humanos. O humano aparece com o nome da conta (claim `name` do JWT). O bot recebe, a cada vez que senta, um nome sorteado de um elenco fixo de 300 nomes do mesmo gerador, derivado do segredo do servidor (o mesmo depois de reiniciar), que não esteja em uso em nenhuma mesa; com o elenco esgotado, o nome sai direto do gerador. Assim o nome de um bot também reaparece entre mesas, como o de um humano (`04` A2.1, SEC-R226-01). O nome é definido ao sentar, não muda enquanto o ocupante está no assento e não se repete na mesa: se o nome da conta já está em uso ali (por bot ou humano), quem chega aparece, só nessa mesa, com o mesmo adjetivo e animal e outro número. Nome de conta fora do formato (token de dev ou de tester) nunca vai para a mesa: entra um sorteado no lugar. O cliente só exibe o nome; para identificar um assento, usa `playerId`.

**`Legal` de Betting** (D-024). Todos os campos estão sempre presentes. `null` quer dizer "essa ação não está disponível agora", e nunca é trocado por `0`. Valores com sufixo `To` e `minBet` são o **total** da aposta do jogador na rodada (como `PlaceBet.amount`). `callAmount` e `allInAmount` são fichas que saem do stack. Os valores dependem só de stacks e apostas, nunca de cartas (PROJ-05). Fonte: `BettingRules.Legal` → `LegalActions` (`01` §5.2).

| Campo | Tipo | Valor | Quando é `null` / significado do zero |
|---|---|---|---|
| `canCheck` | bool | `toCall == 0` | — |
| `callAmount` | int64 | `min(toCall, stack)` | Nunca `null`. `0` = nada a pagar (então `canCheck: true`) |
| `canFold` | bool | `toCall > 0` (D-006) | — |
| `minBet` | int64 \| null | `ante` | `null` se já há aposta na rodada (`currentBet > 0`) ou se `stack < ante` (só resta `allIn`). `bet` só é aceito com `minBet ≠ null` |
| `minRaiseTo` | int64 \| null | `currentBet + minRaiseIncrement` | `null` se ninguém apostou (use `minBet`), se a ação foi fechada por all-in incompleto para quem já agiu (`01` §5.2, BET-05) ou se o stack não cobre o aumento mínimo (só resta `allIn`). `raise` só é aceito com `minRaiseTo ≠ null` |
| `maxRaiseTo` | int64 \| null | `roundContrib + stack` | `null` exatamente quando `minBet` e `minRaiseTo` são ambos `null` (não há `bet`/`raise` com valor). `bet`/`raise` exigem `amount ∈ [minBet ou minRaiseTo, maxRaiseTo]` |
| `allInAmount` | int64 \| null | `stack` | `null` se a ação foi fechada por all-in incompleto (BET-05) **e** `stack > callAmount`: o jogador só pode `call` ou `fold`, e `PlaceBet{action:"allIn"}` → `ILLEGAL_ACTION`. Se `stack ≤ toCall`, vem preenchido (o all-in é um call por menos). O jogador da vez sempre tem `stack > 0`, então o valor nunca é `0` |
| `halfPotTo` / `potTo` | int64 \| null | Alvos prontos dos atalhos ½ POTE e POTE (`01` §5.2.1, D-228): o `amount` a mandar em `bet`/`raise` | `null` juntos, exatamente quando `maxRaiseTo` é `null`. Senão, sempre dentro de `[minBet ou minRaiseTo, maxRaiseTo]`; podem ser iguais entre si ou ao all-in |

**`Legal` de HitOrStay**: `canHit = deckCount > 0`; `canStay` é sempre `true`.

### 3.6 Eventos (Servidor → Cliente)

| `type` | Destinatário | Payload |
|---|---|---|
| `TableSnapshot` | Individual | Estado completo projetado (abaixo) |
| `SeatChanged` | Mesa | `{ "seat": {Seat} }` sem `isYou` e sem `cards` (regra de entrega 1). No fim da mão, também `"handCleared": true` (regra 6) |
| `HandStarted` | Mesa | `{ "handNumber": 418, "buttonSeat": 4, "firstToActSeat": 0, "ante": 10, "participants": [0,1,2,3,4], "deckCount": 35 }` |
| `AntesPosted` | Mesa | `{ "posted": [{ "seat": 0, "amount": 10, "allIn": false, "stack": 530, "handContrib": 10, "status": "active" }], "pots": [{Pot}] }` (regra 7) |
| `LimitRolled` | Mesa | `{ "limit": 9 }` |
| `CardsDealt` | Individual | Seu: `{ "yourCards": [{Card},{Card},{Card}], "deckCount": 20 }`. Dos outros: `{ "yourCards": null, "deckCount": 20 }` |
| `RevealPhaseStarted` | Mesa | `{ "deadline": 1796320810123 }` |
| `PlayerReady` | Mesa | `{ "seat": 3 }` (já escolheu; **não** diz qual carta) |
| `CardsRevealed` | Mesa | `{ "reveals": [{ "seat": 0, "value": 5, "auto": false }] }` + o seu inclui `"slot"` |
| `TurnStarted` | Individual* | `{ "turnId": 57, "seat": 2, "phase": "Betting", "bettingRound": 1, "deadline": 1796320820123, "legal": {Legal} \| null }` |
| `BetPlaced` | Mesa | `{ "seat": 2, "action": "raise", "chipsAdded": 110, "roundContrib": 120, "stack": 420, "currentBet": 120, "potTotal": 250, "auto": false, "handContrib": 130, "status": "active" }` (regra 7) |
| `BettingRoundEnded` | Mesa | `{ "round": 1, "uncalledReturned": [{ "seat": 2, "amount": 60 }], "pots": [{Pot}], "seats": [{ "seat": 2, "stack": 480, "handContrib": 70, "status": "active" }] }` (regra 7) |
| `PlayerHit` | Mesa | `{ "seat": 1, "card": { "faceUp": true, "value": -1, "origin": "hit" }, "cardCount": 4, "deckCount": 14 }` |
| `PlayerStayed` | Mesa | `{ "seat": 1, "auto": false }` |
| `HitPhaseEnded` | Mesa | `{ "reason": "allStayed" }` ou `"deckEmpty"` |
| `ShowdownRevealed` | Mesa | Abaixo |
| `PotsAwarded` | Mesa | Abaixo |
| `HandEnded` | Mesa | `{ "nextHandAt": 1796320861000, "payoutAt": 1796320858000 }` (regra 8) |
| `AfkStrike` | Mesa | `{ "seat": 3, "strikes": 1 }` |
| `PlayerRemoved` | Mesa + individual | `{ "seat": 3, "reason": "afk" }` (`afk \| left \| broke \| sessionReplaced`). Entrega: regra 3 |
| `RebuyOffer` | Individual (só o dono) | `{ "deadline": 1796320871000, "min": 200, "max": 1000, "walletBalance": 3150 }`. Os demais recebem `SeatChanged` na mesma versão (regra 2) |
| `ServerNotice` | Todos (`DRAINING`) ou só a mesa (`TABLE_SUSPENDED`, regra 9) | `{ "code": "DRAINING", "message": "Atualização em 5 min." }` |

\* `TurnStarted` vai para a mesa toda; só o jogador da vez recebe `legal` preenchido, e só se o turno ainda está aberto (regra 4).

**Regras de entrega** (D-024; descrevem o que o `Projector`/`EventRouting` da M2-T4 já fazem). Todas existem para cumprir §3.2: cada evento de domínio gera exatamente um `stateVersion`, e toda conexão do grupo da mesa recebe exatamente um frame de cada versão. Nenhum evento de domínio é omitido.

1. **Eventos internos viram `SeatChanged`.** Eventos do motor sem forma própria neste contrato (`AutoActionTaken`, `PlayerForfeited`, `PlayerSeated`, `SeatStatusChanged`, `SeatFreed`, `PlayerRebought`, `HandCleared`) saem como `SeatChanged` com o estado **público** do assento afetado no fim do lote. Se fossem omitidos, abririam um buraco de versão e forçariam `Resync`. O `Seat` de um `SeatChanged` não tem `isYou` nem `cards`, porque o mesmo frame vai para todos, inclusive o dono. O cliente atualiza o resto do assento e **mantém as cartas que já conhece** (as cartas só chegam por `CardsDealt`, `CardsRevealed`, `PlayerHit`, `ShowdownRevealed` e `TableSnapshot`). Pode haver `SeatChanged` repetido ou sem mudança visível: aplicar é idempotente.
2. **`RebuyOffer` só para o dono.** Na versão da oferta, o dono recebe `RebuyOffer` (com o próprio `walletBalance`) e todos os demais, sentados ou não, recebem `SeatChanged` do assento dele.
3. **`PlayerRemoved` vai ao grupo e ao removido.** O mesmo payload e o mesmo `stateVersion` vão para o grupo da mesa (menos o removido) e, por endereço individual, para o removido. Assim ele recebe exatamente uma cópia, mesmo que já tenha saído do grupo.
4. **`TurnStarted` superado no mesmo lote sai com `legal: null`.** O `legal` é calculado sobre o estado do fim do lote do `TableActor`. Se outro evento do mesmo lote já encerrou aquele turno (`turnId`/assento diferentes do turno atual), o `TurnStarted` sai com `legal: null` também para o jogador da vez. O cliente não trata isso como erro e espera o próximo evento. Se ainda houver turno aberto, ele chega num `TurnStarted` posterior com `legal` preenchido.
5. **`playerId` opaco.** Ver §3.5: id por mesa, sem relação com `userId` e sem distinguir bot de humano.
6. **Fim da mão explícito** (P-29, D-228). Todo `HandCleanup` emite primeiro **um** `SeatChanged` com `"handCleared": true`, mesmo que nenhum assento mude. É o sinal para tirar da mesa cartas, potes, limite e contribuições (volta a `WaitingForPlayers`), sem olhar a troca do `handId`. O `seat` dele é o do botão da mão, com o estado público normal: nada nele fala da mão que acabou, e o frame é o mesmo para todos. Os outros assentos que mudaram vêm nos `SeatChanged` seguintes. Fora do cleanup o campo não existe.
7. **Fichas em valor final** (P-28, D-228). `stack`, `handContrib` e `status` são os do assento logo depois do evento: o cliente copia, não soma `amount` nem `chipsAdded`. Em `BettingRoundEnded`, `seats` traz todos os assentos da mão, na ordem de ação, já com a aposta não paga devolvida; o `roundContrib` de todos volta a 0.
8. **`Showdown` → `Payout`** (P-30, D-228). `payoutAt` é o instante, no relógio do servidor, em que a fase passa a `Payout`; é o mesmo que decide a `phase` do snapshot. Por W.O., a mão já termina em `Payout` e `payoutAt` é o `serverTime` do evento. Quem recebe um snapshot com a mão liquidada tem os mesmos dois horários em `ending` (P-710, D-231).
9. **Mesa suspensa** (P-151, D-228). Quando a mesa é suspensa (`04` A7.2), as conexões dela recebem uma vez `ServerNotice { "code": "TABLE_SUSPENDED" }`, com o `tableId` da mesa e `stateVersion` 0 (fora da sequência, não abre buraco), antes do `PlayerRemoved`. Quem reconecta antes de sair recebe o aviso logo depois do snapshot; pode chegar repetido. O que ele quer dizer: a mesa encerra no fim da mão por falha do servidor, a mão em andamento não conta no dinheiro, e o valor devolvido é o último gravado, que pode diferir do stack na tela.

Os campos da D-228 são **aditivos**: opcionais no schema, sempre enviados pelo servidor, ignorados pelo app que não os conhece. Por isso não há tipo de evento novo nem mudança de `protocolVersion`.

**TableSnapshot** (exemplo para o jogador no assento 0, fase de compras):

```json
{
  "type": "TableSnapshot", "tableId": "tbl_8f3k2q", "handId": "6b1d9a0e-…", "stateVersion": 1842,
  "serverTime": 1796320800123,
  "payload": {
    "protocolVersion": 1, "tier": "rookie", "ante": 10, "phase": "HitOrStay", "step": null,
    "buttonSeat": 4, "handNumber": 418, "limit": 9, "deckCount": 14,
    "yourSeat": 0,
    "seats": [
      { "seat": 0, "playerId": "p_A1", "displayName": "Calmo_Lobo_482", "avatarSku": "avatar_fox", "cardBackSku": "back_plain",
        "stack": 380, "status": "active", "roundContrib": 0, "handContrib": 120, "afkStrikes": 0, "isYou": true,
        "cards": [ { "faceUp": false, "value": 2, "slot": 0 }, { "faceUp": true, "value": 5, "origin": "reveal", "slot": 1 },
                   { "faceUp": false, "value": 1, "slot": 2 } ] },
      { "seat": 1, "playerId": "p_Q7", "displayName": "Sagaz_Corvo_221", "avatarSku": "avatar_owl", "cardBackSku": "back_waves",
        "stack": 0, "status": "allIn", "roundContrib": 0, "handContrib": 120, "afkStrikes": 0, "isYou": false,
        "cards": [ { "faceUp": false }, { "faceUp": false }, { "faceUp": true, "value": 3, "origin": "reveal" },
                   { "faceUp": true, "value": -1, "origin": "hit" } ] },
      { "seat": 2, "status": "empty" },
      { "seat": 3, "playerId": "p_Z9", "displayName": "Veloz_Lince_318", "avatarSku": "avatar_wolf", "cardBackSku": "back_plain",
        "stack": 610, "status": "folded", "roundContrib": 0, "handContrib": 10, "afkStrikes": 1, "isYou": false,
        "cards": [ { "faceUp": false }, { "faceUp": false }, { "faceUp": true, "value": 6, "origin": "reveal" } ] }
    ],
    "pots": [ { "index": 0, "amount": 250, "eligibleSeats": [0, 1] } ],
    "turn": { "turnId": 63, "seat": 0, "phase": "HitOrStay", "bettingRound": null, "deadline": 1796320807000,
              "legal": { "canHit": true, "canStay": true } },
    "reveal": null,
    "currentBet": 0,
    "ending": null
  }
}
```

- `leaveAfterHand` (D-305): booleano opcional, privado do ocupante de `yourSeat`. Indica se tem saída marcada para a mão identificada. Sem marca, o servidor envia `false`. Campo ausente indica servidor antigo. A marca não gera evento nem avanço de `stateVersion` e não é atributo de assento público.
- `results` (D-305): lista opcional com os mesmos resumos de `PotsAwarded` para a mão liquidada, inclusive ao reconectar em `Showdown`. Ausente ou nula fora de `HandComplete`. Não inclui jogadores que entraram depois da distribuição.
- `ending` (P-710, D-231): `{ "payoutAt": 1796320858000, "nextHandAt": 1796320861000 }` com a mão liquidada (`phase` = `Showdown` ou `Payout`); `null` nas outras fases. São os mesmos valores do `HandEnded` daquela mão (regra 8), e nada além deles. Opcional no schema: o app antigo ignora, e o app novo em servidor antigo, sem o campo, fica como antes. Sem mudança de `protocolVersion`.
- `turn`: turno aberto em `Betting` ou `HitOrStay` (mesma forma do payload de `TurnStarted`; `legal` só se `turn.seat == yourSeat`). `null` nas outras fases, inclusive em `Dealing.ChoosingReveal`, que não tem turno por assento.
- `reveal` (D-024): janela de escolha da carta revelada. Preenchido **só** com `phase: "Dealing"` e `step: "ChoosingReveal"`; `null` em qualquer outra fase. Serve para quem reconecta (ou chama `Resync`) durante a janela saber o prazo e se ainda precisa escolher:

```json
"reveal": { "deadline": 1796320810123, "readySeats": [0, 3], "yourChoice": { "slot": 1 } }
```

| Campo | Significado | Visibilidade |
|---|---|---|
| `deadline` | Fim da janela, em epoch ms UTC. É o mesmo valor do `RevealPhaseStarted.deadline` (`HandState.TurnDeadlineMs` na fase). O anel usa `deadline − serverNow` | Público |
| `readySeats` | Assentos da mão que já escolheram, em ordem crescente. É o mesmo conjunto dos `PlayerReady` emitidos nesta mão: inclui quem escolheu e depois saiu da mão (o `status` dele mostra `folded`). Trocar de escolha não muda nada aqui | Público (só o fato de ter escolhido, como `PlayerReady`) |
| `yourChoice` | `null`: `yourSeat` não participa da mão ou já saiu dela, então não há o que escolher (`ChooseReveal` → `NOT_SEATED` / `ILLEGAL_ACTION`). `{ "slot": null }`: participa e ainda não escolheu; se não mandar `ChooseReveal` até o `deadline`, recebe escolha aleatória + 1 strike (`01` §5.1). `{ "slot": n }`, `n ∈ {0,1,2}`: escolha atual de `yourSeat`, que ainda pode ser trocada até o `deadline` | Só do próprio destinatário |

Regra de ouro 3 / `04` A2.1: o snapshot de um assento nunca contém o slot nem a carta escolhida por **outro** assento. Para um destinatário fixo, o snapshot é idêntico byte a byte qualquer que seja a escolha (ou troca de escolha) dos outros assentos (PROJ-07). Os `cards` continuam como em §3.5: a escolha pendente não aparece neles. O dono vê as 3 cartas fechadas com `slot`, e a escolha dele está só em `reveal.yourChoice`.

**ShowdownRevealed**:
```json
{ "limit": 9, "hands": [
  { "seat": 0, "cards": [ {"faceUp":true,"value":2,"origin":"showdown"}, {"faceUp":true,"value":5,"origin":"reveal"},
                          {"faceUp":true,"value":1,"origin":"showdown"}, {"faceUp":true,"value":1,"origin":"hit"} ],
    "total": 9, "busted": false, "cardCount": 4, "rank": 1 },
  { "seat": 1, "cards": [ {"faceUp":true,"value":4,"origin":"showdown"}, {"faceUp":true,"value":3,"origin":"showdown"},
                          {"faceUp":true,"value":3,"origin":"reveal"}, {"faceUp":true,"value":-1,"origin":"hit"} ],
    "total": 9, "busted": false, "cardCount": 4, "rank": 1 } ] }
```

**PotsAwarded**:
```json
{ "byForfeit": false,
  "pots": [ { "index": 0, "amount": 250, "eligibleSeats": [0,1],
              "winners": [ { "seat": 0, "amount": 125 }, { "seat": 1, "amount": 125 } ] } ],
  "stacks": [ { "seat": 0, "stack": 505 }, { "seat": 1, "stack": 125 } ],
  "results": [
    { "seat": 0, "contributed": 125, "received": 125, "net": 0, "stackBeforePayout": 380, "outcome": "Split" },
    { "seat": 1, "contributed": 125, "received": 125, "net": 0, "stackBeforePayout": 0, "outcome": "Split" }
  ] }
```
Com `byForfeit: true`, nenhuma carta fechada é revelada e não há `ShowdownRevealed`.

**Resumo do servidor (D-305).** `results` é uma lista opcional de `HandResultDto`, um por participante, na ordem de ação. Somente informação pública da mão. `seat` é o índice do assento. Os quatro valores em fichas são inteiros de 64 bits. `contributed` é a contribuição depois das devoluções. `received` inclui todos os potes e fichas ímpares. `net` é a variação com sinal, `received − contributed`. `stackBeforePayout` é o stack logo antes de aplicar os prêmios. `outcome` é uma string (`Win`, `Split`, `Loss` ou `Fold` conforme `01` §10). Recompras e saídas posteriores não alteram o resumo.

O servidor distribui e persiste pelo fluxo atual, sem esperar a animação. O app usa a regra 8 e os horários do servidor. Antes de `payoutAt`, exibe `stackBeforePayout` e as cartas permitidas, sem antecipar o desfecho por números, destaque, som ou animação. A partir de `payoutAt`, mostra os valores finais do servidor e o resultado do próprio participante até `nextHandAt`. Não soma fichas nem calcula o resultado quando faltar o resumo. Por W.O. a janela vai direto para o resultado. Os campos e o método são aditivos, com `protocolVersion` 1. Publicar o servidor antes do app.

### 3.7 REST (HTTPS, JWT Bearer exceto onde indicado)

| Método | Rota | Corpo → Resposta |
|---|---|---|
| POST | `/api/auth/guest` (anônimo) | `{ "deviceId": "…", "platform": "android", "appVersion": "1.0.0" }` → `{ "userId", "accessToken", "accessExpiresAt", "refreshToken" }` |
| POST | `/api/auth/refresh` (anônimo) | `{ "refreshToken" }` → mesmos campos (rotação: o token antigo é revogado) |
| POST | `/api/auth/link/{google\|apple}` | Salva a conta no Google Play Games ou no Game Center: §3.8 (`501` se a loja não estiver configurada no servidor) |
| POST | `/api/auth/store/{google\|apple}` (anônimo), `/api/auth/switch`, `/api/me/delete`, `/api/me/delete/cancel` | Entrar pela loja, trocar de conta e excluir a conta: §3.8 (M4-T33) |
| GET / POST | `/api/purchases/offers`, `/api/purchases/intents`, `/api/purchases/confirm`; `/api/stores/{google\|apple}/notifications` (anônimas, chamadas pelas lojas) | Compra de fichas com dinheiro real: §3.9 (M4-T39) |
| GET | `/api/me` | `{ "userId", "displayName", "equipped": { "table_theme": "theme_graphite", "card_back": "back_plain", "avatar": "avatar_fox" }, "seatedTableId": null, "links": { "google": true, "apple": false }, "deletion": null }` (`links` e `deletion`: §3.8.6) |
| | *Equipado (D-105)* | `equipped` é um objeto `type` → `sku`, com os tipos do catálogo (`table_theme`, `card_back`, `avatar`), lido de `user_equipped` da conta do `sub` (só leitura, não grava nada). Conta em `users`: vêm sempre os três; sem linha em `user_equipped` (anterior à loja), os padrões grátis (`theme_graphite`, `back_plain`, `avatar_fox`). `{}` quando não há o que ler: sem `ConnectionStrings:Limiar`, `sub` que não é uuid (token de tester ou `/dev/token`) ou sem linha em `users`; o cliente trata tipo ausente como o padrão. A rota responde `200` nesses casos |
| GET | `/api/wallet` | `{ "balance": 3150, "inPlay": 600 }`; com a compra de fichas, também `"chipDebt": 0` (§3.9.2) |
| GET | `/api/rooms` (`playersOnline` = assentos ocupados, humanos + bots; D-070; sem as mesas privadas, §3.12.7) | `[{ "tier": "rookie", "ante": 10, "minBuyIn": 200, "maxBuyIn": 1000, "playersOnline": 37 }]` |
| | *Limite do lobby (D-163)* | `/api/me`, `/api/wallet` e `/api/rooms` dividem um balde de **120 req/min por usuário** (`sub` do JWT; política `lobby-api`), separado do de recompensas, loja e cosméticos (`user-api`, 30/min) e do de `/api/ads/session`; excesso → `429 RATE_LIMITED`. Pedido sem JWT leva `401` e não consome o balde. O app faz 3 pedidos ao abrir o lobby ou voltar a ele de outra tela e 1 (`/api/wallet`) ao abrir a loja; na volta da mesa faz os 3 e relê só o `/api/wallet` de 1 a 5 vezes (P-483): uma sempre, 1 s depois da primeira resposta, e as outras enquanto vier `inPlay` > 0 ou a rede falhar, com esperas de 2, 4, 8 e 16 s, cada uma contada da resposta anterior; e no `429` mantém o que já estava na tela |
| GET | `/api/rewards/status` | `{ "dailyLogin": { "claimedToday": false, "streakDay": 3, "nextAmount": 300 }, "ads": { "usedToday": 1, "max": 3, "amount": 300, "nextAvailableAt": 1796320830000 }, "nextResetUtc": "2026-12-04T00:00:00Z", "balance": 3150 }` |
| POST | `/api/rewards/daily-login/claim` | → `{ "amount": 300, "streakDay": 3, "balance": 3450 }` ou `409 ALREADY_CLAIMED` |
| POST | `/api/ads/session` | → `{ "nonce": "n_9fK…", "slot": 2, "expiresAt": … }` ou `409 SEATED` / `409 DAILY_LIMIT` / `429 COOLDOWN` |
| GET | `/api/ads/admob/ssv` (anônimo, chamado pelo Google) | Query do AdMob → `200` (sempre 200 após verificar a assinatura, para o Google não repetir; recusas são logadas) |
| | *Rewarded (D-063)* | Só com `ConnectionStrings:Limiar`. **Sessão** (30 req/min por usuário → `429 RATE_LIMITED`): `409 SEATED` se o usuário tem `table_escrow` ou assento na memória (`TableRegistry`); um escrow órfão, de mesa de outro processo, é devolvido antes e não recusa (P-417, §5 regra 4); `409 DAILY_LIMIT` com os anúncios do dia UTC esgotados e `429 COOLDOWN` (+ `Retry-After`) se o último **crédito** foi há menos de `minIntervalSeconds`; nos dois, o corpo de erro traz também `nextAvailableAt` (epoch ms). `nonce` = `n_` + 16 bytes do CSPRNG em base64url; `expiresAt` = agora + 30 min (epoch ms); `slot` é a prévia (anúncios do dia + 1): o slot gravado é decidido no crédito. Uma sessão aberta com ≥ 15 min de vida é devolvida em vez de criar outra. **SSV** (ordem fixa, sem banco antes do passo 1): (1) a query crua até antes de `&signature=` é verificada com ECDSA P-256/SHA-256 (assinatura base64url DER; `signature` e `key_id` têm de ser os dois últimos parâmetros; query ≤ 4.096 caracteres; campo repetido ou sem `transaction_id`/`user_id`/`custom_data`/`timestamp` = malformado) contra as chaves de `https://www.gstatic.com/admob/reward/verifier-keys.json` (cache de 24 h; `key_id` desconhecido recarrega no máximo 1×/min; busca que falha mantém as antigas). Malformado, `key_id` desconhecido ou assinatura inválida → `400 INVALID_SIGNATURE`; nenhuma chave → `503 KEYS_UNAVAILABLE` (o Google repete). Com assinatura válida é sempre `200`; não credita (log `4202`) se `ad_unit` fora de `Ads:AdMob:AdUnitIds` (D-198: o Google manda só o número do bloco; a configuração aceita `ca-app-pub-<16 dígitos>/<10 dígitos>` ou só os 10 dígitos, e a comparação é pelo número, mais o publisher quando os dois lados o trazem; `ad_unit` vazio ou malformado é recusado. Sem a chave: em Staging e Development aceita qualquer bloco, com o aviso `4208`; em qualquer outro ambiente recusa todo callback, com o erro `4211`. Item vazio ou malformado na lista é ignorado, com o erro `4210`; sem nenhum item válido, todo callback é recusado), `transaction_id` fora de `[A-Za-z0-9._-]{1,64}`, `user_id` não uuid, `custom_data` fora do formato do nonce. (2–5) numa transação só (padrão do login diário, SEC-M4L-08): trava a carteira do `user_id`, `transaction_id` inédito, nonce existente, do mesmo `user_id`, não usado e com `expires_at > agora`, menor slot livre do dia UTC (1..`maxPerDay`, ≤ 3), `INSERT daily_rewards_log(ad, ad_transaction_id, created_at = agora)` + `wallets` + `chip_ledger(ad_reward, ref_id = transaction_id, idempotency_key = 'ad:{transaction_id}')` + `ad_sessions.used_at`. O valor é `ads.rewardAmount` do `economy.json`; o `reward_amount` do AdMob é ignorado. Replay (inclusive simultâneo, LED-02) = 1 crédito; `23505` vira replay ou dia cheio. `GET /api/rewards/status`: `ads.nextAvailableAt` = `null` se pode abrir sessão agora, senão o fim do intervalo ou a próxima meia-noite UTC (epoch ms) |
| GET | `/api/shop/catalog` | `[{ "sku", "type", "name", "rarity", "price", "owned": true }]` |
| POST | `/api/shop/purchase` | `{ "sku": "back_waves", "idempotencyKey": "uuid" }` → `{ "balance": 650 }` / `409 ALREADY_OWNED` / `402 INSUFFICIENT_BALANCE` |
| POST | `/api/cosmetics/equip` | `{ "type": "card_back", "sku": "back_waves" }` → `204` / `403 NOT_OWNED`
| | *Loja (D-060)* | Só com `ConnectionStrings:Limiar`. `rarity` ∈ `free`/`common`/`rare`/`epic`/`legendary`; `type` ∈ `table_theme`/`card_back`/`avatar`. Na compra e no equipar, o `sku` é `[a-z0-9_]{1,40}`, a string inteira (sem espaço, maiúscula, `U+0000` nem `\n` no fim); fora disso, `400 INVALID_REQUEST`, antes de qualquer acesso ao banco (D-111, SEC-R141-01). Nas rotas `POST`, `Content-Type` com `charset` diferente de `utf-8` responde `415`, antes de ler o corpo (P-271, D-138). `idempotencyKey` é um uuid obrigatório (`400 INVALID_REQUEST` se faltar ou não for uuid); a chave do ledger é `shop:{userId}:{key}` com `ref_id = sku`, presa à conta. Repetir a chave com o mesmo `sku` devolve `200` com o saldo atual sem novo débito; com outro `sku`, `409 IDEMPOTENCY_CONFLICT`. `404 UNKNOWN_ITEM` (sku inexistente ou inativo). Equipar: `404 UNKNOWN_ITEM`, `400 INVALID_TYPE` (tipo não é o do item). Os itens grátis (`price = 0`) e o equipado padrão (`theme_graphite`, `back_plain`, `avatar_fox`) são concedidos na transação do cadastro, e de novo (idempotente) ao abrir o catálogo, comprar ou equipar, para contas anteriores à loja. JWT válido de conta sem linha em `users` → `401 UNAUTHORIZED` no catálogo, na compra e no equipar (D-105, SEC-M4L2-05). Equipar só responde `204` com o item gravado: se a conta não tem `user_equipped` e ele não pôde ser criado (item padrão ausente do catálogo), `503 EQUIP_UNAVAILABLE` sem efeito, com um `LogError` sem dado do jogador (SEC-R141-02). |

Tokens: access JWT (HS256 ou ES256), 15 min. Refresh opaco de 256 bits, guardado como hash SHA-256, 180 dias, rotativo. No app, o refresh fica em `flutter_secure_storage` (Keychain/Keystore).

**Auth guest (M4-T3, D-050):**

| Rota | Regra |
|---|---|
| `POST /api/auth/guest` | `deviceId`: 8–128 caracteres ASCII visíveis; `platform` ∈ `android`, `ios`; `appVersion`: 1–32 caracteres `[0-9A-Za-z.+-]`. Campo extra ou fora disso → `400 INVALID_REQUEST`. Cria `users` (`display_name` gerado, `device_hash`, hashes do IP), `auth_identities(guest, users.id)`, `wallets` e o 1º refresh numa transação só. Bônus de cadastro (`economy.json` `signupBonus`) só se o aparelho nunca recebeu bônus: `chip_ledger(signup_grant)` com `idempotency_key = 'signup:{userId}'`, e a chave primária de `signup_marks` (§5) garante o 1× por aparelho; senão a carteira nasce com 0. Mais de 3 contas guest do mesmo IP (IPv6: mesmo /64) em 24 h → `429 GUEST_LIMIT` |
| `POST /api/auth/refresh` | Refresh desconhecido ou vencido → `401 INVALID_REFRESH`. Refresh **já revogado** (reuso) → revoga **todos** os refresh do usuário e responde `401 INVALID_REFRESH` (o app volta ao cadastro guest). Conta `banned` → `403 ACCOUNT_BANNED` **sem revogar nada** (P-565, D-197): a recusa se repete a cada tentativa, o app continua com a chave dela, e desfazer a suspensão devolve a mesma conta. Reuso de chave já rotacionada continua derrubando todas, mesmo com a conta suspensa. Sessão encerrada (`ended`, §3.8.5) → `401 INVALID_REFRESH` sem derrubar as outras. Sucesso: revoga o apresentado (`revoked_reason = 'rotated'`, `replaced_by` = o novo) e devolve um novo (rotação). **Janela de tolerância (D-053, 04 A4; D-057):** se o apresentado foi revogado **por rotação** há ≤ 60 s e o sucessor dele ainda não foi usado nem revogado, é a repetição da mesma rotação: o sucessor é revogado (`replaced`), um par novo é emitido (`200`) e o `replaced_by` do apresentado passa a apontar o novo (a janela continua contada da rotação original). Fora disso (> 60 s, sucessor usado ou revogado, ou o apresentado revogado por `reuse`/`replaced`) → reuso, como acima |
| `POST /api/auth/link/{google\|apple}` | Exige JWT. Regra em §3.8.3. Loja sem configuração → `501 NOT_IMPLEMENTED`; outro provedor → `404` |
| todas as `/api/auth/*` | 10 req/min por IP (IPv6: /64) → `429 RATE_LIMITED` |

- `accessExpiresAt` em epoch ms UTC. O access JWT leva `sub` = `users.id`, `name` = `display_name`, `device_hash` (aparelho da sessão) e `signup_device_hash` (aparelho do cadastro), os dois em hex e usados na exclusão do matchmaking (§3.8.5, §4). O refresh é base64url de 32 bytes do CSPRNG; o banco guarda só o SHA-256.
- **Acesso em uso de conta suspensa ou excluída (P-566 a, D-197):** todo JWT ainda válido dela leva `401`, no REST e no hub, e a conexão aberta cai. A api guarda em memória as contas `banned` e `deleting` e as excluídas há menos de 30 min, lidas do banco antes de aceitar conexões e a cada **15 s**; a exclusão pedida pela própria api entra na hora. O app reage ao `401` com o refresh, que responde `403 ACCOUNT_BANNED`. Além disso, buy-in, recompra, loja, recompensas e anúncio leem `users.status` na própria transação e recusam conta que não esteja `active`, então nenhuma ficha se move nem nesses 15 s.
- Corpo de erro REST: `{ "error": { "code": "INVALID_REFRESH", "message": "…" } }` (texto genérico, como no hub).
- Validação do JWT no servidor (SEC-T16-01): `nbf` e `exp` obrigatórios e `exp − nbf ≤ 30 dias`; `sub` com prefixo `tester_` só é aceito com `Auth:TesterTokens:Enabled = true`, que a api recusa fora de Staging/Development (falha a partida).
- Configuração: `ConnectionStrings:Limiar` e `Auth:DevicePepper` (≥ 32 bytes, só pelo ambiente). Em Production os dois são obrigatórios (falha a partida); em Staging/Development, sem a connection string as rotas de auth não existem (`404`) e o acesso é o token de tester (M3-T16) ou o `/dev/token` (só Development com `DevAuth:Enabled`).

### 3.8 Conta: salvar na loja, recuperar e excluir (M4-T33, D-177)

> **Situação:** desenho aprovado pelo PO em 2026-12-24 (D-177), com a guarda de 5 anos da compra sujeita à P-542, e implementado no servidor (M4-T33, D-197). O Game Center só deve ser ligado (`Auth:Apple:BundleId`) depois da prova em iPhone (P-540).

**Em uma frase:** a conta continua sendo a convidada, criada pelo nosso servidor. O perfil do Google Play Games (Android) ou do Game Center (iOS) é só uma **chave a mais** para voltar a ela. Não há cadastro, senha nem e-mail, e recusar o perfil da loja não impede de jogar.

**Vocabulário:** *perfil da loja* = jogador do Play Games ou do Game Center; *prova* = o que o app manda para o servidor confirmar esse perfil; *vínculo* = linha de `auth_identities` com `provider` `google` (Play Games) ou `apple` (Game Center).

**Regras gerais**
1. Vincular, entrar e trocar de conta **nunca** criam, somam nem movem fichas ou itens. A única ficha criada aqui é a do bônus de cadastro, na criação de uma conta (3.8.3).
2. Um perfil da loja aponta para no máximo uma conta, e uma conta tem no máximo um perfil de cada loja (dois `UNIQUE` no banco).
3. O Google e a Apple são mundos separados: a conta salva no Android não abre no iPhone pelo perfil da loja, e vice-versa. O app avisa (M4-T34).
4. O servidor nunca aceita um id de jogador solto. Ele vem da resposta do Google ou está dentro da assinatura da Apple.
5. Do perfil da loja só fica `HMAC-SHA256(pepper, "<provider>:" ‖ id do jogador)` em hex. Id em claro, nome, foto, e-mail, código, token e assinatura não são gravados nem vão para o log. O pepper é o `Auth:DevicePepper`: perdê-lo ou trocá-lo quebra todos os vínculos, então ele fica guardado fora da VPS junto dos outros segredos.
6. Nada muda no SignalR: `protocolVersion` continua **1**. As mudanças no REST só acrescentam rotas, campos e códigos. O app publicado antes não usa o `link`.

#### 3.8.1 Prova do Google Play Games (`provider = google`)

Fontes: [acesso pelo servidor](https://developer.android.com/games/pgs/android/server-access), [`applications.verify`](https://developer.android.com/games/services/web/api/rest/v1/applications/verify), [ids de jogador](https://developer.android.com/games/pgs/next-gen-player-ids), [recuperação da conta](https://developer.android.com/games/pgs/seamless-restore).

O app entra pelo SDK v2 (automático na abertura) e chama `requestServerSideAccess(<client id do servidor>, forceRefreshToken = false)`, **sem** escopos extras (e-mail, perfil e OpenID abririam tela de consentimento). Recebe um código de uso único e o manda:

```json
"proof": { "authCode": "4/0AbC…" }
```

| Passo | O servidor faz | Se falhar |
|---|---|---|
| 1. Formato | `authCode` com 1 a 512 caracteres ASCII visíveis | `400 INVALID_REQUEST` |
| 2. Troca | `POST https://oauth2.googleapis.com/token` com o código, o client id e o segredo **do servidor**, `redirect_uri` vazio. É o Google que recusa código falso, vencido, já usado ou emitido para outro client id | `invalid_grant` → `401 INVALID_PROOF` |
| 3. App certo | `GET https://games.googleapis.com/games/v1/applications/{Auth:Google:GamesApplicationId}/verify` com o token. O Google confirma que o token é **deste** jogo e devolve `player_id` | `401`, `403` ou `404` → `401 INVALID_PROOF` (`403` também gera log de erro: pode ser a nossa configuração) |
| 4. Resultado | `player_id` com 1 a 255 caracteres ASCII visíveis | `401 INVALID_PROOF` |

- **Repetição:** o código é de uso único no Google. Depois de resposta perdida, o app pede outro código, sem tela.
- **Tokens do Google** ficam só na memória do pedido e são descartados. Não pedimos refresh token.
- O `player_id` é o mesmo em qualquer aparelho para o mesmo projeto do Play Games. O Google pede para não usar o Play Games como identidade principal: aqui a principal é a conta do Limiar, e o `player_id` só a localiza.

#### 3.8.2 Prova do Game Center (`provider = apple`)

Fontes: [`fetchItems(forIdentityVerificationSignature:)`](https://developer.apple.com/documentation/gamekit/gklocalplayer/fetchitems(foridentityverificationsignature:)), [`teamPlayerID`](https://developer.apple.com/documentation/gamekit/gkplayer/teamplayerid), [ids com escopo](https://developer.apple.com/documentation/gamekit/protecting-the-player-s-privacy-using-scoped-identifiers).

O app só manda a prova com `isAuthenticated = true` e `scopedIDsArePersistent() = true`. Sem isso o id é temporário, e o jogador segue como convidado.

```json
"proof": {
  "teamPlayerId": "T:_a1b2…",
  "publicKeyUrl": "https://static.gc.apple.com/public-key/gc-prod-12.cer",
  "signature": "<base64>", "salt": "<base64>", "timestamp": 1798113600000
}
```

| Passo | O servidor faz | Se falhar |
|---|---|---|
| 1. Formato | `teamPlayerId` com 8 a 255 caracteres ASCII visíveis e sem espaço, `signature` de 256 a 1.024 bytes, `salt` de 1 a 64 bytes, `timestamp` inteiro em ms | `400 INVALID_REQUEST` |
| 2. Id utilizável | `teamPlayerId` fora da lista de ids genéricos (`UnknownID` e os que a prova em aparelho achar). Um id igual para vários jogadores daria a conta de um ao outro. O código aceita só um **formato fechado**, `T:_` e 32 dígitos hexadecimais minúsculos, que já exclui os genéricos: o id e o bundle são concatenados sem separador, e o tamanho fixo impede que parte do bundle de outro app passe por fim do id. **É premissa até a prova em iPhone (P-540):** id em outro formato é recusado, com o tamanho dele no log `4721` | `401 INVALID_PROOF` |
| 3. Validade | `agora − 5 min ≤ timestamp ≤ agora + 1 min`, no relógio do servidor | `401 INVALID_PROOF` |
| 4. Endereço da chave | `https`, host **igual** a `static.gc.apple.com`, porta padrão, caminho `/public-key/<nome>.cer` com `<nome>` em `[A-Za-z0-9-]{1,64}`, sem usuário, query nem fragmento. Conferido antes de qualquer acesso à rede; redirecionamento não é seguido; resposta de até 8 KB | `401 INVALID_PROOF` + log de aviso |
| 5. Chave da Apple | Certificado dentro da validade, `O=Apple Inc.`, uso `Code Signing`, com cadeia até a **DigiCert Trusted Root G4**. A raiz e a intermediária (`DigiCert Trusted G4 Code Signing RSA4096 SHA384 2021 CA1`) vão no código, com confiança só nelas e sem baixar certificado extra | `401 INVALID_PROOF` + log de **erro** (pode ser troca de autoridade pela Apple) |
| 6. Assinatura e app certo | RSASSA-PKCS1-v1_5 com SHA-256 sobre `teamPlayerId` (UTF-8) ‖ **`Auth:Apple:BundleId` da configuração** (UTF-8) ‖ `timestamp` (UInt64 big-endian) ‖ `salt`. O bundle id nunca vem do app: assinatura feita para outro app não confere | `401 INVALID_PROOF` |
| 7. Repetição | SHA-256 da assinatura guardado em memória por 10 min; a mesma prova só tem efeito uma vez. Ela é **reservada** durante o pedido (a simultânea é recusada) e só fica **usada** quando há efeito: vínculo gravado, sessão emitida ou ticket entregue. Falha, recusa ou `503` soltam a reserva | `401 PROOF_USED` |

- **Cache do certificado:** em memória, só do que passou no passo 5, pelo tempo do `Cache-Control` (visto: 300 s; sem ele, não guarda), no máximo 24 h e 8 endereços.
- **Repetição depois de reiniciar a api:** a lista em memória some, e a janela é a do passo 3 (até 5 min). Reusar a prova ainda exigiria capturá-la dentro do HTTPS.
- **Conferido em 2026-12-24:** o `gc-prod-12.cer` publicado (válido até 2027-05-27) fecha a cadeia acima no `openssl verify`. **Ainda não provado:** a página da Apple não diz qual é o hash da assinatura (SHA-256 é a nossa premissa) nem se o GameKit devolve a mesma assinatura em duas chamadas seguidas. As duas coisas são conferidas em iPhone antes de fechar o código (P-540).
- **Transferência do app:** o `teamPlayerID` muda se o app for transferido para outra conta de desenvolvedor, e todos os vínculos do iOS se perderiam. A conta Apple que publica tem de ser a definitiva.

**Falha da loja (as duas provas):** tempo esgotado (5 s por chamada), erro de rede, `5xx`, `429` ou credencial **nossa** recusada (`invalid_client`) → `503 PROVIDER_UNAVAILABLE`, sem efeito. No máximo 16 verificações ao mesmo tempo; acima disso, o mesmo `503`. O jogo continua: a conta convidada não depende da loja. Toda verificação externa acontece **antes** de abrir transação no banco.

#### 3.8.3 Rotas de entrada

Todas sob o limite de `/api/auth/*` (10 req/min por IP), JSON estrito, corpo de até **4 KB** nas rotas que levam a prova da loja (`store` e `link`: a da Apple não cabe em 1 KB) e de até **1 KB** no `switch`, como nas demais rotas de `/api/auth/*`, e `Cache-Control: no-store`. `{provider}` diferente de `google` e `apple` → `404`; loja sem configuração no servidor → `501 NOT_IMPLEMENTED`.

**`POST /api/auth/store/{provider}`** (anônimo): entra na conta do perfil da loja e, se ela não existir, cria uma já vinculada. É a rota da **primeira abertura** e do **aparelho novo**.

```json
// pedido
{ "deviceId": "…", "platform": "android", "appVersion": "1.0.0", "proof": { "authCode": "4/0AbC…" } }
// 200
{ "userId": "…", "accessToken": "…", "accessExpiresAt": 1798114500000, "refreshToken": "…", "created": false }
```

- `platform` tem de combinar com a loja (`google` ↔ `android`, `apple` ↔ `ios`), senão `400 INVALID_REQUEST`.
- **Já existe vínculo:** sessão nova na mesma conta, com o saldo e os itens que ela tem. Nenhum lançamento. Não gasta o limite de contas novas por IP.
- **Não existe:** o mesmo cadastro de `POST /api/auth/guest` (limite de 3 contas por IP em 24 h → `429 GUEST_LIMIT`) mais o vínculo, numa transação só.
- **Bônus de cadastro:** só se **nem o aparelho nem o perfil da loja** já o usaram (`signup_marks`, §5.1). Reinstalar no Android gera outro `deviceId` (P-89), mas o perfil da loja devolve a conta antiga.
- **Resposta perdida:** repetir com prova nova encontra o vínculo e devolve a mesma conta.
- Conta banida → `403 ACCOUNT_BANNED`, sem criar outra. Conta com a exclusão em andamento → `409 ACCOUNT_DELETING`.

**`POST /api/auth/link/{provider}`** (JWT): salva a conta em uso no perfil da loja. Corpo `{ "refreshToken": "…", "proof": { … } }`.

O `refreshToken` tem de ser válido e da conta do JWT, senão `401 INVALID_REFRESH`, sem consultar a loja. Só o JWT não basta (SEC-R222-01): ele vai na URL do WebSocket, e quem o copiasse vincularia o próprio perfil e ficaria com a conta para sempre. O refresh é só conferido, não rotaciona. Vale igual no `switch` e no `delete`.

| Situação | Resposta |
|---|---|
| Perfil sem conta e conta sem perfil dessa loja | `200 { "linked": true }` |
| Já vinculados um ao outro | `200 { "linked": true }`, sem efeito |
| Perfil já é de **outra** conta | `409 LINK_CONFLICT`, com o corpo abaixo; nada muda |
| Conta já tem **outro** perfil dessa loja, e o apresentado está livre | `409 ALREADY_LINKED`; nada muda |

Pode ser usada sentado à mesa (não toca em ficha). Não dá bônus. Marca o perfil da loja como "bônus já usado".

```json
// 409 LINK_CONFLICT
{ "error": { "code": "LINK_CONFLICT", "message": "Este perfil já tem uma conta salva." },
  "saved":   { "displayName": "Audaz_Corvo_221", "balance": 5400, "createdAt": 1796320800000 },
  "current": { "displayName": "Feliz_Lobo_407",  "balance": 2000, "linked": false },
  "ticket": "k_9fK…", "ticketExpiresAt": 1798113900000 }
```

`balance` é o da carteira, sem o que está em mesa. Os dois só aparecem para quem provou ser dono das duas contas. Se a conta salva está banida, a resposta é `403 ACCOUNT_BANNED`, sem dados dela.

**`POST /api/auth/switch`** (JWT da conta em uso): `{ "ticket": "k_9fK…", "refreshToken": "…" }` (o refresh da conta em uso, como no `link`) → os mesmos campos de `/api/auth/refresh`, da conta salva.
- O `ticket` (32 bytes do CSPRNG) vale 5 min e uma vez, fica só na memória e está preso às duas contas; outro conflito da mesma conta troca o anterior. `SEATED` e `INVALID_REFRESH` não o gastam. O servidor confere de novo que o vínculo e o status não mudaram. Inválido, vencido ou perdido num reinício → `401 INVALID_TICKET`, e o app refaz o `link`.
- `409 SEATED` se a conta em uso está numa mesa ou tem `table_escrow`. Quem está na fila sai dela.
- Encerra a sessão deste aparelho na conta que foi deixada. A outra conta não é apagada, somada nem alterada.

#### 3.8.4 Conflito: o aparelho já tem outra conta

O app mostra as duas e o jogador escolhe. É o que o Google recomenda para este caso.

| Escolha | O que acontece |
|---|---|
| **Usar a conta salva** | `switch`. A conta deste aparelho fica para trás com o que tinha. Se ela não estiver vinculada, não há como voltar a ela; o app diz isso com o saldo na tela |
| **Continuar nesta** | Nada muda. A conta em uso segue **não salva**, e o app não pergunta de novo sozinho |

Não há "juntar contas" nem "passar o vínculo para esta conta" na v1.0.

**Exemplos** (bônus de cadastro = 2.000, `economy.json`):

| # | Situação | Resultado |
|---|---|---|
| 1 | Conta com 3.150 fichas é vinculada; o jogador entra num celular novo pela loja | 3.150 nos dois; 0 linhas novas no ledger |
| 2 | Celular novo com conta nova de 2.000 (bônus do aparelho); a salva tem 5.400; escolhe a salva | Joga com **5.400**, não 7.400. A nova fica com 2.000 na carteira dela |
| 3 | Como no 2, mas escolhe continuar | Joga com 2.000; a salva continua com 5.400 |
| 4 | Aparelho novo, perfil que já usou o bônus e cuja conta foi excluída há 1 mês | Conta nova com **0** fichas; login diário e anúncios continuam valendo |

#### 3.8.5 Sessões e aparelho

- A mesma conta pode ter sessão em até **5** aparelhos. O 6º encerra a sessão usada há mais tempo. Entrar de novo no mesmo aparelho encerra a sessão anterior dele. Só um joga de cada vez (`SessionReplaced`, §3.1).
- Sessão encerrada assim leva `revoked_reason = 'ended'`: usá-la responde `401 INVALID_REFRESH` e **não** conta como roubo (não derruba as outras). Reuso de refresh comum segue como em §3.7.
- **Exclusão do matchmaking:** `refresh_tokens.device_hash` guarda o aparelho **da sessão**, e o do cadastro continua em `users.device_hash`. O JWT leva os dois: `device_hash` (sessão; sem valor, o do cadastro) e `signup_device_hash`. Duas contas **não dividem mesa** se o conjunto {cadastro, sessão} de uma cruza com o da outra (SEC-R222-03). Isso vale no passo 2 da §4, no lugar do `device_hash` único. Só com o da sessão, duas contas criadas no mesmo celular sentariam juntas depois de uma delas ser recuperada em outro.

#### 3.8.6 Excluir a conta

Exigências: Apple [5.1.1(v)](https://developer.apple.com/help/app-review/guideline-reference/5-1-1-account-deletion/) (excluir dentro do app, inclusive conta convidada; desativar não basta; sem obrigar e-mail ou atendimento) e [Google Play](https://support.google.com/googleplay/android-developer/answer/13327111) (dentro do app **e** por uma página na web, sem exigir reinstalar). As duas deixam guardar o que for necessário por lei ou contra fraude, desde que isso seja avisado.

**`POST /api/me/delete`** (JWT, limite `user-api`)

```json
// pedido: o refresh prova que é a sessão viva, e não só um access copiado
{ "refreshToken": "…", "confirm": "EXCLUIR" }
// 200: excluída agora
{ "status": "deleted", "backupUntil": 1800705600000 }
// 202: estava em mesa; termina sozinha quando as fichas saírem da mesa
{ "status": "deleting", "backupUntil": null }
```

| Erro | Quando |
|---|---|
| `400 INVALID_REQUEST` | `confirm` diferente de `EXCLUIR` ou corpo fora do formato |
| `401 INVALID_REFRESH` | O refresh não é válido ou não é da conta do JWT |

**Sem volta e sem espera** quando o pedido vem do app: a confirmação é na tela. O app avisa antes que fichas (**inclusive compradas**) e itens se perdem, que excluir não é pedir reembolso (isso é com a loja), e que quem está em mesa desiste da mão. Resposta perdida: a repetição recebe `401`, e o refresh também. Com um pedido de exclusão em aberto, o app trata isso como "conta excluída".

**Passo 1, marcar** (na hora, uma transação): `status = 'deleting'` e apaga todos os `refresh_tokens`. A partir daqui:
- O servidor recusa com `401` todo JWT dessa conta que ainda não venceu, no REST e no hub, por uma lista em memória (refeita do banco no boot com as exclusões dos últimos 30 min; §3.7), e fecha a conexão aberta.
- **Nenhuma ficha entra nem sai por ação do jogador:** buy-in, recompra, loja, recompensas, sessão e crédito de anúncio, equipar, vincular e **abrir** compra leem `users.status` com `FOR SHARE` no começo da própria transação e recusam se não for `active`. O `FOR SHARE` espera a marcação em andamento e vice-versa, então não há débito atrasado. O crédito de um pagamento já feito usa a mesma trava, mas aceita também conta `banned` (`02` §8.2); em `deleting` ou `deleted` ele é recusado, para o dinheiro voltar pela loja (§3.9.6). Quem **emite sessão** (`refresh`, `store`, `switch`) também trava a linha de `users` e confere o status, com `FOR NO KEY UPDATE` (§5.1), para não gravar um refresh depois de eles serem apagados (SEC-R222-04). Cash-out, estorno, `crash_refund` e ajuste manual **não** olham o status: até o passo 3, devolver ficha sempre funciona. Depois dele não há carteira, e um pendente de mesa é encerrado sem ajuste (`ajuste-manual-de-fichas.md` §6).

**Passo 2, sair da mesa:** o servidor tira a conta da fila e executa o `LeaveTable` por ela (`01` §8: desiste da mão, o que já apostou fica no pote, o resto volta à carteira). Vale o caminho normal de cash-out, com quarentena e recovery (§5 regras 3, 4 e 7).

**Passo 3, apagar** (uma transação), só quando não existe `table_escrow` da conta. Como todo crédito vindo de mesa precisa apagar o escrow, sem escrow não há crédito pendente. O próprio pedido tenta por até 5 s; depois, um worker tenta a cada 5 s nos primeiros 5 min, a cada 1 min e no boot depois do crash recovery. Conta em `deleting` há mais de 24 h → log `Critical` (4732), um por dia.

| Dado | Na exclusão | Por quê |
|---|---|---|
| `users` | Fica uma linha vazia: `status = 'deleted'`, nome "Conta excluída", `device_hash` nulo. Os hashes de IP e rede ficam só até completar 8 dias do cadastro | Ledger e mãos apontam para o id, que é aleatório. Sem os 8 dias, criar e excluir contas furaria o limite de 3 por IP e o job de multi-conta |
| `auth_identities`, `refresh_tokens`, `user_cosmetics`, `user_equipped`, `ad_sessions`, `daily_rewards_log` | **Apagados** | — |
| `wallets` | Saldo > 0 vira um lançamento `account_deleted` de `−saldo` (chave `delete:{userId}`); depois a linha é **apagada** | Σ do ledger da conta fecha em 0, e sem carteira nenhum crédito atrasado tem onde cair |
| `chip_ledger`, `wallet_operations` | **Ficam**, só com o id aleatório | São append-only e a contabilidade das mesas e dos outros jogadores depende deles. Não guardam nome, aparelho, IP nem perfil da loja |
| `signup_marks` | Fica o hash do aparelho e do perfil da loja, **sem ligação com a conta**, por 12 meses | Impede excluir e recriar para ganhar o bônus de novo |
| `hand_history` | O `userId` no JSON fica até a mão completar 30 dias | Serve à apuração de trapaça e aos outros da mesa. Depois do passo 3, o id não leva a mais ninguém |
| `security_flags` | Seguem o prazo próprio (3.8.8) | Combate a fraude |
| Compra de fichas (M4-T39) | Fica o registro da compra, **sem o `user_id`** (3.8.7) | Reembolso e obrigação fiscal |
| Logs do servidor | Rotação por tamanho (§7); têm só o id | — |
| Backups | Até 7 dias na VPS (mais, só enquanto a trava de restauração estiver fechada: §5.3) e 30 dias na cópia remota, cifrada; o Google pode levar mais 180 para remover de vez (D-192) | O arquivo de backup não é editado |

**Conta banida também pode ser excluída** (pelo pedido da web, já que ela não entra no app). A regra "cai se a conta for usada na espera" não vale para ela: abrir o app só mostra o aviso de suspensão. No passo 1, a marca do perfil da loja dela recebe `blocked`, e entrar ou vincular com ele responde `403 ACCOUNT_BANNED` até a marca vencer.

**Restaurar um backup não ressuscita conta excluída** (P-541). O banco restaurado traria de volta quem excluiu depois do dump. Por isso:
- **A cada hora**, `infra/backup/export-deletions.sh` tira do banco **e da VPS** a lista das exclusões dos últimos **40 dias** (`user_id` e data, nada mais), pelo mesmo remoto `crypt` do backup. Cada envio é um arquivo **novo** e completo: a credencial da VPS não sobrescreve nem apaga (D-192).
- **Antes de a api abrir**, `infra/backup/reapply-deletions.sh` mostra a lista para conferência (uma api comprometida poderia ter posto exclusões falsas nela) e só grava com `--confirmar`. Ele recusa com a api no ar, com lista cortada ou fora do formato, e não aplica a linha **suspeita**: a que diz que a conta foi excluída antes do último uso que o próprio backup mostra. Conta que tinha ficha em mesa no backup fica `deleting`, e a api a termina depois do crash recovery. Conta criada e excluída depois do dump ganha uma linha vazia, para continuar nas listas seguintes. A marca do bônus vence contando da data original.
- **Nunca se restaura cópia com mais de 40 dias**, nem a da hospedagem: a lista não cobriria quem excluiu antes disso. O script recusa um banco sem atividade nos últimos 40 dias.
- **Janela que resta:** exclusões da última hora antes do desastre, e pedidos pela web ainda na espera, que se refazem pelos e-mails.
- **A api recusa abrir sozinha num banco que voltou no tempo** (P-572, abaixo).

**Trava de restauração** (P-572, D-214). A cópia semanal da hospedagem traz a VPS inteira de volta (banco, `.env`, volumes e arquivos) e os containers sobem sozinhos. Uma marca guardada na VPS volta junto e parece coerente. O que não volta é o **relógio**, então a api compara com ele:
- Com a api no ar, o banco guarda a hora da última batida dela (`server_heartbeat.beat_at`, uma escrita por minuto).
- **Na partida**, depois da trava de instância e antes do crash recovery e de abrir a porta, a api lê a marca. Se ela tem **mais de 1 hora**, ou está mais de 5 min no futuro, a api **não abre** e não grava nada: registra `Critical` com o comando de liberação e sai. O `restart` do compose a faz tentar de novo, então ela abre sozinha depois de liberada.
- **No ar**, a batida que encontra a marca velha demais (VPS suspensa e retomada, banco trocado por baixo) para a api, que então cai na regra da partida.
- **Banco sem nenhuma conta** abre sempre: não há quem ressuscitar.
- **1 hora** é a janela que a lista de exclusões já tem. Uma cópia de menos de 1 hora passa pela trava. Reinício da VPS e deploy levam minutos e também passam.
- O `pg_restore` de um dump cai na mesma trava: a marca vem dentro dele.
- Vale com `Persistence:EnforceProductionProfile` ligado: o compose liga em staging e produção, e fora de `Development` e `Staging` ele já é o padrão (§7). Não há opção no `.env` para desligar: ela voltaria junto com a imagem.

**Liberar** (`infra/backup/release-restore-hold.sh`, com `--operador` e `--motivo`, e a api **parada**). A liberação acerta a marca para agora, vale por 1 hora e uma vez, e fica registrada em `restore_releases`, com a marca antiga. Só o `limiar_owner` libera; o papel da api não consegue. Cada recusa diz o próximo passo.

| Tipo | Quando | Recusa | Saída explícita |
|---|---|---|---|
| `restaurado` | O banco voltou de uma cópia | Lista não reaplicada desde a última batida, ou reaplicada há mais de 24 h (a reaplicação pode ter vindo dentro da cópia); lista reaplicada **anterior à última batida** (não traz ninguém que excluiu depois da cópia); lista mais nova fora da VPS que a reaplicada | `--sem-lista-mais-nova`: não existe lista mais nova que sirva. Dispensa as duas últimas recusas, nunca as 24 h. Dispensa a reaplicação **só** se não há lista nenhuma, nem na VPS nem no destino (destino ilegível não conta como sem lista, nem destino com arquivos que o `crypt` não abre: a senha errada responde "a pasta não existe", P-692) |
| `parada` | A api só ficou parada mais de 1 hora | Lista fora da VPS gerada mais de 1 h 05 min **depois** da marca (o banco voltou no tempo); lista mais nova de mais de 2 h **antes** da marca (a exportação já estava parada e não prova nada); listas ilegíveis ou nenhuma | `--sem-conferir`: dispensa **toda** a comparação com as listas, inclusive a primeira. A decisão é do operador |

- As saídas explícitas ficam no registro (`forced`). Mesmo com elas, o script lê as listas e mostra a mais nova antes de liberar. `lists_checked` diz se a comparação com a lista mais nova de fora foi feita: no `restaurado`, destino fora do ar só gera aviso, porque o desastre pode ser lá.
- Liberado **sem lista nenhuma**, o registro fica sem data de reaplicação, vale a mesma regra dos 40 dias, e o script avisa que a venda de fichas não foi desligada (quem a desliga é a reaplicação) e mostra o comando.
- `parada` também recusa, sem saída, marca de mais de **40 dias** (a lista não cobre) e banco com contas e **sem a marca**. Nesse último, o `reapply-deletions.sh` recria a marca com a data da última atividade, no mínimo 2 h atrás, e o caminho é o `restaurado`.
- O `reapply-deletions.sh` e a liberação recusam com a api no ar **ou reiniciando**: solta no meio do loop, ela abriria antes de as suspensões serem refeitas.

**Quando não se exporta.** O `export-deletions.sh` falha (e avisa o monitor) enquanto a trava estiver fechada. Senão, a VPS restaurada mandaria para fora uma lista velha com a data de hoje, e "a lista mais nova" deixaria de ter quem excluiu depois da cópia. É também o que torna válida a prova do tipo `parada`. Num banco **sem nenhuma conta** (produção nova, ou volume recriado antes de restaurar) ele também não manda nada, pela mesma razão, mas isso não é falha: o monitor recebe o sucesso. Se a VPS já guarda listas anteriores, as contas sumiram, e aí ele falha e avisa.

**Custo aceito:** api parada por mais de 1 hora (manutenção longa, queda da hospedagem, PostgreSQL fora do ar) só volta com o operador. A trava não consulta nada externo na partida: o serviço de backup fora do ar não impede a api de subir.

**Limites:**
- Cópia da VPS feita **antes** de este código estar no ar não tem a trava. Nela vale parar a api à mão (`infra/README.md`).
- Cópia restaurada menos de 1 hora depois de tirada: a api abre sozinha. As exclusões desse intervalo só voltam a valer se a lista for reaplicada à mão.
- Desastre até 65 min depois da cópia, restaurada mais tarde: a api fica presa, mas a lista mais nova de fora cabe no prazo da marca, e `parada` não percebe a restauração. Quem sabe que restaurou usa `restaurado`.
- VPS suspensa e retomada: a api atende por até 1 min, até a batida seguinte a parar.
- A imagem anterior da api não bate: depois de uma volta de versão, a trava fecha em 1 hora, e a versão nova só abre com a liberação.

| # | Situação | Marca | Resultado |
|---|---|---|---|
| 1 | Reinício da VPS, 4 min | há 4 min | Abre |
| 2 | Imagem de 5 dias atrás | há 5 dias | Não abre; reaplicar a lista e liberar como `restaurado` |
| 3 | Imagem de 5 dias, e o operador tenta `parada` | há 5 dias; lista de 1 h atrás fora da VPS | Liberação recusada |
| 4 | Manutenção de 3 h, sem restauração | há 3 h; última lista até 1 h depois da marca | Não abre; `parada` libera |
| 5 | Dump da madrugada restaurado à tarde | há 12 h | Não abre; como a 2 |
| 6 | Produção nova, sem contas | qualquer | Abre |
| 7 | Imagem de 5 dias; a lista reaplicada foi gerada 30 min antes da marca | há 5 dias | `restaurado` recusado: reaplicar uma lista mais nova |
| 8 | Marca de 5 dias; a lista mais nova fora da VPS é de 12 dias | há 5 dias | `parada` recusada: a exportação já estava parada |

**Exemplos:**

| # | Situação | Ledger | Resultado |
|---|---|---|---|
| 5 | Saldo 3.150, fora de mesa | `account_deleted −3.150` | Σ = 0; `200 deleted` |
| 6 | Carteira 2.550 e 600 em mesa; apostou 60 na mão em andamento | `table_cashout +540`, depois `account_deleted −3.090` | Os 60 ficam no pote da mesa; `202 deleting` |
| 7 | Saldo 0 | nenhuma linha (`delta` não pode ser 0) | `200 deleted` |
| 8 | Excluiu com 3.150 e abre o app de novo no mesmo celular | nenhuma | Conta nova com **0** (a marca do aparelho vale 12 meses) |

**Pedido pela web (site, M4-T31).** A página diz o que é apagado, o que fica e os prazos, e o pedido é por e-mail ao contato público. Quem ainda tem o app é levado ao botão, mas não é obrigado a reinstalar.
1. **Achar a conta:** pelo **código da conta** (o `userId`, que o Perfil passa a mostrar com botão de copiar) ou pelo nome de exibição com mais **dois** fatos **que a mesa não mostra** (SEC-R222-02): mês do cadastro, tema de mesa comprado, número do recibo da loja, loja em que a conta está salva (Google, Apple ou nenhuma). Nome, último dia de jogo, saldo aproximado, avatar e verso não contam: um adversário os vê. Sem achar **uma** conta, nada é agendado; não se exclui por palpite. A resposta ao e-mail é **sempre a mesma**, ache ou não a conta: o pedido foi recebido; se os dados baterem, a exclusão sai em até 30 dias; e quem quiser pode mandar o código da conta ou mais dados. Uma resposta diferente contaria a quem testa combinações que a conta existe.
2. **Agendar:** quem opera acha a conta com `docs/qa/conta-excluir-achar.sql` (só leitura) e roda `docs/qa/conta-excluir-agendar.sql` (ensaio por padrão, como o ajuste manual), que marca `deletion_source = 'web'` e `deletion_scheduled_at = agora + a espera`: **7 dias** com o código da conta, tema comprado ou recibo; **30 dias** se os dois fatos forem só o mês do cadastro e a loja, que são fáceis de chutar. A conta segue funcionando.
3. **Proteção contra pedido de outra pessoa:** nessa espera, quem abrir o app vê "Pediram a exclusão desta conta pelo site", com **Cancelar** e **Excluir agora**. `POST /api/me/delete/cancel` (JWT, sem corpo) → `200 { "status": "active" }`, ou `409 NOTHING_SCHEDULED`. Abrir o app não cancela na hora. Mas, no pedido feito **sem o código da conta**, se ela foi usada durante a espera (`last_seen_at` depois do pedido; com pedido em aberto, o `GET /api/me` também o atualiza, porque o app aberto com um JWT ainda válido não passa pelo refresh) e ninguém tocou em **Excluir agora**, o pedido **cai** no vencimento. Com o código, ele segue.
4. **Vencido o prazo:** o worker segue os passos 1 a 3 acima.

**`GET /api/me`** ganha dois campos (cliente antigo ignora):

```json
"links": { "google": true, "apple": false },
"deletion": { "source": "web", "scheduledFor": 1798718400000 }   // null no caso comum
```

#### 3.8.7 O que a compra de fichas (M4-T39) tem de respeitar

A tabela de compras é da M4-T39 (desenho em §3.9.10 e §5.2). A exclusão impõe:
1. O `chip_ledger` da compra leva em `ref_id` e na chave o **id interno** da compra, nunca o número da transação da loja. Assim o ledger não guarda dado da loja.
2. `user_id` da compra é anulável. Na exclusão ele vira `NULL`, e são apagados o recibo bruto, o `purchaseToken` e o identificador de conta enviado à loja.
3. **Fica:** loja, produto, número da transação, valor e moeda, fichas, datas e estado (creditada, reembolsada). **Por 5 anos**, contados do 1º dia do ano seguinte ao da compra, e depois é apagado. Motivo: o aviso de reembolso da loja chega pelo número da transação, e o prazo acompanha o fisco ([CTN, arts. 173 e 195](https://www.planalto.gov.br/ccivil_03/leis/l5172compilado.htm)), que é a hipótese de guarda por obrigação legal da [LGPD, art. 16, I](https://www.planalto.gov.br/ccivil_03/_ato2015-2018/2018/lei/l13709.htm). **A confirmar:** se essa obrigação alcança uma pessoa física sem CNPJ, e por quanto tempo (P-542).
4. **Reembolso depois da exclusão:** muda só o estado da compra. Nenhum lançamento, porque não há carteira.
5. **Compra que chega depois da exclusão** nunca é creditada em conta excluída nem em outra conta. Como ela é recusada: §3.9.6.
6. Trocar de conta não leva as compras junto: as fichas são da conta que comprou.
7. **Suspensão por reembolsos** (regra da M4-T38, SEC-R222-05): a compra de conta excluída guarda por **180 dias** o hash da marca do aparelho (formato de `signup_marks`), sem ligação com a conta. Assim, excluir e recriar não zera a suspensão.
8. A unicidade por loja e número da transação **sobrevive à exclusão**: a mesma transação não credita de novo em outra conta.

**Exemplo 9:** pacote de 5.000 fichas creditado, 1.200 gastas, conta excluída com 3.800 → `account_deleted −3.800`. Uma semana depois a loja reembolsa: a compra passa a "reembolsada", 0 linhas no ledger, nenhum saldo negativo.

#### 3.8.8 Prazos de guarda (limpeza diária)

Um serviço da api roda 1× por dia e vale para **todas** as contas, não só as excluídas. São os prazos para P-78, P-114 (b) e parte da P-525, e a Política de Privacidade tem de dizer os mesmos números. Os **prazos ficam dentro da função** `limiar_purge_personal_data`, do `limiar_owner` (§5.1): a api não os encurta, nem comprometida (D-197). `AccountRetention:*` só ajusta o ritmo (lote, intervalo e atraso da 1ª rodada, 15 min depois do boot).

| Dado | Prazo | Por que esse |
|---|---|---|
| `users.signup_ip_hash`, `signup_net_hash` | 8 dias do cadastro | O limite usa 24 h e o job de multi-conta usa 7 dias |
| `refresh_tokens` | Até vencer (180 dias da emissão) | Antes disso a linha detecta reuso |
| `ad_sessions` | 7 dias depois de vencer | O crédito já está no ledger |
| `security_flags` de sinais | 180 dias | Revisão e reincidência |
| `security_flags` `manual_adjust` e `flag_review` | Sem limpeza automática na v1.0 | Explicam lançamentos do ledger |
| `signup_marks` de conta excluída | 12 meses da exclusão | Bônus repetido |
| Marca do aparelho na compra de conta excluída | 180 dias da exclusão | Suspensão por reembolsos (M4-T39) |
| Registro da compra (M4-T39) | 5 anos, contados do 1º dia do ano seguinte; com dívida em aberto, espera quitar | 3.8.7 |
| Abertura de compra (M4-T39) | 180 dias | Pagamento pendente ou aviso atrasado ainda acha a conta |
| `security_flags` `purchase_admin` (M4-T39) | Sem limpeza automática na v1.0 | Explica reembolso feito pelo PO |
| Sala de espera, convites e aparelhos de push (§3.11.4) | 30 dias, 24 h e 60 dias sem uso | Bloquear depois da partida, limites de convite, token abandonado |
| Partida privada: quem jogou, fichas por par e por dia, resultado contra bots (§3.12.8) | 180 dias, também depois da exclusão (só o id aleatório) | Repasse e reincidência, como as flags |
| Conta parada | Sem exclusão automática na v1.0; rever depois do lançamento | Decisão do PO (D-177) |

#### 3.8.9 Códigos de erro novos (REST)

| HTTP | Código | Significado |
|---|---|---|
| 401 | `INVALID_PROOF` | Prova falsa, vencida, de outro app ou com id inutilizável. Texto único; o motivo vai só para o log, sem dado do jogador |
| 401 | `PROOF_USED` | A mesma prova da Apple já teve efeito |
| 401 | `INVALID_TICKET` | Troca de conta vencida ou já usada |
| 409 | `LINK_CONFLICT` / `ALREADY_LINKED` | 3.8.3 |
| 409 | `ACCOUNT_DELETING` | Exclusão em andamento |
| 409 | `NOTHING_SCHEDULED` | Não há exclusão a cancelar |
| 503 | `PROVIDER_UNAVAILABLE` | A loja não respondeu; sem efeito |

#### 3.8.10 Configuração e o que o PO faz nos consoles

| Chave (ambiente) | Valor | Segredo? |
|---|---|---|
| `Auth:Google:GamesApplicationId` | Id do projeto do Play Games | Não |
| `Auth:Google:WebClientId` | Client id do tipo "Web", do servidor | Não |
| `Auth:Google:WebClientSecret` | Segredo desse client | **Sim**: só no ambiente, nunca no repositório |
| `Auth:Apple:BundleId` | `tech.mastsoft.limiar` | Não |

Faltando a chave de uma loja, a rota dela responde `501` e o resto funciona. Configuração do Google pela metade derruba a partida. No `infra/.env`: `GOOGLE_GAMES_APPLICATION_ID`, `GOOGLE_WEB_CLIENT_ID`, `GOOGLE_WEB_CLIENT_SECRET` e `APPLE_BUNDLE_ID` (este só depois da P-540).

**Google** (depende da conta do Play, P-558): criar o jogo em *Play Games Services → Configuração*; conferir que os ids de jogador de nova geração estão ligados; criar a credencial **Android** (pacote `tech.mastsoft.limiar` e SHA-1 da assinatura do Play) e a credencial **Servidor do jogo** (client OAuth "Web"); cadastrar as contas de teste; **publicar** a configuração do Play Games; no formulário de segurança dos dados, informar o endereço da página de exclusão.
**Apple** (idem): ligar *Game Center* no App ID e na versão do app no App Store Connect ([ajuda](https://developer.apple.com/help/app-store-connect/configure-game-center/overview-of-game-center/)); declarar o identificador do jogador na privacidade do app, porque o `teamPlayerID` exige.
**VPS:** pôr as quatro chaves no `.env`. O servidor passa a chamar `oauth2.googleapis.com`, `games.googleapis.com` e `static.gc.apple.com`.

**Dependências novas:** no servidor, **nenhuma** (`HttpClient` e `System.Security.Cryptography`). No app, proposta para a M4-T34 com `D-xxx` próprio: SDK oficial `play-services-games-v2` no Android e GameKit (do sistema) no iOS, por um canal nativo pequeno do próprio app.

#### 3.8.11 Testes (o Security leva ao `04`)

Em `backend/tests/Limiar.Server.Tests`: ACC em `Auth/StoreProofTests` e `Api/StoreAccountTests`, DEL em `Api/AccountDeletionTests` e `Persistence/DeletionListTests` (DEL-08, com os scripts da infra), todos com o papel `limiar_app`. As lojas são falsas; nenhuma prova real foi feita (P-540, P-558).

| ID | Verifica |
|---|---|
| ACC-01 | Google: código falso, vencido, repetido, de outro client ou token de outro jogo → `INVALID_PROOF`, nada gravado |
| ACC-02 | Apple: assinatura alterada, outro bundle id, `timestamp` fora da janela, cadeia errada, certificado vencido, id genérico → `INVALID_PROOF` |
| ACC-03 | Apple: endereço da chave em outro host, com usuário, porta, query ou redirecionamento → recusado **sem** pedido de rede |
| ACC-04 | A mesma prova da Apple duas vezes, inclusive em paralelo → um efeito só |
| ACC-05 | Loja fora do ar ou lenta → `503`, sem transação aberta; o cadastro convidado continua |
| ACC-06 | Vincular e entrar em outro aparelho: mesmo `userId`, saldo e itens; 0 linhas no ledger |
| ACC-07 | Dois pedidos simultâneos com o mesmo perfil (`store` × `store`, `store` × `link`, `link` × `link`) → uma conta vinculada e no máximo um bônus |
| ACC-08 | Conflito e troca (exemplos 2 e 3): saldos separados; ticket vencido, repetido ou de outra conta recusado; `SEATED` |
| ACC-09 | Bônus: aparelho novo com perfil usado, e aparelho usado com perfil novo → 0 |
| ACC-10 | Não sentam juntas: duas contas usadas no mesmo aparelho, e duas criadas no mesmo aparelho com uma delas recuperada em outro |
| ACC-11 | O 6º aparelho encerra a sessão mais antiga sem derrubar as outras |
| ACC-12 | Id do jogador, código, token, segredo e assinatura não aparecem no banco nem nos logs |
| ACC-13 | `link` e `switch` com JWT válido e sem refresh válido da mesma conta → `INVALID_REFRESH`, nada muda |
| ACC-14 | Prova da Apple num pedido que terminou em `503` ou recusa pode ser usada de novo |
| DEL-01 | Exemplos 5 e 7: Σ do ledger = 0, tabelas da matriz apagadas, linha de `users` vazia |
| DEL-02 | Exemplo 6: exclusão no meio da mão; `INV-02` e `INV-02-LEDGER` verdes; os outros jogadores recebem o pote certo |
| DEL-03 | Exclusão em corrida com buy-in, recompra, compra na loja, login diário, crédito de anúncio, `refresh`, `store` e `switch` → nunca sobra carteira, escrow, refresh válido ou lançamento depois do `account_deleted`, e sem deadlock |
| DEL-04 | JWT ainda válido, refresh e hub recusados depois da marcação, inclusive após reiniciar a api |
| DEL-05 | Queda da api entre os passos 1 e 3, e com escrow em quarentena → termina depois, uma vez só |
| DEL-06 | Excluir e recriar no mesmo aparelho ou perfil → 0 fichas; limite de contas por IP continua contando |
| DEL-07 | Pedido pela web: cancelar, excluir agora, vencer o prazo; sem o código e com a conta usada na espera → cai; só mês e loja → 30 dias |
| DEL-08 | Restaurar backup antigo e reaplicar a lista: a conta excluída não volta |
| DEL-09 | `limiar_app` não apaga carteira, não muda `status` direto e não tira ninguém de `deleted` |
| DEL-10 | Limpeza diária respeita os prazos de 3.8.8 e não toca em conta ativa além deles |

### 3.9 Compra de fichas (M4-T39, D-208)

> **Situação:** spec aprovada pelo PO em 2026-12-25 (D-208, D-211) e implementada no servidor (M4-T39). A economia (pacotes, reembolso, dívida, travas) é a do `02` §8; aqui está só como o servidor a cumpre. Nada foi provado numa loja real (3.9.14).

**Em uma frase:** o app abre uma compra no servidor, a loja cobra, o servidor pergunta à loja se foi pago e só então credita, uma vez.

**Vocabulário:** *abertura* = o pedido de compra feito antes da cobrança (`purchase_intents`); *compra* = um pagamento que a loja confirmou ou deixou pendente (`purchases`); *número da transação* = `orderId` no Google, `transactionId` na Apple; *consulta* = o servidor perguntar o estado da transação à API da loja.

**Regras gerais**
1. **Só a consulta move ficha.** O que o app ou o aviso da loja diz serve para saber *qual* transação consultar. Duas exceções, as do `02` §8.6: o comando do PO (3.9.8) e a compra em curso ou reembolsada por fora, em que a consulta não manda.
2. **Número da transação**, SKU, quantidade, conta e valor vêm da consulta e das nossas tabelas, nunca do app.
3. Toda chamada à loja acontece **antes** de abrir transação no banco: 5 s por chamada, no máximo 16 ao mesmo tempo, redirecionamento não seguido, resposta de até 256 KB. Sem resposta, nada muda.
   **Tudo o que entra no caminho de uma URL da loja** (`purchaseToken`, `transactionId`, `orderId`, `productId`, `--recibo`) passa antes por `[A-Za-z0-9._-]`, a string inteira, e não pode ser `.` nem `..`; é escapado mesmo assim, e o servidor confere que o caminho final é o que montou. Sem isso, o jogador escolheria a que endereço a nossa credencial pergunta. (IAP-47)
4. `purchaseToken`, JWS, chave e número da transação **não vão para o log**. O log leva o id interno da compra.
5. Nada muda no SignalR: `protocolVersion` continua **1**. No REST só há rotas, campos e códigos novos.
6. **Sem dependência nova:** `HttpClient`, `System.Security.Cryptography` e o JwtBearer que já existe.

#### 3.9.1 Do toque ao crédito

| Passo | Quem | O que acontece |
|---|---|---|
| 1 | App | Lê o sinal de idade e pede a abertura do SKU |
| 2 | Servidor | Confere as travas (3.9.3) e devolve `intentId`, um uuid aleatório preso à conta |
| 3 | App | Abre a cobrança com o `intentId`: [`obfuscatedAccountId`](https://developer.android.com/google/play/billing/integrate) no Google, [`appAccountToken`](https://developer.apple.com/documentation/appstoreserverapi/appaccounttoken) na Apple. Nunca o `userId` |
| 4 | App | Manda ao servidor o `purchaseToken` (Google) ou o `transactionId` (Apple) |
| 5 | Servidor | Consulta a loja, confere (3.9.4 e 3.9.5) e credita numa transação (3.9.6) |
| 6 | Servidor ou app | Google: o **servidor** consome a compra. Apple: o **app** a finaliza, quando a resposta diz `finish: true` |

Se o app fechar entre 3 e 4, o crédito sai pelo aviso da loja (3.9.7), que traz o mesmo `intentId`. O app também reenvia, ao abrir, tudo o que a loja ainda lista como não entregue ([`queryPurchasesAsync`](https://developer.android.com/google/play/billing/integrate), [`Transaction.unfinished`](https://developer.apple.com/documentation/storekit/transaction/unfinished)).

#### 3.9.2 Rotas

As do app exigem JWT e só existem com `ConnectionStrings:Limiar`; JSON estrito, corpo de até 4 KB, `Cache-Control: no-store`.

**`GET /api/purchases/offers`** (limite `user-api`)
```json
{ "available": true, "reason": null, "nextAvailableAt": null, "chipDebt": 0,
  "packs": [ { "sku": "chips_5k", "chips": 5000 } ], "pending": [ { "sku": "chips_15k", "chips": 15000 } ] }
```
`available` é uma prévia das travas de 3.9.3, sem a idade; `reason` traz o código da recusa. **Não há preço na resposta:** o app mostra o que a loja devolve (`02` §8.1).

**`POST /api/purchases/intents`** (limite `user-api`)
```json
// pedido
{ "store": "google", "sku": "chips_5k", "ageCleared": true }
// 200
{ "intentId": "7f0c…", "sku": "chips_5k", "chips": 5000, "expiresAt": 1798115400000 }
```
Uma abertura da mesma conta, loja, SKU e aparelho, com menos de 15 min e sem pagamento, é devolvida em vez de criar outra: cancelar e tentar de novo não gasta a trava do comprador novo. `expiresAt` (30 min) só diz até quando ela conta na trava: **pagamento que chega depois credita do mesmo jeito**, mas pode acusar quem fugiu das travas (3.9.6).

**`POST /api/purchases/confirm`** (10 por minuto por conta)
```json
{ "store": "google", "purchaseToken": "…" }        // 1 a 1.500 caracteres [A-Za-z0-9._-]
{ "store": "apple",  "transactionId": "2000000…" } // 1 a 64 dígitos, sem zero à esquerda
// 200
{ "status": "credited", "chips": 5000, "debtPaid": 0, "balance": 8150, "finish": true }
```

| `status` | Quando | Fichas | `finish` |
|---|---|---|---|
| `credited` | Creditada agora, para a conta do JWT. `debtPaid` = quanto abateu de dívida | `N` | `true` |
| `already_credited` | Repetição; `balance` é o saldo atual | 0 agora | `true` |
| `pending` | A loja ainda não recebeu | 0 | `false` |
| `refunded` | Reembolsada, antes ou depois do crédito, ou em `refunding` | 0 | `true` |
| `other_account` | A transação é de outra conta. Se ainda não estava creditada, é creditada **a ela**. Vem só `status` e `finish` | 0 para quem pediu | Google: `true` se a outra recebeu. Apple: a regra abaixo |
| `rejected` | Verdadeira, mas não creditável (3.9.6) | 0 | Google: `false`. Apple: a regra abaixo |

**`finish` na Apple** (D-216, P-620). A App Store não vende de novo um pacote enquanto a transação anterior dele não é finalizada. Por isso, `finish: true` sempre que o servidor já gravou um **estado final**: creditada, reembolsada, anulada ou recusada, também em `other_account`. As recusas com dinheiro cobrado que podem ser **erro nosso** ficam com `false`; a tabela por caso está em 3.9.6. A linha com o número da transação e o alerta devido são confirmados no banco **antes** da resposta. Única exceção à regra de só finalizar o que foi gravado: a compra de SKU desconhecido que a Apple já dá por devolvida, em que não há dinheiro nem ficha em jogo (3.9.6). Nada depois disso precisa do aparelho: reembolso e reembolso desfeito chegam pelo aviso e pela varredura (3.9.7), que perguntam à Apple pelo número. No Google nada muda: não consumir é o que devolve o dinheiro. O app nunca finaliza sem `finish: true`; na recusada, só depois do `ENTENDI`. Um app antigo que não finalize em `rejected` continua como hoje, e `protocolVersion` não muda. (IAP-12, IAP-49)

Recibo que a loja não reconhece → `400 INVALID_RECEIPT`, que **nunca** autoriza o app a finalizar ou consumir: a Apple avisa que a transação pode sumir por um tempo. Loja sem resposta → `503 PROVIDER_UNAVAILABLE`: **nada é gravado**, porque a prova ainda pode ser falsa. A compra não se perde: ela continua não entregue no aparelho, o app repete, e o aviso da loja e a varredura chegam por fora.

**`GET /api/wallet`** ganha `"chipDebt": 0` (cliente antigo ignora). O app usa isso para dizer quanto falta.

**`POST /api/stores/google/notifications`** e **`POST /api/stores/apple/notifications`** (anônimas, chamadas pelas lojas): 3.9.7.

#### 3.9.3 Travas para abrir a compra

Nesta ordem; a primeira que falhar responde.

| # | Trava | Resposta |
|---|---|---|
| 1 | Formato; SKU fora da tabela | `400 INVALID_REQUEST`; `404 UNKNOWN_ITEM` |
| 2 | Venda desligada, ou loja sem configuração no servidor | `409 PURCHASES_DISABLED` |
| 3 | `ageCleared` diferente de `true` (IAP-06) | `403 AGE_NOT_CONFIRMED` |
| 4 | Conta fora de `active` | `401 UNAUTHORIZED` |
| 5 | `table_escrow` ou assento em memória; escrow órfão é devolvido antes, como no anúncio (P-417) | `409 SEATED` |
| 6 | Dívida de fichas | `409 CHIP_DEBT`, com `chipDebt` |
| 7 | Suspensão por reembolsos | `403 PURCHASES_SUSPENDED` |
| 8 | Trava do comprador novo | `429 PURCHASE_LIMIT`, com `nextAvailableAt` (`null` se só a loja pode liberar) e `Retry-After` |

- **Idade:** o app manda só `true` ou `false`. O servidor não grava nada além da existência da abertura, que é o "liberada ou não" do `02` §8.3. A faixa e a resposta da loja nunca chegam a ele.
- **Aparelho:** é a marca `sha256('limiar:mark:device:' ‖ device_hash)` (formato de `signup_marks`), a do aparelho **da sessão**, gravada na abertura e copiada para a compra. As travas 7 e 8 olham a conta **e** os aparelhos {cadastro, sessão} do JWT.
- **Trava 7:** conta reembolso com `refund_strike`. Suspende se houve 3 deles dentro de 180 dias e nenhum foi liberado numa revisão. Só a revisão do PO libera, não a passagem do tempo (`02` §8.7: "até revisão manual").
- **Trava 8:** se a 1ª compra creditada da conta tem mais de 168 h, não há trava. Senão, soma: creditadas nas últimas 24 h (inclusive as reembolsadas), pendentes de qualquer data e aberturas sem pagamento de menos de 30 min. Três ou mais → recusa. `nextAvailableAt` é a hora em que a soma cai para 2.
- **Simultâneas:** a abertura trava as marcas de aparelho (`pg_advisory_xact_lock`, em ordem) e a carteira. Duas ao mesmo tempo, na mesma conta ou em duas contas do aparelho, não passam juntas. A soma sai de **uma consulta só**, porque o crédito de outra conta do mesmo aparelho não espera pela nossa carteira. (IAP-31)
- Compra de teste (3.9.6) não conta nas travas 7 e 8.

#### 3.9.4 Consulta ao Google

O servidor entra com a conta de serviço: assina um JWT RS256 e troca por um token de até 1 h ([OAuth para conta de serviço](https://developers.google.com/identity/protocols/oauth2/service-account)), escopo `androidpublisher`, guardado só em memória.

| Passo | Chamada | O que se confere |
|---|---|---|
| 1 | [`purchases.productsv2.getproductpurchasev2`](https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.productsv2/getproductpurchasev2), com o **nosso** pacote na URL | Token de outro app ou inventado (`400` de token inválido, `404` ou `410`) → `INVALID_RECEIPT` |
| 2 | Campos de [`ProductPurchaseV2`](https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.productsv2) | Um item só, `quantity` = 1, `productId` da tabela, `orderId` presente e no formato, `testPurchaseContext` (teste), `obfuscatedExternalAccountId` = uma abertura |
| 3 | [`orders.get`](https://developers.google.com/android-publisher/api-ref/rest/v3/orders) | Estado do dinheiro e valor pago |

**Recusa da nossa credencial não é recibo inválido.** Nas duas lojas, `401`, `403`, `429`, `5xx` e resposta fora do esperado → `503 PROVIDER_UNAVAILABLE`, com log de erro, e nada muda. (IAP-40)

| `purchaseState` | Pedido (`orders.get`) | Leitura |
|---|---|---|
| `PENDING` | — | Pendente. O `orderId` pode não existir ainda |
| `CANCELLED` | — | Cancelada; se já creditada, reembolsada |
| `PURCHASED` | `PROCESSED` | Paga |
| `PURCHASED` | `PENDING`, `PENDING_REFUND` | Nada muda; consulta de novo |
| `PURCHASED` | `CANCELED`, `REFUNDED` | Reembolsada. Pega também a devolução feita sem "revogar", que a lista de anuladas não mostra, na reconsulta diária (3.9.7) |
| `PURCHASED` | `PARTIALLY_REFUNDED` | Parcial (3.9.6) |

- Estar em [`voidedpurchases.list`](https://developers.google.com/android-publisher/voided-purchases) também vale como reembolsada, mesmo se `orders.get` disser outra coisa: é ali que aparece a contestação no cartão.
- **No Google o reembolso é final.** Não há aviso de "desfeito", então uma consulta posterior que diga "paga" não devolve fichas; gera só o alerta 4811.
- **Sem `orderId`** (código promocional, recompensa do Play Games) não houve pagamento: recusada. Não criamos nenhum dos dois.
- **Consumo:** depois do COMMIT, o servidor chama [`purchases.products.consume`](https://developers.google.com/android-publisher/api-ref/rest/v3/purchases.products/consume), que também confirma a compra. Falhou: a varredura repete a cada 10 min. O Google [devolve o dinheiro em 3 dias](https://developer.android.com/google/play/billing/integrate) de uma compra não confirmada; com 24 h sem conseguir, alerta 4808. Pendente e recusada nunca são consumidas; enquanto o Google não devolve a recusada, ele não deixa comprar o mesmo pacote de novo, e o app avisa (M4-T40).

#### 3.9.5 Consulta à Apple

[App Store Server API](https://developer.apple.com/documentation/appstoreserverapi) com um [JWT ES256](https://developer.apple.com/documentation/appstoreserverapi/generating-json-web-tokens-for-api-requests) por pedido (vida de 5 min). O app manda só o `transactionId`; o servidor pega a transação com a própria Apple, em [`Get Transaction Info`](https://developer.apple.com/documentation/appstoreserverapi/get-transaction-info).

| Passo | O servidor confere | Se falhar |
|---|---|---|
| 1. Existe | A Apple achou a transação do nosso app em produção. `transactionId` da JWS **igual** ao pedido. `4040010` ([não achada](https://developer.apple.com/documentation/appstoreserverapi/transactionidnotfounderror)): só com o sandbox ligado (3.9.6) pergunta também ao endereço de sandbox. `4000006`: número inválido | `INVALID_RECEIPT` |
| 2. Assinatura | A cadeia da Apple, abaixo | `503`, e log de **erro** (veio da própria Apple) |
| 3. App certo | `bundleId` = `Purchases:Apple:BundleId`; `environment` = o do endereço consultado | `INVALID_RECEIPT` |
| 4. Produto | `type` = `Consumable`, `inAppOwnershipType` = `PURCHASED`, `productId` da tabela, `quantity` = 1, `price` > 0 e sem `offerType` | Recusada (3.9.6) |
| 5. Conta | `appAccountToken` = uma abertura | Recusada |
| 6. Dinheiro | `revocationDate` ausente = paga; presente = reembolsada; [`revocationType`](https://developer.apple.com/documentation/appstoreserverapi/revocationtype) = `REFUND_PRORATED` com [`revocationPercentage`](https://developer.apple.com/documentation/appstoreserverapi/revocationpercentage) abaixo de 100000 = parcial | 3.9.6 |

**Cadeia da Apple** (consulta e avisos). As conferências são as da [biblioteca oficial da Apple](https://github.com/apple/app-store-server-library-python/blob/main/appstoreserverlibrary/signed_data_verifier.py):
1. `alg` = `ES256` e [**exatamente três** certificados](https://developer.apple.com/documentation/appstoreserverapi/jwsdecodedheader) em `x5c`.
2. Folha com a extensão `1.2.840.113635.100.6.11.1`; intermediário com a `1.2.840.113635.100.6.2.1` e `CA = true`.
3. Cadeia até a **Apple Root CA - G3**, que vai no código. Confiança só nela, sem baixar certificado extra.
4. Folha e intermediário válidos **na data `signedDate`**, porque o histórico traz avisos antigos; `signedDate` mais de 5 min no futuro é recusado.
5. A assinatura da JWS conferida com a chave **da folha**.

Não consultamos revogação de certificado: a consulta vem por TLS da própria Apple, e o aviso é só gatilho.

- **Ordem no tempo:** cada compra guarda o `signedDate` da última consulta aplicada (no Google, a hora em que a consulta começou). Resposta mais velha que essa é ignorada.
- **Pendente** ("pedir para comprar"): a Apple não dá número até o pagamento. O servidor fica sabendo pelo aviso `ONE_TIME_CHARGE` ou pelo app.
- Campo desconhecido é aceito, como a Apple pede. O `price` da Apple vem em milésimos e é gravado em milionésimos. A Apple também avisa que ele não serve para a contabilidade: a receita oficial é a do App Store Connect.

#### 3.9.6 Estados da compra e crédito

| Estado | Significa | Fichas do pacote |
|---|---|---|
| `pending` | A loja ainda não recebeu | Não creditadas |
| `canceled` | Pendente que caiu; se a loja disser "paga" depois, credita | Não creditadas |
| `credited` | Entregue | Com o jogador |
| `voided` | Reembolsada antes do crédito | Nunca creditadas |
| `refunding` | O PO iniciou a devolução | Retiradas ou em dívida |
| `refunded` | Devolvida, com `refund_via` = `store` ou `external` | Retiradas ou em dívida |
| `rejected` | A loja confirma, mas não creditamos; `reject_reason` diz por quê | Não creditadas |

| De | Para | Quando | Efeito |
|---|---|---|---|
| (nova), `pending`, `canceled` | `credited` | Paga | Crédito `iap:{id}`, abate de dívida |
| `rejected` em dúvida, só Apple | `credited` | Comando `compra creditar` (3.9.9) | 1º crédito na conta que o PO indicou, `iap:{id}`, abate de dívida |
| (nova), `pending` | `voided` | Reembolsada | Nenhum (IAP-18) |
| `voided` | `credited` | Apple diz "paga" | 1º crédito, `iap:{id}` (IAP-24) |
| `credited` | `refunded` / `store` | Reembolsada | Retirada (3.9.8) |
| `refunded` / `store` | `credited` | Apple diz "paga" | Volta (3.9.8) |
| `credited` | `refunding` | Comando do PO | Retirada |
| `refunding` | `refunded` / `store` | A loja confirma | Nenhuma ficha |
| `refunding` | `refunded` / `external` | O PO conclui por fora | Nenhuma ficha |
| `refunding`, `refunded` / `external` | `credited` | Só o comando de desfazer | Volta |
| `refunded` / `store`, **sem conta** | `credited` | Apple diz "paga" | Só o estado, nenhuma ficha |
| `voided` que não pode creditar (sem conta, ou outra recusa abaixo), fora teste | `rejected` | Apple diz "paga" | Nenhuma ficha; guarda o motivo da recusa e apaga `store_refunded_at`; alerta 4802, uma vez por compra. Com `no_account`, vira compra em dúvida (3.9.9, D-255) |
| `credited`, creditada por `compra creditar` | `credited` em outra conta | Comando `compra creditar --trocar-de` (3.9.9) | Retirada da conta errada e crédito na certa (D-255) |
| `refunded` / `external` | igual | A loja também reembolsa | Alerta 4806, uma vez |

Toda outra combinação não muda nada. (IAP-17, IAP-32)

**O crédito, numa transação** (ordem das travas em §5.2): trava a transação da loja; lê a abertura e acha a conta; trava `users` e recusa se não for `active` ou `banned`; trava a carteira; relê a compra; grava-a como `credited`; `+N` com o motivo `chip_purchase`; abate a dívida. O número gravado e travado é o **da resposta da loja**, nunca o do pedido. O `UNIQUE` por loja e número é a última barreira: violado, o servidor desfaz, relê a linha e decide de novo, sem erro `500`: vira repetição ou, no índice da D-211, `intent_used`. Cinco confirmações simultâneas, ou app e aviso juntos, dão 1 crédito. (IAP-09)

- **Conta `banned` recebe** (`02` §8.2). **Conta `deleting` não:** ela já pediu para sair, a carteira será apagada em seguida, e recusar é o que faz o dinheiro voltar no Google. (P-620, aprovado pelo PO.)
- **Sentado:** credita na carteira; escrow e stack não mudam. (IAP-14)
- **Dois pagamentos com a mesma abertura** são duas transações. Na **Apple**, as duas creditam a conta da abertura, porque lá o dinheiro não volta sozinho. No **Google**, só a primeira (D-211, abaixo).
- **Google: uma abertura credita uma compra só** (D-211, decisão do PO). Com a carteira travada, se **outra** compra da mesma abertura já foi creditada alguma vez (`credited_at` preenchido, mesmo que depois reembolsada), a nova é `rejected` com `intent_used`: 0 fichas, não é consumida, o Google devolve o dinheiro em até 3 dias, e sai o alerta 4802. Um índice único parcial (§5.2) é a última barreira. **Não recusam a compra boa:** (IAP-48)
  - o mesmo pagamento repetido: a linha é achada antes, pelo token ou pelo número, e responde `already_credited`;
  - uma 1ª transação que nunca creditou: pendente, cancelada, recusada, ou reembolsada antes do crédito. Se a pendente for paga depois de a 2ª creditar, a recusada é ela.
- **Quem foge das travas é acusado** (SEC-R244-01). Um app adulterado pode abrir uma vez e pagar várias (Apple), ou pagar muito depois. O pago é entregue, mas não em silêncio: na mesma transação, com a carteira travada, o servidor reavalia as travas 6, 7 e 8 sem contar a própria compra. Se alguma recusaria, **e** além disso (a) a abertura já tem outra compra (só na Apple; no Google a 2ª nem credita) ou (b) o pagamento é posterior ao `expiresAt`, grava a flag `purchase_guard_bypass` e o alerta 4812. A hora do pagamento é a da loja; para compra que já esteve em `pending`, vale a hora em que a pendência foi vista. Na Apple a pendência não é visível, então um "pedir para comprar" aprovado tarde pode acusar à toa: a flag só pede revisão. Compra de teste não entra. (IAP-46)
- **SKU:** vale o da loja, mesmo que seja outro que o da abertura. A quantidade fica gravada na compra.

**Recusadas** (`rejected`, 0 fichas, nunca consumidas no Google; na Apple, `finish` pela tabela mais abaixo):

| `reject_reason` | Caso | Teste |
|---|---|---|
| `no_account` | Sem abertura reconhecível, ou conta excluída ou saindo | IAP-12 |
| `quantity` | Quantidade diferente de 1 | IAP-27 |
| `intent_used` | Google: a abertura já creditou outra compra (D-211) | IAP-48 |
| `not_paid` | Sem `orderId`, preço 0 ou oferta. Resposta da loja que vem **sem** o valor, ou com um absurdo, não é recusa: é resposta inesperada (`503`), sem crédito | IAP-10 |
| `test` | Compra de teste com o sandbox desligado | IAP-10 |
| `test_cap` | Passaria do teto diário de teste | IAP-26 |

**SKU fora da tabela numa compra nova** não é recusa, é erro nosso de configuração: nada é gravado, a resposta é `503` e sai o alerta 4802, no máximo um por hora. A loja e o app repetem, e a compra credita quando a tabela for corrigida; no Google, em até 3 dias. Compra **já gravada** não olha mais a tabela: reembolso, pendência e reconsulta usam as fichas da linha, mesmo que o SKU tenha saído do `economy.json` (SEC-R244-13). Compra **nunca gravada** que a loja já dá por devolvida ou cancelada não tem o que corrigir: é ignorada, sem alerta. (IAP-01)

Fora `test` e `test_cap`, a recusa gera o alerta 4802: alguém pagou e não recebeu. No Google o dinheiro volta sozinho em 3 dias. O Google [recomenda](https://developer.android.com/google/play/billing/integrate) reembolsar na hora pela API; não fazemos, para o servidor nunca devolver dinheiro sozinho. (P-620, aprovado pelo PO.) Na Apple, o jogador pede o reembolso, com a transação finalizada ou não.

**Quando a Apple pode finalizar** (D-216). Finalizar não tira ficha de ninguém: `rejected` já é final no servidor. O que muda é o aparelho parar de reenviar a transação e a loja voltar a vender o pacote. Onde a recusa pode ser erro nosso e houve cobrança, a transação fica no aparelho até a Apple devolver o dinheiro: a compra segue `rejected`, sem mover ficha, guarda a devolução em `store_refunded_at` e passa a `finish: true`. Se a Apple desfizer a devolução, volta a `false`. O PO fica sabendo da recusa pelo alerta 4802 (SEC-R255-01) e a resolve com `compra creditar` ou `compra liberar` ("Compra em dúvida", em 3.9.9).

| Caso na Apple | Gravado? | Definitivo? | `finish` |
|---|---|---|---|
| Creditada agora ou antes, inclusive de conta depois excluída | Sim | Sim | `true` |
| Reembolsada, em `refunding` ou anulada (`voided`) | Sim | Sim; se a Apple desfizer, o aviso devolve ou credita sem o aparelho | `true` |
| Anulada (`voided`) sem conta que a Apple voltou a dar por paga (D-255) | Sim | **Dúvida**, como `no_account` abaixo: o dinheiro está conosco e ninguém recebeu. Se o app já a finalizou, nada muda no aparelho | `false` |
| Recusa em dúvida que o PO creditou (`compra creditar`) | Sim | Sim: é uma creditada como as outras; para outra conta, `other_account` | `true` |
| Recusa em dúvida que o PO liberou (`compra liberar`) | Sim | Sim: segue `rejected`, sem ficha; `released_at` encerra a dúvida, mesmo que a Apple devolva e depois desfaça | `true` |
| Qualquer recusa cujo dinheiro a Apple já devolveu | Sim | Sim, enquanto a Apple não desfizer | `true` |
| `no_account`, conta conhecida que está saindo ou já saiu | Sim | Sim: `deleting` não volta atrás | `true` |
| `no_account`, abertura desconhecida ou ausente, paga **antes** de a conta que pede existir | Sim | Sim: sobrou de uma conta anterior do aparelho | `true` |
| `no_account`, abertura desconhecida ou ausente, e a conta que pede **já existia** no pagamento | Sim | **Dúvida:** o app não mandou a abertura, um backup restaurado a perdeu, ou o app falou com o servidor errado | `false` |
| `quantity` | Sim | Sim: regra do `02` §8.5; o nosso app só pede 1 | `true` |
| `not_paid` com preço 0 | Sim | Sim: ninguém pagou | `true` |
| `not_paid` com preço maior que 0 (oferta paga, tipo de produto errado) | Sim | **Dúvida:** produto mal cadastrado por nós | `false` |
| Paga, mas a resposta veio sem o preço ou com um absurdo | Não | Não: resposta inesperada; tenta de novo, como no Google. Fora teste, sai o alerta 4802, no máximo um por hora, sem número de transação: não há linha no banco, e na Apple o dinheiro não volta sozinho (SEC-R255-04) | `503` |
| `test`, `test_cap` | Sim | Sim: não há dinheiro, e o revisor da Apple pode tentar de novo | `true` |
| SKU fora da tabela | Não | Não: erro nosso; credita quando a tabela for corrigida | `503` |
| SKU fora da tabela, já devolvida pela Apple | Não | Sim: o dinheiro já voltou e não há ficha. É a exceção à regra de só finalizar o que foi gravado; sem ela, o app repetiria o recado para sempre (SEC-R255-02) | `true` |
| Sandbox e produção trocados, outro app, número desconhecido | Não | Não: a Apple pode achar depois | `400` |
| Credencial nossa recusada, loja fora do ar, assinatura que não fecha, relógio errado (`signedDate` no futuro) | Não | Não | `503` |
| Abertura vencida (30 min), dívida, suspensão, trava do comprador novo, venda desligada, conta `banned` | Sim | Não recusam: credita | `true` |

- **Limite conhecido:** "pedir para comprar" aprovado depois de excluir a conta **e** de criar outra cai na dúvida e fica `false`. O contrário também existe: se o backup perdeu a própria conta, a nova é mais recente que o pagamento e recebe `true`. Nos dois, a linha e o alerta 4802 ficam para o PO, que pode creditar a conta nova.
- A abertura é apagada 180 dias depois de criada (§3.8.8); pagamento mais velho que isso cai na mesma regra.

**Teste e sandbox.** `sandbox_until` (3.9.9) libera as compras de teste das duas lojas até a data dada, no máximo 14 dias à frente: se o PO esquecer ligada, ela se desliga sozinha. O teto de 200.000 fichas por dia UTC soma todas as contas sob uma trava do dia, e o reembolso de teste não devolve espaço. A compra fica com `is_test = true` e sai das métricas de receita, mas entra na conservação. Vale igual em staging.

**Reembolso parcial feito pela loja.** O `02` não tem regra para ele. Na v1.0, nenhuma ficha muda, a compra guarda a porcentagem e sai o alerta 4810. (P-620, aprovado pelo PO.)

#### 3.9.7 Avisos das lojas e varredura

O aviso é só um gatilho: autêntico, ele manda consultar; falso, não chega ao banco. (IAP-25)

| | Google (RTDN) | Apple (Server Notifications V2) |
|---|---|---|
| Formato | [Mensagem do Pub/Sub por push](https://developer.android.com/google/play/billing/rtdn-reference) | [`signedPayload`](https://developer.apple.com/documentation/appstoreservernotifications/responsebodyv2decodedpayload), um JWS |
| Autenticidade | [JWT do Google](https://cloud.google.com/pubsub/docs/authenticate-push-subscriptions) no `Authorization`: RS256 com as chaves de `https://www.googleapis.com/oauth2/v3/certs`, `iss` = `https://accounts.google.com`, `aud` e `email` iguais aos da configuração, `email_verified`, dentro da validade | A mesma cadeia de 3.9.5, e a **forma de aviso**: `data.bundleId`, `data.environment` e, em produção, `data.appAppleId`. A JWS de transação que todo aparelho tem fecha na mesma cadeia, com `bundleId` na raiz; ela não é aviso |
| App certo | `packageName` | `data.bundleId` |
| Avisos usados | `ONE_TIME_PRODUCT_PURCHASED`, `ONE_TIME_PRODUCT_CANCELED`, `voidedPurchaseNotification` | [`ONE_TIME_CHARGE`, `REFUND`, `REFUND_REVERSED`](https://developer.apple.com/documentation/appstoreservernotifications/notificationtype) |
| Só registrados | os demais | `CONSUMPTION_REQUEST` (não respondemos, `02` §8.9), `REFUND_DECLINED`, `TEST` e os demais |
| Se falharmos | O Pub/Sub repete até a mensagem vencer (7 dias, no padrão) | [5 repetições](https://developer.apple.com/documentation/appstoreservernotifications/responding-to-app-store-server-notifications), em 1, 12, 24, 48 e 72 h |

Resposta: `204` quando tratado ou ignorado de propósito; `401` se não for autêntico; `503` se a loja ou o banco não responder, para ela repetir. Corpo de até 64 KB, lido em até 5 s **antes** de ocupar uma das 8 vagas de cada loja (acima do prazo ou das vagas, `503`): quem manda devagar gasta só a própria conexão. Aviso não autêntico gera o log 4803, no máximo um por minuto, com o contador. `kid` desconhecido no push recarrega as chaves do Google no máximo 1× por minuto.

**Aviso de reembolso que a consulta não confirma** (as APIs podem demorar a concordar): nada muda, resposta `503`, e a varredura resolve.

**Varredura.** Um serviço da api, sem cursor gravado: relê a janela inteira e pula o que já está aplicado. Reiniciar ou ficar horas fora não perde nada dentro da janela.

| Ritmo | O que | Janela |
|---|---|---|
| Cada hora e no boot | Google: `voidedpurchases.list` | 30 dias (o máximo da API) |
| Cada hora e no boot | Apple: [`Get Notification History`](https://developer.apple.com/documentation/appstoreserverapi/get-notification-history), `REFUND` e `REFUND_REVERSED` | 30 dias (a Apple guarda 180) |
| Cada hora e no boot | Apple: idem, `ONE_TIME_CHARGE` | 30 dias até a 1ª varredura completa; depois, 3 dias mais o tempo desde a última completa |
| Cada 10 min | Pendentes do Google; pagas sem consumo | — |
| Cada dia | Reconsulta das creditadas, nas duas lojas | 30 dias desde o crédito |
| Cada hora | Em `refunding`: consulta, e avisa uma vez acima de 48 h (4805) | — |

Cada achado passa pela mesma consulta e pelas mesmas transições do aviso. **Uma falha fica nela:** cada compra, lista, alerta e passo falha sozinho (log 4814), os outros seguem, e a varredura daquela loja conta como incompleta. Creditada cuja reconsulta falhou é repetida a cada hora. Mais de 24 h sem uma varredura completa → alerta 4809, que não depende de a rodada chegar ao fim nem do banco. **Pendente que o Google deixou de conhecer** vira `canceled` 7 dias depois de vista e deixa de contar na trava 8; paga mais tarde, ainda credita. **Loja que perdeu a configuração** não para em silêncio: se há compra dela no banco e faltam as chaves, o 4809 sai no boot e a cada 24 h.

#### 3.9.8 Reembolso, dívida e abate

**Retirada** (`credited` → `refunding` ou `refunded`), numa transação: `d = min(N, saldo)`; a compra passa a `refund_debited = d` e `debt = N − d`; `n = refund_count + 1`; se `d > 0`, lançamento `purchase_refund` de `−d` com a chave `iapref:{id}:{n}`. O estado muda **na mesma transação**, então o aviso repetido com saldo 0 não dobra a dívida (SEC-R220-01, IAP-17).

**Abate.** Todo crédito de usuário chama, na própria transação a função `limiar_settle_chip_debt(user, chave do crédito)`. Ela trava a carteira (quem chama já a tem), percorre as compras com dívida, da mais antiga para a mais nova, e para cada uma tira `min(debt, saldo)`: `purchase_refund`, chave `debt:{chave do crédito}:{id}`. Devolve o saldo final, que é o que vai para o cache (§5 regra 8), para a resposta e para `wallet_operations.balance_after`.
- **Quem chama:** login diário, anúncio, cash-out, estornos de buy-in e de recompra, `crash_refund`, crédito de compra, volta de reembolso e `ajuste-manual.sql` com valor positivo. Fica **no banco** para o C# e o roteiro SQL usarem o mesmo código. O bônus de cadastro não chama: a conta acabou de nascer.
- **Tamanho da chave:** a maior chave de crédito tem 86 caracteres, então cabe id de até 8 dígitos em 100. Se passar, a chave vira `debt:h:{sha256 da chave do crédito, em hex}:{id}`. Um cash-out nunca cai por isso.
- **`ref_id`** de todo lançamento de compra é `iap:{id}`, nunca a mesa: a `INV-02-LEDGER` não o vê.

**Volta** (`refunded`/`store` na Apple, ou comando de desfazer): zera `debt`, devolve só `refund_debited` com `purchase_refund_reversed` e a chave `iaprev:{id}:{refund_count}`, abate outras dívidas, e tira o `refund_strike`. (IAP-19)

**Exemplo com as linhas do ledger** (IAP-15; compra de id 7, 5.000 fichas, 1.000 na carteira e 3.000 na mesa):

| Evento | Lançamentos (`chave`: valor) | Carteira | `refund_debited` | `debt` |
|---|---|---|---|---|
| Reembolso | `iapref:7:1`: −1.000 | 0 | 1.000 | 4.000 |
| Sai com 3.500 | `cashout:…`: +3.500 · `debt:cashout:…:7`: −3.500 | 0 | 4.500 | 500 |
| Vídeo | `ad:…`: +300 · `debt:ad:…:7`: −300 | 0 | 4.800 | 200 |
| Login | `login:…`: +250 · `debt:login:…:7`: −200 | 50 | 5.000 | 0 |

**Na mesma transação da retirada**, porque a repetição do aviso não refaz nada:
- `refund_strike = true` se faltou ficha (`debt > 0`) ou se a conta já não existe; o pacote devolvido inteiro na hora não conta. No 3º em 180 dias: flag `refund_abuse`. O strike vale também quando só o estado muda, na conta excluída. (IAP-22)
- Se a dívida total da conta **cruzou** 35.000 nesta retirada: marca o alerta 4804. (IAP-28)
- Marca "cálculo de repasse devido".

**A varredura cumpre essa marca**, em até 10 min, e nunca o pedido de um jogador: recalcula o `purchase_transfer_suspect` da conta sobre as mãos que restam desde a compra (`02` §8.7, `04` A5). Achando um B: flag e alerta 4807. O job de hora em hora faz o cálculo dos últimos 7 dias. (IAP-23)

**Fichas não gastas** (depois de 7 dias, IAP-29). Percorre o `chip_ledger` da conta, em ordem de `id` (`created_at` é o começo da transação, não a vez dela), a partir do crédito da compra. O valor contado em cada linha é `balance_after` + o que está em mesa: soma dos débitos menos os estornos desde o último cash-out, e zero depois do cash-out ou do `crash_refund`. Não gastas se o menor valor contado ≥ `N`, o saldo de agora ≥ `N` e não há `table_escrow`. O que já estava em mesa na hora do crédito também conta. Sair da mesa sem fichas não lança no ledger: a saída vem de `wallet_operations`, na sessão daquela mesa, no lançamento que tem o saldo que ela gravou.

**Prazo de 7 dias** (IAP-30): aceito até 23:59:59 do 7º dia depois do dia da entrega, em `America/Sao_Paulo`, pela data do pedido que o PO informa.

#### 3.9.9 Comandos do PO

Na VPS, com `docker compose exec api`, no mesmo programa da api em modo de comando: não abre porta, não toma a trava de instância, não roda recovery, e conecta como `limiar_app`. **Nenhum deles é rota HTTP.** Sem `--confirmar` é ensaio: faz tudo, mostra o depois e desfaz. Exige `--operador` e `--motivo` (10 a 500 caracteres, sem dado pessoal), gravados em `security_flags` com `kind = purchase_admin`, na mesma transação.

| Comando | Faz | Recusa |
|---|---|---|
| `compra achar --loja --recibo` | Mostra id interno, estado, datas, fichas e conta; em compra de conta excluída, "conta excluída", nunca o id. Na Apple, o recibo do jogador traz o **número do pedido**, não o da transação: o comando o troca por [`Look Up Order ID`](https://developer.apple.com/documentation/appstoreserverapi/look-up-order-id) | Nenhuma ou várias |
| `compra reembolso iniciar --id --pedido-em` | Aplica o `02` §8.6.1: retira as fichas e passa a `refunding`. Mostra a dívida que vai ficar, os reembolsos em 180 dias (conta e aparelho) e se há um B suspeito | Estado diferente de `credited`; sem conta; depois de 7 dias, com ficha gasta (mostra o menor valor contado) ou sentado. Pedidos juntos: um por vez, da compra mais antiga para a mais nova |
| `compra reembolso concluir --id --por loja\|fora` | `loja`: consulta; só conclui se ela já confirma, senão segue `refunding` e a varredura conclui. `fora`: estado final | Estado diferente de `refunding` |
| `compra reembolso desfazer --id` | Consulta a loja e volta | A loja já devolveu o dinheiro, ou **não respondeu** |
| `compra creditar --id --conta` | Compra em dúvida (abaixo): consulta a Apple e credita a conta indicada | A Apple não respondeu, não reconhece ou já devolveu; não é uma dúvida; é de outra conta; a conta não existe, está saindo ou saiu |
| `compra creditar --id --conta --trocar-de` | Crédito manual feito na conta errada (abaixo): consulta a Apple, tira de `--trocar-de` e credita `--conta`, na mesma transação | A Apple não respondeu, não reconhece ou já devolveu; a conta da compra não é a de `--trocar-de`; o crédito não foi escolha do PO; a troca anterior ainda tem dívida; a conta certa não existe, está saindo ou saiu |
| `compra liberar --id` | Compra em dúvida: nenhuma ficha; o app passa a poder finalizar, e o pacote volta à venda | Não é uma dúvida, ou já está liberada |
| `compra conferir --dias N` | Reconsulta todas as creditadas do período; para depois de restaurar um backup (§5.2) | — |
| `compra revisar --conta` | Libera a suspensão: apaga os `refund_strike` da conta e dos aparelhos dela, e grava `flag_review` | Nada a liberar |
| `compra venda ligar\|desligar` | Chave de desligar a venda | — |
| `compra sandbox ligar --dias 1..14`, `desligar` | Compras de teste | — |

**Compra em dúvida** (D-218, P-659). É a recusa da Apple que 3.9.6 deixa com `finish: false` porque pode ser erro nosso: `no_account` sem abertura conhecida e `not_paid` com preço maior que 0. O PO escolhe um dos dois comandos. (IAP-50 a IAP-52)

| Regra de `creditar` | Por quê |
|---|---|
| Consulta a Apple antes; sem resposta, ou com o dinheiro devolvido, recusa. A devolução é conferida de novo com a compra travada | O dinheiro tem de estar conosco; o aviso de reembolso pode chegar entre a consulta e a gravação |
| Uma transação: a chave da transação da loja (a mesma do app, do aviso e da varredura), `users`, carteira, compra (§5.2). Grava a conta, `credited`, `credited_at` = agora, `+N` com a chave `iap:{id}` e abate a dívida | Repetido, em corrida ou para duas contas ao mesmo tempo, sai 1 crédito: o segundo encontra `credited` e recusa |
| `N` são as fichas da linha, nunca um valor digitado | O comando não cria ficha além da compra |
| Compra que já tem conta (`not_paid` com abertura) só credita **essa** conta | O recibo de um não vira ficha de outro |
| Compra de conta que saiu (sem conta, com a marca do aparelho): recusa. Passados os 180 dias da marca, o servidor não distingue mais esse caso; vale a conferência do PO | O dinheiro dela só volta pela Apple |
| Conta `active` ou `banned` recebe; `deleting`, `deleted` ou inexistente, não | A mesma regra do crédito normal (3.9.6) |
| Compra de teste: recusa | Não houve dinheiro, e o teto diário não pode ter atalho |
| Pagamento anterior à criação da conta: credita, com `ATENÇÃO` na tela | Acontece com backup perdido, mas também é o sinal de recibo alheio |

- **Depois de creditada**, é uma compra como as outras: o app recebe `already_credited` e finaliza; o reembolso que chegar retira as fichas ou cria dívida (3.9.8); os 7 dias contam do crédito; ela conta na trava do comprador novo. As travas 6 a 8 não são reavaliadas: o PO já olhou o caso.
- **`liberar` não consulta a loja** e não devolve dinheiro: o jogador ainda pede o reembolso à Apple. Serve quando não dá para saber de quem é a compra. Uma compra liberada ainda pode ser creditada.
- **No Google não há dúvida a resolver:** a compra recusada não é consumida e o dinheiro volta em 3 dias. Os dois comandos recusam.
- **De quem é a compra** é decisão do PO, e o servidor não tem como provar. O número do pedido (recibo) e o código da conta vêm do jogador; `infra/README.md` diz o que conferir.
- **Quem apresentou** (P-695, SEC-R262-01): quando o app manda `confirm` de uma compra em dúvida, o servidor grava a primeira conta que a trouxe e a hora; se outra conta também a trouxer, só fica marcado que houve. Aviso, varredura e comando não contam. Grava também na `voided` da Apple sem conta, sem marca de aparelho e fora de teste: o app a finaliza e não a reenvia, então é a única chance de saber quem pagou se a Apple desfizer a devolução (SEC-R300-02). `compra achar` mostra a conta e o ensaio do `creditar` avisa se ela não é a indicada, se há mais de uma ou se nenhuma foi gravada. É sinal, não prova: não recusa nada, e a resposta ao app não muda.
- **Outros avisos do ensaio** (SEC-R262-02), que também não recusam: devolução parcial já feita pela Apple (o pacote é creditado inteiro, e o alerta 4810 sai com o crédito), dívida da conta antes e depois, compras suspensas na conta ou num aparelho dela, e conta suspensa.
- **Registro:** quem, quando, por quê, o motivo da recusa e a conta ficam em `security_flags` (`purchase_admin`), na mesma transação. Nada vai ao log além do que já ia. A lista que sai da VPS (§5.2) leva a conta também em `creditar`.

**Compra devolvida que voltou a valer** (D-255, P-661). A Apple devolveu o dinheiro antes do crédito, a compra ficou `voided` sem conta, e depois a Apple desfez a devolução. Não há comando novo: quando a consulta diz "paga", a compra passa de `voided` a `rejected` com `no_account` e vira uma compra em dúvida, com as regras acima. Vale para o aviso, a varredura e a consulta do próprio `creditar`, então também resolve as que já estavam paradas. Creditada antes de o alerta 4802 sair, ele não sai mais. (IAP-54)

Ex.: compra 7, de 5.000 fichas. O reembolso chega primeiro: `voided`, 0 fichas. A Apple desfaz: `rejected`, 0 fichas, alerta 4802. O PO confere o recibo e roda `compra creditar --id 7 --conta B`: B vai de 300 a 5.300, com a chave `iap:7`.

| Caso | `compra creditar --id 7 --conta B` |
|---|---|
| Apple diz "paga"; B `active` ou `banned`, sentada ou não | **Aceito**: credita na carteira; a mesa não muda |
| B tem dívida de 2.000 | **Aceito**: +5.000, −2.000 de abate, sobram 3.000 |
| A Apple ainda diz "reembolsada" | Recusado: a loja já devolveu |
| A Apple não respondeu | Recusado: tente de novo |
| Compra de teste | Recusado: ninguém pagou. Continua `voided` |
| Compra de conta que saiu (sem conta, com a marca do aparelho) | Recusado: é de uma conta que saiu |
| Recusa definitiva (`quantity`, preço 0) | Recusado |
| B `deleting`, `deleted` ou inexistente | Recusado |
| Já creditada, inclusive por outro comando ao mesmo tempo | Recusado: 1 crédito só |
| Google | Recusado: lá a anulada nunca volta a valer |

**Crédito na conta errada** (D-255, P-662). `compra creditar --id 7 --conta B --trocar-de A` faz, numa transação: a retirada de A, como a do reembolso (3.9.8); a mudança da conta da compra; e o crédito em B, com abate. `--trocar-de` é obrigatório para trocar e tem de ser a conta que está na compra: repetir o comando, ou rodar duas trocas ao mesmo tempo, faz uma só. (IAP-55 a IAP-57)

**Só vale para conta que o PO escolheu**, isto é, compra creditada pelo `compra creditar` sem abertura conhecida. O banco sabe disso sem confiar em registro: toda compra que o app abriu guarda a abertura (`intent_id`) enquanto tem conta, e a do comando não tem. Compra creditada pelo app, e `not_paid` com abertura (que só credita a conta dela), são de quem comprou e nunca trocam.

Ex.: compra 7, de 5.000 fichas. O PO creditou A por engano; A tinha 0, gastou 3.800 e está com 1.200. B tem 300.

| Lançamento (`ref_id` = `iap:7`) | Conta | Motivo | Valor | Saldo | Dívida de A |
|---|---|---|---|---|---|
| `iap:7` (o engano) | A | `chip_purchase` | +5.000 | 5.000 | 0 |
| `iapswap:7:1:out` | A | `purchase_refund` | −1.200 | 0 | 3.800 |
| `iapswap:7:1:in` | B | `chip_purchase` | +5.000 | 5.300 | 3.800 |
| `login:…` e `debt:login:…:7` | A | `daily_login`, `purchase_refund` | +250, −250 | 0 | 3.550 |

- **A conta errada já gastou** (`02` §8.6.3, decisão do PO em 2026-12-27, D-259)**:** sai `min(N, saldo)` e o resto vira dívida **de A**, abatida pelo mesmo caminho do reembolso, e que impede compra nova enquanto existir. Assim a compra rende um crédito líquido só: o de B. Não é reembolso, então não há `refund_strike`, nem conta para os 3 em 180 dias, nem alerta 4804: o ensaio mostra a dívida ao PO. Saldo 0 não gera o lançamento `out`; a dívida é de 5.000.
- **Se A for excluída** depois, a dívida dela acaba, como a de reembolso (IAP-21); a compra de B não muda. **Se a compra de B for reembolsada**, B devolve o que recebeu, e a dívida de A continua.
- **Os 7 dias e as "fichas não gastas"** de B contam da troca, que é quando as fichas chegaram a ela.
- **Mais de uma troca** é aceita (chaves `:2:`, `:3:`), desde que a anterior não tenha deixado dívida em aberto: a compra guarda a dívida de uma conta errada por vez.

| Caso | `compra creditar --id 7 --conta B --trocar-de A` |
|---|---|
| A tem 5.000 ou mais | **Aceito**: −5.000 em A, +5.000 em B, sem dívida |
| A gastou parte ou tudo | **Aceito**: dívida em A pelo que faltar |
| A sentada à mesa | **Aceito**: o stack não é tocado; o que faltar na carteira vira dívida, cobrada na saída. O ensaio avisa |
| A `banned` ou `deleting` | **Aceito** enquanto a carteira existir |
| B `active` ou `banned`, sentada ou não, com ou sem dívida | **Aceito**, como em todo crédito |
| Compra reembolsada e depois desfeita pela Apple | **Aceito**: está `credited` |
| B `deleting`, `deleted` ou inexistente | Recusado: A não perde nada |
| A já excluída (a compra ficou sem conta) | Recusado: compra de conta excluída nunca vai para outra (3.8.6). O dinheiro só volta pela Apple |
| A conta da compra não é A, inclusive porque a troca já foi feita | Recusado |
| Creditada pelo app, ou com abertura conhecida; Google | Recusado: ficha de quem comprou não muda de conta |
| Compra de teste | Recusado (nunca tem crédito manual) |
| Ainda em dúvida | Recusado: use sem `--trocar-de` |
| `refunding` ou `refunded` | Recusado: não há ficha a trocar |
| A Apple não respondeu | Recusado: tente de novo |
| A troca anterior desta compra ainda tem dívida | Recusado |

- **Ensaio:** não grava nada do comando. O que a Apple responde à consulta é gravado, com ou sem `--confirmar`, como em todo comando que consulta: é a verdade da loja, a mesma que a varredura traria. Mostra o que sai, a dívida que fica, os avisos do `creditar` sobre B e, se A perdeu as fichas para uma mesma conta, o repasse suspeito.
- **Registro:** `purchase_admin` com o comando `creditar`, na conta B, e `trocada_de`, `retiradas` e `divida` no detalhe. A lista que sai da VPS mostra então dois `creditar` da mesma compra: ao refazer depois de restaurar um backup (§5.2), vale a conta do último.

- `concluir --por loja` não aceita só a palavra do PO: se aceitasse, a consulta seguinte, ainda dizendo "paga", devolveria as fichas.
- `iniciar` confere "sentado" e "não gastas" com a carteira **já travada**, na transação da retirada.
- `revisar` alcança compras de outras contas do aparelho: trava as linhas em ordem de id (§5.2).
- As duas chaves ficam em `purchase_settings`, uma linha lida em cada abertura e em cada crédito de teste: valem na hora, **sem reiniciar a api** nem interromper mesas. A venda nasce ligada (P-567); o sandbox, desligado. (IAP-33)
- O comando é outro processo, então o saldo em cache da api pode ficar velho até a próxima movimentação da conta, como já ocorre no ajuste manual. É só exibição.

#### 3.9.10 Exclusão da conta

`limiar_finalize_deletion` ganha a limpeza, **na mesma transação**, depois de travar a carteira:

| Linha | O que acontece |
|---|---|
| Aberturas da conta | Apagadas, e o `intent_id` das compras vira nulo. O `intentId` deixa de apontar para alguém, então pagamento que chega depois é `no_account` |
| Compras sem número de transação (pendentes) | Apagadas |
| Demais compras | `user_id`, `purchase_token`, `token_hash`, `country` e `partial_refund` viram nulos; `debt` vira 0; a marca do aparelho vence em 180 dias, contados do pedido de exclusão |
| Compra em dúvida que a conta apresentou | `presented_by` vira nulo; a hora fica, e nenhuma outra conta ocupa o lugar |
| Compra que saiu da conta numa troca (D-255) | `swapped_from` vira nulo e `swap_debt`, 0; a compra segue com a conta certa |

Ficam loja, SKU, número da transação, valor, moeda, fichas, datas e estado, pelo prazo de 3.8.7. O `UNIQUE` do número impede creditar a mesma transação em outra conta. Reembolso depois da exclusão muda só o estado, com `refund_strike` pela marca do aparelho. (IAP-12, IAP-21)

**O que ainda liga** (P-623, aceito pelo Security com condições). O `chip_ledger` guarda `iap:{id}` ao lado do id aleatório da conta vazia, e não se edita. Trocar o id da compra não cortaria a ligação: valor e hora do lançamento também casam. E o número da transação leva ao comprador **no console da loja**, a que o PO tem acesso. Então o registro é **pseudonimizado, não anônimo**, e a Política tem de dizer isso (P-624). A ligação acaba quando a compra é apagada, no prazo de 3.8.8.

#### 3.9.11 Pedido de exclusão pela web: número do recibo (P-573)

O recibo passa a valer como um dos dois fatos de 3.8.6. O `conta-excluir-achar.sql` ganha `-v recibo=<número da transação>`: casa se **a conta** tem compra não recusada e não de teste com esse número. Continua exigindo o nome e outro fato, e a resposta ao e-mail continua a mesma, ache ou não. A prova passa a ser `recibo`, com espera de 7 dias (`conta-excluir-agendar.sql` já a aceita).
- **Google:** o número do recibo (`GPA.…`) é o próprio `orderId`.
- **Apple:** o PO roda antes `compra achar --loja apple --recibo <número do pedido>`, que devolve o número da transação. (IAP-41)

#### 3.9.12 Erros e alertas novos

| HTTP | Código | Significado |
|---|---|---|
| 400 | `INVALID_RECEIPT` | A loja não reconhece, ou é de outro app. Texto único |
| 403 | `AGE_NOT_CONFIRMED` / `PURCHASES_SUSPENDED` | 3.9.3 |
| 409 | `PURCHASES_DISABLED` / `CHIP_DEBT` | 3.9.3 |
| 429 | `PURCHASE_LIMIT` | 3.9.3 |

`SEATED`, `UNKNOWN_ITEM` e `PROVIDER_UNAVAILABLE` já existem.

| `EventId` | Nível | O quê |
|---|---|---|
| 4801 | `Information` | Creditada |
| 4802 | `Critical` | Paga e não creditada, fora teste (3.9.6). Sem linha gravada (SKU fora da tabela; na Apple, resposta sem o preço): no máximo um por hora, por loja e motivo |
| 4803 | `Warning` | Aviso não autêntico, ou recibo inválido |
| 4804 | `Critical` | Dívida da conta cruzou 35.000 |
| 4805 | `Critical` | `refunding` há mais de 48 h |
| 4806 | `Critical` | Devolvida por fora e também pela loja |
| 4807 | `Critical` | Reembolso com repasse suspeito |
| 4808 | `Critical` | Paga e não consumida há 24 h |
| 4809 | `Critical` | Loja sem varredura completa há 24 h |
| 4810 | `Critical` | Reembolso parcial da loja |
| 4811 | `Warning` | Google diz "paga" depois de reembolsada |
| 4812 | `Critical` | Compra que fugiu das travas (3.9.6) |
| 4813 | `Error` | A loja recusou a nossa credencial ou respondeu fora do esperado |
| 4814 | `Error` | Uma compra ou um passo da varredura falhou; os outros seguiram |

Levam só o id interno e números. O `integrity-watch.sh` passa a ler os `Critical` da faixa e a mandá-los pelo mesmo canal (§7). Os de uma vez só (4802 de compra gravada, 4804 a 4808, 4810 e 4812) deixam a marca no banco na mesma transação, e a varredura repete o log se o processo caiu antes de escrevê-lo. Só a api escreve esses logs: o que um comando do PO deixa devido sai na varredura seguinte, em até 10 min.

#### 3.9.13 Configuração e passos do PO

| Chave (ambiente) | Valor | Segredo? |
|---|---|---|
| `Purchases:Google:PackageName` | Pacote do app | Não |
| `Purchases:Google:ServiceAccountJson` | JSON da conta de serviço, em base64 | **Sim** |
| `Purchases:Google:PushServiceAccount`, `PushAudience` | E-mail que assina o push; endereço da rota | Não |
| `Purchases:Apple:BundleId`, `AppAppleId` | App | Não |
| `Purchases:Apple:IssuerId`, `KeyId` | Da chave de In-App Purchase | Não |
| `Purchases:Apple:PrivateKey` | O `.p8`, em base64 | **Sim** |

Loja sem nenhuma chave: a venda nela responde `PURCHASES_DISABLED` e o resto funciona. Configuração pela metade derruba a partida. Os segredos ficam só no `infra/.env` da VPS, nunca no repositório.

- **Google:** ligar a *Google Play Android Developer API* num projeto do Google Cloud; criar a conta de serviço e convidá-la no Play Console com a [permissão de dados financeiros](https://developer.android.com/google/play/billing/getting-ready) e a de gerenciar pedidos; criar o tópico do Pub/Sub, com `google-play-developer-notifications@system.gserviceaccount.com` como *Publisher*, e a assinatura **push com autenticação** para `/api/stores/google/notifications`; no Play Console, em *Monetization setup*, apontar o tópico e escolher **assinaturas, compras anuladas e todos os produtos avulsos**.
- **Apple:** em *Users and Access*, gerar a chave de **In-App Purchase**; em *App Information*, cadastrar `/api/stores/apple/notifications` para produção e sandbox, **versão 2**.
- **VPS:** pôr as chaves no `.env`. O servidor passa a chamar `androidpublisher.googleapis.com`, `www.googleapis.com`, `api.storekit.apple.com` e `api.storekit-sandbox.apple.com`.
- **Staging e produção usam o mesmo app nas lojas.** Um servidor com as chaves receberia as compras do outro como `no_account`. Depois do lançamento, o staging fica **sem** as chaves e **sem** a assinatura do Pub/Sub.
- **Conta de serviço própria da compra**, que não é a do backup, com permissão só no app Limiar e sem poder publicar versões.
- **Risco da chave do Google:** com a permissão de gerenciar pedidos, quem roubar a conta de serviço pode reembolsar compras. O servidor não chama essa função.

#### 3.9.14 O que fica sem prova até as contas das lojas existirem

O validador fica atrás de `IStorePurchaseClient`, com uma implementação por loja. Os testes usam lojas falsas no nível do HTTP, com certificados e chaves de teste, então o código que monta pedidos e confere assinaturas roda de verdade. **Não provado** (P-621):
1. As duas APIs aceitarem as nossas credenciais e devolverem os campos como a documentação diz, em especial `orders.get` e `productsv2` **depois** de consumo, reembolso e contestação.
2. Uma JWS real da Apple fechar na cadeia do código, inclusive as duas extensões e a validade em `signedDate`.
3. A permissão exata do Play Console para o consumo pelo servidor.
4. O push do Pub/Sub e o da Apple atravessarem a borda do staging.
5. `ONE_TIME_CHARGE` chegar para todo consumível, inclusive o que foi "pedir para comprar".
6. Os códigos com que cada loja recusa um recibo falso ou de outro app, que separam `400` de `503`. No Google, o texto do motivo do `400` é premissa: motivo desconhecido vira `503`, que não perde compra.
7. Uma compra e um reembolso reais, de ponta a ponta, em cada loja (exigência do `04` A6).

#### 3.9.15 Testes (o Security leva ao `04`)

Em `backend/tests/Limiar.Server.Tests/Purchases`: `PurchaseStoreTests` (banco, com o relógio do teste), `PurchaseApiTests` (rotas, avisos, varredura e comandos, com as duas lojas falsas no HTTP), `PurchaseSweepTests` (falhas isoladas e corpos lentos), `TransferTests` e `PurchaseSqlTests` (roteiros de `docs/qa`). A idade (IAP-06) só prova o lado do servidor.

IAP-01 e IAP-06 a IAP-33 são os do `02` §8.9, todos em PostgreSQL real com o papel `limiar_app`. O IAP-09 cobre também app, aviso e varredura ao mesmo tempo, e número da resposta diferente do pedido. (IAP-08, a sugestão do lobby, já é regra do `/api/rooms` e do app.) Mais os desta spec:

| ID | Verifica |
|---|---|
| IAP-34 | Aviso do Google com assinatura, `aud`, `email` ou validade errados, e da Apple com cadeia, folha, validade ou app errados, com 2 ou 4 certificados, ou **uma JWS de transação no lugar do aviso** → `401`, 0 consultas à loja, 0 acessos ao banco |
| IAP-35 | Exclusão: tabela de 3.9.10; corrida entre excluir e creditar, reembolsar ou abrir → nunca sobra carteira nem lançamento depois do `account_deleted` |
| IAP-36 | Crédito, reembolso, cash-out, fim de mão, recompra, `crash_refund`, login, buy-in, exclusão, limpeza diária e `compra revisar` ao mesmo tempo → sem deadlock, `Σ ledger = carteira` |
| IAP-37 | `limiar_app` não apaga compra, não muda conta, SKU, fichas nem número já gravado, e não desfaz `credited_at` |
| IAP-38 | Cada caminho de crédito com dívida abate; a lista sai do `ledger_reason`, então um motivo novo sem decisão quebra o teste; chave de 86 caracteres com id de 9 dígitos |
| IAP-39 | Limpeza diária: prazos de 3.8.8; compra com dívida não é apagada |
| IAP-40 | Loja fora do ar, lenta, `401`, `403`, `429`, `5xx` ou resposta estranha → `503`, sem transação aberta e sem linha nova; depois credita uma vez |
| IAP-41 | Recibo como fato (P-573): da conta certa, de outra, recusado, de teste |
| IAP-42 | `purchaseToken`, JWS, chaves, `intentId` e número da transação não aparecem nos logs |
| IAP-43 | Consumo que falha é repetido e não credita de novo; pendente e recusada nunca são consumidas |
| IAP-44 | Reembolso parcial da loja: 0 fichas movidas, um alerta |
| IAP-45 | Apple: dois pagamentos com a mesma abertura → dois créditos; consulta mais velha que a última aplicada → ignorada |
| IAP-46 | Fuga das travas: 2º pagamento da mesma abertura (Apple) e pagamento vencido (as duas lojas), com a trava 6, 7 ou 8 fechada → credita, flag e um alerta; pendente vista a tempo que cai depois → sem flag |
| IAP-47 | Token, número, SKU e recibo com `/`, `?`, `#`, `%`, `:`, `.` ou `..` → recusados, 0 pedidos à loja |
| IAP-48 | Google, D-211: 2º pagamento da mesma abertura, em série e simultâneo → 1 crédito, a outra `intent_used`, 0 consumos dela, um alerta; continuam creditando: repetição do 1º, 1ª pendente, cancelada, recusada ou reembolsada antes do crédito; 1ª pendente paga depois da 2ª → recusada a 1ª |
| IAP-49 | Apple, D-216: `finish` de cada linha da tabela de 3.9.6, com a linha e o alerta gravados antes da resposta; repetir dá a mesma resposta; recusa em dúvida → `true` quando a Apple devolve, `false` se ela desfaz, 0 fichas; sem preço → `503` e credita depois; em `other_account` recusada e anulada → `true`; reembolso avisado depois de finalizar → retira as fichas, e o desfeito as devolve; no Google, as mesmas recusas seguem `false` |
| IAP-50 | `compra creditar`: os dois casos de dúvida, ensaio sem gravar, 1 crédito com `iap:{id}`, dívida abatida, registro com operador e motivo; o app recebe `finish: true` e o pacote volta; repetir ou trocar a conta → recusa; reembolso depois → retirada normal; recusa quando a Apple devolveu ou não respondeu, conta saindo, excluída, inexistente ou diferente da compra, recusa definitiva, compra de teste e Google; `banned` recebe |
| IAP-51 | `compra liberar`: 0 fichas, `finish: true` também depois de a Apple devolver e desfazer; repetir → recusa; creditar depois ainda funciona |
| IAP-52 | Corrida: dois `creditar` (também para contas diferentes), app, aviso, varredura, reembolso e exclusão da conta ao mesmo tempo → no máximo 1 crédito, sem deadlock, `Σ ledger = carteira`; o `limiar_app` não põe conta numa compra por fora da função |
| IAP-53 | Quem apresentou: a 1ª conta fica, a 2ª só marca; só em dúvida aberta da Apple; exclusão tira a conta; corrida entre apresentar, creditar e excluir sem deadlock; o ensaio avisa conta diferente, devolução parcial, dívida e suspensão |
| IAP-54 | P-661: `voided` sem conta que volta a "paga" → `rejected`/`no_account`, um alerta 4802, `finish: false`; `creditar` dá 1 crédito; linha parada de antes também; quem a apresentou enquanto `voided` fica gravado; 4802 ainda não escrito não sai depois do crédito; cada recusa da tabela; anulada de novo → 0 fichas |
| IAP-55 | P-662: cada caso aceito e recusado da tabela da troca, com os lançamentos do exemplo, a dívida abatida por login, vídeo e cash-out, a compra nova recusada, o reembolso depois da troca, os 7 dias e as fichas não gastas contados da troca, exclusão de A e de B; ensaio sem gravar |
| IAP-56 | Corrida: duas trocas para contas diferentes, a mesma duas vezes, trocas cruzadas de duas compras, ordem das travas com dívida de troca mais antiga, reembolso, varredura, login, `reembolso iniciar` e exclusão ao mesmo tempo → no máximo 1 crédito líquido, sem deadlock, `Σ ledger = carteira` |
| IAP-57 | O `limiar_app` não troca a conta de uma compra, nem aumenta a dívida da troca, por fora da função; a função recusa compra com abertura, de teste, do Google ou não creditada |

**Auditoria** (em `economy-queries.sql`, junto da compra na conservação do `02` §5): para cada compra com conta, Σ do ledger **dessa conta** com `ref_id = iap:{id}` = (fichas, se creditada alguma vez) − `refund_debited`; na conta errada de uma troca, a mesma soma = `swap_debt` (D-255); dívida > 0, de reembolso ou de troca, ⇒ saldo 0. (P-570)

### 3.10 Social: nick, amizades e convites (S1, D-308)

**Situação:** contrato do lote S1, desligado por padrão. Contrato revisto depois do parecer do Security e do Game Designer (D-312); o código ainda passa por revisão. Números marcados **(provisório)** são configuração, não limite definitivo. Mesa privada fica em §3.10.8, só como requisito: **nenhum código dela mexe em ficha antes das análises de S1-T4 a S1-T6**.

**Princípios**
1. **Sem desconhecidos:** não há busca, sugestão, lista de jogadores, "jogou com você" nem convite a partir de uma mesa pública. Só se chega a alguém pelo código ou link que a própria pessoa entregou. **Exceção (D-317):** o link de uma sala privada é aberto, e quem o tem encontra na espera pessoas que pode não conhecer (§3.11.2).
2. **O nick não vai para a mesa pública.** Lá continua o nome gerado (§3.5, D-178). Um nome livre diria quem é humano (`04` A2.1) e ligaria a pessoa entre mesas.
3. **O `userId` de outra pessoa nunca sai do servidor**: ele é o código da conta usado no pedido de exclusão pela web (§3.8.6). Amigo, pedido e bloqueio são tratados por ids próprios da relação, que só valem para quem os recebeu.
4. Nada de ficha: amizade não dá prêmio, presente nem bônus.

#### 3.10.1 Chaves

`Social:Enabled` (padrão `false`): desligada, nenhuma rota de §3.10 existe (`404`) e o `GET /api/me` não muda. Só com `ConnectionStrings:Limiar`. `Social:PrivateTables:Enabled` fica reservada, padrão `false`; ligar sem o lote de mesa privada derruba a partida do servidor.

#### 3.10.2 Nick

- Campo próprio, `users.nickname`, nulo até o jogador escolher. O `display_name` gerado não muda, nem o claim `name`. **O `display_name` nunca aparece em Amigos** (SEC-S1-03): ligaria a pessoa à mesa pública. Nick nulo vai como `null`, e o app mostra "Jogador sem nick".
- **Onde aparece** (decisão do PO, D-321): o nick aparece no lobby, no Perfil e para os amigos. Na mesa pública continua o nome gerado.
- Pedir e aceitar amizade exigem nick: sem ele, `409 NICKNAME_REQUIRED`.
- O primeiro nick exige o aceite das regras de conduta (`"rulesAccepted": true`), gravado com data. Sem ele, `409 RULES_REQUIRED` (SEC-S1-09).
- Formato: 3 a 16 caracteres `[A-Za-z0-9_]`, começa por letra, sem `_` no fim nem dois seguidos. Sem acento: a fonte de pixel não tem. O servidor não corrige o que veio: aceita ou recusa.
- Recusa: palavra da lista de bloqueio (`config/nickname-blocklist.json`, conferida como **trecho**, sem maiúsculas, sem `_`, com letras repetidas reduzidas e as trocas comuns de número por letra, e com lista de exceções; os termos curtos ou que aparecem dentro de nome comum, só como palavra) ou reservada: `limiar` em qualquer posição; as longas (`admin`, `suporte`, `moderador`, `oficial` e parecidas) também no começo ou no fim; as curtas (`bot`, `mod`, `adm`) só como palavra inteira ou parte em CamelCase (SEC-S1-40), e nome no formato gerado que não seja o da própria conta.
- **O que a lista recusa** (D-326, decisão do PO): palavrão sexual explícito, em português e em inglês; os ambíguos `viado`, `bicha`, `sapatao`, `puta`, `vadia`, `vagabunda`, `prostituta`, `retardado` e equivalentes em inglês; `macaco` e variações (`macaca`, `macako`, `macaquinho`); ofensa a grupo, nazismo, estupro e conteúdo sexual com menores. A lista também recusa `porra`, `arrombado`, `cuzao`, `bunda` e `vagabundo`. **Passam** xingamento leve e palavrão não sexual (`otario`, `babaca`, `merda`, `corno`, `bosta`). `pica` sozinha é recusada; `Pica_Pau`, `Picasso` e `Picape` passam. Nome comum que contém um termo passa (`Bichano`, `Deputado`, `Computador`, `Macacao`, `Scunthorpe`), e cada exceção da lista tem de servir a algum termo. A lista vale na hora de escolher: não apaga nick já aceito.
- **Não é único** e não serve para achar ninguém. Quem identifica é o código.
- Troca: uma a cada 24 h **(provisório)**; voltar ao nome gerado (`null`) é sempre permitido e não zera a espera. Só o nick apagado pela moderação a zera (§3.10.10).

| Rota | Pedido → resposta |
|---|---|
| `PUT /api/me/nickname` | `{ "nickname": "Corvo_Azul", "rulesAccepted": true }` (`rulesAccepted` é opcional depois do 1º aceite) ou `{ "nickname": null }` → `200 { "nickname": "Corvo_Azul", "nextChangeAt": 1798718400000 }` |
| `GET /api/me` | ganha `"nickname": null` e `"nicknameNextChangeAt": null`, só com `Social:Enabled` |

Erros: `400 NICKNAME_INVALID` (formato), `409 NICKNAME_NOT_ALLOWED` (nick filtrado, reservado ou removido por decisão em vigor, com a mesma resposta nos três casos), `429 NICKNAME_COOLDOWN` (com `nextChangeAt`, epoch ms, na **raiz** do corpo, ao lado de `error`, como o `nextAvailableAt` dos anúncios), `409 RULES_REQUIRED` e `403 SOCIAL_SUSPENDED` (§3.10.10). Repetir o nick atual responde `200` e não conta como troca.

#### 3.10.3 Código, link e QR

- **Código de amigo:** 10 caracteres do alfabeto Crockford base32 em maiúsculas (50 bits do CSPRNG), único, criado na primeira leitura de `GET /api/friends`. Na entrada, aceita minúsculas, espaço e hífen, e lê `O` como `0`, `I` e `L` como `1`.
- **Trocar:** `POST /api/friends/code/rotate` → `200 { "code" }`. O anterior deixa de valer na hora e os pedidos **recebidos** em aberto são descartados, sem aviso a quem pediu (SEC-S1-10); as amizades ficam.
- **Link:** `https://<site>/amigo#K7Q2M9XR4T`. O código vai no **fragmento**, que o navegador não manda ao servidor, então não cai em log nem em `Referer`. O QR leva o mesmo link. Abrir o link **nunca** manda o pedido sozinho: o app mostra a confirmação e só então chama a rota.
- App Links (Android, `autoVerify` numa Activity de passagem sem Flutter e fora dos recentes, que traz a `MainActivity` existente sem criar segunda instância nem fechar telas por cima) e Universal Links (iOS) só para `/amigo` e `/sala` (com e sem barra no fim) em `https://<site>`, sem esquema próprio (`limiar://`) nem outro caminho. O link vindo do sistema passa pelos leitores estritos do app (`FriendInviteLinks` e `RoomInviteLinks`, aceitando opcionalmente a barra final `/amigo/#CODIGO` e `/sala/#CODIGO`); link inválido, de outro host ou sem código é ignorado em silêncio e o app nunca grava o código em log nem na tarefa dos recentes (o log interno do próprio Android ao despachar intents fica fora do controle do app). O app nunca envia pedido sozinho nem interrompe partida ou sala de espera em andamento; em dois links seguidos vale o último; o mesmo link ainda pendente não é processado duas vezes, mas pode ser aberto de novo depois de dispensado, concluído ou falho; pendências vencem em 10 min em memória e são descartadas em troca de conta, bloqueio de idade ou confirmação de social desligado no `/api/me`. No site, `/.well-known/assetlinks.json` e `/.well-known/apple-app-site-association` (`application/json`, sem redirecionamento) só são publicados quando preenchidos fora do repositório (`ANDROID_APP_LINKS_SHA256` e `APPLE_TEAM_ID`); no iOS, `Associated Domains` entra depois de habilitar a permissão no portal da Apple. O app sempre aceita colar ou digitar o código.

#### 3.10.4 Amizades

| Rota | Resposta |
|---|---|
| `GET /api/friends` | objeto abaixo |
| `POST /api/friends/requests` `{ "code" }` | `202 { "status": "pending" }`, ou `200 { "status": "friends" }` se o outro já tinha pedido |
| `POST /api/friends/requests/accept` `{ "requestId" }` | `200 { "status": "friends" }` |
| `POST /api/friends/requests/decline` `{ "requestId" }` | `204` (quem pediu não é avisado; o pedido dele segue como enviado até vencer) |
| `POST /api/friends/requests/cancel` `{ "requestId" }` | `204` (só quem pediu) |
| `POST /api/friends/remove` `{ "friendId" }` | `204` (some dos dois lados, sem aviso; apaga também o pedido oculto que sobrou do par, SEC-S1-56) |
| `POST /api/friends/blocks` `{ "friendId" }` ou `{ "requestId" }` ou `{ "memberId" }` (§3.11.2), com `"report"` opcional (um motivo de denúncia) | `204` (bloqueia e, com `report`, denuncia na mesma transação) |
| `POST /api/friends/blocks/remove` `{ "blockId" }` | `204` (não refaz a amizade) |
| `POST /api/friends/reports` `{ "friendId" }`, `{ "requestId" }`, `{ "blockId" }` ou `{ "memberId" }`, com `"reason"` ∈ `offensive_name`, `harassment`, `other` | `204` |

```json
{
  "code": "K7Q2M9XR4T",
  "friends": [
    { "friendId": "uuid", "nickname": "Corvo_Azul", "avatarSku": "avatar_owl", "since": 1798718400000, "previousNickname": null, "online": true },
    { "friendId": "uuid", "nickname": "Raposa_Serena", "avatarSku": "avatar_fox", "since": 1798718400000, "previousNickname": null, "online": false }
  ],
  "incoming": [{ "requestId": "uuid", "nickname": "Lobo", "avatarSku": "avatar_wolf", "similarToFriend": false, "createdAt": 1798718400000 }],
  "outgoing": [{ "requestId": "uuid", "createdAt": 1798718400000, "expiresAt": 1801310400000 }],
  "blocked":  [{ "blockId": "uuid", "nickname": "Tigre_9", "since": 1798718400000 }]
}
```

- **Ids no corpo, nunca no caminho** (SEC-S1-12): o log do proxy grava o caminho.
- **`requestId` em bloqueio e denúncia só vale para pedido recebido.** Pedido enviado responde `404` (SEC-S1-02): senão, bloquear o próprio pedido mostraria o nick do outro.
- **Relação encerrada:** por 30 dias **(provisório)**, o `friendId` e o `requestId` recebido ainda servem para bloquear e denunciar, e para nada mais (SEC-S1-05). Uma amizade nova tem id novo.
- **Recusa e remoção valem por par** por 30 dias **(provisório)**: novo pedido de quem foi recusado ou removido nasce oculto, com a mesma resposta, mesmo que ele cancele e repita (SEC-S1-04). Quem recusou ou removeu pode pedir quando quiser, e isso encerra a espera.
- **Imitação** (SEC-S1-08): `similarToFriend` é `true` se o nick, sem maiúsculas, sem `_` e com as letras e números parecidos igualados, é igual ao de um amigo meu. `previousNickname` traz o nick anterior do amigo por 7 dias **(provisório)** depois da troca.
- **O pedido enviado não mostra nome nem avatar** do outro: ter o código não dá o perfil antes do aceite.
- Pedido a quem me bloqueou: mesma resposta, mesmo item em `outgoing`, e o outro nunca vê. Pedido a quem **eu** bloqueei: `409 BLOCKED_BY_YOU`. Bloquear apaga a amizade e os pedidos dos dois lados; o pedido que o bloqueado tinha enviado continua aparecendo para ele até vencer.
- Repetir um pedido em aberto responde o mesmo `202` sem criar outro. Dois pedidos cruzados ao mesmo tempo viram uma amizade só.
- Pedido vence em 30 dias. Tetos por conta: 100 amigos, 20 pedidos enviados em aberto, 50 recebidos em aberto, 200 bloqueios **(todos provisórios)**. Pedido enviado em aberto **reserva vaga** nos meus 100, então quem aceita nunca esbarra no teto do outro. Teto do **outro** nunca é revelado a quem pede: vale a resposta de pedido oculto.
- Conta que não está `active` some das listas e não age.
- **O estado do outro nunca aparece** (SEC-S1-06, SEC-S1-13). O servidor faz as mesmas consultas e travas nos casos de cada linha:

| Ação | Situação do outro | Resposta |
|---|---|---|
| Pedir | normal, me bloqueou, me recusou há pouco, cheio, suspenso ou saindo | `202 pending`, com o mesmo item em `outgoing` |
| Pedir | código que não é de ninguém, ou de conta já excluída | `404 FRIEND_CODE_INVALID` |
| Aceitar | cancelou, venceu, foi suspenso, saiu ou me bloqueou | `404 NOT_FOUND` |
| Listar `outgoing` | qualquer um, até o prazo | o item continua, inclusive depois de recusado |

- Id que não existe, de outra relação ou da qual não participo: o mesmo `404 NOT_FOUND`.
- **Presença, só entre amigos (D-320, servidor implementado na S1-T18/D-330):** `online` em cada item de `friends`, decidido pelo servidor: `true` com o app do amigo ligado ao hub, `false` sem conexão há mais de 60 s **(provisório)**. Conta com `users.status` diferente de `active` (banida, saindo ou excluída) **some** de `friends`, então não tem presença. Suspensão só do social (§3.10.10) **não muda nada**: a presença segue a mesma regra de qualquer amigo, porque um `false` forçado contaria a punição (SEC-S1-54, SEC-S1-87). O campo fica **ausente** enquanto o servidor não informar presença, e o app então não mostra nada. Só em amizade vigente dos dois lados: nunca em pedido, bloqueio, sala, link ou para quem não é amigo; bloquear ou desfazer a amizade tira na mesma leitura. Sem "em mesa", "visto por último", evento de mudança nem log de presença: o valor só vem quando o app lê a lista.
- Sem "em mesa", saldo, ganhos ou histórico do amigo.
- **Denúncia** grava quem, sobre quem, o motivo, o nick daquele momento e o anterior, enquanto ele valer (SEC-S1-42), em `social_reports`, para revisão manual. Não pune sozinha e não avisa o denunciado. Uma por par a cada 24 h; a repetição responde `204`.

Erros: `400 INVALID_REQUEST`, `404 FRIEND_CODE_INVALID`, `409 SELF`, `409 ALREADY_FRIENDS`, `409 BLOCKED_BY_YOU`, `409 FRIENDS_FULL` (só o meu teto), `409 NICKNAME_REQUIRED`, `403 SOCIAL_SUSPENDED` (§3.10.10), `404 NOT_FOUND`, `429 RATE_LIMITED`.

#### 3.10.5 Limites e registro

Balde próprio `social-api`, 60/min por usuário; `POST /api/friends/requests` tem ainda 10/min por usuário e 30/min por IP (IPv6 por /64) **(provisório)**. Do mesmo par de contas chegam no máximo 3 pedidos visíveis em 24 h **(provisório)**; acima disso, a resposta é a mesma e nada chega nem entra no histórico (SEC-S1-43). Corpo com campo extra, tipo errado ou `charset` fora de `utf-8`: as regras da loja (§3.7). Respostas com `Cache-Control: no-store`. Nick, código e ids de relação nunca vão para log nem para mensagem de exceção.

#### 3.10.6 Banco

Tabelas `friend_codes`, `friend_requests`, `friendships` (um par, uma linha, ordenada), `user_blocks` e `social_reports`, com as regras no próprio banco (sem par comigo mesmo, sem par repetido) e privilégio mínimo para o `limiar_app` em `infra/postgres/grants.sql`. Toda escrita trava as duas contas em ordem de id e lê `users.status` na própria transação. A api não ganha `UPDATE` de `status` nem de `display_name`.

#### 3.10.7 Exclusão e guarda

A exclusão da conta (§3.8.6, passo 3) apaga, na mesma transação, nick, código, amizades, pedidos e bloqueios em que a conta aparece dos dois lados. A denúncia **feita por** ela perde a autoria; a denúncia **contra** ela perde o nick, mas guarda o id aleatório da conta até o prazo da denúncia, para excluir a conta não apagar o histórico de assédio (SEC-S1-07). Exclusão e limpeza rodam **também com `Social:Enabled` desligada** (SEC-S1-14). Um backup restaurado pode trazer amizade desfeita e perder bloqueio recente: risco aceito, a registrar no roteiro de restauração (SEC-S1-15). Limpeza diária (§3.8.8): pedidos vencidos; denúncia já decidida, junto com a decisão (§3.10.10); e qualquer denúncia com mais de 180 dias.

#### 3.10.8 Mesa privada (requisitos; contrato em §3.12)

**VETO do Security** a ligar fichas até existirem os controles C1 a C12 de `docs/reviews/s1-mesa-privada-analise.md` e as decisões do PO listadas lá.

**Decidido pelo PO (D-317):** só a sala Novato, com entrada de 200; pessoas da mesma casa jogam juntas em aparelhos diferentes, nunca no mesmo aparelho; bots com **nomes comuns, sem "Bot", de um elenco só da sala privada**, nunca do elenco público (C8). A escolha "completar com bots" aparece para todos na sala, então ninguém entra sem saber que pode haver bots; o servidor não marca qual assento é bot, mas quem viu a lista da espera deduz: quem não estava nela é bot. O `04` A2.1 vai admitir isso na sala privada, em vez de prometer sigilo. O Security ajusta o `04` antes do código da S1-T7.

**Risco aceito pelo PO, por ora (D-318):** já sabendo do golpe do reembolso (SEC-S1-20), o PO decidiu começar **sem teto** de ganho e perda entre jogadores (C1, C2), **sem espera** para a ficha comprada (C3) e **sem teto** de fichas ganhas dos bots (C5; o mínimo de 2 humanos continua). Os quatro ficam como configuração do servidor, desligada, para ligar depois sem refazer, se couber sem custo relevante; o registro por par (C4) é gravado desde o primeiro dia, porque sem ele o teto não teria o que somar. As denúncias são olhadas pelo PO, em até 2 dias. **Revisto pelo PO em 2027-01-01 (D-334):** entra um limite de perda de 1.200 fichas em 24 h por conta, e quem tem dívida de fichas não joga; o resto continua dispensado (§3.12.3).

**O veto do Security não foi retirado.** Ele reavalia diante desta decisão na próxima revisão prevista do lote. Até a resposta, fichas na sala ficam desligadas por padrão. C4 e C6 a C12 continuam obrigatórios.

Pedido do PO: mesa só por link ou convite, com **fichas permanentes** (as mesmas da carteira), bots para completar e sem lista pública. Entrada só por `Amigos`. Antes do contrato, S1-T4 a S1-T6 têm de responder: repasse de fichas entre amigos, compra seguida de repasse e reembolso, conluio contra bots pagos pela banca (`02` §6), limites por aparelho e rede, como mostrar bots, e o que entra nas flags do `04` A5. Tudo o que protege a mesa pública continua como está. **Bots são escolha do anfitrião** (D-314), desmarcada por padrão: sem ela, a mesa precisa de 4 pessoas; com ela, de 2. O convite por notificação (§3.11) é preso à conta convidada. O **link da sala é aberto** (D-317): quem o tem entra, mesmo sem ser amigo, o que muda o C10.

**C10 com link aberto (Security, S1-T3), exigido antes de qualquer ficha:**
1. O link só leva à espera. Sentar exige que cada pessoa confirme a entrada de 200, com participantes e opção de bots já fechados; qualquer mudança anula as confirmações.
2. O link morre quando o jogo começa.
3. C4 vale para todos, amigos ou não, por conta, par, aparelho e rede, somando todas as salas. C1 a C3, se forem ligados (D-318), valem do mesmo jeito, conferidos no banco na transação da entrada.
4. ~~Quem não é amigo do anfitrião tem regra mais dura.~~ Retirado pelo Security na reavaliação (D-334): a amizade se faz na hora. Conta salva em perfil de loja passa a valer para todos, por decisão do PO (§3.12.3).
5. Aprovação do anfitrião não conta como controle, e "mesmo aparelho" não basta sozinho.
6. Par com bloqueio não senta junto, sem revelar o motivo.
7. Teto de salas e links por anfitrião por dia, com registro de quem entrou, por qual caminho e com qual anfitrião (C7).
8. Troca de anfitrião não dá poder sobre a mesa em jogo (C9).

#### 3.10.9 Testes (o Security leva ao `04`)

| ID | O que prova |
|---|---|
| SOC-01 | Desligada: rotas `404` e `GET /api/me` igual ao de hoje |
| SOC-02 | Nick: formato, lista, reservado, formato gerado, espera, voltar a `null` |
| SOC-03 | Mesa pública: quem tem nick aparece com o nome gerado, no evento e no snapshot |
| SOC-04 | Pedir, aceitar, recusar, cancelar, remover; pedido cruzado e aceite duplo concorrentes dão uma amizade |
| SOC-05 | Bloqueio: resposta idêntica para quem foi bloqueado, em `POST` e em `GET` |
| SOC-06 | Nenhuma resposta traz `userId` nem `display_name` de outra pessoa, amiga ou não; id alheio dá o mesmo `404` |
| SOC-07 | Tetos e taxa; o teto do outro não vaza |
| SOC-08 | Conta suspensa, saindo ou excluída some e não age |
| SOC-09 | Exclusão apaga tudo de §3.10.7 e o ledger segue fechando |
| SOC-10 | Migração sobe, desce e aceita a api anterior; `limiar_app` só com os privilégios listados |
| SOC-11 | Nenhum log leva nick, código ou id de relação |
| SOC-12 | Duas trocas de nick ao mesmo tempo: uma vale, a espera fica |
| SOC-13 | Primeira leitura dupla do código, e pedido durante a troca: um código ativo |
| SOC-14 | Aceitar ao mesmo tempo que cancelar, recusar ou bloquear: um estado final |
| SOC-15 | Bloqueio dos dois lados; desbloquear um não solta o outro |
| SOC-16 | Vários aceites pela última vaga: nenhum teto estoura |
| SOC-17 | Suspender ou excluir durante pedido, aceite, denúncia ou troca de nick: nada é gravado depois; falha no meio da exclusão desfaz tudo |
| SOC-18 | Id de relação antiga não age sobre a nova; só bloqueia e denuncia por 30 dias |
| SOC-19 | Recusado ou removido que cancela e repete não gera aviso novo; quem recusou pode pedir |
| SOC-20 | Bloquear ou denunciar pedido **enviado** dá `404` e não mostra nada do outro |
| SOC-21 | Chave desligada com dados gravados: exclusão e limpeza rodam |
| SOC-22 | Muitas contas em ordens cruzadas: sem deadlock que sobre nem duplicação |
| SOC-23 | Presença só em amizade vigente; ausente em pedido, bloqueio e sala; some ao bloquear ou remover; conta não ativa some da lista; suspensa só do social mantém a presença de um amigo comum; nada em log |

#### 3.10.10 Moderação (S1-T10, SEC-S1-01, D-318)

Quem decide é o PO, na VPS, em até 2 dias. **Nenhuma rota HTTP modera.** Os comandos são SQL rodados pelo `psql` como `limiar_owner`, no modelo de `conta-suspender.sql`: o comando `compra` roda como `limiar_app`, e a api não pode ter esse poder. Roteiro: `docs/release/moderacao.md`.

| Comando (`docs/release/moderacao/`) | Faz |
|---|---|
| `listar.sql` | Denúncias abertas, da mais antiga para a mais nova; com `denuncia` ou `conta`, uma conta por dentro. Só leitura. Mostra quantas pessoas denunciaram, nunca quem |
| `decidir.sql` | `sem-acao`, `apagar-nick` ou `suspender-social` (1 a 365 dias, ou `sem-prazo`) |
| `desfazer.sql` | Desfaz uma decisão; a denúncia volta à lista se não sobrar outra nela |

- **Ensaio por padrão:** só grava com `confirmar=SIM`. Repetir a mesma decisão responde `JA DECIDIDA` e não grava; outro prazo exige desfazer antes. `sem-acao` não combina com outra decisão; as outras duas podem valer juntas.
- **Código da denúncia:** os 8 primeiros caracteres do id (o id inteiro, se dois começarem igual).
- **Apagar nick** (D-326) tira o nick atual e o anterior e **não trava**: o jogador escolhe outro na mesma hora, sem esperar o intervalo entre trocas (`nickname_next_change_at` volta a nulo), e o filtro de §3.10.2 vale no novo. Repor o mesmo nick (ignorando maiúsculas e sublinhados) dá `409 NICKNAME_NOT_ALLOWED` enquanto a decisão estiver guardada e não tiver sido desfeita. Depois da escolha, a espera normal recomeça. Desfazer devolve o nick, se o jogador ainda não escolheu outro e nenhuma outra decisão em vigor o apagou.
- **Duas denúncias contra a mesma conta:** vale o maior prazo de suspensão; desfazer uma mantém o que a outra decidiu.
- **Quantidade não pune** (decisão do PO): ninguém é suspenso só pelo número de denúncias, e palavrão não sexual no nick não é motivo de punição. A definição de nick ofensivo é a dos Termos. O filtro também recusa palavrão sexual. Se o único problema for um palavrão sexual que passou pelo filtro, a moderação pode apagar apenas o nick e o jogador pode escolher outro na hora.
- **Contestação:** 30 dias para reclamar, primeira resposta em 5 e decisão em 10, contados do e-mail.
- **Não toca** partidas, fichas, compras, itens, login nem `users.status`.

**O que a api responde**

| Quem | Resposta |
|---|---|
| Suspenso: enviar pedido, aceitar, trocar de nick (inclusive para `null`) | `403 SOCIAL_SUSPENDED`, antes de olhar o código ou o id |
| Suspenso, na sala de espera (§3.11.1) | não cria, não entra, não é convidado e sai da lista de quem está nela |
| Suspenso: ler a lista, recusar, cancelar, remover, bloquear, desbloquear, denunciar, trocar o código | como sempre |
| Quem já tem relação com o suspenso (amizade, bloqueio, pedido recebido ou histórico): remover, bloquear, desbloquear, denunciar | como com uma conta comum (SEC-S1-54) |
| Listas dos outros | ele continua em `friends` e `blocked`, igual a uma conta comum e com a mesma regra de presença; o pedido que ele enviou não aparece em `incoming` enquanto a suspensão durar |
| Os outros: aceitar ou recusar pedido dele | `404 NOT_FOUND`, como o de quem cancelou (SEC-S1-59); quando a suspensão acaba, o pedido volta, se não venceu |
| Os outros: pedido novo pelo código dele | amigo: `409 ALREADY_FRIENDS`; quem o bloqueou: `409 BLOCKED_BY_YOU`; sem relação: `202 pending` oculto, idêntico ao de conta inativa |
| Nick apagado: escolher outro | `200`, na mesma hora; `GET /api/me` traz `nickname` e `nicknameNextChangeAt` nulos |

Nas tabelas de §3.10.4 e §3.10.9, "suspenso" é a conta com `users.status` = `banned`; a suspensão só do social segue esta tabela. O prazo vence sozinho, sem tarefa agendada. As janelas de 30 dias de §3.10.4 continuam correndo durante a suspensão: a amizade e o bloqueio não vencem, então a vítima não depende delas. O app que não conhece os códigos novos os trata como erro comum.

**Banco:** `users.social_suspended_until` (`infinity` = sem prazo) guarda o efeito; a api lê e não tem `UPDATE` nele. `users.nickname_locked_until` está sem uso desde a D-326, sempre nula: fica porque a api anterior ainda a lê, e sai numa migração futura, quando o deploy não puder mais voltar a uma imagem que a use. `social_moderation` é o registro (quem, quando, motivo, prazo e efeito): só cresce, desfazer é linha nova, e um gatilho recusa editar ou apagar, até para o dono. As duas exceções: a exclusão da conta tira o nick da linha, e a limpeza diária apaga o que passou do prazo, abaixo. O `limiar_app` não lê `social_moderation` nem as visões `social_moderation_active`, `social_reports_open` e `social_moderation_expired`, e não executa `limiar_purge_moderation`: a limpeza roda com os privilégios do `limiar_owner`. Para a troca de nick, a api só pode consultar se o nick proposto foi removido por uma decisão em vigor daquela conta, por uma função que devolve verdadeiro ou falso. **Limite conhecido:** ele já tinha `UPDATE` em `users.nickname`, sem o qual ninguém troca de nick, e o banco não distingue de quem é a linha; quem garante que cada um só muda o seu é o código da api.

**Prazo de guarda (D-326):** a decisão fica enquanto a suspensão dela durar e, no mínimo, **40 dias** (30 para contestar e 10 para decidir). Vale para nick apagado, `sem-acao`, suspensão e desfazer. A denúncia e todas as linhas dela no registro formam um **caso**, que sai inteiro, na mesma transação, 40 dias depois da última linha: denúncia decidida nunca reabre e decisão desfeita nunca volta a valer (SEC-S1-57, MOD-16). Caso com linha presa por outra transação espera a limpeza seguinte. Denúncia sem decisão em vigor continua na lista até 180 dias, e nenhuma denúncia passa disso, mesmo com a suspensão valendo. Conta excluída não tem mais suspensão: só os 40 dias. O gatilho do registro recusa apagar antes dos 40 dias, até para o dono. Consequência aceita: decisão antiga some, e a reincidência só é vista dentro desse prazo.

**Aviso ao PO:** `infra/monitor/moderacao-aviso.sh`, no cron do host, de hora em hora, pelo mesmo Telegram do monitor (`integrity-watch.sh --avisar`). Só contagens. Avisa quando chega denúncia nova, quando uma passa de 36 h e, enquanto houver alguma assim, uma vez por dia.

| ID | O que prova |
|---|---|
| MOD-01 | Lista: ordem, prazo, nicks, quantas pessoas; nunca quem denunciou |
| MOD-02 | Ensaio não grava, em cada decisão e ao desfazer |
| MOD-03 | `sem-acao` fecha a denúncia sem mudar a conta; desfazer reabre |
| MOD-04 | `apagar-nick`: nick atual e anterior somem, outro na mesma hora sem a espera e com o filtro, recusa do mesmo nick enquanto a decisão valer, e volta ao desfazer |
| MOD-05 | Suspenso: o que é recusado, o que segue, e o que os outros veem |
| MOD-06 | Repetição não duplica; prazo diferente e entrada errada são recusados |
| MOD-07 | Duas denúncias contra a mesma conta |
| MOD-08 | Suspender ou apagar nick durante pedido, aceite ou troca; a mesma decisão em paralelo; recusa após limpeza da denúncia |
| MOD-09 | Exclusão da conta; decisão e denúncia saem juntas aos 40 dias, ou no fim da suspensão; denúncia aberta, aos 180 |
| MOD-10 | `limiar_app` sem nenhum desses poderes; registro que nem o dono edita |
| MOD-11 | Migrações sobem, descem e aceitam a api e os comandos anteriores; quem estava travado é solto |
| MOD-12 | Aviso: quando sai, quando cala, só contagem, canal e banco fora do ar |
| MOD-13 | Fichas, itens, sessão e `users.status` intactos |
| MOD-14 | A vítima vê o suspenso como conta comum e remove, bloqueia, desbloqueia e denuncia; aceitar ou recusar o pedido dele dá `404` até a suspensão acabar |
| MOD-15 | Fim da amizade não deixa pedido oculto que impeça readicionar, igual ao remover e ao bloquear |
| MOD-16 | Limpeza em lotes não reabre denúncia nem faz valer decisão desfeita |

### 3.11 Sala de espera, convite e push (S1, D-314)

**Situação:** contrato do lote S1, desligado por padrão; o Security revisa antes de ligar. A sala desta seção é só de **espera**: não senta ninguém, não cria mesa e não toca carteira, ledger nem escrow. Começar o jogo com fichas segue vetado (§3.10.8). Números **(provisório)** são configuração.

#### 3.11.1 Sala

- Só existe com `Social:Rooms:Enabled` (padrão `false`), além de `Social:Enabled`: ligar Amigos não liga a sala. Desligada, as rotas desta seção dão `404`.
- Criada pelo anfitrião em Amigos, com até 6 pessoas. Só fica na memória da api: reiniciar encerra as salas, e o convite responde que acabou. Uma sala por pessoa.
- **Tetos (SEC-S1-85; aprovados pelo PO em 2026-12-31):** 1.000 salas ao mesmo tempo na api (`503 ROOMS_FULL`); 50 pessoas diferentes por sala, contando quem saiu ou foi tirado (depois disso, gente nova recebe `409 ROOM_FULL` e quem já esteve ainda volta); por anfitrião, 50 salas e 100 links criados ou trocados por dia (`429 RATE_LIMITED`). O dia é uma janela de 24 h a partir do primeiro uso, guardada no banco: reiniciar a api não a zera. O link que troca sozinho com o anfitrião não conta.
- **Bots:** `fillWithBots`, escolhido pelo anfitrião numa caixa de marcar **dentro da caixa de entrada**, desmarcada por padrão. O anfitrião pode mudar enquanto a sala espera, e todos veem o valor.

| `fillWithBots` | Mínimo para começar | Quem completa |
|---|---|---|
| `false` | 4 pessoas (o mínimo da mesa, §4) | ninguém |
| `true` | 2 pessoas | bots até 4 lugares, com nomes do elenco da sala privada (C8), dentro do orçamento da banca (C5) |

- `canStart` vem do servidor. Enquanto o veto valer, ele é sempre `false`, com `startBlockedReason: "NOT_AVAILABLE"`. O contrato da partida, com os outros valores, está em §3.12.
- O anfitrião sai: os convites em aberto dele são cancelados e a sala passa a quem está nela há mais tempo, que convida os próprios amigos. Sem ninguém, ou 10 min sem atividade: acaba.
- **Atividade** é qualquer pedido de quem está na sala, inclusive ler. Vale também por pessoa: quem fica 10 min sem nenhum pedido sai, como se tivesse saído sozinho, e assim um app fechado não segura lugar nem a vez de anfitrião. `expiresAt` da sala é quando ela acaba se ninguém fizer mais nada.
- **Só Novato, com entrada de 200** (D-317): valores fixos do servidor, que a sala informa em `tier` e `buyIn`. O pedido não escolhe faixa nem valor.
- **Criar e entrar** (por link ou convite) exigem conta `active`, idade liberada no app, nick e regras aceitas.
- **Social suspenso** (§3.10.10): não cria, não entra e não é convidado. Criar, `preview`, entrar, aceitar, convidar, `options`, `link`, `link/cancel` e `kick` respondem `403 SOCIAL_SUSPENDED`, antes de olhar código ou id. `GET current` responde como quem não está em sala, `GET /api/invites` responde `[]`, e sair, recusar, silenciar e as rotas de `/api/me/push` seguem. Quem já estava na sala sai dela na leitura seguinte de qualquer pessoa, igual a quem saiu sozinho. Vale também durante uma entrada: se alguém da sala deixou de valer enquanto ela esperava as travas, essa pessoa sai primeiro, o link troca se era o anfitrião, e a entrada é conferida de novo (SEC-S1-81). Convidar um amigo suspenso responde o mesmo `202` e nada chega: ele continua na lista de amigos sem sinal (SEC-S1-54).
- Só se fica num lugar de cada vez: quem senta numa mesa pública sai da espera na leitura seguinte (P-967, §3.12.4). Vale quando a partida privada for programada; até lá, sentar não tira ninguém da espera.

#### 3.11.2 Convite

Há dois caminhos: o **link da sala**, para qualquer pessoa, e o **convite por notificação**, só para amigos.

**Link da sala (D-317)**
- `https://<site>/sala#CODIGO`, com o mesmo formato de código de §3.10.3, mais QR e digitação. Sorteado pelo servidor e independente do código de amizade. Vai no fragmento, então não chega ao log do site.
- Quem tem o link entra **sem ser amigo**. Precisa de conta ativa, idade liberada, nick e regras aceitas. Abrir o link nunca entra sozinho: o app mostra a sala e pede confirmação. Quando chega do sistema (App Links / Universal Links), segue as mesmas regras de §3.10.3 e só consulta `/preview` após o jogador tocar em **Ver sala**, para outro app não gastar o limite de tentativas da conta.
- Vale enquanto a sala existir, no máximo 60 min **(provisório)**. O anfitrião pode cancelar ou trocar o link; o antigo morre na hora, e quem já entrou fica. Troca de anfitrião troca o link: se havia um valendo, o novo anfitrião recebe outro código.
- **Lotação:** 6 pessoas, conferida pelo servidor na entrada.
- **Tirar alguém:** com link aberto, o anfitrião pode tirar uma pessoa da espera, e ela não volta àquela sala, nem por outro link.
- **Bloqueio:** quem o anfitrião bloqueou, ou tirou da sala, recebe o mesmo `404` de link vencido em `preview` e em `join`, conferido no banco e **antes** da lotação. Entre os demais vale a regra de "Pessoas na sala", abaixo.
- **Mesmo aparelho:** duas contas que dividem aparelho não ficam na mesma sala, nos dois sentidos. Contam o aparelho do **cadastro**, o de cada **sessão viva** e o da sessão do pedido (SEC-S1-80), lidos no banco na entrada e em toda leitura. Mesma rede pode. Se duas pessoas já na sala passam a dividir aparelho, sai a que chegou depois. Quem divide aparelho com alguém da sala **que o bloqueou** recebe o `404` de código inválido em `preview`, `join` e `accept`, nunca `SAME_DEVICE`, que contaria que essa pessoa está ali (SEC-S1-83).
- **Teto de entradas:** as entradas de cada conta gravam no máximo 500 encontros novos por dia, o bastante para 100 entradas em sala cheia; acima disso, entrar responde `429 RATE_LIMITED`. Só contam as entradas dela: visita recebida não gasta a cota de quem já estava na sala (SEC-S1-85). Sem ele, entrar e sair em ciclo faria o registro de `memberId` crescer sem fim.
- Código errado, vencido, cancelado ou de sala encerrada: a mesma resposta. O código nunca vai para log. Tentativas, somando `preview` e `join`: 10/min por usuário e 30/min por IP (IPv6 por /64) **(provisório)**.

**Convite por notificação**
- **Preso à conta** convidada e só entre amigos diretos do anfitrião, com amizade vigente. Vale 10 min **(provisório)** e nunca mais que a sala.
- **Aceitar só põe a pessoa na sala de espera.** Nunca senta, nunca debita, nunca confirma buy-in. Quem está numa mesa recebe o convite no app e só entra depois de sair dela.
- Desfazer amizade, bloquear, suspender ou excluir a conta cancela os convites do par. A memória não basta, porque a suspensão é feita no banco: amizade e status das duas contas são **relidos no banco** ao listar, ao aceitar e logo antes do push, com a ordem de travas de §3.10.6 (SEC-S1-49).
- **Pessoas na sala (SEC-S1-48):** por decisão do PO (D-317), quem está na sala pode não se conhecer, e todos veem nick e avatar uns dos outros. O app diz isso ao entrar e ao compartilhar o link. Por isso:
  - bloquear e denunciar (§3.10.4) aceitam também `memberId`, de quem **esteve** na sala junto comigo, por 30 dias **(provisório)**, mesmo que a pessoa saia, a sala acabe ou a api reinicie. Conta da última entrada de um dos dois. O par fica no banco e é apagado com a conta (SEC-S1-52);
  - quando entra alguém que uma pessoa da sala bloqueou, só ela é avisada, em particular (SEC-S1-53), por `blockedPresent` na sala que ela lê: quantas pessoas presentes ela bloqueou, sem dizer quais. Nas respostas dos outros o número é o deles;
  - toda rota da sala relê no banco o status da conta; membro suspenso sai da lista;
  - quem **bloqueou** alguém presente é avisado **antes** de entrar e confirma ou desiste (`409 BLOCKED_PRESENT`, sem dizer quem); quem **foi bloqueado** não percebe nada. Bloquear alguém já na sala avisa só quem bloqueou, que decide se sai.
- Quem convida vê "enviado" e, se a pessoa aceitar, ela na sala. Nunca vê recusa, silêncio, falta de permissão, nem se o push chegou. A presença do amigo é só a da lista (§3.10.4), igual com ou sem convite.
- **Contra insistência (provisório):** 1 convite em aberto por par; depois de recusa ou vencimento, 10 min até outro ao mesmo par; 3 por par por dia; 20 por anfitrião por hora. O par é de quem convida para quem é convidado, nesse sentido. Convite cancelado (o anfitrião saiu) ou aceito não abre espera; os três por dia contam só os que chegaram. Passou do limite do par, a resposta é a mesma de "enviado", e nada chega. O mesmo vale para quem já está na sala ou foi tirado dela. O limite por hora é contado **antes** de olhar o destino, inclui o pedido que deu `404` e responde `429 RATE_LIMITED`. Os limites ficam no banco, pelo **par de contas** e não pelo `friendId`: reiniciar a api ou refazer a amizade não os zera (SEC-S1-49).
- **Silenciar:** por amigo e geral, gravado no banco, lido em `GET /api/friends` (`muted` em cada amigo) e em `GET /api/me/push`, e apagado com a conta. Silenciado não gera push; o convite aparece no app sem destaque, com `muted: true`. O silêncio é de quem o pôs para a outra conta: desfazer e refazer a amizade não o tira.
- **Como o app sabe que a sala mudou:** lendo `GET current` com a tela da sala aberta, a cada `refreshAfterMs` (5.000, **provisório**; 12 leituras por minuto cabem no balde de 60). Não há evento no hub. `version` cresce a cada mudança de pessoas, anfitrião, bots ou link; na mesma `roomId`, resposta com `version` menor que a já mostrada chegou atrasada e é descartada. Nick e avatar são os do momento da leitura.
- **Sem sala ou desligado:** desligada, a rota não existe e o `404` vem **sem corpo**. Ligada e sem sala, o `404` traz `error.code = "NOT_FOUND"`. Vale para todas as rotas desta seção.

| Rota | Resposta |
|---|---|
| `POST /api/rooms/private` `{ "fillWithBots": false }` | `201` com a sala, ou `409 ALREADY_IN_ROOM`, `SEATED`, `NICKNAME_REQUIRED` ou `RULES_REQUIRED`; `429 RATE_LIMITED`; `503 ROOMS_FULL` |
| `GET /api/rooms/private/current` | a sala em que estou, ou `404 NOT_FOUND` (não estou em sala; desligado é `404` sem corpo) |
| `POST /api/rooms/private/options` `{ "fillWithBots" }` | `200` com a sala; quem não é o anfitrião, ou já não está em sala, recebe `409 NOT_HOST`, como nas outras rotas do anfitrião |
| `POST /api/rooms/private/leave` | `204`, mesmo sem sala |
| `POST /api/rooms/private/link` | `200 { "code", "expiresAt" }`: cria ou troca o link; `409 NOT_HOST`; `429 RATE_LIMITED` |
| `POST /api/rooms/private/link/cancel` | `204`; `409 NOT_HOST` |
| `POST /api/rooms/private/preview` `{ "code" }` | `200 { "fillWithBots", "members": 3, "expiresAt" }` (`expiresAt` é o do link), sem nick de ninguém; `404 NOT_FOUND` |
| `POST /api/rooms/private/join` `{ "code", "confirmBlocked": false }` | `200` com a sala; `404 NOT_FOUND`; `409 ROOM_FULL`, `SEATED`, `ALREADY_IN_ROOM`, `NICKNAME_REQUIRED`, `RULES_REQUIRED`, `SAME_DEVICE` ou `BLOCKED_PRESENT`; `429 RATE_LIMITED` |
| `POST /api/rooms/private/kick` `{ "memberId" }` | `204`; `409 NOT_HOST`; `404 NOT_FOUND` |
| `POST /api/rooms/private/invites` `{ "friendId" }` | `202 { "status": "sent" }`; `404 NOT_FOUND` (não é amigo meu), `409 NOT_HOST`, `409 ROOM_FULL`, `429 RATE_LIMITED` |
| `GET /api/invites` | `[{ "inviteId", "hostNickname", "avatarSku", "fillWithBots", "expiresAt", "muted" }]` |
| `POST /api/invites/accept` `{ "inviteId", "confirmBlocked": false }` | `200` com a sala, `404 NOT_FOUND` (acabou, venceu ou não é meu), `409 SEATED`, `ALREADY_IN_ROOM`, `NICKNAME_REQUIRED`, `RULES_REQUIRED`, `ROOM_FULL`, `SAME_DEVICE` ou `BLOCKED_PRESENT`; `429 RATE_LIMITED` |
| `POST /api/invites/decline` `{ "inviteId" }` | `204`, haja convite ou não; só muda convite em aberto que é meu |
| `POST /api/friends/mute` `{ "friendId", "muted" }` | `204`; `404 NOT_FOUND` |
| `GET /api/me/push` | `{ "invitesEnabled", "showNickname" }`: o silêncio geral da conta e se a notificação que ela recebe mostra o nick |
| `PUT /api/me/push/invites` `{ "invitesEnabled", "showNickname" }` | `204` |
| `PUT /api/me/push` `{ "platform", "environment", "token" }` | `204` (liga este aparelho à conta); `environment` é `production` ou `sandbox`, e `sandbox` só no iOS |
| `POST /api/me/push/remove` `{ "token" }` | `204`, haja token ou não; só apaga o que é da própria conta |

Em todas, conta que não está `active` recebe `401`, conferido no banco (SEC-S1-84). Conta presa por outra operação por mais de 2 s responde `503 ROOM_BUSY`: nada mudou, e o app pode repetir.

Taxa **(provisório)**: rotas de sala e convite no balde `social-api`, 60/min por usuário; as que gravam em `/api/me/push`, 10/min por usuário, em balde próprio. O `GlobalLimiter` é um só por aplicação: limite novo é encadeado ao existente, nunca definido de novo.

Sala: `{ "roomId", "youAreHost", "fillWithBots", "minHumans", "canStart", "startBlockedReason", "members": [{ "memberId", "nickname", "avatarSku", "isHost" }], "expiresAt", "yourMemberId", "version", "refreshAfterMs", "blockedPresent", "link", "tier", "buyIn" }`. `memberId` vale só naquela sala e é o mesmo para todos nela; `yourMemberId` diz qual é o de quem lê. `link` é `{ "code", "expiresAt" }` com o link que está valendo, **só para o anfitrião**; para os outros é sempre `null`, haja link ou não. `startBlockedReason`, `nickname` e `link` podem ser `null`.

#### 3.11.3 Push

- **Sem pacote no app nem no servidor quando der:** o iOS usa a APNs direto (o servidor assina ES256 com a biblioteca padrão), sem Firebase no iPhone. O Android só recebe push pelo Firebase Cloud Messaging, então precisa da biblioteca nativa `firebase-messaging`, por canal próprio e sem Analytics. Ela entra só na task do Android, com licença e versão conferidas.
- **Texto da notificação (D-320):** "Corvo_Azul te chamou para jogar", com o nick de quem convida, lido no banco no envio. Quem **recebe** pode esconder o nick nas configurações (`showNickname`, padrão `true`), porque a tela bloqueada é vista por outros; escondido, ou sem nick, o texto é "Um amigo te chamou para jogar". Nunca foto, sala, faixa ou valor. Os dados da carga continuam só `type` e `inviteId`; o nick vai apenas no texto, passa pela Apple e pelo Google (a Política de Privacidade declara) e nunca vai para log. O app abre, passa pela checagem de idade e pela sessão, busca o convite e mostra **ACEITAR** ou **AGORA NÃO**. Tocar na notificação não aceita.
- **O app é a fonte.** Push é só aviso: sem permissão, atrasado ou perdido, o convite está em `GET /api/invites`, lido ao abrir, ao voltar ao app e na tela Amigos. Convite vencido mostra "Este convite acabou".
- **Permissão** (Android 13+ e iOS) pedida só depois de um toque do jogador em "avisar quando um amigo me chamar", com explicação antes. Nunca na abertura. Recusou: não se pede de novo sozinho; há atalho para os ajustes do sistema.
- **Token do aparelho:** no máximo 5 por conta **(provisório)**, e o novo tira o usado há mais tempo (SEC-S1-50); um dono por vez (outra conta no aparelho o toma), apagado ao sair, trocar ou excluir a conta, quando a loja diz que ele não existe mais, e com 60 dias sem uso **(provisório)**. Nunca vai para log. Aviso de token inválido só apaga se a conta e o registro ainda forem os do envio; no `410` da Apple, só se o registro for anterior ao horário que ela informa. O registro é de **um aparelho da conta**: sai também quando a sessão daquele aparelho termina (troca de conta, 6º aparelho ou reuso de refresh).
- **Envio:** validade igual à do convite, sem reenvio depois de vencido, no máximo 2 tentativas, prazo curto e fora do caminho do pedido. Provedor fora do ar não muda a resposta a quem convida. Um push por convite, agrupado por sala. Fila e vagas separadas por provedor, para um fora do ar não atrasar o outro (SEC-S1-45). Falha e descarte são contados por provedor e por código de uma lista fixa, sem corpo, URL ou token (SEC-S1-46).
- **Só convite.** Push de propaganda, de "sentimos sua falta" ou de compra não existe.

#### 3.11.4 Chaves e dados

`Push:Enabled` (padrão `false`), `Push:Apple` e `Push:Fcm` (vazio = canal fechado; pela metade = a partida falha, como em §3.9.13). Fora de produção, `Push:DryRun` valida e não entrega. Chaves só pelo ambiente. `Social:Rooms:Enabled` sem `Social:Enabled` não liga nada.

| Tabela | Guarda | Sai |
|---|---|---|
| `room_encounters` | dono, `memberId`, a outra pessoa, se foi o dono quem entrou, prazo | 30 dias, exclusão de um dos dois |
| `room_invites` | sala, quem convida, quem é convidado, se chegou, desfecho e prazos; nenhum nome | 24 h depois de criado, exclusão de um dos dois |
| `room_quotas` | por conta: quantas salas e links no dia | 24 h depois do primeiro uso, exclusão |
| `social_mutes` | quem silenciou e quem | ao tirar o silêncio, exclusão de um dos dois |
| `push_preferences` | silêncio geral e `showNickname` | exclusão |
| `push_devices` | conta, plataforma, ambiente, token e o hash dele, aparelho da sessão, último uso | troca, saída, prazo e exclusão |

O `limiar_app` lê, grava e apaga só o que o código usa (`infra/postgres/grants.sql`); não apaga encontro nem convite. Exclusão e limpeza diária rodam com as chaves desligadas. Entrar na sala trava as contas presentes e a que entra em ordem de id, relê status, bloqueios e aparelhos e só então grava. **Travas na memória (SEC-S1-82):** uma por sala, segurada durante o banco, e nenhum pedido segura a de duas salas; o que é comum a todas (índices, tetos) fica numa trava à parte, sem espera dentro. Uma conta presa no banco só atrasa a própria sala, por até 2 s. O push lê o convite sem esperar sala nenhuma, 4 por vez e com até 500 convites pendentes; acima disso a notificação é descartada e o convite continua no app. Token: Android de 1 a 4.096 caracteres visíveis de ASCII; iOS de 64 a 200 dígitos hexadecimais, em número par. Política de Privacidade e formulários das lojas passam a declarar o token e o envio a Apple e Google.

#### 3.11.5 Testes

| ID | O que prova |
|---|---|
| INV-S01 | Convite por notificação só entre amigos vigentes; `inviteId` de outro dá `404` |
| INV-S02 | Aceitar nunca muda carteira, escrow, ledger, assento nem fila |
| INV-S03 | Recusa, silêncio, limite do par, sem permissão e provedor fora: a mesma resposta a quem convida |
| INV-S04 | Bloquear, remover, suspender ou excluir cancela o convite, inclusive ao mesmo tempo que o aceite; recusar e aceitar juntos têm um só desfecho; conta não ativa não recusa |
| INV-S05 | Limites por par e por anfitrião, e vencimento pelo relógio do servidor |
| INV-S06 | `fillWithBots` nasce `false`, só o anfitrião muda, `minHumans` 4 ou 2, `canStart` sempre `false` com a partida privada desligada (ligada, PRV-01 a PRV-30) |
| INV-S07 | Reinício: sala some, o convite diz que acabou e os limites do par continuam |
| INV-S08 | Bloqueado presente: só quem bloqueou é avisado, antes de entrar; `memberId` bloqueia e denuncia por 30 dias, também depois de sair e de reiniciar a api; de quem nunca esteve comigo dá `404` |
| INV-S09 | Suspensão ou bloqueio direto no banco: o convite some da lista, não é aceito e não gera push |
| INV-S10 | Link: não amigo entra só com confirmação, nick e regras; vencido, trocado, cancelado, errado e bloqueado pelo anfitrião dão o mesmo `404`; entradas ao mesmo tempo não passam de 6 |
| INV-S11 | Tirado pelo anfitrião não volta por link nem convite; duas contas no mesmo aparelho não ficam na mesma sala; mesma rede fica; o aparelho do cadastro e o das sessões vivas contam |
| INV-S12 | Anfitrião ou membro suspenso, banido ou excluído durante uma entrada sai antes dela, e o link antigo morre; uma sala presa no banco não atrasa as outras |
| INV-S13 | Tetos de salas, de pessoas por sala e de salas e links por dia, este depois de reiniciar; visita não gasta a cota de encontros de quem recebe |
| PUSH-01 | Dados só com `type` e `inviteId`; texto com o nick, ou genérico quando quem recebe escondeu ou não há nick; validade certa, nos dois provedores |
| PUSH-02 | Token inválido é apagado; `429` e `5xx` tentam no máximo 2 vezes e param no vencimento |
| PUSH-03 | Desligado, sem chave ou `DryRun`: nada sai; pela metade: a partida falha |
| PUSH-04 | Token, chave e `inviteId` fora de log e de exceção |
| PUSH-05 | Teto de aparelhos; ambiente validado; `remove` de token alheio não apaga; token troca de dono com a conta; sai na exclusão, na troca e no prazo |
| PUSH-06 | App: tocar na notificação não aceita; carga hostil é ignorada; sem permissão, o convite aparece |

### 3.12 Partida privada com fichas (S1-T7, D-334)

**Situação:** contrato, sem código. Desligada por padrão (`Social:PrivateTables:Enabled = false`) e **vetada pelo Security**. Com ela ligada, a api só sobe em `Development` ou `Staging`; em `Production`, em qualquer outro nome de ambiente ou com qualquer valor preenchido em `Purchases:Google:*` ou `Purchases:Apple:*`, recusa subir (§3.12.11). O que falta para ligar a jogadores está em §3.12.11. Números **(provisório)** são configuração.

**Em uma frase:** quem está na sala de espera confirma a entrada de 200, a mesa nasce com essas pessoas, joga pelas regras de sempre (`01`) e, no fim, as fichas voltam para a carteira e as pessoas para a sala.

Reaproveita o `TableActor`, o Matchmaker, o escrow, o ledger e o `Projector` da mesa pública. Não há motor, moeda, evento de hub nem dependência nova, e `protocolVersion` segue **1**.

#### 3.12.1 Fases da sala

| `phase` | O que é | Sai para |
|---|---|---|
| `waiting` | A espera de §3.11 | `confirming`: o anfitrião toca em Começar |
| `confirming` | Pessoas e bots congelados, cada um decide. Dura até 45 s **(provisório)** | `starting`: todos confirmaram · `waiting`: alguém recusou, algo mudou ou o prazo venceu |
| `starting` | O servidor debita e senta. Dura o tempo do banco, em geral menos de 1 s | `playing`: todos sentados · `waiting`: a entrada foi recusada e ninguém pagou |
| `playing` | A mesa existe | `waiting`: a mesa encerrou |

**Nenhuma ficha se move em `waiting` nem em `confirming`.** Ninguém é debitado sem o próprio toque que confirma a entrada daquela rodada.

#### 3.12.2 Começar

1. **Quem pode:** só o anfitrião da sala, com `canStart: true`. `canStart` pede: recurso ligado e não parado (§3.12.7), sem drain, fase `waiting` e pessoas suficientes (4 sem bots, 2 com bots).
2. **O toque do anfitrião** abre, no app, a mesma janela que os outros vão ver: entrada de 200 fichas, quem joga, se há bots. Confirmar manda `start { version }`, e **isso já é a confirmação dele**. `version` diferente da atual dá `409 ROOM_CHANGED`: ele confirmaria uma lista que não viu.
3. **Releitura no banco**, com a sala segurada e as contas travadas em ordem de id (§3.11.4). Quem deixou de valer (conta, suspensão social, nick, regras, aparelho em comum) sai da sala, como em toda leitura, e a resposta é `409 ROOM_CHANGED`. Par com bloqueio, em qualquer sentido e entre quaisquer pessoas: `409 START_FAILED`, o mesmo código e texto de qualquer outra recusa do grupo, sem dizer quem nem por quê (SEC-S1-172). Quem bloqueou já vê o próprio aviso em `blockedPresent`.
4. **Rodada aberta:** o servidor sorteia o `startId` (uuid) e fixa pessoas, `fillWithBots`, entrada de 200 e `deadline`. `refreshAfterMs` cai para 2.000 durante `confirming` e `starting`.
5. **Cada pessoa confirma** com `start/confirm { startId }`. O servidor confere que ela tem 200, que não está sentada nem na fila e que passa na conferência de §3.12.3 (conta salva, sem dívida, dentro do limite de perda). Recusa vai **só a ela**; a rodada segue até o prazo, e ela pode tentar de novo. "Agora não" manda `start/cancel` e encerra a rodada para todos. O `startId` basta, sem `version`: ele nasce com uma versão da sala e morre com qualquer mudança, e exigir a versão faria duas confirmações simultâneas se recusarem.
6. **Última confirmação:** passa a `starting`, uma vez só por `startId`. Daí o começo não depende de app nenhum.
7. **O Matchmaker recebe um pedido só** e o trata inteiro antes do próximo:
   1. Confere, sem debitar, que ninguém está sentado, reservado, em quarentena ou na fila, que ninguém divide aparelho, que há vaga (`MaxTables`), que o recurso não está parado, que a trava de instância é desta api e que o id da mesa é novo. Escrow órfão de mesa morta é devolvido antes, como hoje (P-402). Alguma falha: recusa, sem lançamento.
   2. Cria a mesa marcada como privada, com `TableConfig(10, 200, 200)` e o **início segurado**, e reserva os assentos na ordem da sala. A trava é própria da mesa privada e **não tem prazo**: o `Hold` de hoje (`BotSwapHoldMs`) se solta sozinho em 3 s, e um banco lento começaria a mão pela metade. Só o Matchmaker a solta, no passo 6, ou a mesa é encerrada.
   3. **Debita todos numa transação só** (§3.12.3): ou saem 200 de cada um, ou de ninguém.
   4. Só depois do commit senta todos, pelo `SitAsync` de sempre, que continua com um chamador só (P-68). Nunca existe rota de "entrar na mesa X".
   5. Com `fillWithBots`, senta bots até 4 lugares, 200 cada, da banca.
   6. Solta o início. A primeira mão começa com todos à mesa, sem esperar a conexão de ninguém: quem demora a abrir o app entra no relógio e no AFK normais.
8. **A trava da sala não fica segurada enquanto o Matchmaker trabalha:** a fase `starting` é que impede mudança. Ler continua respondendo.

**Falha no meio**

| Falha | Efeito |
|---|---|
| Recusa de qualquer pessoa na transação (saldo, conta, bloqueio, aparelho, conferência) | rollback: **nenhum lançamento de ninguém**. A mesa some e a sala volta a `waiting` |
| Banco sem resposta no commit (pode ter debitado ou não) | ninguém senta. **Cada assento** vai para a quarentena que já existe (§5 regra 7), com o próprio `revert:{chave}`, fora do laço, até resolver. A sala volta logo a `waiting`, com `START_FAILED` para todos |
| Mesa não respondeu depois do débito | nenhuma mão começou: quem sentou sai com 200 e quem não sentou é estornado |
| Bot inicial não pôde sentar | não derruba o começo; vale a regra dos 15 s (§3.12.5) |

**Enquanto o estorno não resolve:** a mesa continua no Matchmaker, fechada e sem jogo, com os assentos em quarentena. Assim `QuarantinedSeats` e `LongHeldSeats` a contam como hoje, o id segue em `_ownTables` e a devolução de órfão (P-402) não a toca. As contas desses assentos não entram em mesa nenhuma, pública ou privada, até o próprio estorno terminar; um começo novo com uma delas dá `START_FAILED` a todos. A mesa some quando o último assento resolve.

**Por que o estorno por assento basta:** o débito toma a chave de todos antes de gravar. Se ele gravou, cada estorno devolve 200. Se ainda não chegou, o primeiro estorno deixa a recusa gravada na chave, e o débito atrasado, ao achar **uma** chave já usada, recusa o grupo inteiro.

| Exemplo (4 pessoas) | A | B | C | D | Resultado |
|---|---:|---:|---:|---:|---|
| Antes | 1.150 | 200 | 900 | 200 | todos confirmaram |
| D compra um item de 200 na loja | 1.150 | 200 | 900 | 0 | a confirmação não reserva saldo |
| Transação | recusada | recusada | recusada | recusada | D não tem 200 |
| Depois | 1.150 | 200 | 900 | 0 | 0 linhas no ledger da mesa. D lê "você não tem 200 fichas"; os outros, "não deu para começar" |

**Toques repetidos e corridas**

| Situação | Resposta |
|---|---|
| Começar de novo em `confirming` (mesmo anfitrião) | `200` com a mesma rodada |
| Confirmar de novo o mesmo `startId` | `200`, sem efeito |
| Confirmar `startId` vencido, cancelado ou de outra sala | `409 START_OVER` |
| Cancelar depois de `starting`, ou rodada que já acabou | `204`, sem efeito. A confirmação não volta atrás depois que o débito começou |
| Sair, tirar alguém, mudar os bots, perder alguém na releitura, inatividade ou trocar de anfitrião em `confirming` | vale na hora e **anula todas as confirmações** |
| Entrar, aceitar convite, convidar ou criar, trocar e cancelar link em `confirming` ou `starting` | `503 ROOM_BUSY`, sem efeito. Assim quem tem o link não derruba a rodada. O `404` de tirado ou bloqueado continua vindo antes |
| Sair, tirar ou mudar os bots em `starting` | `503 ROOM_BUSY`, sem efeito |
| Bloquear, suspender ou excluir ao mesmo tempo que o débito | as duas transações travam as contas em ordem de id: quem grava antes vale. Bloqueio antes do débito recusa o começo; depois, vale como durante o jogo (§3.12.5) |
| Convidado (conta não salva), com dívida ou no limite de perda | **cria, entra e espera na sala normalmente**, e é avisado desde a entrada (`yourEntry`). Só é barrado ao confirmar; se é o anfitrião, ao tocar em Começar. Salvar a conta dali resolve na leitura seguinte, sem anular a rodada |
| App sem esta tela | nunca confirma; a rodada vence e ninguém é debitado |

**Como cada app descobre a mesa.** Ao sentar, o servidor já manda o `TableSnapshot` à conexão da pessoa (§3.1), e o app abre a mesa com ele em qualquer tela. Reserva: `GET current` com `phase: "playing"` e `match.seated: true` faz o app pedir `Resync` do `match.tableId`; `GET /api/me` (`seatedTableId`) já responde o mesmo. Quem estava com o app fechado encontra a mesa ao abrir, e até lá valem o tempo e o AFK de sempre.

#### 3.12.3 Transação da entrada e conferência única

Toda ficha que entra numa mesa privada passa por **um só ponto**, dentro da transação do ledger que debita. Dois usos: a entrada do grupo e a recompra de uma pessoa.

1. **Travas**, sempre nesta ordem, a mesma de hoje no `LedgerService`:

   | | Entrada do grupo | Recompra |
   |---|---|---|
   | Chaves de idempotência | as de todos, por assento crescente | a da recompra |
   | `users`, `FOR SHARE` | todos, por `id` crescente | só quem recompra |
   | Assento | os da mesa nova, crescente | o dela |
   | `wallets`, `FOR UPDATE` | todas, por `user_id` crescente | a dela |

   O estorno de cada assento toma só as duas chaves dele, a original e depois a `revert:`, como hoje. Na recompra, os outros da mesa são **lidos sem trava**; aparelho que mude ao mesmo tempo cai na conferência de 30 s.
2. **Conferência** (`IPrivateEntryGate`), com a conexão e a transação do ledger, **depois de todas as travas** e antes de gravar. Ela só lê: **não trava linha nenhuma**, nem de `purchases`, que se trava depois da carteira (§5.2). Por ler com a carteira já travada, não perde compra nem reembolso que termine ao mesmo tempo. Responde "pode", a recusa de **uma** pessoa ou a recusa **do grupo**. Sem implementação registrada, recusa tudo.

   | Condição | Entrada do grupo | Recompra | De quem é a recusa |
   |---|---|---|---|
   | Conta `active`, sem suspensão social, com nick e regras aceitas | sim | sim | da pessoa |
   | Aparelho (cadastro, sessões vivas e o da confirmação) diferente do de todos os outros da mesa | sim | sim | do grupo; na recompra, da pessoa |
   | Nenhum bloqueio entre nenhum par | sim | não | **do grupo** |
   | Conta salva no Google ou na Apple (linha em `auth_identities`) | sim | sim | da pessoa: `STORE_ACCOUNT_REQUIRED` |
   | Sem dívida de fichas (`purchases.debt` e `swap_debt`, a mesma soma de §3.9) | sim | sim | da pessoa: `CHIP_DEBT` |
   | Perda na sala de amigos dentro do limite | sim | sim | da pessoa: `PRIVATE_LOSS_LIMIT` |

   A recusa do grupo vem antes das da pessoa, e estas saem na ordem da tabela, com o saldo por último; as de conta, suspensão e nick usam `ENTRY_NOT_ALLOWED`, sem motivo. Havendo mais de uma pessoa recusada, vale a primeira na ordem da sala. Ficha comprada **vale na hora**: nada aqui olha de onde veio a ficha.

3. **Registro:** na entrada, grava `private_table_entries` (§3.12.8). Mesma transação, então partida sem registro não existe, e começo recusado não deixa linha. Um débito gravado e depois estornado deixa a linha de uma mesa sem mãos, que os sinais ignoram.
4. **Débito e escrow** de cada pessoa, com a chave `buyin:{mesa}:{assento}:{startId}`; na recompra, a chave de hoje. Saldo menor que o valor recusa o grupo inteiro.

A conferência também roda ao ler a sala (`yourEntry`, §3.12.10) e em `start/confirm`, só para avisar cedo. **Quem decide é a da transação.**

**Limite de perda (decisão do PO, 2027-01-01).** Cada conta perde no máximo **1.200 fichas em 24 h** na sala de amigos (`DailyLossLimit`), somando todas as salas.

- **A conta é por partida inteira:** tudo o que a pessoa pagou naquela mesa (entrada, complemento e recompra) menos tudo o que voltou dela (saída, estorno e devolução por queda). Sai do `chip_ledger`, por `ref_id` = mesa.
- **Uma partida conta desde a entrada até 24 h depois que a pessoa saiu da mesa.** Enquanto está sentada, tudo o que pagou conta como perdido. Sair da janela leva a entrada e o retorno juntos.
- **A hora da saída** é a do `wallet_operations` (`cashout` ou `crash`), que grava também a saída com 0 fichas; o `chip_ledger` não grava. Vale o relógio do banco.
- **Regra:** recusa se `máx(0, soma das partidas) + valor novo > 1.200`. Só é olhada quando ficha entra. No meio da mão nunca para nada: quem não pode recomprar sai com o que tem.
- **Por que não somar lançamento por lançamento:** uma entrada de 25 h atrás com retorno de 1 h atrás contaria só o retorno, e daria margem que não existe.
- **`retryAt`:** o primeiro momento em que a entrada de 200 volta a caber, se a pessoa não jogar mais nada na sala de amigos. O servidor tira as partidas da soma na ordem em que vencem e para na primeira que resolve. Vai na recusa da entrada; na recompra não, porque a janela é de 10 s.

| Caso | Conta | Resultado |
|---|---|---|
| 6 entradas perdidas, saídas às 10:00, 10:30, 11:00, 11:30, 12:00 e 12:30. Às 13:00 tenta a 7ª | 1.200 + 200 = 1.400 | recusa, `retryAt` 10:00 do dia seguinte (aí 1.000 + 200 = 1.200, cabe) |
| Perdeu 4 entradas (800) e ganhou uma partida: pagou 200, recebeu 500 | 800 − 300 = 500 | o ganho devolve 300 de margem: cabem mais 3 entradas; a 4ª daria 1.300 |
| Só ganhou: +500 no dia | máx(0, −500) = 0 | entra. Pode perder 1.700 dali em diante e ainda fica 1.200 abaixo no total |
| Perdeu 1.000, começo debitado e estornado | 1.000 + 200 − 200 = 1.000 | a próxima entrada cabe: 1.200 |
| Entrada antiga, retorno na janela: entrou ontem às 09:00, saiu às 11:00 com 700. Hoje às 10:00 | −500, inteira | às 11:00 a partida sai inteira, e a margem dela também |
| Entrada antiga, perda na janela: entrou ontem às 09:00, saiu às 11:00 com 0. Hoje às 10:00 | 200, inteira | ainda conta, embora a entrada tenha 25 h; sai às 11:00 |
| Perdeu 1.200 até 23:50 e tenta às 00:10 | 1.200 + 200 | recusa: a janela não vira à meia-noite |
| Perda de 1.000 e duas recompras de 200 ao mesmo tempo, de dois aparelhos | a trava da carteira põe uma depois da outra | a 1ª grava (1.200); a 2ª vê 1.400 e é recusada, sem débito |
| Queda na mão 7: pagou 200, tinha 90 no fim da mão 6 | 200 − 90 = 110 | conta 110 até 24 h depois da devolução |
| Estorno ainda sem resposta do banco | 200 pagos contam | a conta já não entra em mesa nenhuma até resolver; resolvido, conta 0 |
| Conta excluída sentada com 150, de 200 | 200 − 150 = 50 | as linhas ficam com o id aleatório. Conta nova tem o próprio limite, começa sem bônus se o perfil da loja já o usou (§3.8) e também precisa estar salva |

**Recusa do grupo nunca aponta ninguém** (SEC-S1-172): bloqueio ou aparelho em comum dão `START_FAILED` a **todos**, inclusive aos envolvidos. Quem divide aparelho sai da sala na leitura seguinte, como na espera.

**Interfaces entre a S1-T7a e a S1-T7b** (1º commit da T7a; os nomes valem, o resto é de quem programa):

| Peça | O que faz |
|---|---|
| `IPrivateEntryGate.CheckStartAsync(conn, tx, start)` | Entrada do grupo: confere e grava `private_table_entries`. Devolve `null` ou `PrivateEntryRefusal` |
| `IPrivateEntryGate.CheckRebuyAsync(conn, tx, tableId, userId, amount)` | Recompra: só confere |
| `PrivateEntryRefusal(Guid? Account, string Code, DateTimeOffset? RetryAt)` | `Account` nulo = recusa do grupo; `Code` e `RetryAt` só vão à pessoa. `RetryAt` só em `PRIVATE_LOSS_LIMIT` na entrada |
| `PrivateStart` | `StartId`, mesa, anfitrião, `FillWithBots` e, na ordem da sala: conta, nick, caminho de entrada, aparelho e rede |
| `IPrivateTables` | `StartAsync(PrivateStart)`, `RemoveAfterHandAsync(tableId, userId)`, `StopAsync()`, `Resume()`, `Status` e o aviso de fim `Ended(tableId, motivo, devolvido por conta)`, que não bloqueia o Matchmaker |
| `PrivateTableOptions` | `MaxTables`, `StallSeconds`, `MaxBotReplacements`. A T7b o registra só com a chave ligada; sem ele, `StartAsync` recusa tudo |

#### 3.12.4 Sala de espera e mesa pública (P-967)

**Uma coisa de cada vez.**
- Sentou na mesa pública: a pessoa sai da sala na leitura seguinte de qualquer um, como quem sai sozinho. Se era o anfitrião, a sala passa adiante; se havia rodada, ela é anulada. O aviso dela é `LEFT_FOR_TABLE`.
- Só na fila pública: continua na sala, mas confirmar dá `409 SEATED`.
- Sentou ou entrou na fila entre confirmar e debitar: o Matchmaker, que é um laço só, vê antes do primeiro débito e recusa o começo para todos, sem débito.
- Na partida privada, `JoinMatchmaking` dá `ALREADY_SEATED`, e criar, entrar ou aceitar outra sala dá `409 ALREADY_IN_ROOM` ou `SEATED`.
- Por baixo disso, `ux_escrow_user` (§5) impede no banco duas mesas para a mesma conta.

#### 3.12.5 Durante a partida

**Ninguém entra no meio.** O link morre quando a fase vira `playing`, e os convites em aberto são cancelados. Entrar, convidar, criar link e mudar os bots ficam fechados (`409 MATCH_IN_PROGRESS`) até a partida acabar. Quem saiu da mesa também só volta na próxima.

| Situação | O que acontece | Exemplo |
|---|---|---|
| Sair | As regras de `01` §8, sem mudança: agora (desiste da mão) ou ao fim dela. A pessoa volta à sala, que mostra "partida em andamento" | C tem 200, pôs 10 de ante e 30 de aposta e sai: recebe 160; os 40 ficam no pote |
| Conexão cai | O assento fica, o tempo corre e a volta traz o snapshot | — |
| AFK | 2 ações automáticas seguidas tiram da mesa, com o que sobrou | tinha 150 depois do pote: recebe 150 |
| Ficar sem fichas | Recompra em 10 s, por toque, de **exatamente 200**, se couber no limite de perda (§3.12.3). Sem ela, sai da mesa e fica na sala | carteira 700 → 500, mesa 0 → 200 |
| Completar o stack | Só entre mãos e só até 200 (`200 − stack`) | com 150, só aceita 50; 60 dá `INVALID_AMOUNT` |
| Anfitrião sai da mesa | O jogo segue. Anfitrião não tem poder nenhum sobre a mesa: nem aposta, nem tempo, nem quem fica. Se sair da sala, ela passa adiante como na espera | — |
| Anfitrião quer tirar alguém | **Só na sala de espera** (C9): antes de começar e depois que a partida acaba. Em `playing`, `kick` dá `409 MATCH_IN_PROGRESS`, também contra quem já saiu da mesa | — |
| Bloquear alguém | Não tira ninguém nem avisa. O par não começa outra partida junto | — |
| Suspensão social, conta banida ou nick apagado pela moderação | Conferidos no banco a cada 30 s **(provisório)**: a pessoa termina a mão, recebe o stack todo, sai da mesa e não volta à sala. Não recompra. Conta banida continua perdendo a conexão em até 15 s, como hoje | com 260: recebe 260 |
| Exclusão da conta | O fluxo de §3.8.6, sem mudança: desiste da mão na hora e o resto volta antes de apagar | — |
| Duas contas no mesmo aparelho, descobertas no meio | Na mesma conferência de 30 s, sai no fim da mão a que **chegou depois** na sala, com o stack. Quem sai por isso lê só "você saiu da mesa" | A chegou antes de D: D sai com 190 |
| Sair **da sala** ainda sentado | `409 SEATED`: primeiro se sai da mesa | — |

Saída decidida pelo servidor é uma marca do ator da mesa, separada de `LeaveAfterHand`: a pessoa não a desfaz, e ela nunca tira ficha já apostada nem muda a mão. **Sem mão em curso** (`WaitingForPlayers`, inclusive nos 10 s da recompra de outro), a pessoa sai **na hora**, com o stack todo. Durante a mão ou no resultado dela, sai antes da limpeza, junto com as saídas marcadas, e não joga a seguinte.

**Quando a partida acaba.** Ao fim de cada mão e a cada saída fora de mão, o servidor olha quem ainda está sentado. Pessoa nos 10 s da recompra conta; bot sem fichas não conta e sai.

| Situação, nesta ordem | Decisão |
|---|---|
| Recurso parado, drain ou mesa suspensa | acaba no fim da mão (§3.12.7, §7, `04` A7) |
| Menos de 2 pessoas | acaba. Nunca se joga só contra bots |
| 4 lugares ocupados ou mais | segue |
| Menos de 4, com bots ligados e **cota de bots suficiente** para completar 4 (§3.12.6) | entram bots novos até 4, entre mãos, e segue |
| Menos de 4 em qualquer outro caso (bots desligados, ou cota gasta) | acaba |
| 15 s **(provisório)** sem conseguir começar uma mão (recompra que não veio, bot que não pôde sentar) | acaba |

Acabar é o `DrainAsync` daquela mesa: a mão em curso termina, todos recebem o stack pelo cash-out normal e a mesa some. A sala volta a `waiting` com quem ainda está nela, **sem link** (o anfitrião cria outro). Para jogar de novo, todos confirmam outra vez. Os convites não voltam, e os 10 min de atividade recomeçam. Enquanto há partida a sala não expira, e estar sentado conta como atividade.

- **Ex. sem bots:** A 300, B 170, C 200 e D 130 (800 no total). D sai. Restam 3 pessoas: a partida acaba e a carteira de A recebe 300, a de B 170 e a de C 200.
- **Ex. com bots:** A, B, C e 1 bot. C sai com 250. Um bot entra com 200 da banca e seguem 2 pessoas e 2 bots. B sai: resta 1 pessoa, a partida acaba, A recebe o stack e o dos bots volta à banca.
- **Ex. bot quebrado:** A 430, B 170, um bot com 200 e outro com 0 (800 no total). O quebrado sai e entra um bot novo, com outro nome e 200 da banca: 1.000 na mesa, 3 bots usados de 4.
- **Ex. cota gasta:** na mesma partida, outro bot quebra e é trocado: 1.200 na mesa, 4 bots usados de 4. Quebra mais um, com A em 720, B em 280 e o último bot com 200. Não há mais troca: a partida acaba, e as carteiras de A e B recebem 720 e 280. A banca pôs 800 e recebeu 200: perdeu 600, o que A (+520) e B (+80) ganharam.

#### 3.12.6 Bots e nomes (C8)

- Só com `fillWithBots`, só para completar **4 lugares**, no começo, quando alguém sai e quando um bot quebra. Logo, nunca mais de 2 sentados ao mesmo tempo. Com 4 pessoas ou mais, nenhum. Sem a caixa marcada, nunca.
- Jogam como na mesa pública (`01` §9), mas entram com 200 e **não recompram** (a regra dos 30% de `02` §6 não vale aqui).
- **Cota por partida:** `2 + MaxBotReplacements` bots no total, contando os do começo, os que entram no lugar de pessoa e os que trocam bot quebrado. Padrão 2 trocas: **até 4 bots, 800 fichas da banca por partida**. Aceita de 0 a 4 (até 6 bots, 1.200 fichas); fora disso a api não sobe.
- **Bot quebrado** sai assim que a mão é limpa, sem esperar os 10 s da recompra. O novo entra entre mãos, com 200, `playerId` novo e nome novo.
- Ledger da banca sem mudança: `botbuyin:` e cash-out em `house_ledger`, com `ref_id` = mesa. O resultado das mesas privadas é medido à parte (§3.12.8). Teto por dia continua dispensado (C5, D-318).
- **Nomes:** os 50 do elenco do Game Designer, em `Social/PrivateBotNames.cs`, nunca os 300 da mesa pública. A cada partida o servidor embaralha (CSPRNG) os que não se parecem com o nick de ninguém da sala, pela mesma chave de semelhança do filtro de nick, e usa um por bot, sem repetir na partida, nem o de um bot que já saiu. A comparação olha todos os nicks da sala no começo, e o nick visto na mesa não muda depois. Nick que só difere do bot por números pode (`Rafa` e `Rafa27`).
- **Pessoas** aparecem com o **nick**, fixo desde que sentam. Nick repetido na mesa: o segundo na ordem da sala ganha `_2` (`Nando`, `Nando_2`), o terceiro `_3`, pulando o que outra pessoa já usa. É o nome mostrado que entra no filtro dos bots. Em `SeatNames`, a mesa privada tem método próprio; o caminho público (`DisplayNames.IsGenerated`) não muda. O nome gerado nunca aparece na mesa privada, porque ligaria a pessoa à mesa pública (SEC-S1-03).
- **Avatar:** na mesa privada, o mesmo critério para todos (o gratuito sorteado pelo `playerId`, como hoje). Mostrar o avatar equipado só das pessoas marcaria os bots.
- **Sigilo:** o servidor não marca quem é bot, em evento, campo ou ausência de campo. Nenhum `memberId` vai na mesa, porque só pessoas teriam um. Bloquear e denunciar usam a lista da sala e "quem já esteve com você". Quem viu a lista da sala deduz: quem não estava nela é bot. Isso é aceito e dito ao jogador antes de confirmar (`04` A2.1).

#### 3.12.7 Fora do público e chave de parada (C11)

- `RegisteredTable` ganha a marca de privada. A mesa privada nunca é candidata do matchmaking, nunca recebe gente da fila, nunca troca bot por humano e não entra em `playersOnline`. Ex.: 5 sentados em mesa pública e 4 numa privada → `playersOnline: 5`.
- **Mesma rede pode**, mesmo aparelho não: a exclusão por rede de §4 vale só para a mesa pública.
- **Teto:** 50 partidas ao mesmo tempo **(provisório)**; acima, `503 ROOMS_FULL`.
- **Parar na hora:** `POST /admin/private-tables/stop`, com a barreira do `/admin/drain` (só loopback, de dentro do container). Nenhuma partida nova começa; rodada aberta é anulada; cada mesa privada termina a mão e paga todos. A mesa pública não muda. Resposta `{ "stopped": true, "tables": 3 }`. Repetir não tem efeito. `POST /admin/private-tables/resume` desfaz. O estado é da memória: para não voltar no reinício, desligue também `Social:PrivateTables:Enabled`.
- `GET /admin/integrity` ganha `privateTables` (agora) e `privateTablesStopped`.

#### 3.12.8 Registro por par e por partida (C4, C7)

Gravado desde a primeira partida.

```sql
-- wallet_operations ganha índice (user_id, created_at) WHERE kind IN ('cashout','crash'): saídas das últimas 24 h (§3.12.3)
-- hand_history ganha is_private boolean NOT NULL DEFAULT false, com índice (ended_at) WHERE is_private
CREATE TABLE private_table_entries (              -- quem jogou, com qual anfitrião, por qual caminho
  table_id      varchar(16) NOT NULL,             -- o mesmo ref_id do chip_ledger e do house_ledger
  user_id       uuid NOT NULL REFERENCES users(id),
  host_user_id  uuid NOT NULL REFERENCES users(id),
  entry_via     varchar(6) NOT NULL CHECK (entry_via IN ('host','link','invite')),
  created_at    timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (table_id, user_id)
);
CREATE INDEX ix_private_entries_time ON private_table_entries (created_at);          -- limpeza de 180 dias
CREATE INDEX ix_private_entries_user ON private_table_entries (user_id, created_at); -- sinais de compra e reembolso
CREATE TABLE private_pair_daily (
  day_utc           date NOT NULL,                -- dia UTC do fim da mão
  user_low          uuid NOT NULL REFERENCES users(id),
  user_high         uuid NOT NULL REFERENCES users(id),
  hands             integer NOT NULL CHECK (hands > 0),
  flow_low_to_high  bigint NOT NULL CHECK (flow_low_to_high >= 0),  -- perdido por user_low para user_high
  flow_high_to_low  bigint NOT NULL CHECK (flow_high_to_low >= 0),
  updated_at        timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (day_utc, user_low, user_high),
  CHECK (user_low < user_high)
);
CREATE TABLE private_bot_daily (
  day_utc       date NOT NULL,
  user_id       uuid NOT NULL REFERENCES users(id),
  hands         integer NOT NULL CHECK (hands > 0),
  net_vs_bots   bigint NOT NULL,                  -- positivo: ganhou da banca
  updated_at    timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (day_utc, user_id)
);
```

- **Conta do par:** a de `02` §8.7. Em cada mão, a perda líquida de cada um é dividida entre os ganhadores na proporção do ganho, com os bots somados como banca. Divisão inteira, com a sobra para o maior resto (empate: menor assento, banca por último), então o total de quem perdeu fecha exato. **Ex.:** A −200, B −100, C +180, bots +120 → A→C 120, A→banca 80, B→C 60, B→banca 40. Nesse dia, `net_vs_bots` é −80 para A e −40 para B. `hands` conta a mão em que houve fluxo no par (ou com a banca).
- **Quando grava:** o `PersistenceWorker` soma na **mesma transação** em que a mão privada entra de fato no `hand_history` (`ON CONFLICT DO NOTHING RETURNING hand_id`). As somas do lote são juntadas em memória por par e dia, e por conta e dia, **antes** do `INSERT … ON CONFLICT DO UPDATE`: o PostgreSQL recusa (21000) a mesma linha duas vezes no mesmo comando, e o lote inteiro se perderia. Mão repetida não soma de novo. Fora do laço da mesa, como hoje: nada bloqueia o jogo.
- **Limite conhecido:** mão que a fila do `hand_history` descarta (banco fora por muito tempo) fica fora da soma, com o erro que já existe no log. O total por pessoa e por mesa continua exato no `chip_ledger`.
- **Marca de partida privada:** `is_private`, lida do `TableRegistry` no **começo** da mão (`HandStarted`); no fim, a mesa pode já ter saído dele. O formato do `summary` não muda.
- **Aparelho e rede:** os jobs cruzam os pares com o que o `users` já guarda (`04` A5). Nenhum hash novo por partida.

**Sinais próprios**, na rodada de hora em hora dos jobs, em `security_flags`, sem repetir na mesma janela. Só revisão manual: nenhum muda `users.status`.

| `kind` | O que mede, só em mãos privadas |
|---|---|
| `private_pair_transfer` | Líquido de uma conta para outra em 24 h e em 7 dias; all-ins perdidos para a mesma conta; e o dividido: uma que recebe de várias, ou uma que perde para várias |
| `private_chain_transfer` | A passa a B e B passa a C, na mesma janela |
| `private_bot_abuse` | Uma perde para a banca o que outra ganha dela, na mesma mesa; e ganho líquido alto contra a banca em 24 h e em 7 dias |
| `private_purchase_transfer` | Quem comprou ou teve reembolso e perdeu em mesa privada, somando todos que receberam, com `entry_via` e anfitrião. No reembolso, sai na mesma varredura da IAP-23 |

- **Os limites** ficam em `SecurityJobs:Private:`, todos obrigatórios com a partida ligada, e maiores que 0 (a fração, até 1): `Pair24hChips`, `Pair7dChips`, `AllInCount24h`, `AllInChips24h`, `Split24hChips`, `Chain24hChips`, `BotBridge24hChips`, `BotGain24hChips`, `BotGain7dChips`, `PurchaseLossChips`, `PurchaseLossShare` e `BankDailyLossAlert`. Os **valores** vêm do Security, fora do repositório, e vão só no ambiente. Com a partida **desligada**, faltar não impede a api de subir, e estes sinais não rodam. **Ex.** de teste: com `Pair24hChips` em 1.000, A perde 400 + 350 + 250 para B em três salas no mesmo dia: 1.000, marca; 999 não marca.
- **Resultado da banca privada:** a soma de `net_vs_bots` do dia, com sinal trocado. Passou de `BankDailyLossAlert`, a api registra uma vez por dia o `Critical` **4815** (`PrivateBankDailyLoss`), e `/admin/integrity` mostra `privateBankNetToday`. O vigia do host só avisa os ids da lista dele, então a S1-T7b inclui o 4815 em `infra/monitor/integrity-watch.sh`. Só avisa; quem para é o PO (§3.12.7).
- Os sinais do `04` A5 continuam valendo sobre estas mãos.

**Guarda e exclusão.** As três tabelas saem com **180 dias**, em lotes, na limpeza diária (§3.8.8), também com o recurso desligado. `AccountStore.PurgeAsync` inclui as três em `MoreSocial`, para repetir o lote enquanto houver linha vencida. Na exclusão da conta as linhas **ficam** até o prazo, só com o id aleatório, sem nick, aparelho nem rede, como no ledger: excluir a conta não apaga o registro. O `limiar_app` lê e insere nas três, atualiza só contagem, fluxo e `updated_at` das duas diárias, e não apaga.

#### 3.12.9 Reinício, queda e deploy

| Quando | Fichas | O que fica |
|---|---|---|
| Queda em `waiting` ou `confirming` | nada a devolver | a sala acaba |
| Queda em `starting`, antes do commit | ninguém foi debitado | sem partida |
| Queda em `starting`, depois do commit, com 4 pessoas | o crash recovery (§5 regra 4) devolve 200 a cada uma das 4 | sem partida |
| Queda no meio da mão 7 | cada um recebe o stack do fim da mão 6: A 310, B 90, C 250 e o bot 150, que volta à banca (800 no total) | a mão 7 é anulada; quem já tinha saído nela segue `01` §8.1 |
| Queda entre a última mão e o pagamento | o stack da última mão, uma vez só: o cash-out e a devolução só pagam apagando o escrow | — |
| Deploy com drain (§7) | a mão termina e todos recebem | `canStart` vira `false` e a sala acaba com a troca do container |

- **Sem partida dupla:** a partida só existe na memória do processo que a criou, e a confirmação também. Depois do reinício não há rodada a retomar, e o `startId` antigo dá `404`.
- **No app:** a reconexão não traz mesa, `GET current` dá `404 NOT_FOUND` e o saldo é relido (P-483). Texto em `05` §4.14.

#### 3.12.10 Rotas, campos, erros e chaves

| Rota (balde `social-api`) | Resposta |
|---|---|
| `POST /api/rooms/private/start` `{ "version": 12 }` | `200` com a sala em `confirming`; as recusas da pessoa (abaixo); `409 NOT_HOST`, `ROOM_CHANGED`, `NOT_ENOUGH_PEOPLE`, `START_FAILED`, `SEATED` ou `MATCH_IN_PROGRESS`; `503 NOT_AVAILABLE`, `ROOMS_FULL` ou `ROOM_BUSY` |
| `POST /api/rooms/private/start/confirm` `{ "startId" }` | `200` com a sala (`confirming`, ou já `starting`/`playing`); as recusas da pessoa (abaixo); `409 START_OVER` ou `SEATED` |
| `POST /api/rooms/private/start/cancel` `{ "startId" }` | `204`, sempre |
| `POST /api/rooms/private/kick` `{ "memberId" }` (já existe) | em `playing`: `409 MATCH_IN_PROGRESS` |
| `POST /api/rooms/private/leave` (já existe) | em `playing`, sentado: `409 SEATED` |

Todas seguem as regras de conta de §3.11: `401` sem conta ativa, `403 SOCIAL_SUSPENDED`, `404 NOT_FOUND` sem sala. Com a partida desligada e as salas ligadas, `start` responde `503 NOT_AVAILABLE`, e a espera fica como em §3.11.

| Recusa da pessoa | HTTP | No aviso (`notice`) |
|---|---|---|
| `INSUFFICIENT_BALANCE` | 402 | `YOUR_BALANCE` |
| `STORE_ACCOUNT_REQUIRED`: conta não salva no Google ou na Apple | 403 | `YOUR_ACCOUNT` |
| `CHIP_DEBT`: conta com dívida de fichas (o código da loja, §3.9) | 409 | `YOUR_DEBT` |
| `PRIVATE_LOSS_LIMIT`, com `limit` e `retryAt` (epoch ms) na raiz do corpo | 409 | `YOUR_LIMIT`, com os mesmos dois campos |
| `ENTRY_NOT_ALLOWED`: as outras, sem motivo | 403 | `YOUR_ENTRY` |

**Sala:** ganha campos, todos opcionais para o app antigo.

```json
"phase": "playing",
"start": null,
"match": { "tableId": "t8f3k2q9a1b2", "seated": true },
"yourEntry": null,
"notice": null
```

- `start`, só em `confirming` e `starting`: `{ "startId", "deadline", "youConfirmed", "confirmed": ["memberId"] }`. Todos veem quem já confirmou; ninguém vê por que alguém não confirmou.
- `match`, só em `playing`. `seated` é de quem lê. Cada `members[]` ganha `playing`.
- `yourEntry`, em `waiting` e `confirming`: `null` se a pessoa pode entrar agora, ou a recusa dela, `{ "code": "PRIVATE_LOSS_LIMIT", "limit": 1200, "retryAt": 1798797600000 }`. Só ela vê. É aviso, não garantia.
- `notice` é o último aviso para quem lê, ou `null`: `{ "code": "MATCH_FEW_PEOPLE", "version": 31, "returned": 300 }`. O app mostra cada `version` uma vez. `returned`, só nos dois avisos de fim, é quanto a mesa devolveu à carteira **de quem lê** quando a partida acabou; ausente para quem já tinha saído. Motivo de outra pessoa nunca aparece.
- `startBlockedReason`: `NOT_AVAILABLE`, `NOT_ENOUGH_PEOPLE`, `MATCH_IN_PROGRESS` (inclui a rodada aberta) ou `null`.

| `notice.code` | Quem lê |
|---|---|
| `START_DECLINED` / `START_EXPIRED` / `START_CHANGED` | todos: alguém não quis, o prazo venceu, a sala mudou |
| `START_FAILED` | todos menos quem recebe o aviso da linha de baixo; na recusa do grupo ou no banco sem resposta, todos |
| `YOU_ARE_SEATED` e os cinco `YOUR_*` da tabela de recusas | só quem causou. Nunca por bloqueio nem aparelho em comum: aí é `START_FAILED` para todos |
| `MATCH_FEW_PEOPLE` / `MATCH_STOPPED` | quem está na sala no fim: faltou gente (ou a mesa ficou parada), ou o servidor encerrou |

`LEFT_FOR_TABLE` é a exceção: a pessoa já não está na sala, então vem no `404` dela, uma vez, em `error.reason`. Vale só para `GET current`. Fica na memória por 10 min, com no máximo 10.000 entradas (sai a mais antiga).

**`TableSnapshot`:** ganha `privateTable: true` na partida privada, igual para todos da mesa. Ausente é mesa pública. Serve para o app voltar à sala, e não ao lobby. `PlayerRemoved.reason` não muda: sair por decisão do servidor é `left`. A recusa do `Rebuy` ganha `ENTRY_NOT_ALLOWED`, `STORE_ACCOUNT_REQUIRED`, `CHIP_DEBT` e `PRIVATE_LOSS_LIMIT`.

| Chave | Padrão |
|---|---|
| `Social:PrivateTables:Enabled` | `false`. Ligada, a api só sobe com tudo isto: ambiente `Development` ou `Staging`, nenhum valor em `Purchases:Google:*` e `Purchases:Apple:*`, `Social:Enabled`, `Social:Rooms:Enabled`, `ConnectionStrings:Limiar`, `IPrivateEntryGate` e os limites de `SecurityJobs:Private:*` |
| `Social:PrivateTables:ConfirmSeconds` | 45 |
| `Social:PrivateTables:StallSeconds` | 15 |
| `Social:PrivateTables:CheckSeconds` | 30 |
| `Social:PrivateTables:MaxTables` | 50 |
| `Social:PrivateTables:MaxBotReplacements` | 2, de 0 a 4 |
| `Social:PrivateTables:DailyLossLimit` | 1200, de 200 a 10000; não há valor que o desligue |
| `SecurityJobs:Private:*` | sem padrão: os 12 limites de §3.12.8, obrigatórios só com a partida ligada |

Faixa, entrada (200) e ante (10) **não** são configuração: saem de `economy.json` (Novato), com o máximo igual ao mínimo.

#### 3.12.11 Controles C4 a C12: o que existe e o que falta

| | Já existe (código em `f5e4225`) | Falta, neste contrato |
|---|---|---|
| **C1** e **C3**, só a parte decidida pelo PO | Não. A dívida só barra compra nova (`PurchaseEndpoints.cs`) | Limite de 1.200 em 24 h, dívida e conta salva na conferência única |
| **C4** registro por par | Não. `room_encounters` diz quem esteve com quem, 30 dias, sem fichas (`RoomStore.cs:136`); o `hand_history` sai em 30 dias | As três tabelas de §3.12.8, 180 dias |
| **C5** banca | O mínimo de 2 pessoas, só na espera (`WaitingRooms.cs:468`) | Mínimo em jogo, cota de bots por partida (800 fichas no padrão), medição e alerta. Teto por dia segue dispensado |
| **C6** mesmo aparelho | Espera: cadastro, sessões vivas e pedido (`WaitingRooms.cs:309`, `:372`). Mesa pública: `Matchmaker.cs:579` | Conferir na transação do débito, na recompra e a cada 30 s; rede liberada só aqui |
| **C7** sinais próprios | Parcial. Sinais gerais (`AntiAbuseRules.cs:63`) e de ficha comprada (`TransferSuspect.cs:60`); tetos de 50 salas e 100 links por dia (`RoomStore.cs:174`) | `is_private`, caminho e anfitrião, os 4 sinais |
| **C8** nomes | Não: o elenco é o público (`SeatNames.cs`) | Elenco próprio, nick na mesa, `04` A2.1 |
| **C9** tirar alguém | Na espera (`WaitingRooms.cs:145`) | Fechar o `kick` durante a partida |
| **C10** entrada | Parcial. Link aberto, com prévia, troca, cancelamento e prazo; convite preso à conta; tirado ou bloqueado pelo anfitrião recebe `404` (`WaitingRooms.cs:216`, `:305`) | Confirmação com tudo fechado, link que morre no começo, par bloqueado que não senta, registro do caminho |
| **C11** fora do público | Não; a chave só existe como veto (`SocialRegistration.cs`) | Marca, filtros, teto e parada |
| **C12** textos e prova | Parcial. Propostas em `docs/release/` e site, só sobre a espera | Lista de §3.12.12, experimento do QA e nova revisão |

**O que vale do C10 com o link aberto (D-317).** Dos 8 itens de §3.10.8: 1 (confirmação com tudo fechado), 2 (link morre), 3 (C4 e C7 para todos), 5 (aprovação do anfitrião não é controle), 6 (par bloqueado), 7 (tetos e registro do caminho) e 8 (troca de anfitrião). **O item 4 cai:** o Security não exige regra diferente para quem não é amigo, porque a amizade se faz na hora. O que ele queria conter fica com a conta salva, exigida de todos.

**Quando o veto sai (Security, 2027-01-01)**

| Para | Precisa |
|---|---|
| Programar | este contrato aprovado pelo Security, com tudo desligado |
| Ligar no staging, sem compra real | C4 e C6 a C11 no código, testados e revisados; experimento do QA rodando |
| **Ligar para jogadores** | tudo acima e a lista abaixo |

**Decisões do PO (2027-01-01), já no contrato e na S1-T7b:**
1. **Ficha comprada vale na hora**, e cada conta perde no máximo 1.200 em 24 h na sala de amigos. Conta com dívida de fichas não entra nem recompra. Fora disso, C1, C2, C3 e C5 seguem dispensados.
2. **Convidado não joga com fichas entre amigos:** precisa da conta salva no Google ou na Apple.

**O que falta para ligar a jogadores,** depois de T7a a T7d na `staging`:
1. C12: os textos de §3.12.12 publicados pelo PO, e os formulários das lojas conferidos.
2. Experimento do QA (PRV-28) com relatório, e os limites dos sinais postos no ambiente de produção.
3. Revisão final do Security sobre o código e o experimento, retirando o veto.
4. Um PR próprio, aprovado pelo Security, que aceita `Production` na lista de ambientes e deixa de recusar chave de compra real. Até ele, a api não sobe com a partida ligada ali.
5. O PO liga a chave.

**A trava de ambiente entra já na S1-T7b**, no lugar da recusa de hoje: lista fechada (`Development` e `Staging`), sem chave de compra real, e `Social__PrivateTables__Enabled: ${SOCIAL_PRIVATE_TABLES_ENABLED:-false}` no compose. Ninguém a liga no staging antes da revisão final do Security sobre T7a e T7b.

#### 3.12.12 Textos que mudam (só lista; publicar é com o PO)

| Onde | O que muda |
|---|---|
| Política de Privacidade §4.10 | Nick também na mesa privada (o avatar equipado fica só na sala de espera); registro de fichas por par e por dia, resultado contra bots, anfitrião e caminho de entrada de cada partida |
| Política §6 (finalidades), §10 e §11 | Base legal do registro (antifraude), prazo de **180 dias** e o que fica depois da exclusão |
| Termos §6 (e as páginas do site, geradas de `docs/release/`) | Bots da sala privada usam apelidos comuns, como os dos jogadores; quem viu a lista da sala consegue saber quem é pessoa |
| Termos §6 e §10.1 | Partida entre amigos só com conta salva e sem dívida de fichas; limite de perda de 1.200 em 24 h |
| Termos §10 e §10.1 | Perder de propósito para passar fichas continua proibido entre amigos; o nick aparece na mesa privada; o anfitrião só tira alguém na sala de espera |
| FAQ, "Bots e justiça" e "Amigos, nick e sala privada" | Quando as 200 saem, falha no começo, sair, recompra, falta de gente, troca de bot que quebra, queda do servidor, limite de perda e quando volta, por que salvar a conta |
| `formulario-de-dados.md`, lote S1 | O nick hoje diz "não vai à mesa pública": incluir a mesa privada e o registro novo; refazer as perguntas de interação e de conteúdo de usuário |
| `politica-das-lojas.md` R1 e §3.2 | Ficha de anúncio em mesa com conhecidos: juntar à pergunta já aberta com o AdMob |
| `ficha-da-loja.md` | Só se a loja for anunciar a partida com amigos |
| `moderacao.md` e `ajuste-manual-de-fichas.md` | Como revisar os sinais `private_*` e o efeito da suspensão durante o jogo |

#### 3.12.13 Testes

| ID | O que prova |
|---|---|
| PRV-01 | 4 pessoas com 1.000 cada confirmam: 4 débitos de 200, carteiras 800, Σ mesa 800, primeira mão com 4. Com o débito levando 4 s (mais que o `Hold` de 3 s), nenhuma mão começa antes de todos sentarem. Com 6 pessoas, a primeira mão tem as 6 |
| PRV-02 | Sem a confirmação de um, nenhum lançamento, nem no prazo (45 s) nem no cancelamento; app antigo na sala idem |
| PRV-03 | Débito coletivo: o 4º sem saldo, suspenso, em exclusão ou recusado pela conferência → 0 lançamentos, 0 escrows, 0 `private_table_entries`, carteiras 1.150, 200, 900 e 0 intactas, ninguém recebe `TableSnapshot`; só D sabe o motivo |
| PRV-04 | Commit sem resposta, com débito gravado, não gravado e ainda em voo: cada conta é estornada no máximo uma vez, ninguém senta, carteiras iguais às de antes, e outra mesa joga enquanto isso. Até resolver, `QuarantinedSeats` é 4, as 4 contas não entram em mesa nenhuma e o órfão (P-402) não as toca; passado o prazo, `LongHeldSeats` sobe. Débito do grupo junto com estorno, recompra, bloqueio e compra de fichas das mesmas contas, em ordem trocada: sem deadlock |
| PRV-05 | 20 `start` e 20 `confirm` iguais ao mesmo tempo: 1 partida, 1 débito por pessoa; `startId` velho dá `START_OVER` |
| PRV-06 | Sair, tirar, mudar bots, suspender e trocar de anfitrião em `confirming` anulam as confirmações; entrar e convidar dão `ROOM_BUSY` e não anulam; em `starting`, tudo é `ROOM_BUSY` |
| PRV-07 | Par com bloqueio, nos dois sentidos e entre não anfitriões: `START_FAILED`, igual ao de outra recusa. Gravado durante a rodada: `START_FAILED` para todos, nunca `YOUR_ENTRY`. Bloqueio, suspensão, banimento ou aparelho igual gravados direto no banco depois da última confirmação: ninguém é debitado. Sem `IPrivateEntryGate` registrado: recusa sempre, na entrada e na recompra |
| PRV-08 | P-967: sentar em público tira da sala e anula a rodada; `JoinMatchmaking` junto com o começo, 200 vezes: sempre uma mesa só e um débito só; escrow órfão é devolvido antes do começo |
| PRV-09 | Mesa privada não é candidata, não recebe da fila, não troca bot e `playersOnline` fica em 5 (5 públicos e 4 privados) |
| PRV-10 | Duas contas na mesma rede sentam; no mesmo aparelho, não |
| PRV-11 | `stop` no meio da mão: a mão termina, 4 stacks pagos, mesa pública segue, `start` dá `NOT_AVAILABLE`; fora do loopback, `404`; 51ª partida, `ROOMS_FULL` |
| PRV-12 | Link e convites morrem em `playing`; entrar, convidar e mudar bots dão `404` ou `MATCH_IN_PROGRESS`; quem saiu não volta à mesa |
| PRV-13 | Sair no meio com 40 no pote e 160 no stack credita 160; recompra de 0 só aceita 200 (1.000 dá `INVALID_AMOUNT`); com 150, só 50; suspenso, banido ou recusado pela conferência não recompra |
| PRV-14 | Sem bots, 4 → 3 pessoas: acaba e paga 300, 170 e 200. Com bots, 3 → 2 pessoas: entra bot; 2 → 1: acaba. Nunca uma mão com 1 pessoa. Bot quebrado é trocado entre mãos, com nome e `playerId` novos, até a cota; gasta, acaba e paga 720 e 280, banca −600. Com 0, 2 e 4 trocas, em 1.000 partidas, a banca nunca põe mais de (2 + trocas) × 200 por mesa nem há 3 bots sentados |
| PRV-15 | Recompra que não vem e bot que não senta: acaba em 15 s, com o stack de todos |
| PRV-16 | `kick` em `playing` dá `MATCH_IN_PROGRESS` e não muda a mesa; anfitrião novo ou antigo não altera aposta, tempo nem assento; na espera, depois da partida, volta a funcionar |
| PRV-17 | Suspenso, banido, nick apagado e mesmo aparelho no meio: saem no fim da mão, em até 30 s mais a mão, com o stack inteiro, inclusive all-in; sem mão em curso (recompra de outro), saem na hora e não jogam a seguinte; `SetLeaveAfterHand` não desfaz a marca |
| PRV-18 | Excluir a conta sentado: o resto volta antes de apagar; as linhas das três tabelas ficam só com o id, também com a chave desligada (PRIV-C4-03) |
| PRV-19 | Queda antes e depois do commit, depois de sentar e no meio da mão 7: Σ carteiras + banca certa, ninguém pago duas vezes, `startId` antigo sem efeito (PostgreSQL real) |
| PRV-20 | Drain: a mão termina, todos pagos, rodada aberta anulada |
| PRV-21 | Bots: no máximo 2 sentados; nenhum com 4 pessoas; nomes só dos 50, nunca parecidos com um nick da sala (`Nando` tira `Nando` e `N4ndo`), sem repetir na partida; `Rafa` na sala não tira `Rafa27`; nick repetido vira `_2`, ou `_3` se alguém já é `Nando_2`; nenhum nome gerado na mesa |
| PRV-22 | Nenhum frame, rota ou log diz qual assento é bot; campos e ausência de campos iguais em todos os assentos; `PROJ-01` a `PROJ-11` verdes na mesa privada; `privateTable` ausente na pública |
| PRV-23 | Par por dia: exemplo da conta (120, 80, 60 e 40), resto da divisão, mão às 23:59:59Z e às 00:00:01Z; 100 mãos do mesmo par num lote só; regravar a mesma mão 3 vezes não soma de novo; mesa que some antes do fim da mão continua privada; mão pública não soma (PRIV-C4-01, PRIV-C7-01) |
| PRV-24 | Cada sinal marca no limite configurado e não marca 1 ficha abaixo, com os detalhes completos; soma salas e mesas diferentes; não repete na janela; nunca muda `users.status`; compra, perda e reembolso marcam na varredura de 10 min com quem recebeu e por onde entrou (PRIV-C7-02 e 03). Mesa sem mão gravada não conta. O 4815 sai uma vez por dia e o `integrity-watch.sh` o avisa |
| PRV-25 | `hand_history` sai em 30 dias sem levar os diários; estes saem com 180, pela função do dono; `limiar_app` não apaga nem muda outra coluna; `private_table_entries` diz `host`, `link` ou `invite` certo, sem código de link nele nem em log (PRIV-C4-02, PRIV-C10-04) |
| PRV-26 | Ligada, sobe em `Development` e em `Staging`. Não sobe em `Production`, em ambiente desconhecido, com qualquer valor de compra real, sem `Rooms`, sem banco, sem um dos limites de `SecurityJobs:Private` ou com `MaxBotReplacements` em −1 ou 5. Desligada, sobe sem esses limites: §3.11 idêntica, `canStart: false` |
| PRV-27 | App: a janela mostra entrada, pessoas e bots; nada é enviado antes do toque; o snapshot abre a mesa de qualquer tela e o fim volta à sala; aviso uma vez por `version`; convidado vê o aviso na sala, salva a conta dali e volta; limite mostra o horário de `retryAt`, e nenhuma recusa leva à loja de fichas; servidor sem os campos novos fica como hoje |
| PRV-28 | QA, experimento: §B3 com `TableConfig(10, 200, 200)`, recompra humana de 200 e bots sem recompra, com `MaxBotReplacements` 2 e 4; 2 e 3 pessoas com bots; resultado da banca por 100 mãos e por hora; os vetores dos quatro sinais, com alvo de acerto ≥ 95% acima do limite e alarme falso < 1% em jogo honesto entre amigos. Relatório público sem receita de repasse |
| PRV-29 | Limite de perda: cada linha da tabela de §3.12.3, com a hora do banco; 1.200 cabe e 1.201 não; `retryAt` exato, e 1 ms antes ainda recusa; saída com 0 fichas conta; partida pública e compra de item não contam; duas salas somam; nunca para uma mão em curso. 50 recompras e entradas ao mesmo tempo nunca passam de 1.200 |
| PRV-30 | Convidado cria, entra e espera, e é barrado ao confirmar e ao começar; salva a conta durante a rodada e confirma a mesma rodada. Dívida que nasce depois da confirmação (reembolso em voo) recusa o grupo sem débito, e só a pessoa sabe; com dívida não recompra. Ficha comprada um segundo antes entra |

**Mudanças que os testes de hoje sentem:** o P-68 (`SitOnlyThroughMatchmakerTests`) continua exigindo um só chamador de `SitAsync`; o INV-S06 passa a valer só com a partida desligada.

---

## 4. Matchmaking

```
JoinMatchmaking(tier, buyIn):
  1. Valida saldo e buy-in.
  2. Procura mesa do tier com assento livre, ordenando por (nº de humanos desc, nº de assentos livres asc),
     excluindo mesas com outro jogador do mesmo aparelho (o conjunto {cadastro, sessão} de um cruza com o do outro,
     §3.8.5) ou mesmo IP /24.
     Não achou → cria a mesa (WaitingForPlayers).
  3. Reserva o assento em memória (o Matchmaker é actor único, sem corrida) e executa UMA transação:
     debita a carteira (table_buyin) + INSERT table_escrow(table_id, seat, stack=buyIn).
     Sucesso → senta (status=waiting). Falha → libera a reserva e devolve o erro.
  4. Mesa em WaitingForPlayers com < 4 prontos 3 s após o 1º humano → adiciona bots até 4.
  5. Mesa cheia (6) com bot e humano na fila do tier → o bot sai no próximo HandCleanup e o humano entra.
  6. Bots só entram enquanto a mesa tiver < 4 jogadores: nunca ocupam a 5ª nem a 6ª vaga (reservadas a humanos).
```

**Mesa privada** (§3.12) usa o mesmo Matchmaker por um pedido próprio, com o grupo inteiro. Nenhum dos passos acima a enxerga: não é candidata, não recebe da fila e não troca bot por humano.

**Mesa lenta** (P-08, SEC-T8-04, D-136). O Matchmaker é um laço só para todas as mesas, então espera uma mesa no máximo **2 s** (`Matchmaking:TableWaitMs`).
- **Desistência atômica:** cada comando leva uma marca disputada uma vez só. Ou a mesa a pega antes de aplicar, ou o Matchmaker cancela, e aí a mesa descarta o comando quando chegar a ele. Se a mesa ganhou, o Matchmaker espera a resposta (ela está aplicando em memória, sem I/O).
- **Mesa que trava aplicando** (P-362, D-147): essa espera é **sem prazo**, porque desistir ali estornaria um débito que a mesa ainda pode aplicar. Só um bug no motor ou no sink causa isso, e o laço inteiro para. Passados mais 2 s (4 s desde o envio) sai o alerta **4405** (`TableStuck`, `Critical`), uma vez por travamento, com a mesa, o pedido e o tempo de espera, sem carta nem jogador; quando ela responde, o **4406** (`TableUnstuck`, `Warning`). O monitor do host avisa o 4405 pelo mesmo canal da INV-02 (§7). O `/health` não muda e nada reinicia a api sozinho.
- **Depois de um débito**, desistência é recusa: buy-in volta por `revert:` (`SERVER_DRAINING`) e recompra é estornada (`WRONG_PHASE`, gravada na chave); estorno sem resposta segue a §5 regra 7. Nenhuma ficha é criada nem perdida quando a mesa volta. Saída cancelada: `WRONG_PHASE`, e o jogador continua sentado.
- **Uma espera por travamento:** depois da 1ª, a mesa sai do matchmaking e todo pedido para ela é recusado na hora, sem débito, até ela responder a uma sonda no fim da própria fila. Na volta, o Matchmaker refaz o preenchimento com bots.
- **O que não pode ser cancelado** (drain, saída dos bots de uma mesa que fecha) fica na fila da mesa e o laço segue; o cash-out vem depois, pelos eventos.

---

## 5. PostgreSQL

```sql
CREATE TYPE ledger_reason AS ENUM (
  'signup_grant','daily_login','ad_reward','table_buyin','table_cashout',
  'shop_purchase','crash_refund','admin_adjust','account_deleted');  -- account_deleted: só a exclusão (§3.8.6); a compra acrescenta três (§5.2)
CREATE TYPE reward_kind   AS ENUM ('login','ad');
CREATE TYPE cosmetic_type AS ENUM ('table_theme','card_back','avatar');
CREATE TYPE room_tier     AS ENUM ('rookie','mid','high');

CREATE TABLE users (
  id               uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  display_name     varchar(20) NOT NULL,            -- gerado: Adjetivo_Animal_123
  device_hash      bytea,                           -- SHA-256(deviceId || pepper), aparelho do cadastro; nulo só em conta excluída
  status           varchar(12) NOT NULL DEFAULT 'active',  -- active | banned | deleting | deleted (trigger: §5.1)
  created_at       timestamptz NOT NULL DEFAULT now(),
  last_seen_at     timestamptz NOT NULL DEFAULT now(),
  signup_ip_hash   bytea,                           -- SHA-256(IP de cadastro || pepper); IPv6: o /64 (D-050)
  signup_net_hash  bytea                            -- SHA-256(rede /24 ou /64 || pepper), para o job de multi-conta de 04 A5
  deletion_scheduled_at timestamptz,                -- pedido pela web: quando vence
  deletion_opened_at    timestamptz,                -- pedido pela web: quando foi registrado
  deletion_by_code      boolean,                    -- pedido pela web: trouxe o código da conta?
  deletion_source       varchar(4),                 -- app | web
  deletion_requested_at timestamptz,                -- entrou em 'deleting'
  deleted_at            timestamptz,
  CONSTRAINT ck_users_status  CHECK (status IN ('active','banned','deleting','deleted')),
  CONSTRAINT ck_users_deleted CHECK ((status = 'deleted') = (deleted_at IS NOT NULL)),
  CONSTRAINT ck_users_device  CHECK (device_hash IS NOT NULL OR status = 'deleted'),
  CONSTRAINT ck_users_deletion_source CHECK (deletion_source IN ('app','web'))
);
CREATE INDEX ix_users_deletion ON users (status, deletion_scheduled_at) WHERE status <> 'active' OR deletion_scheduled_at IS NOT NULL;
CREATE INDEX ix_users_device ON users(device_hash);
CREATE INDEX ix_users_signup_ip ON users(signup_ip_hash, created_at) WHERE signup_ip_hash IS NOT NULL;

CREATE TABLE auth_identities (               -- preparado para Account Linking
  id               bigserial PRIMARY KEY,
  user_id          uuid NOT NULL REFERENCES users(id),
  provider         varchar(10) NOT NULL,          -- guest | google (Play Games) | apple (Game Center)
  provider_subject varchar(255) NOT NULL,         -- guest: = users.id; loja: hex(HMAC-SHA256(pepper, provider ‖ ':' ‖ id)), §3.8
  created_at       timestamptz NOT NULL DEFAULT now(),
  UNIQUE (provider, provider_subject)
);
CREATE UNIQUE INDEX ux_auth_identities_user_provider ON auth_identities (user_id, provider);

CREATE TABLE signup_marks (                  -- bônus de cadastro já usado (§5.1); sem user_id de propósito
  subject_hash bytea PRIMARY KEY CHECK (octet_length(subject_hash) = 32),
  blocked      boolean NOT NULL DEFAULT false,    -- perfil da loja de conta banida e excluída
  release_on   date                               -- nulo = há conta viva; senão, dia em que a marca é apagada
);
-- aparelho: sha256('limiar:mark:device:' ‖ device_hash) · loja: sha256('limiar:mark:store:' ‖ provider_subject)

CREATE TABLE refresh_tokens (
  id          bigserial PRIMARY KEY,
  user_id     uuid NOT NULL REFERENCES users(id),
  token_hash  bytea NOT NULL UNIQUE,
  expires_at  timestamptz NOT NULL,
  revoked_at  timestamptz,
  replaced_by bigint REFERENCES refresh_tokens(id),  -- sucessor emitido na rotação que revogou este (D-053)
  revoked_reason varchar(8)                       -- rotated | replaced | reuse | ended (§3.8.5) | banned (só linhas anteriores à D-197)
              CHECK (revoked_reason IS NULL OR revoked_reason IN ('rotated','replaced','reuse','banned','ended')),
  device_hash bytea,                              -- aparelho da sessão; nulo = anterior à D-177 (vale o do cadastro)
  created_at  timestamptz NOT NULL DEFAULT now(), -- emissão: o último uso da sessão
  CHECK ((revoked_reason IS NULL) = (revoked_at IS NULL))
);
CREATE INDEX ix_refresh_tokens_replaced_by ON refresh_tokens (replaced_by);

CREATE TABLE wallets (
  user_id     uuid PRIMARY KEY REFERENCES users(id),
  balance     bigint NOT NULL CHECK (balance >= 0),
  updated_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE chip_ledger (                   -- append-only; nunca UPDATE/DELETE
  id               bigserial PRIMARY KEY,
  user_id          uuid NOT NULL REFERENCES users(id),
  delta            bigint NOT NULL CHECK (delta <> 0),
  balance_after    bigint NOT NULL CHECK (balance_after >= 0),
  reason           ledger_reason NOT NULL,
  ref_id           varchar(64),                   -- tableId, sku, transaction_id…
  idempotency_key  varchar(100) NOT NULL UNIQUE,
  created_at       timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_ledger_user_time ON chip_ledger(user_id, created_at DESC);
CREATE INDEX ix_ledger_ref ON chip_ledger(ref_id);  -- INV-02-LEDGER: 2 leituras por fim de mão (regra 6, D-084)

CREATE TABLE house_accounts (                -- banca dos bots, pode ser negativa
  tier     room_tier PRIMARY KEY,
  balance  bigint NOT NULL DEFAULT 0
);

CREATE TABLE house_ledger (                  -- lançamentos da banca (02 §6); append-only, como o chip_ledger
  id               bigserial PRIMARY KEY,
  tier             room_tier NOT NULL,
  delta            bigint NOT NULL CHECK (delta <> 0),
  balance_after    bigint NOT NULL,               -- a banca pode ficar negativa
  reason           varchar(12) NOT NULL
                   CHECK (reason IN ('bot_buyin','bot_rebuy','bot_cashout','crash_refund')),
  ref_id           varchar(64) NOT NULL,          -- tableId
  idempotency_key  varchar(100) NOT NULL UNIQUE,
  created_at       timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_house_ledger_ref ON house_ledger(ref_id);

CREATE TABLE wallet_operations (             -- conteúdo e desfecho de cada chave de carteira/banca (regra 5)
  idempotency_key  varchar(100) PRIMARY KEY,      -- a mesma do lançamento (chip_ledger ou house_ledger), mesma transação
  kind             varchar(8) NOT NULL
                   CHECK (kind IN ('buyin','topup','revert','cashout','crash')),
  owner_type       varchar(4) NOT NULL,           -- user | bot
  user_id          uuid REFERENCES users(id),     -- a conta a que a chave fica presa (bot: NULL, banca do tier)
  tier             room_tier NOT NULL,
  table_id         varchar(16) NOT NULL,
  seat             smallint NOT NULL CHECK (seat BETWEEN 0 AND 5),
  amount           bigint NOT NULL CHECK (amount >= 0),
  balance_after    bigint NOT NULL,               -- saldo do dono depois (carteira ou banca)
  outcome          varchar(32),                   -- NULL = aplicada; código = recusa gravada pelo estorno (regra 5)
  created_at       timestamptz NOT NULL DEFAULT now(),
  updated_at       timestamptz NOT NULL DEFAULT now(),
  CHECK ((owner_type = 'user') = (user_id IS NOT NULL))
);
CREATE INDEX ix_wallet_operations_table ON wallet_operations (table_id);  -- id de mesa já usado? (SEC-M4L-02)

-- chip_ledger e house_ledger: append-only imposto no banco (trigger BEFORE UPDATE OR DELETE e BEFORE TRUNCATE
-- que lança; vale para qualquer papel, inclusive o dono das tabelas). wallet_operations: só outcome,
-- balance_after e updated_at mudam, e só no estorno (regra 5); DELETE recusado.

CREATE TABLE table_escrow (                  -- fichas em mesa; base da recuperação após crash
  table_id     varchar(16) NOT NULL,
  seat         smallint NOT NULL CHECK (seat BETWEEN 0 AND 5),
  owner_type   varchar(4) NOT NULL,             -- user | bot
  user_id      uuid REFERENCES users(id),
  tier         room_tier NOT NULL,
  stack        bigint NOT NULL CHECK (stack >= 0),
  hand_number  bigint NOT NULL DEFAULT 0,       -- última mão persistida (só aplica se maior)
  updated_at   timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (table_id, seat),
  CHECK ((owner_type = 'user') = (user_id IS NOT NULL))
);
CREATE UNIQUE INDEX ux_escrow_user ON table_escrow(user_id) WHERE user_id IS NOT NULL; -- 1 assento por usuário

CREATE TABLE cosmetics (
  id         smallserial PRIMARY KEY,
  sku        varchar(40) NOT NULL UNIQUE,
  type       cosmetic_type NOT NULL,
  name       varchar(40) NOT NULL,
  rarity     varchar(10) NOT NULL,
  price      bigint NOT NULL CHECK (price >= 0),
  active     boolean NOT NULL DEFAULT true
);

CREATE TABLE user_cosmetics (
  user_id      uuid NOT NULL REFERENCES users(id),
  cosmetic_id  smallint NOT NULL REFERENCES cosmetics(id),
  acquired_at  timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (user_id, cosmetic_id)
);

CREATE TABLE user_equipped (
  user_id         uuid PRIMARY KEY REFERENCES users(id),
  table_theme_id  smallint NOT NULL REFERENCES cosmetics(id),
  card_back_id    smallint NOT NULL REFERENCES cosmetics(id),
  avatar_id       smallint NOT NULL REFERENCES cosmetics(id)
);

CREATE TABLE daily_rewards_log (
  id                 bigserial PRIMARY KEY,
  user_id            uuid NOT NULL REFERENCES users(id),
  reward_date        date NOT NULL,               -- (now() AT TIME ZONE 'UTC')::date
  kind               reward_kind NOT NULL,
  slot               smallint NOT NULL CHECK (slot BETWEEN 1 AND 3),  -- login: sempre 1
  amount             bigint NOT NULL,
  streak_day         smallint,                    -- só para login (1..7)
  ad_transaction_id  varchar(128) UNIQUE,         -- só para ad
  created_at         timestamptz NOT NULL DEFAULT now(),
  UNIQUE (user_id, reward_date, kind, slot),
  CHECK (kind = 'ad' OR slot = 1)
);

CREATE TABLE ad_sessions (
  nonce       varchar(32) PRIMARY KEY,
  user_id     uuid NOT NULL REFERENCES users(id),
  slot        smallint NOT NULL,
  expires_at  timestamptz NOT NULL,
  used_at     timestamptz
);

CREATE TABLE hand_history (                  -- auditoria e disputas; retenção de 30 dias. S1-T7 soma is_private (§3.12.8)
  hand_id      uuid PRIMARY KEY,
  table_id     varchar(16) NOT NULL,
  tier         room_tier NOT NULL,
  hand_number  bigint NOT NULL,
  limit_value  smallint NOT NULL,
  started_at   timestamptz NOT NULL,
  ended_at     timestamptz NOT NULL,
  summary      jsonb NOT NULL                   -- assentos, cartas, ações, potes, pagamentos (só servidor)
);
CREATE INDEX ix_hand_history_time ON hand_history(ended_at);

CREATE TABLE security_flags (
  id          bigserial PRIMARY KEY,
  user_id     uuid REFERENCES users(id),
  kind        varchar(40) NOT NULL,            -- chip_dump_suspect, ssv_invalid, guest_farm…
  details     jsonb NOT NULL,
  created_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE server_heartbeat (                -- uma linha só; trava de restauração (§5.3, D-214)
  id           boolean PRIMARY KEY DEFAULT true CHECK (id),
  beat_at      timestamptz NOT NULL,           -- última batida da api
  reapplied_at timestamptz,                    -- quando a lista de exclusões foi reaplicada, desde a última batida
  reapplied_list_at timestamptz                -- quando essa lista foi gerada
);
CREATE TABLE restore_releases (                -- quem liberou a api, sem dado de jogador; não é a fila de security_flags
  id            bigserial PRIMARY KEY,
  released_at   timestamptz NOT NULL DEFAULT now(),
  kind          varchar(10) NOT NULL CHECK (kind IN ('restaurado','parada')),
  previous_beat timestamptz,
  reapplied_at  timestamptz,
  reapplied_list_at timestamptz,
  lists_checked boolean NOT NULL,              -- comparada com a lista mais nova de fora da VPS
  forced        boolean NOT NULL,              -- liberada com --sem-conferir ou --sem-lista-mais-nova
  operator      varchar(40) NOT NULL,
  reason        varchar(500) NOT NULL
);
```

**Trava do `hand_history`** (P-432, SEC-R185-01, D-154): um trigger do `limiar_owner` recusa o `DELETE` de mão com `ended_at` há menos de 7 dias, também para o `limiar_app`, que tem o `DELETE` da retenção de 30 dias.

**Regras de persistência das fichas:**
1. Buy-in (assento já reservado em memória): na mesma transação, `UPDATE wallets … WHERE balance ≥ $x` + `INSERT chip_ledger(table_buyin)` + `INSERT table_escrow`. Só depois dele o humano entra na mesa, por um caminho só (P-68, D-141): `TableActor.SitAsync` (interno), chamado pelo `Matchmaker.SeatHumanAsync`; o `SubmitAsync` público recusa `SitDown`, como já recusava `Rebuy` (M4-T19), e um teste lê o IL e quebra se outro caminho sentar um humano.
2. Payout: no `PotsAwarded`, o Matchmaker confere o lado do ledger da `INV-02-LEDGER` (regra 6), grava os stacks numa instrução só (`UPDATE table_escrow SET stack, hand_number WHERE hand_number < $n`, um assento por linha de `unnest`) e confere o lado do escrow, que precisa do escrow daquela mesma versão; por isso essa parte não passa pela fila. O assento **retido** por recompra incerta (regra 7) vai na mesma instrução **por delta**: `stack = stack + (stack da mesa − stack gravado)`, só onde `hand_number` é a mão-base do stack gravado (P-146, D-084). O escrow dele pode ter o débito incerto, e o delta o preserva; o estorno (`stack − débito`, outra transação) comuta com ele. Se a gravação de uma mão falha sem saber se aplicou, o Matchmaker guarda as duas mãos-base possíveis e manda uma linha delta para cada; o banco casa só a do `hand_number` dele. Quem saiu na mão (stack 0 na mão, forfeit) tem gravado no escrow o que a mesa deve a ele até o assento ficar livre, para o cash-out que ainda espera (quarentena, retenção) não passar do escrow (P-165). **Escrow atrasado** (P-162, D-090; `04` A7.1.1): se a gravação de um fim de mão (ou a leitura do ledger antes dela) fica sem resposta, o Matchmaker guarda a mão como mão-base possível de cada cadeira no espelho do escrow (por ocupante: o buy-in o recomeça e o assento solto o apaga) e o escrow da mesa fica atrasado até uma gravação dar certo: (a) a do fim de mão seguinte, que leva na mesma instrução as linhas atrasadas de quem **não** está na mão (saiu e espera o cash-out com a linha ainda no escrow), com o que a mesa deve a ele; ou (b) a **regravação** antes de um cash-out da mesa: numa instrução só, cada assento atrasado com o que a mesa diz que ele tem (a última mão liquidada mais as recompras depois dela; quem saiu: o que a mesa deve), na mão mais nova entre eles, então a mesa inteira fica na mesma mão. A regravação passa pelas duas conferências da regra 6. O `hand_history` vai pelo `PersistenceWorker` (fila limitada a 1.000 itens, fora do loop do Matchmaker, `INSERT … ON CONFLICT (hand_id) DO NOTHING`); fila cheia descarta a mão com log de erro e nunca segura a mesa. A banca **não** muda no payout: as fichas dos bots ficam no escrow e só entram ou saem da banca no buy-in, na recompra e no cash-out do bot (`house_ledger`, 02 §6). Atualizar a banca no payout contaria as fichas duas vezes.
3. Cash-out: `DELETE table_escrow` + crédito na carteira + `INSERT chip_ledger(table_cashout, idempotency_key = 'cashout:{tableId}:{seat}:{stateVersion}')` (bot: banca + `house_ledger(bot_cashout)`). O `stateVersion` é o do `PlayerRemoved`, único na mesa; o `handNumber` repetiria a chave para dois jogadores que sentam e saem do mesmo assento sem mão entre eles (P-70). Como as chaves de cash-out e de bot levam o id da mesa, o Matchmaker só cria uma mesa com um id que o banco ainda não conhece (escrow, `wallet_operations` ou lançamento com `ref_id` = id; SEC-M4L-02). Cash-out que volta como **replay** já na 1ª tentativa é bug crítico (log `Critical`): o escrow do jogador é devolvido com a chave `{chave}:r`, que não paga duas vezes (o cash-out só credita apagando o escrow). Replay depois de uma tentativa que lançou é o efeito dela mesma (commit sem resposta) e vale como sucesso.
4. **Crash recovery** (no boot, antes de o servidor aceitar conexões): todo `table_escrow` restante → cash-out com `reason = crash_refund` no `stack` persistido (a mão em andamento é anulada, porque o escrow reflete o fim da última mão persistida). O escrow de bots volta para `house_accounts` (`house_ledger(crash_refund)`). Um escrow por transação, chave `crash:{tableId}:{seat}:{handNumber}:{userId|bot}`: rodar de novo (outro boot no meio da recuperação) não credita duas vezes. **Escrita ainda em andamento** (P-437, SEC-R192-01, D-157): antes de listar o escrow, a api toma `LOCK TABLE table_escrow IN SHARE ROW EXCLUSIVE MODE` numa transação só dela, que não grava nada e termina logo. A trava só é concedida quando toda transação que já escreveu na tabela terminou, então o fim de mão que o banco ainda **executava** na queda fica inteiro antes da listagem (ou inteiro fora, se falhou), e o buy-in com o COMMIT em voo já é devolvido nesse boot. O `limiar_app` pode tomá-la pelo `DELETE` que já tem na tabela. O prazo é o teto do ledger (5 s), num `lock_timeout` que vale só nessa transação; vencido, sai um log `Warning` e a partida segue sem esperar. Só então valem as situações abaixo: linha que muda e buy-in que aparece depois. O `UPDATE` do fim de mão que ainda executa e já segura as linhas não mistura duas mãos (P-581, D-207): ele as trava na mesma ordem de assentos do recovery (regra 5), que espera a primeira delas; sem resposta em 5 s, a partida cai sem pagar esses assentos, e o boot seguinte paga a mão inteira. Resta a escrita do processo morto que só **começasse** a travar linhas com o recovery já devolvendo a mesa: um assento sai pelo stack antigo e outro pelo novo, com a diferença no 4404 da mesa. **Linha que muda durante o recovery** (P-418, SEC-R187-02, D-152): se o COMMIT de um fim de mão estava em voo na queda, a trava espera por ele e a linha volta com outro `hand_number`; o recovery a tenta de novo com o que a trava leu (chave da mão nova, stack dela), até 5 vezes por escrow. Assim jogador e bot recebem no próprio boot. Esgotadas as tentativas, o escrow fica no banco e a partida segue. **Conferência do ledger** (P-186, D-100; P-256, D-119; P-418): logo depois da última devolução de cada mesa, antes da primeira da mesa seguinte, o ledger da mesa (Σ débitos − estornos − cash-outs com `ref_id` = mesa, como na regra 6) tem de ser igual ao escrow que resta nela (0, no caso comum), os dois lidos na mesma consulta; diferente disso sai o 4404 da mesa com `ledger − escrow` (`04` A7.3; positivo = fichas debitadas que ninguém recebeu de volta, ex.: a contribuição ao pote de quem saiu no meio da mão anulada, LED-05/P-79). É só leitura e alerta: nada muda no banco e a leitura sem resposta (teto de 5 s por mesa) vira um 4404 da mesa "ledger não conferido", sem valor (P-217), sem derrubar a partida. Se a recuperação cai no meio, as mesas já esvaziadas já foram conferidas; a que ficou com escrow é conferida no boot que devolver o último assento dela, e nenhuma é alertada de novo. A exceção é a mesa conferida com escrow restante (tentativas esgotadas, ou buy-in que apareceu depois da listagem): sai um log `Warning` com o valor que ainda volta, e quem devolver esse escrow confere a mesa de novo e pode repetir a mesma diferença num segundo 4404. Quando uma devolução falha, a api ainda vê se a mesa dela ficou sem escrow (a última devolução gravou e só a resposta se perdeu) e, se ficou, confere a mesa antes de cair com o erro original; a conferência também não para com o cancelamento da partida. Se é essa leitura do escrow que fica sem resposta, sai o 4404 "ledger não conferido", sem valor (P-217); se a mesa ainda tinha escrow, o boot seguinte a termina e confere, e pode dar um segundo 4404 dela, este com o valor. **Janela que resta** (P-297): nada no banco registra que a conferência foi feita, então a mesa fica sem o 4404 com o valor se (a) o processo morre entre o commit da última devolução dela e o log, (b) a leitura do ledger fica sem resposta, ou a do escrow depois da falha fica sem resposta e a mesa já não tinha escrow (sai só o 4404 "ledger não conferido", sem valor; P-217), ou (c) um commit sem resposta só termina no banco depois dessa verificação. Nenhuma ficha é paga errado em nenhum dos casos. **Escrow órfão** (P-402, SEC-R180-01, D-147): se a api cai com um COMMIT em voo, o recovery do boot seguinte pode não devolver o escrow (o do buy-in ainda não aparece, ou as tentativas da linha que muda se esgotam). O Matchmaker o devolve no pedido seguinte do jogador, quando o buy-in volta `ALREADY_SEATED` ou o saldo não basta: se o escrow do jogador é de uma mesa que **este processo nunca criou**, paga o `stack` persistido, lido sob a trava do escrow e não antes dela (SEC-R187-01, P-418), com a mesma chave `crash:…` (gravado como cash-out comum, então o motivo no ledger é `table_cashout`), confere o ledger da mesa contra o escrow que resta nela (diferença ou leitura sem resposta: 4404 da mesa) e tenta o buy-in de novo. Só credita apagando o escrow, então repetir não paga duas vezes. O escrow de uma mesa deste processo nunca é tocado por aqui: viva, suspensa, em quarentena, com operação em andamento ou já encerrada (`04` A7). Que a mesa do outro processo está morta vem da mesma garantia do recovery, a instância única. A **sessão de anúncio** usa a mesma devolução (P-417, D-152): com `table_escrow` do usuário e sem assento na memória, `POST /api/ads/session` pede a devolução ao laço do Matchmaker e tenta a sessão uma vez mais; o escrow de mesa deste processo não é tocado, então a segunda tentativa volta `409 SEATED`, como o Matchmaker sem resposta em 10 s. O escrow órfão de um bot espera o boot seguinte. **Instância única** (SEC-M4L-03, condição da D-052; D-057): antes do recovery (e de qualquer outro serviço), a api toma `pg_try_advisory_lock(0x4C4D6931, 1)` de **sessão** numa conexão dedicada que fica aberta enquanto o processo vive; sem a trava em `InstanceLock:WaitSeconds` (padrão 10 s), a partida falha. Se a conexão cair, a trava some junto: a api vê a queda na hora (leitura pendente na conexão; o que ninguém avisa, como a rede muda, na conferência de `InstanceLock:CheckIntervalSeconds`, padrão 10 s), tenta retomá-la a cada 1 s e, se ela segue ocupada por 5 s (ou `WaitSeconds`, se maior), outra a tomou e esta para; a espera existe porque a sessão que cai avisa antes de soltar a trava. **Sem a trava não há débito novo** (SEC-M4L2-06, D-167): cada débito do Matchmaker (entrada direta ou pela fila, buy-in de bot, recompra do humano e do bot) pergunta ao PostgreSQL (`pg_locks`, teto de 2 s, por outra conexão) se a sessão da trava ainda a segura, **antes** de debitar e de novo **depois** do débito, antes de a mesa receber as fichas. Não segura, ou o banco não respondeu: antes, recusa `SERVER_DRAINING` sem gravar nada (a mesma chave de recompra vale depois); depois, o débito é estornado (`revert:{chave}`) e a recusa é a mesma. A segunda conferência exige a **mesma** sessão, então prova que a trava foi desta api durante o débito inteiro, commit incluído; perdida e retomada no meio não vale. A recusa é reversível e não é o modo drain (§7): mesas, fila e mãos seguem, cash-out, estorno, quarentena e gravação de fim de mão continuam, e o preenchimento com bots tenta de novo a cada 2 s. A devolução de escrow órfão também exige a trava, conferida a cada tentativa. **Janela que resta:** a trava que cai depois da segunda conferência encontra uma mesa viva comum; se outra api subir e devolver os escrows dela, o `crash_refund` baixa o ledger da mesa e o próximo fim de mão a suspende antes de gravar (regra 6), sem pagar o excesso. No escrow órfão, a janela é entre a conferência e o commit daquela devolução. Sem recovery (`Persistence:RecoverEscrowOnStartup = false`, só testes; o A6 exige ligado) não há trava.
5. **Idempotência da operação inteira** (SEC-T8-01): a `idempotency_key` fica presa ao conteúdo da 1ª operação (mesa, assento, valor; buy-in também dono e tier) e à **conta** (`wallet_operations.user_id`; recompra e estorno: o dono do escrow tem de ser a conta gravada, SEC-T8-08 a). Repetir a chave devolve o desfecho gravado, marcado como replay, sem lançamento; a mesma chave com outro conteúdo ou de outra conta dá `INVALID_AMOUNT`, sem saldo na resposta (SEC-T8-08 b). O lançamento único vem do `UNIQUE` de `chip_ledger`/`house_ledger`; o conteúdo e o desfecho, de `wallet_operations` (mesma chave, mesma transação; a operação toma `pg_advisory_xact_lock` da chave, então duas chamadas iguais ao mesmo tempo viram 1 efeito + 1 replay). **Ordem das travas** (P-137, D-141), a mesma em toda operação: (1) `pg_advisory_xact_lock` da chave da operação; (2) no estorno (de buy-in ou de recompra), a chave **original** é a (1) e a `revert:{chave}` vem depois dela; (3) no buy-in e na recompra, a linha de `users` do jogador com `FOR SHARE`, que recusa conta que não esteja `active` (§3.8.6); (4) o **assento**: a linha do `table_escrow` ou, no buy-in, que ainda não a tem, `pg_advisory_xact_lock(0x4C4D7331, hashtext('{tableId}:{seat}'))`; (5) a carteira ou a banca. **Quem já tem a conta nunca espera um assento** (P-581, D-207): com (4) e (5) na mão, o buy-in lê o escrow e recusa se o assento está ocupado ou se o jogador já tem escrow; o que essa leitura não vê não aparece até o `INSERT`, porque outro buy-in no assento espera em (4) e outro do mesmo jogador, em (5). Só o buy-in toma a trava consultiva do assento, uma por transação. O **fim de mão** é o único que trava várias linhas do escrow, e as trava do menor assento para o maior (`SELECT … ORDER BY seat FOR UPDATE` dentro da mesma instrução), qualquer que seja a ordem da lista; não toma conta nenhuma. A ordem vale no banco, sem depender da serialização do Matchmaker (antes dependia, SEC-R180-02: dois buy-ins no mesmo assento, com um fim de mão e a saída de outro bot, fechavam um ciclo). A repetição do `LedgerService` num deadlock fica só como defesa em profundidade. No crash recovery, que devolve na mesma ordem de assentos, um `UPDATE` de fim de mão que já executa não deixa mais um assento pago pela mão velha e outro pela nova (regra 4); a mistura só resta para a escrita que começa com o recovery já devolvendo a mesa. O crash recovery segue (1), (4), (5) com a chave `crash:`; o fim de mão só trava escrow; loja, recompensas e anúncios não tomam (1) a (3); a trava de instância (regra 4) é de sessão, tomada no boot com `pg_try_advisory_lock`, que não espera, noutro espaço de chaves. Quem chama **nunca** repete o efeito fora da carteira num replay: não manda `Rebuy` nem `SitDown` à mesa. Na recompra, a chave é `rebuy:{userId}:{commandId:D}`, montada no servidor a partir do `commandId` tipado (`Guid`) do hub, nunca de texto livre e nunca nula para recompra de cliente (C1, D-075; a recompra do bot usa `botrebuy:{tableId}:{seat}:{handNumber}`), e o estorno (mesa recusou depois do débito) grava a recusa na chave original (`outcome`) na **mesma transação** do crédito de volta, então repetir devolve essa recusa. O desfecho gravado é consultado antes da pré-checagem da mesa. Operação que falha (saldo, assento, valor) não grava nada: a mesma chave pode ser tentada de novo. A exceção é a chave de um buy-in estornado antes de gravar: fica recusada (regra 7). Chave com mais de 100 caracteres (ou que passe de 100 com o prefixo `revert:`) é erro de quem chama.
6. **INV-02-LEDGER** (SEC-T8-02): a cada `PotsAwarded`, o Matchmaker confere a mesa contra o dinheiro de fora, com o livro da mesa (buy-ins + recompras − cash-outs) refeito com os eventos na ordem em que os processa: `ledger da mesa (Σ débitos − estornos − cash-outs com refId = tableId, em chip_ledger e house_ledger) == livro + pendentes` e `Σ table_escrow da mesa == livro + pendentes` ("pendente" = debitado e aceito pela mesa, com o `PlayerSeated`/`PlayerRebought` ainda na fila). No PostgreSQL, os dois lados vêm da mesma consulta (`ix_ledger_ref`, `ix_house_ledger_ref`, PK do escrow), lida **duas vezes** por fim de mão (P-160, D-084): **antes** de gravar o escrow, o lado do ledger (que não depende do escrow); divergiu → alerta `INV-02-LEDGER` e a mesa é **suspensa sem gravar a mão**, então a devolução paga o escrow do último fim de mão bom mais os débitos depois dele, todo com lastro; **depois** de gravar, o lado do escrow; divergiu → alerta e suspensão com o escrow da mão. Nos dois casos, se `ledger ≠ escrow` na leitura, a devolução pelo escrow não acerta a diferença: alerta 4404 da mesa com `ledger − escrow` (positivo inclui o que quem saiu no meio da mão anulada deixou no pote). Sem resposta na leitura de antes: a mão não é gravada (o escrow fica inteiro na anterior, atrasado: regra 2). **Com assento em quarentena ou retido** (regra 7) os dois lados continuam conferidos (SEC-M4L2-07, D-167). O lado do ledger, contra o livro **mais o que está em voo** (P-181, D-090): o desvio tem de ser uma soma de subconjunto das operações sem resposta (cash-out em quarentena e estorno de buy-in incerto: 0 ou o valor; recompra incerta de assento retido: 0 ou o débito; cash-out esperando a retenção: sempre o valor). O lado do escrow, depois de gravar: `Σ escrow == ledger` na mesma consulta, porque cada operação em voo mexe nos dois na mesma transação, tenha sido aplicada ou não. Fichas sem débito deixam o ledger abaixo de qualquer soma e não são gravadas; um débito sem mesa de valor igual a uma soma passa pelo lado do ledger: num assento na mão, a gravação o apaga do escrow e o lado do escrow acusa nessa mão (4404 da mesa); num assento fora dela, é acusado quando a operação em voo se resolve (`04` A7.2, gatilho 2, SEC-R128-03). A **regravação do escrow atrasado** (regra 2) faz as mesmas duas leituras: o lado do ledger antes de gravar, contra o livro daquele momento mais o cash-out que está saindo (o livro já o descontou e a carteira ainda não pagou), e o lado do escrow depois. **Recusa do escrow** (P-183): a gravação que o `CHECK (stack >= 0)` recusa (delta negativo: o espelho diverge do banco) não é repetida e é o gatilho 2, com a mesa suspensa sem gravar a mão. Reação em `04` A7 (D-079): sem mão nova nem dinheiro novo, escrow congelado e cash-out pago pelo escrow do assento. Mesa suspensa não confere mais a `INV-02-LEDGER`; quando ela é encerrada (todo assento pago ou devolvido), o Matchmaker lê o ledger dela uma vez, **sempre** (tenha ou não havido 4404 antes nela), e dá o 4404 da mesa com `ledger final − Σ 4404 já dados na mesa` quando isso não for 0 (P-182; P-202, SEC-R128-02, `04` A7.3); a leitura sem resposta dá o mesmo 4404 "ledger não conferido", sem valor (P-217). A soma conta só os 4404 medidos no ledger da mesa: o da mesa no gatilho 2 (`ledger − escrow`) e o da devolução pelo escrow recusada; o de assento sem escrow (fichas sem lastro, nunca debitadas) fica de fora.
7. **Falha da carteira no laço do Matchmaker** (SEC-M4L-01; D-057): cada operação do ledger tem um teto de 5 s (conexão, trava da chave, instruções e commit). No laço, cada chamada tem até 3 tentativas curtas (50 e 200 ms entre elas) e cada evento de um `TableUpdate` é tratado à parte: um que falha não derruba os seguintes. Cash-out (ou estorno de um buy-in cuja resposta se perdeu) que esgota as tentativas põe o assento em **quarentena**: o jogador sai do registro e é avisado da saída na hora (como num cash-out comum), o assento fica bloqueado (o escrow ainda o ocupa) e o cash-out é repetido **fora do laço**, com a mesma chave, em 1, 2, 5, 10 e depois a cada 30 s, até pagar (ou `NOT_SEATED`: não havia escrow). A mesa só é destruída depois. Cash-out que a carteira **recusa** (no laço, ou na repetição com código ≠ `NOT_SEATED`) não deixa mais o escrow órfão: a mesa é suspensa e o escrow do assento volta com a chave `{chave}:e` (`04` A7, gatilho 3; SEC-T8-03). Com quarentena na mesa, a `INV-02-LEDGER` dela continua valendo nos dois lados, com o que está em voo (regra 6). Assento há mais de **5 min** em quarentena ou retido pela mesma operação: log `Critical` e contador `LongHeldSeats`, que vira alerta (§7; SEC-M4L2-07, D-167); a repetição continua. Gravar o escrow do fim de mão que falha deixa o da mão anterior inteiro, ou esta inteira se gravou sem resposta (uma instrução só; a próxima grava por cima; o crash recovery usa o que estiver lá); a falha que o `CHECK` recusa não é repetida (P-183, regra 6). O assento retido fica sempre na mesma mão das outras cadeiras (SEC-R117-04). **Cash-out com o escrow atrasado** (P-162, D-090; `04` A7.1.1): nenhum cash-out é pago contra o escrow atrasado (nem o de quem perdeu a mão, que caberia nele). Antes de pagar quem sai, o Matchmaker faz a regravação (regra 2) no laço, com as tentativas do laço; sem resposta, o cash-out vai para a quarentena **sem ir à carteira** e espera a **rodada da regravação da mesa** (P-201, SEC-R128-01, D-100): uma por mesa, no ritmo da quarentena (1, 2, 5, 10 e depois 30 s), com **uma** tentativa e as leituras com teto curto (500 ms; a gravação fica só com o teto do ledger, porque abandonada poderia gravar depois), por mais assentos que esperem; enquanto há rodada marcada, o cash-out seguinte da mesa só entra nela, sem tentar a regravação de novo. Rodada que dá certo (ou um fim de mão gravado no meio) devolve cada cash-out que esperava à repetição fora do laço, com a mesma chave e o valor da mesa; mesa suspensa no meio (inclusive pela conferência da regravação) devolve-o como devolução pelo escrow (a mão não gravada é anulada para todos). Um cash-out em quarentena que volta `INVALID_AMOUNT` com o escrow atrasado também espera a rodada e repete com a mesma chave (a recusa não gravou nada); não é o gatilho 3. **Buy-in incerto** (SEC-M4L2-01, D-068): no buy-in, humano e de bot, um replay que volta depois de uma tentativa que lançou é **incerto**, porque pode ser o commit da própria tentativa (resposta perdida) ou uma operação antiga com a mesma chave. A chave do humano é só do servidor, `buyin:{tableId}:{seat}:{nonce}`, com nonce aleatório novo a cada pedido (P-136, D-074, D-100): o `JoinMatchmaking` não leva chave e o `commandId` do cliente não entra nela (repassá-lo exige nova revisão do Security; os testes que repetem a chave usam a costura `MatchmakerServices.BuyInNonceFactory`, nula em produção), então o replay incerto é quase sempre o commit da própria tentativa; a regra continua como defesa em profundidade. Ninguém senta: o Matchmaker estorna com `revert:{chave}` pelo cash-out, que só credita apagando o escrow do assento (commit desta vez → as fichas voltam; operação antiga → `NOT_SEATED`, sem efeito), libera o assento (estorno sem resposta → quarentena) e recusa o pedido com `SERVER_DRAINING`; contador `UncertainBuyIns`. **Buy-in em voo** (P-137, SEC-FX-02, D-141): quando as tentativas esgotam, o débito pode ainda não ter aparecido. O estorno do buy-in toma primeiro a trava da chave original (regra 5), então um commit em voo termina antes e o estorno paga o escrow dele; sem resposta no teto de 5 s, o assento segue em quarentena. Se a chave original não tem nada gravado, o estorno grava nela, na mesma transação, o buy-in com `outcome = SERVER_DRAINING` (saldo intacto, sem lançamento) e volta `NOT_SEATED`: uma tentativa que chegue depois recebe essa recusa, sem débito nem escrow. O estorno só paga o escrow do dono daquele buy-in, e inteiro; stack diferente do buy-in é bug (`INVALID_AMOUNT`, gatilho 3 de `04` A7). Vale para humano e bot, igual em memória e no PostgreSQL. Replay sem tentativa que lançou continua recusado como na regra 5. Tratar o replay depois de uma tentativa que lançou como sucesso só vale para chaves geradas pelo servidor e conferidas como novas antes da 1ª tentativa: cash-out (regra 3), recompra (o desfecho gravado é consultado antes, regra 5) e os estornos e devoluções derivados delas. **Recompra incerta** (P-94, SEC-T8-07 / C3, D-075): a recompra (humano e bot) fica **incerta** quando o débito esgota as tentativas (pode ter sido gravado sem resposta) ou quando a mesa recusou e o estorno esgota as tentativas ou volta com erro. Nos três casos a mesa não recebe nada e o Matchmaker grava em memória o desfecho **"estorno pendente"** da chave: repetir a chave devolve a recusa (débito sem resposta: `SERVER_DRAINING`; mesa recusou: o código da mesa), nunca "aplicada", e nunca debita de novo nem vai à mesa (outro `amount` com a mesma chave: `INVALID_AMOUNT`). Débito ou estorno **sem resposta**: o assento fica **retido** até o estorno resolver: o stack dele vai ao escrow nos fins de mão **por delta** (regra 2; P-146, D-084), na mesma instrução e na mesma mão das outras cadeiras (o escrow guarda o débito incerto; gravar o stack da mesa por cima apagaria as fichas, e somar o débito ao stack criaria fichas no crash recovery se ele não foi gravado; o delta não faz nenhum dos dois), nova recompra no assento é recusada (`SERVER_DRAINING`), a `INV-02-LEDGER` da mesa conta o débito como em voo (regra 6) e, se o jogador sair, o cash-out espera (o assento fica bloqueado como na quarentena). Assim o crash recovery no meio da retenção (regra 4) paga o stack da mesa do retido, mais o débito se ele foi gravado e não estornado, e não cria nem perde fichas (SEC-R112-01, SEC-R112-04). O estorno `revert:{chave}` é repetido **fora do laço** (mesmo ritmo da quarentena) até responder: estornou → a chave passa a guardar a recusa no banco (regra 5, mesma transação); sem débito gravado (`FindTopUpAsync` sem a chave) → nada a desfazer, e a chave fica livre como em toda operação que falha (regra 5). Com a resposta, o Matchmaker faz o cash-out que esperava e solta o assento; o escrow não precisa de gravação à parte (acompanhou a mesa por delta, e o estorno, se houve, tirou o débito dele). Estorno que **volta com erro** (a carteira respondeu e recusou: só por bug) não é repetido: a chave fica "estorno pendente" em memória e a mesa é suspensa (`04` A7, gatilho 4): no laço, antes do próximo fim de mão, então o escrow guarda o débito e a devolução pelo escrow o paga de volta; na repetição fora do laço, o escrow do retido acompanhou a mesa por delta e ainda guarda o débito confirmado (`stack da mesa + débito`), então a devolução pelo escrow o paga de volta, sem 4404 (P-161, D-084). Depois que a suspensão tira o jogador, a repetição da chave volta `NOT_SEATED` (continua recusa, nunca "aplicada"). Contador `UncertainRebuys`. Depois de reiniciar, o jogador não está mais sentado (crash recovery), então a chave não alcança a mesa: `NOT_SEATED`, ou `INVALID_AMOUNT` noutra mesa.
8. **Cache de saldo** (SEC-M4L-08, SEC-M4L2-05; D-163): o `RebuyOffer.walletBalance` sai do último saldo conhecido em memória (`PgWalletService`), porque a thread da mesa não espera o banco. É só exibição: nenhum débito depende dele. Toda movimentação (buy-in, recompra, estorno, cash-out, compra, anúncio, login diário) o atualiza só depois do COMMIT. Se duas se cruzam na mesma conta, não dá para saber pela ordem de chegada qual saldo é o mais novo: o valor é descartado e o saldo é relido do banco em segundo plano, então um valor mais velho não fica por cima de um mais novo.
9. **Ajuste manual** (P-152, D-169): o `admin_adjust` feito à mão segue só o roteiro `docs/release/ajuste-manual-de-fichas.md`: roda como `limiar_app`, só com a mesa sem escrow, com a chave `adjust:{mesa}:{conta}:{n}`, e grava na mesma transação o saldo, a linha do ledger e o registro com motivo e operador em `security_flags` (`kind = manual_adjust`). A decisão da revisão de uma flag é outra linha de `security_flags` (`kind = flag_review`); a flag original não muda.
10. **Id da conta** (P-87, SEC-M4L-06, D-222): na carteira e no escrow é o uuid em formato `D` minúsculo, o mesmo texto do `sub`. Outro formato do mesmo uuid (maiúsculas, sem hífens, com chaves) não é conta: saldo 0, buy-in `INSUFFICIENT_BALANCE`, sem lançamento. Crédito nunca se perde por isso: o cash-out paga o dono gravado no escrow, recompensa e compra creditam pelo uuid, e a devolução de escrow órfão para um dono que não é conta falha com exceção, com o escrow intacto.

### 5.1 Migração da conta: vínculo, exclusão e prazos (M4-T33, D-177)

Migração `AccountLinkAndDeletion`; as tabelas e colunas estão no DDL acima. O `Down` deixa o rótulo `account_deleted` no enum, porque o PostgreSQL não tira rótulo.

**Bônus 1× por aparelho: a chave do ledger mudou.** Ela era `signup:{hash do aparelho}`, e o ledger não se edita: excluir a conta deixaria o hash do aparelho lá para sempre. Cadastro novo usa `signup:{userId}`, e quem garante o "1× por aparelho" é o `INSERT` em `signup_marks` na mesma transação (chave primária). A migração cria as marcas a partir das chaves antigas e **não toca** no ledger. As linhas antigas existem só no staging, com dados de teste; a produção nasce com a chave nova.

**`release_on`:** na exclusão, cada marca da conta recebe a data de hoje + 12 meses, a menos que outra conta não excluída use o mesmo aparelho. Se a marca volta a ser usada por uma conta nova, `release_on` volta a nulo.

**Ordem das travas.** Entrada e vínculo: (1) `pg_advisory_xact_lock` do perfil da loja; (2) no cadastro, IP e depois aparelho, como hoje; (3) a linha de `users`. Exclusão: a linha de `users` com `FOR NO KEY UPDATE` (não `FOR UPDATE`, que travaria as chaves estrangeiras de um cash-out em andamento e poderia fechar ciclo), depois `table_escrow` (só leitura) e a carteira. O `FOR SHARE` em `users` das operações do jogador vem **antes** de tudo da §5 regra 5. Quem emite sessão atualiza `last_seen_at`, então toma `FOR NO KEY UPDATE` **direto** (`FOR SHARE` seguido de `UPDATE` fecharia ciclo entre dois pedidos) e trava `users` **antes** da linha de `refresh_tokens`: a rotação lê o dono do token sem trava, trava `users`, trava o token e confere de novo. Antes ela travava o token primeiro, o que fecharia ciclo com a marcação da exclusão. O `switch` trava as duas contas na ordem do id.

**Privilégios.** O `limiar_app` continua **sem** `DELETE` nas tabelas da conta e sem `UPDATE` de `users.status`. Quem apaga são funções do `limiar_owner`, `SECURITY DEFINER` com `search_path` fixo, sem SQL dinâmico e com `REVOKE EXECUTE … FROM PUBLIC` e `EXECUTE` só para o `limiar_app` (o `grants.sql` repete o `REVOKE`, porque a restauração do backup é sem ACL). A que marca, `limiar_mark_deleting`, é interna e não é concedida a ninguém:

| Função | Faz | Recusa |
|---|---|---|
| `limiar_request_deletion(user, source, wait, by_code)` | `app`: marca `deleting` e apaga os refresh (o worker faz o mesmo quando o agendamento da web vence). `web`: agenda, com `wait` ≥ 7 dias, e registra se veio o código da conta. Pedido já aberto: nada muda. Conta `banned`: marca o perfil da loja com `blocked` antes de trocar o status | Conta já em `deleting` ou `deleted` |
| `limiar_expire_deletion_wait(user)` | Vencimento do pedido da web: marca como acima ou, sem o código e com a conta ativa usada na espera, limpa o agendamento | Sem agendamento vencido |
| `limiar_cancel_deletion(user)` | Limpa o agendamento | Sem agendamento, ou já em `deleting` |
| `limiar_finalize_deletion(user)` | O passo 3 de §3.8.6, inteiro | `status` diferente de `deleting`, ou `table_escrow` existente |
| `limiar_purge_personal_data(batch)` | Um lote da limpeza de §3.8.8, com os prazos dentro | Lote fora de 1 a 10.000 |

Um trigger em `users` recusa tirar uma conta de `deleted` e só deixa `deleting` virar `deleted`. A função da M4-T39 que limpa as compras é chamada por `limiar_finalize_deletion`, na mesma transação.

**Também mudou com a exclusão:** o motivo `account_deleted` entra como saída nas consultas de conservação (`Limiar.LoadTest/sql/conservation.sql`, `docs/qa/economy-queries.sql`, `docs/qa/ajuste-manual-diagnostico.sql`), sem ser ralo da economia; o cache de saldo (regra 8) descarta a conta na marcação; e o job de multi-conta por aparelho ignora a conta excluída, que não tem mais aparelho (a regra por rede continua valendo).

### 5.2 Migração da compra de fichas (M4-T39, D-208)

> Migração `ChipPurchases`. O `Down` deixa os três rótulos no `ledger_reason`, como a da conta.

```sql
-- ledger_reason ganha: 'chip_purchase', 'purchase_refund', 'purchase_refund_reversed'
CREATE TABLE purchase_intents (               -- abertura: feita antes da cobrança (§3.9.2)
  id           uuid PRIMARY KEY DEFAULT gen_random_uuid(),   -- vai à loja; nunca o userId
  user_id      uuid NOT NULL REFERENCES users(id),
  store        varchar(6)  NOT NULL CHECK (store IN ('google','apple')),
  sku          varchar(40) NOT NULL,
  device_mark  bytea NOT NULL CHECK (octet_length(device_mark) = 32),
  created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX ix_purchase_intents_user   ON purchase_intents (user_id, created_at);
CREATE INDEX ix_purchase_intents_device ON purchase_intents (device_mark, created_at);

CREATE TABLE purchases (                      -- um pagamento da loja; nunca apagada pela api
  id                   bigserial PRIMARY KEY,           -- id interno: é o que vai ao ledger e ao log
  user_id              uuid REFERENCES users(id),       -- nulo: sem conta, ou conta excluída
  intent_id            uuid,                            -- sem FK de propósito: ver as travas
  store                varchar(6) NOT NULL CHECK (store IN ('google','apple')),
  store_transaction_id varchar(64),                     -- orderId | transactionId; nulo só em pendente ou sem pedido
  purchase_token       text,                            -- Google: consumir e consultar; apagado na exclusão
  token_hash           bytea,                           -- SHA-256 do token; idem
  sku                  varchar(40) NOT NULL,            -- o da loja; sempre um da tabela
  chips                bigint NOT NULL CHECK (chips > 0),   -- fixado na 1ª gravação
  price_micros         bigint,                          -- o que a loja informou
  currency             char(3),
  country              varchar(3),
  is_test              boolean NOT NULL DEFAULT false,
  state                varchar(10) NOT NULL
                       CHECK (state IN ('pending','canceled','credited','voided','refunding','refunded','rejected')),
  reject_reason        varchar(12),
  refund_via           varchar(8) CHECK (refund_via IN ('store','external')),
  refund_count         integer NOT NULL DEFAULT 0,      -- o n das chaves iapref e iaprev
  refund_debited       bigint  NOT NULL DEFAULT 0 CHECK (refund_debited >= 0),
  debt                 bigint  NOT NULL DEFAULT 0 CHECK (debt >= 0),
  refund_strike        boolean NOT NULL DEFAULT false,  -- conta para a suspensão (§3.9.8)
  partial_refund       integer,                         -- milésimos de %, se a loja devolveu só parte
  device_mark          bytea,
  device_release_on    date,                            -- só em conta excluída: dia em que a marca é apagada
  store_checked_at     timestamptz NOT NULL,            -- signedDate (Apple) ou início da consulta (Google)
  created_at           timestamptz NOT NULL DEFAULT now(),
  purchased_at         timestamptz,                     -- data do pagamento na loja
  pending_seen_at      timestamptz,                     -- 1ª vez vista pendente (§3.9.6)
  credited_at          timestamptz,                     -- 1º crédito; nunca volta a nulo
  consumed_at          timestamptz,
  refund_requested_at  timestamptz,                     -- comando do PO
  refunded_at          timestamptz,
  store_refunded_at    timestamptz,                     -- a loja também devolveu
  alerts_due           integer NOT NULL DEFAULT 0,      -- bits do que se faz uma vez só (alertas, cálculo de repasse): devidos...
  alerts_sent          integer NOT NULL DEFAULT 0,      -- ...e já feitos
  UNIQUE (store, store_transaction_id),
  UNIQUE (store, token_hash),
  CHECK (store_transaction_id IS NOT NULL OR state IN ('pending','canceled','rejected')),
  CHECK ((state = 'rejected') = (reject_reason IS NOT NULL)),
  CHECK ((state = 'refunded') = (refund_via IS NOT NULL)),
  CHECK (state NOT IN ('credited','refunding') OR credited_at IS NOT NULL),
  CHECK (user_id IS NOT NULL OR debt = 0),
  CHECK (user_id IS NULL OR refund_debited + debt = CASE WHEN state IN ('refunding','refunded') THEN chips ELSE 0 END)
);
CREATE INDEX ix_purchases_user   ON purchases (user_id, id);
CREATE INDEX ix_purchases_intent ON purchases (intent_id) WHERE intent_id IS NOT NULL;
CREATE UNIQUE INDEX ux_purchases_google_intent ON purchases (intent_id)   -- D-211: uma abertura, um crédito
  WHERE store = 'google' AND credited_at IS NOT NULL;
CREATE INDEX ix_purchases_device ON purchases (device_mark) WHERE device_mark IS NOT NULL;
CREATE INDEX ix_purchases_debt   ON purchases (user_id, id) WHERE debt > 0;
CREATE INDEX ix_purchases_work   ON purchases (state, id) WHERE state IN ('pending','refunding')
  OR (store = 'google' AND state = 'credited' AND consumed_at IS NULL);
CREATE INDEX ix_purchases_alerts   ON purchases (id) WHERE alerts_due <> alerts_sent;
CREATE INDEX ix_purchases_credited ON purchases (credited_at) WHERE credited_at IS NOT NULL;

CREATE TABLE purchase_settings (              -- uma linha só (§3.9.9)
  id             boolean PRIMARY KEY DEFAULT true CHECK (id),
  sales_enabled  boolean NOT NULL DEFAULT true,
  sandbox_until  timestamptz,
  updated_at     timestamptz NOT NULL DEFAULT now(),
  CHECK (sandbox_until <= updated_at + interval '14 days')
);
```

A migração cria a linha única de `purchase_settings`. A conta, o SKU, as fichas, a loja, o aparelho, a marca de teste e o número da transação não mudam depois de gravados. O número só passa de nulo a um valor, e `credited_at` também; um trigger do `limiar_owner` recusa o resto. Quem anula `user_id` é só a exclusão; quem o preenche ou troca depois é só o `compra creditar` (abaixo).

**Ordem das travas.** A compra entra **no fim** da ordem da §5 regra 5, sem mudar o que já existe:
1. a trava de quem chama. Na compra, **uma chave por loja**: `iaptx:google:{hash do token}` e `iaptx:apple:{número}`, a mesma para app, aviso, lista e comando; as marcas de aparelho, em ordem, na abertura; a chave de sempre no resto;
2. no crédito de teste, a trava do dia, `iaptest:{data UTC}`;
3. a linha de `users`, `FOR SHARE`, no crédito e na abertura;
4. o **assento** (a linha do `table_escrow` ou, no buy-in, a trava consultiva dele; D-207), só em quem já o trava hoje;
5. a carteira;
6. as linhas de `purchases` da conta, com `FOR UPDATE`, em ordem de `id`, **sempre lidas depois da carteira**.

**Toda instrução que toca mais de uma linha de `purchases` as trava antes, em ordem de `id`**: a limpeza de 5 anos (com `SKIP LOCKED`) e o `compra revisar`, inclusive. O `intent_id` não tem chave estrangeira porque o `ON DELETE SET NULL` atualizaria compras na ordem das aberturas e fecharia ciclo com o abate (SEC-R244-04).

A linha é procurada pelo hash do token **ou** pelo número: depois da exclusão o hash é nulo, e basta a trava da linha.

Quem precisa da conta antes de travar a carteira lê a compra sem trava e confere de novo no passo 6. Retirada em que a carteira sumiu: a conta foi excluída no meio; só o estado muda. A exclusão trava `users`, a carteira e então as compras, na mesma ordem. **Quem já tem a carteira nunca espera um assento** (D-207): a abertura e o `reembolso iniciar` leem o `table_escrow` **sem** trava. No crédito, as marcas de aparelho não são travadas: a reavaliação das travas (3.9.6) pode não ver o crédito simultâneo de **outra** conta do aparelho, e só deixa de acusar.

**Funções**

| Função | Quem executa | Faz |
|---|---|---|
| `limiar_settle_chip_debt(user, credit_key)` | `limiar_app`, com os próprios direitos (não é `SECURITY DEFINER`) | O abate de §3.9.8. Trava a carteira ela mesma; sem dívida, é uma leitura no índice parcial |
| `limiar_finalize_deletion` | como hoje | Ganha §3.9.10 |
| `limiar_purge_purchases(batch)` | `limiar_app` (`SECURITY DEFINER`, como a outra limpeza) | Os três prazos de compra de §3.8.8, na mesma rodada diária |
| `limiar_purge_personal_data` | como hoje | Deixa de apagar também as flags `purchase_admin` |

**Privilégios do `limiar_app`:** `purchase_intents`: `SELECT, INSERT`. `purchases`: `SELECT, INSERT` e `UPDATE` só das colunas de estado, número, token, dinheiro da loja, dívida, datas e alertas; **sem** `UPDATE` de `user_id`, `intent_id`, `sku`, `chips`, `store`, `is_test` e `device_mark`, e **sem** `DELETE`. `purchase_settings`: `SELECT` e `UPDATE` das duas chaves e de `updated_at`. `ledger_reason` novo não pede grant.

**Roteiros que mudam junto:** `ajuste-manual.sql` (abate na mesma transação) e o desfazer dele, que só tira o que ainda houver de saldo e recusa o resto, como hoje (desfazer um débito credita, então também abate); `ajuste-manual-diagnostico.sql` (D9), `economy-queries.sql` e `conservation.sql`, com os três motivos novos; `conta-excluir-achar.sql` (recibo); `integrity-watch.sh` (os `Critical` de 4802 a 4812).

**Restaurar um backup** (P-622). O banco volta no tempo, e o dinheiro não. Antes de a api abrir, o passo que reaplica as exclusões (§3.8.6) também **desliga a venda e o sandbox**. O PO só religa depois de:
1. **Refazer os comandos dele.** Um reembolso pago por fora (Pix) voltaria como `credited`, porque nenhuma loja o conhece. Por isso o `export-deletions.sh` passa a mandar para fora, de hora em hora e cifrado, a lista dos comandos `compra` dos últimos 40 dias: data, comando, loja, número da transação e id interno; em `revisar` e `creditar`, a conta. Sem operador nem motivo. A lista é **mostrada para conferência**: uma api comprometida poderia ter posto linhas nela, então o PO a compara com os comprovantes dele antes de refazer. Ela não tem a última hora antes do desastre (SEC-R244-15).
2. **Rodar `compra conferir --dias 90`**, que reconsulta cada creditada. A lista do Google só tem 30 dias, e o backup pode ter 40.
3. **Compras feitas depois do dump:** na Apple, a varredura do boot as relê (30 dias) e credita de novo se a abertura estiver no backup. No Google não há lista de compras pagas: com o aviso já aceito e a compra consumida, só o e-mail do jogador com o recibo a revela.

**Compra em dúvida** (D-218, migração `PurchaseSupport`):
- `purchases.released_at timestamptz`: quando o PO liberou o pacote sem crédito (§3.9.9). O `limiar_app` pode gravá-la.
- `limiar_credit_doubtful_purchase(id, user, now)`: põe a conta e `credited` numa recusa em dúvida e devolve `false` se ela não for uma. `SECURITY DEFINER`, só para o `limiar_app`: ele continua **sem** `UPDATE` de `user_id`. O crédito no ledger é de quem chama, na mesma transação.
- O trigger passa a aceitar a conta de nula a um valor **só** nessa passagem: Apple, de `rejected` em dúvida, sem marca de aparelho, sem devolução e fora de teste, para `credited`.
- `purchases.presented_by uuid REFERENCES users(id)`, `presented_at timestamptz` e `presented_by_others boolean NOT NULL DEFAULT false` (P-695, D-229; migração `PurchasePresenter`, só aditiva: linha antiga fica sem ninguém até o app reenviar). O `limiar_app` pode gravá-las; o trigger não deixa trocar a conta nem a hora depois de gravadas, só anular a conta, que é o que a `limiar_finalize_deletion` faz.
- Trava: a conta que apresenta é travada em `users` (`FOR SHARE`) logo depois da chave da transação da loja, antes de carteira e compra.
- `partial_refund` de uma recusa em dúvida acompanha o que a Apple diz, sem alerta.

**Troca da conta de um crédito manual** (D-255, migração `PurchaseSwap`, só aditiva; a versão anterior da api roda sobre ela). A migração é necessária porque o banco proíbe mudar a conta de uma compra creditada, e porque a dívida da conta errada não cabe na linha, que passa a ser da certa.
- `purchases.swapped_from uuid REFERENCES users(id)`, `swapped_at timestamptz`, `swap_count integer NOT NULL DEFAULT 0` e `swap_debt bigint NOT NULL DEFAULT 0`: a conta errada da última troca, quando, quantas, e o que ela ainda deve. `CHECK`: `swap_debt` entre 0 e `chips`, só com `swapped_from`, que nunca é a própria conta da compra.
- `limiar_swap_manual_credit(id, from, to, debt, now)`: troca a conta e devolve `false` se a compra não for `credited`, da Apple, fora de teste, da conta `from`, sem abertura nem marca de aparelho, e sem dívida de troca. `SECURITY DEFINER`, só para o `limiar_app`, que continua **sem** `UPDATE` de `user_id`. O trigger confere a mesma passagem e só deixa `swap_debt` **subir** nela. O ledger é de quem chama, na mesma transação.
- `limiar_settle_chip_debt` abate também as compras com `swapped_from` = conta e `swap_debt > 0`, na mesma ordem de `id`. O `limiar_app` ganha `UPDATE` de `swap_debt`. A dívida da conta (`chipDebt`, travas) soma as duas.
- `limiar_finalize_deletion`: §3.9.10. `limiar_purge_purchases`: compra com `swap_debt` espera, como a com `debt`.
- **Travas:** a chave da loja; `users` da conta certa; as **duas** carteiras, em ordem de id da conta; as compras (a trocada e as com dívida das duas contas), em ordem de `id`. É a única transação que trava duas carteiras. Como a conta de uma compra agora pode mudar, todo comando a lê **depois** da chave da loja.

### 5.3 Trava de restauração (P-572, D-214)

Migração `RestoreHold`. O comportamento está em §3.8.6; aqui, o que fica no banco. O prazo de 1 hora fica **dentro da função**, para a api e os scripts usarem o mesmo.

| Função | Quem executa | Faz |
|---|---|---|
| `limiar_restore_hold()` | `limiar_app` e os scripts | Só leitura. `NULL` = aberta; senão o motivo: `old` (mais de 1 h), `future` (mais de 5 min à frente) ou `missing` (sem marca) |
| `limiar_heartbeat()` | `limiar_app` (`SECURITY DEFINER`) | Trava aberta: `beat_at = now()`, limpa `reapplied_at` e `reapplied_list_at` e devolve `true`. Fechada: não grava e devolve `false` |

O `limiar_app` tem só `SELECT` em `server_heartbeat` e nada em `restore_releases`: a api não consegue abrir a própria trava.

**Banco que já tinha contas quando a migração rodou:** a marca nasce com a última atividade gravada (`users.last_seen_at` ou `chip_ledger`), e não com a hora da migração. Assim, um dump anterior à migração, restaurado e migrado, também fica preso. O preço é uma liberação à mão no primeiro deploy, se ninguém jogou na última hora.

**Backup diário** (P-654, D-223). O `infra/backup/pg_dump.sh` lê a trava três vezes: antes do dump, depois dele (só então o arquivo ganha nome de backup) e antes da limpeza. Trava fechada, consulta que falha ou banco sem `limiar_restore_hold()` (migração não aplicada): ele falha, avisa o `BACKUP_PING_URL` e não apaga cópia nenhuma. Se ela fechar só durante o envio, o dump de hoje fica, porque foi conferido, e a limpeza não roda. Banco sem nenhuma conta e sem backup anterior com contas (produção nova) gera o dump e avisa sucesso, sem apagar cópia anterior. Se já houve backup com contas (marca `.com-contas` em `BACKUP_DIR`, que a limpeza não apaga, ou uma lista do `export-deletions.sh`), ele falha, avisa o monitor e não faz dump (P-685); num disco novo não há como saber. Se as contas somem no meio do backup, ele também falha. A leitura é a mesma do `export-deletions.sh` (`infra/backup/restore-hold.sh`). **Limites:** enquanto a trava estiver fechada, nada é apagado, então as cópias na VPS **passam dos 7 dias** de §3.8.6; o primeiro backup que der certo depois da liberação apaga as vencidas; no Google Cloud quem apaga é o bucket, aos 29 dias, sem olhar a trava: um banco preso por 29 dias fica sem cópia externa.

---

## 6. Estrutura do monorepo

```
/
├── AGENTS.md
├── docs/
│   ├── 01-game-design.md
│   ├── 02-economy-and-ads.md
│   ├── 03-architecture-and-protocol.md
│   ├── 04-security-and-qa.md
│   ├── 05-ui-ux-and-visual-style.md
│   ├── 06-backlog-and-milestones.md
│   ├── qa/                              # playtests, relatórios de carga, SQL de economia
│   └── release/                         # busca de marca, Termos/FAQ
├── backend/
│   ├── Limiar.sln
│   ├── Directory.Build.props            # net10.0, Nullable, TreatWarningsAsErrors
│   ├── src/
│   │   ├── Limiar.Engine/               # C# puro. ZERO PackageReference.
│   │   │   ├── Cards/                   # Card, DeckFactory (composição de 01 §2), IDeckProvider, ShuffledDeckProvider
│   │   │   ├── Rng/                     # IRandomSource, CryptoRandomSource
│   │   │   ├── Table/                   # TableEngine puro: assentos, botão, strikes AFK, entrada/saída, recompra, cleanup
│   │   │   ├── Hand/                    # HandState, HandEngine.Apply, EngineCommand, fases
│   │   │   ├── Betting/                 # BettingRound, LegalActions, validação no-limit
│   │   │   ├── Pots/                    # PotBuilder (BuildPots), PotDistributor (Distribute)
│   │   │   ├── Showdown/                # HandRanker (key de 01 §6)
│   │   │   ├── Projection/              # SeatView (visão filtrada pura, usada por bots e pelo Projector)
│   │   │   └── Events/                  # DomainEvent records
│   │   ├── Limiar.Bots/                 # BotPolicy.Decide, perfis; depende só do Engine
│   │   ├── Limiar.Contracts/            # DTOs públicos + schemas/*.json gerados
│   │   │   ├── Public/                  # PublicCardDto (sem Value), SeatDto, PotDto…
│   │   │   └── Private/                 # OwnCardDto, LegalDto
│   │   ├── Limiar.Persistence/          # EF Core + Npgsql, migrações, LedgerService
│   │   └── Limiar.Server/               # ASP.NET Core
│   │       ├── Hubs/TableHub.cs
│   │       ├── Tables/                  # TableActor, TableRegistry, TurnScheduler
│   │       ├── Matchmaking/
│   │       ├── Wallet/                  # IWalletService/IEscrowStore: InMemory* (M2) → Pg* (M4)
│   │       ├── Ads/  Security/Jobs/  Persistence/   # SsvVerifier, jobs anti-colusão, PersistenceWorker
│   │       ├── Projections/             # Projector (DomainEvent → DTO por destinatário)
│   │       ├── Purchases/               # M4-T39: lojas, avisos, varredura e comandos do PO (§3.9)
│   │       ├── Api/                     # Auth, Wallet, Rewards, Ads (SSV), Shop, Purchases
│   │       └── config/                  # economy.json, bots.json
│   ├── tests/
│   │   ├── Limiar.Engine.Testing/       # SeededRandomSource (xoshiro256**), RiggedDeckProvider, builders. Só testes/simulador
│   │   ├── Limiar.Engine.Tests/         # xUnit + FsCheck
│   │   ├── Limiar.Bots.Tests/
│   │   ├── Limiar.Server.Tests/         # vazamento de projeção, hub com clientes reais em memória
│   │   ├── Limiar.Persistence.Tests/    # Testcontainers PostgreSQL
│   │   ├── Limiar.Simulator/            # console: bot-vs-bot, invariantes, sim-report.json
│   │   ├── Limiar.HeadlessClient/       # cliente SignalR que joga com BotPolicy (testes e carga)
│   │   ├── Limiar.LoadTest/             # 1.000 conexões (04 B4)
│   │   └── fixtures/frames/             # .jsonl de frames por assento (consumidos pelo mobile)
│   └── Dockerfile
├── mobile/
│   ├── pubspec.yaml                     # signalr_netcore, riverpod, go_router, google_mobile_ads,
│   │                                    # flutter_secure_storage, freezed/json_serializable
│   ├── lib/
│   │   ├── main.dart
│   │   ├── app/                         # router, l10n, theme/ (tokens de 05 §2)
│   │   ├── core/
│   │   │   ├── net/hub_client.dart      # conexão, reconexão, envelope, Resync por gap de versão
│   │   │   ├── net/api_client.dart
│   │   │   ├── auth/                    # guest-first, refresh, secure storage
│   │   │   ├── time/server_clock.dart   # offset por mediana
│   │   │   ├── pixel/                   # PixelGrid, PixelSnap, PixelPanel, PixelDigits (05 §2)
│   │   │   ├── audio/sfx_service.dart
│   │   │   ├── lifecycle/               # background/foreground, banner de reconexão
│   │   │   └── ads/rewarded_service.dart
│   │   ├── contracts/                   # DTOs Dart gerados dos JSON Schemas
│   │   └── features/
│   │       ├── lobby/  table/  shop/  rewards/  profile/
│   │       └── table/                   # state/, layout/, widgets/, fx/, background/
│   ├── shaders/felt_waves.frag          # único shader do MVP (05 §3.2)
│   ├── assets/                          # fonts/, clareira/, sprites/{faces,backs,rewards,brand}/, sfx/, palette.gpl, LICENSES.md
│   └── test/
├── art/                                 # fontes .aseprite (não vão para o bundle)
├── tools/                               # gen_contracts.sh, check_sprites.py
├── infra/
│   ├── docker-compose.yml               # api, postgres (sem porta publicada; redes internal e edge-limiar)
│   ├── traefik/                         # borda do staging (Traefik do Coolify, D-181): rotas do Limiar, modelo
│   ├── limiar.caddy                     # site do Limiar na borda Caddy (modelo; install-site.sh instala e recarrega)
│   ├── install-site.sh
│   ├── deploy.sh                        # deploy automático do staging, chamado pelo GitHub Actions (D-240)
│   ├── ci-imagens.sh                    # CI: monta as imagens, migra um banco novo e exige /health 200 (D-261)
│   ├── conferir-ci.sh                   # trava do botão do deploy: só o que o ci-backend aprovou (D-250)
│   ├── proxy/                           # borda Caddy, para VPS sem Coolify (D-033): 80/443, redes edge-<projeto>
│   │   ├── docker-compose.yml
│   │   └── Caddyfile
│   └── backup/                          # pg_dump.sh (diário, cópia fora da VPS), lista de exclusões (de hora em hora) e restauração
└── .github/workflows/                   # ci-backend.yml (testes, simulador e imagens: ci-imagens.sh, D-261), ci-mobile.yml, deploy-staging.yml
```

---

## 7. Deploy e capacidade (perfil de 2 GB)

O Limiar cabe no perfil de uma VPS de 2 GB, definido pelos limites de memória do compose. A VPS real pode ser maior e compartilhada com outros projetos (D-033). Nesse caso os limites continuam os da tabela, e a borda é o **proxy compartilhado** da VPS: no staging, o Traefik do Coolify (`infra/traefik`, D-181); numa VPS sem Coolify, o Caddy de `infra/proxy`. Cada projeto fica numa rede própria com o proxy (`edge-<projeto>`), e o proxy tem IP fixo em cada uma. A api aceita `X-Forwarded-For` só desse IP (`ForwardedHeaders:KnownProxies`).

| Container | Limite de memória | Notas |
|---|---|---|
| `api` | 900 MB | `DOTNET_GCHeapHardLimit=0x30000000` (768 MB), `DOTNET_gcServer=0`, `DOTNET_GCConserveMemory=5` |
| `postgres` | 512 MB | `shared_buffers=128MB`, `work_mem=4MB`, `max_connections=30` |
| `caddy` | 128 MB | Só na borda Caddy (`infra/proxy`; no staging a borda é do Coolify e não conta aqui): TLS automático e proxy de WebSocket para todos os projetos. Numa VPS só do Limiar, entra nos 2 GB |
| `site` | 64 MB | Site público (`infra/site`, compose próprio): Caddy só com arquivos estáticos |

**Soma dos limites** (P-651): 900 + 512 + 64 = **1.476 MB**; com a borda Caddy, **1.604 MB**. Sobram 444 MB dos 2 GB (2.048 MB) para o sistema. O `migrate` (128 MB) roda e sai no deploy, com os outros no ar: 1.732 MB no pico.

**PostgreSQL na infra (M4-T15, D-058).** `infra/docker-compose.yml` sobe o `postgres` (17-alpine) no perfil `db`, só na rede `internal` (nenhuma porta publicada), com os limites da tabela acima, volume `pgdata`, `pg_hba.conf` próprio (pela rede entram só `limiar_app` e `limiar_owner`, só no banco `limiar`, com SCRAM; o superusuário só pelo socket do container) e o backup diário de `infra/backup/pg_dump.sh` (`pg_dump -Fc`, conferido e enviado para fora da VPS com o `rclone`; `restore-test.sh` restaura em um postgres descartável e confere carteira = Σ ledger). De hora em hora, `export-deletions.sh` manda para fora a lista de contas excluídas, que `reapply-deletions.sh` reaplica numa restauração (§3.8.6, P-541).

**Papéis do banco** (SEC-M4L-05, condição da D-052): `limiar_owner` é dono do banco e das tabelas e só o passo de migração conecta com ele; `limiar_app` é o papel da api e **não é dono de nada**: sem `ALTER`/`DROP`/`TRUNCATE`/`CREATE`/`TRIGGER`, sem `DELETE` nos ledgers, `UPDATE` só nas colunas listadas em `infra/postgres/grants.sql` (hoje: `users.last_seen_at`, `refresh_tokens.revoked_at/revoked_reason/replaced_by`, `signup_marks.release_on`, `wallets.balance/updated_at`, `house_accounts.balance`, `table_escrow.stack/hand_number/updated_at`, `wallet_operations.outcome/balance_after/updated_at`). Como só o dono desliga um trigger (`ALTER TABLE … DISABLE TRIGGER`), a conta da api, mesmo comprometida, não desliga o append-only de `chip_ledger`/`house_ledger`. Tabela nova nasce **sem acesso** para a api: a task que cria o código concede no `grants.sql` e na matriz de `DbRolesTests`, que falha se existir tabela sem decisão.

**Migrações em staging/produção** (P-76): a api não migra (`Persistence:MigrateOnStartup` desligado). O passo do deploy é o serviço `migrate` do compose: gera, das mesmas migrações do EF, o script SQL idempotente (`dotnet ef migrations script --idempotent`, no build da imagem) e o aplica com o `psql` como `limiar_owner`, sob `pg_advisory_lock`, seguido de `grants.sql`. Com `Persistence:EnforceProductionProfile` ligado (padrão em todo ambiente que não seja `Development` nem `Staging`, inclusive um nome errado, que também deixa o aviso `AMBIENTE DESCONHECIDO` no log; P-694. Nesses dois o padrão é desligado, e o compose liga), a api recusa subir se a migração estiver ligada, se o crash recovery estiver desligado ou se a conta conectada for superusuária/dona/puder criar objetos (`PersistenceProfileGuard`), e também num banco que voltou no tempo (`RestoreHoldGuard`, §3.8.6). Em `Production`, só `Persistence:EnforceProductionProfile=false` explícito desliga, e desliga junto a trava de restauração; cada partida assim deixa um aviso (`Warning`) no log.

Estimativas (devem ser validadas no teste de carga em `04`): mesa ≈ 30 KB, conexão SignalR ≈ 40 KB. Meta da v1.0: **1.000 conexões simultâneas / 250 mesas** na VPS de 2 GB, com p95 de latência comando→evento < 150 ms.

**Deploy sem perder fichas**: `POST /admin/drain` (só de dentro do container da api, por `127.0.0.1` ou `::1`; P-690) → `ServerNotice DRAINING`, recusa novos assentos e encerra as mesas no próximo `HandCleanup` (cash-out de todos). Quando não houver mais mesas, ou após 5 min, o container é trocado; antes da troca o monitor da INV-02 roda uma vez à mão (abaixo), porque o log e os contadores somem com o container (`infra/README.md`, "Atualizar"; D-115). O que restar é tratado pelo crash recovery. A api nova só sobe depois que a antiga soltou a trava de instância única (§5 regra 4): deploy lado a lado ou réplica falha a partida de propósito.

**Deploy automático do staging** (D-240; branch `staging` desde a M4-T50, §7.1): merge na `staging` com o `ci-backend` verde faz o GitHub Actions chamar `infra/deploy.sh` na VPS, por uma chave SSH que só roda esse arquivo e só com um commit da `staging`; merge na `main` não dispara nada. Chamado num terminal, o mesmo script confere o `ci-backend` pela consulta pública do GitHub, mostra o que muda e pede confirmação (10 min de prazo; os títulos de commit saem só com caracteres visíveis; P-809). **Da confirmação aceita em diante o deploy vai até o fim** (SEC-R324-01): o script e os comandos dele ignoram `INT`, `QUIT` e `TSTP`, e o terminal deixa de gerá-los (`stty -isig`, religado na saída), porque o `docker compose` volta a tratar o `INT` que herdou ignorado. Antes dela, o `Ctrl+C` cancela. As pastas de estado e de log vêm do `.env` ou do padrão, nunca do terminal (SEC-R324-05). O que é igual no staging e na produção fica em `infra/deploy-comum.sh`. Segue a mesma ordem do roteiro à mão, com backup antes da migração, e volta a imagem anterior se a api nova não passar na conferência. O log do Actions é público e leva só o andamento, sem dizer se o monitor alertou. Regras (D-250): o commit é conferido contra `refs/remotes/origin/staging` por extenso, sem tags; com outro backup em andamento o script espera até 10 min e faz o próprio dump, e sem dump terminado para antes do código, da migração e da api (o cron diário segue saindo 0 sem esperar); a pasta de estado é `700` e as cópias de log saem depois de 30 dias. O botão **Run workflow** obedece à pausa `DEPLOY_STAGING` e só sobe o topo da `staging` se os arquivos que o `ci-backend` olha forem iguais aos do último commit em que ele ficou verde (`infra/conferir-ci.sh`). Só um deploy roda por vez, e os da fila não são cancelados (`queue: max`, no job). Produção é recusada pelo script: ela só muda por um comando do PO na VPS (§7.1; `infra/README.md`, "Deploy automático do staging").

**Contadores da reação à INV-02 fora do processo** (M4-T27, P-150, D-091): `GET /admin/integrity` (mesma barreira do `POST /admin/drain`: só loopback, de dentro do container da api; `404` com corpo vazio para qualquer outra origem, inclusive outro container da rede do Docker e o proxy; P-690; a borda não publica `/admin`) devolve JSON só com números, sem mesa, usuário, carta nem token: `conservationViolationsActiveTables` (soma de `TableActor.ConservationViolations` das mesas ainda ativas; cai quando a mesa suspensa fecha, então é só observação), `conservationViolations` (gatilho 1 **acumulado desde o boot** no Matchmaker, somado a cada lote e no encerramento de cada mesa; não cai; P-192, D-100), `ledgerViolations`, `cashOutRefusals`, `suspendedTables`, `cashOutReplays`, `uncertainRebuys`, `uncertainBuyIns`, `quarantinedSeats`, `retainedSeats` (os de `04` A7.4), `longHeldSeats` (assentos que passaram 5 min em quarentena ou retidos, desde o boot; SEC-M4L2-07, D-167), `draining` e `bootedAtMs` (quando o processo subiu, epoch ms UTC do relógio do servidor: o nascimento do Matchmaker; muda a cada reinício; P-204). Os totais valem desde o boot do processo (voltam a 0 no reinício). O alerta de produção é `infra/monitor/integrity-watch.sh` (cron a cada minuto no host): lê o log da api atrás dos `EventId` 4401, 4402 e 4404 (`Critical`; e do 4405, mesa travada, P-362, §4) e compara **um a um** com a rodada anterior os contadores "sempre 0" (`ledgerViolations`, `cashOutRefusals`, `suspendedTables`, `cashOutReplays`, `conservationViolations`) e o `longHeldSeats` (o `conservationViolationsActiveTables` fica de fora): qualquer um que sobe alerta. `bootedAtMs` diferente do da rodada anterior é reinício e a base volta a 0 (numa api sem o campo, um contador que caiu faz o mesmo). O canal é o Telegram (M4-T36, D-186): `sendMessage` do Bot API, form-urlencoded, com `TELEGRAM_BOT_TOKEN` e `TELEGRAM_CHAT_ID` lidos só do `infra/.env`. A URL do Telegram (que contém o token), o chat id e a URL do heartbeat vão ao `curl` pelo stdin (`-q -K -`), fora da linha de comando (SEC-R127-02); o token não entra em log nem em mensagem de erro. `quarantinedSeats` ou `retainedSeats` > 0 por 5 rodadas seguidas viram uma linha de aviso no log do cron, sem Telegram (SEC-R127-03). O teste do script (`infra/monitor/test-integrity-watch.sh`, só bash) roda no job `monitor` do `ci-backend.yml` (P-194). Notifica pelo canal configurado no `infra/.env` (`infra/README.md`, "Alerta da reação à INV-02"). Sem dependência nova (regra de ouro 11).

**Entrega do alerta** (P-257, D-115):
- **Sem `/admin/integrity`** (api fora do ar, resposta sem os contadores): violação achada no log é avisada mesmo assim, com a indicação de que os contadores não foram lidos. A janela do log avança, para a mesma linha não voltar a cada minuto; a base dos contadores e o `bootedAtMs` guardado não. Sem violação no log, a rodada sai 2 e a janela do log fica parada.
- **Sem o log** (P-317, SEC-R160-01): `docker compose logs` que falha ou passa do prazo não impede a leitura dos contadores; o que foi lido do log pela metade é descartado. Um contador "sempre 0" que subiu é avisado na mesma rodada, e a base dos contadores avança (depois de o alerta pendente estar gravado, como em toda rodada). A janela do log **não anda**, então o que ficou sem ler é lido na rodada seguinte: o 4401, o 4402 e o 4404 não se perdem, e a violação já avisada pelo contador pode gerar um segundo aviso, pelo log. A rodada sai 2 e sem heartbeat, mesmo tendo avisado ou reenviado um pendente (P-338, SEC-R165-01): o deploy lê 1 como "pode trocar o container", e sem o log lido não pode. O 4404 não tem contador e continua dependendo do log. Log e `/admin/integrity` falhando juntos: nenhum alerta novo, sai 2 e o estado não muda.
- **Leituras com prazo** (P-288): `docker compose logs` e a leitura dos contadores têm no máximo 10 s cada (`timeout` no host; `wget -T` no container). Uma api que aceita a conexão e não responde vale como api fora do ar, e não segura o alerta já lido no log. A trava da rodada (`$ALERT_STATE_DIR/.lock`) que não abre é falha da rodada (sai 2), não "outra rodada em andamento".
- **Telegram que não aceita:** o alerta fica em `$ALERT_STATE_DIR/pending` e vai de novo a cada rodada, inclusive nas que falham, até o canal aceitar. Só resposta `2xx` com `"ok":true` é entrega: `4xx`, `5xx` e `3xx` (o redirecionamento não é seguido) deixam o alerta pendente (P-288). Enquanto houver pendente não há heartbeat e a rodada sai 1 (2 em toda rodada sem o log, inclusive a que só reenvia). O pendente é um registro único (contagem por `EventId`; valor e quanto subiu por contador), somado a cada alerta novo, então não cresce e o canal que volta recebe uma mensagem. É gravado (arquivo temporário, relido e conferido, e `mv`) antes de o estado avançar; se não puder ser gravado (disco cheio), o estado não avança. Ilegível, o aviso sai dizendo isso. A entrega é pelo menos uma vez: queda entre o envio e a retirada do pendente repete a mensagem. Sem Telegram configurado (nenhuma das duas variáveis; só uma conta como canal quebrado e o alerta fica pendente) não se cria pendente (log local, syslog e aviso no log do cron), mas o que já existe é mantido, soma os alertas novos e é registrado no log local uma vez, até o canal voltar (P-289).
- **Deploy:** `integrity-watch.sh --wait` entre o drain e a troca do container; o `--wait` espera a rodada do cron em vez de sair 0 sem rodar.

### 7.1 Servidor de produção (P-793, D-267)

**Estado:** o repositório já comporta os dois ambientes (M4-T45) e tem o `deploy-producao.sh` (M4-T46); na VPS, nada montado. As tasks são a M4-T45 a M4-T51 (`06`). **Decisão do PO em 2026-12-27 (P-797, confirmada na P-802):** produção na **mesma VPS do staging**, com a api em `api.limiar.mastsoft.tech`, e uma branch para cada ambiente: `staging` protegida para o staging, `main` para a produção. **Há veto do Security a montar a produção ali** até as condições do fim desta seção estarem conferidas (D-268). O que foi comparado e as condições dessa escolha estão no fim desta seção.

#### Nomes próprios

Uma segunda cópia do Limiar na mesma máquina, com os mesmos nomes, não sobe ao lado do staging, ela o **substitui**: o compose reconhece o ambiente pelo nome do projeto, então um `up` na segunda pasta recriaria os containers do staging com o `.env` da produção, em cima do banco do staging. Ter uma branch por ambiente **não** evita isso: a colisão é na máquina, não no git (M4-T45). Por isso tudo tem nome próprio, que continua valendo se a produção mudar de VPS um dia.

| O quê | Staging (não muda) | Produção | Como se separa |
|---|---|---|---|
| Domínio | `staging.limiar.mastsoft.tech` | `api.limiar.mastsoft.tech` (confirmado pelo PO) | `LIMIAR_DOMAIN` |
| Pasta do código e `.env` | `/srv/limiar` | `/srv/limiar-prod` | um clone por ambiente |
| Branch do GitHub | `staging` (M4-T50) | `main` | cada pasta segue a sua |
| Projeto do compose | `limiar` | `limiar-prod` | `COMPOSE_PROJECT_NAME` no `.env`, que vence o `name:` do arquivo. Separa também o volume `pgdata` e a rede `internal` |
| Imagens | `limiar-api`, `limiar-migrate` | `limiar-prod-api`, `limiar-prod-migrate` | `LIMIAR_API_IMAGE` e `LIMIAR_MIGRATE_IMAGE` no `.env`; o `deploy.sh` lê o nome dali. Com a mesma etiqueta, um build do staging entraria na produção no próximo `up` |
| Rede da borda | `edge-limiar` | `edge-limiar-prod`, com sub-rede própria | `LIMIAR_EDGE_NETWORK` (sem a linha, `edge-limiar`) |
| IPs fixos (borda e api) | os de hoje | outros, na sub-rede nova | `PROXY_IP` e `API_EDGE_IP` já existem. `PROXY_IP` errado junta todos os jogadores num IP só |
| Alias da api | `limiar-api` | `limiar-prod-api` | `LIMIAR_API_ALIAS` (sem a linha, `limiar-api`), no compose e na rota. Repetido na mesma rede, a borda dividiria os jogadores entre os dois servidores |
| Rota | `limiar.yaml` | `limiar-prod.yaml` | `traefik/gerar-rota.sh` preenche o modelo com o `.env` do clone. Os nomes de rota, serviço e middleware começam pelo nome do projeto, porque valem para todos os arquivos da pasta |
| Backup, estado do monitor e do deploy, logs | `/var/backups/limiar`, `/var/lib/limiar-*`, `/var/log/limiar-*` | os mesmos com `limiar-prod` | `BACKUP_DIR`, `ALERT_STATE_DIR`, `ALERT_LOG`, `DEPLOY_STATE_DIR` e `DEPLOY_LOG` no `.env`, nunca no terminal |
| Cron | crontab do `root` | `/etc/cron.d/limiar-prod` | arquivo próprio: o roteiro atual do alerta apaga do crontab toda linha do `integrity-watch.sh`, inclusive a do outro ambiente |

O staging fica como está: sem variável nova no `.env` dele, o compose e as rotas gerados têm de sair iguais aos de antes.

**Linha esquecida no `.env` da produção não pode passar em silêncio** (SEC-R308-03). Sem `COMPOSE_PROJECT_NAME`, o compose usa o projeto e o **banco do staging**. Sem `ASPNETCORE_ENVIRONMENT`, a api sobe como `Staging`. E qualquer variável do terminal vence a do arquivo, não só as `COMPOSE_*`. Por isso, uma conferência única (`infra/conferir-ambiente.sh`, M4-T45) roda antes de todo script e de todo cron da produção, e antes do primeiro `up`:
- roda **dentro** do script que a chama (incluída por ele, ou chamando-o com o ambiente limpo), e descarta do terminal toda variável que o compose lê, não só as `COMPOSE_*`. Um script separado não limparia as variáveis de quem o chamou;
- recusa se faltar ambiente, `LIMIAR_DOMAIN`, nome do projeto, imagens, rede, alias, IPs, `BACKUP_DIR`, `ALERT_STATE_DIR`, `ALERT_LOG`, a pasta de estado ou o log do deploy, ou se algum for igual ao do staging. `BACKUP_RCLONE_REMOTE` é exigido só nos scripts de backup e de exclusões, porque nasce na M4-T48;
- confere no resultado do `docker compose config`, **sem mostrá-lo** (ele tem segredos): projeto, volume, ambiente, tokens de tester desligados, imagens, rede, alias e IPs.

**O outro sentido também é conferido** (D-281, SEC-R320-01 e 02). No staging, a mesma conferência recusa no `.env` um nome, imagem, rede, alias, IP, pasta, arquivo de log, domínio ou remoto da produção: os do `.env.producao.example` e, com o clone dela ao lado, os do `.env` dela. Imagem com `docker.io/` ou `library/` e link para a mesma pasta contam como iguais (SEC-R320-07). As variáveis `BACKUP_*`, `ALERT_*`, `DEPLOY_STATE_DIR` e `DEPLOY_LOG` do terminal são descartadas; passa só o `BACKUP_LOCK_WAIT`. Na produção, com o `.env` do staging ao lado, são recusados os mesmos `JWT_KEY`, `PLAYER_DIRECTORY_SECRET`, `DEVICE_PEPPER`, as três senhas, os três endereços de monitor, o bot do Telegram e as três chaves secretas das lojas, sempre mostrando só o nome. A recusa num cron avisa o `/fail` do monitor dele (`BACKUP_PING_URL`, `BACKUP_DELETIONS_PING_URL`, `ALERT_HEARTBEAT_URL`), e o `ALERT_HEARTBEAT_URL` é obrigatório para instalar os crons da produção (SEC-R320-03).

Do outro lado, o `deploy.sh` exige `Staging` **escrito** no `.env` e limpa só as imagens do próprio projeto. Antes do merge da M4-T45, conferir que o `.env` do staging tem a linha: sem ela, o deploy recusa.

#### Banco e segredos

- **Banco vazio e próprio**, criado pelas migrações. Nada do staging é copiado: contas, fichas e compras de teste ficam lá.
- **Gerados na VPS de produção, nunca iguais aos do staging:** `JWT_KEY`, `PLAYER_DIRECTORY_SECRET`, `DEVICE_PEPPER` e as três senhas do banco. `DEVICE_PEPPER` e senhas vão também para o cofre do PO: perder o pepper quebra os vínculos com as lojas.
- **`.env` de produção:** `ASPNETCORE_ENVIRONMENT=Production`, `TESTER_TOKENS_ENABLED=false`, `COMPOSE_PROFILES=db`. Dono `root`, modo `600`.
- **Compra de fichas:** as chaves das lojas são **novas** na produção (conta de serviço do Google e chave de In-App Purchase da Apple). As que passaram pelo staging são **revogadas na loja**, e não só apagadas do `.env`: quem já leu uma chave continua com ela (SEC-R308-02, P-803). O mesmo vale para o segredo do Google da conta salva na loja (`GOOGLE_WEB_CLIENT_SECRET`): novo na produção, e o que passou pelo staging é desativado. A assinatura do Pub/Sub sai do staging (§3.9.13). Loja sem chave fica com a venda fechada, e o resto funciona: serve para lançar numa loja só ou sem vender.
- **Anúncios:** os blocos reais ficam só na produção, e a URL do SSV deles aponta para o domínio dela (P-113). Sem os blocos, a produção recusa todo anúncio.

#### Rede, borda e memória

- Nenhum container publica porta. Só a borda publica 80 e 443; SSH só por chave. Access log desligado, porque o JWT vai na URL do WebSocket.
- A borda é o Traefik do Coolify, que entra na rede `edge-limiar-prod` com IP fixo. Mudar as redes dele recria o proxy e derruba por instantes **todos** os projetos da VPS: fazer fora do horário de jogo. O IP vive na configuração do proxy e se perde se alguém a redefinir no painel; aí caem os dois ambientes.
- **IPv6 (P-691):** a borda já foi conferida no staging, mas ganha uma rede nova. Repetir a conferência antes de o domínio ganhar `AAAA`.
- **Memória:** os limites da tabela do §7 valem **por ambiente**. Os dois e o site somam 2 × (900 + 512) + 64 = **2.888 MB**, fora o Coolify, os outros projetos e o build do .NET, que o staging repete a cada merge que mexe no servidor. **Medir a memória livre antes de montar**, também durante um build, e pôr limite em todos os projetos da máquina (MV-6). Se não couber, a decisão volta ao PO.

#### Backup, exclusões e alerta

Os mesmos scripts do staging, com destino e avisos próprios:
- **Backup diário:** bucket, conta de serviço e remoto `crypt` próprios, com outra senha e outro sal, guardados no cofre. As regras do bucket são as da D-192, que a Política §9 descreve. RPO de até 24 h (aceito pelo PO, P-98).
- **Lista de exclusões** de hora em hora, no mesmo remoto (P-541).
- **Três monitores separados** dos do staging: backup, lista de exclusões e silêncio do alerta.
- **Alerta no Telegram** (P-190): bot próprio. A mensagem leva o domínio, então dá para ver de qual ambiente veio.
- **Cópia da hospedagem:** ela traz a VPS **inteira** de volta. Restaurá-la por causa do staging também volta a produção no tempo, com as compras feitas desde então. Por isso, com a produção no ar, problema só do staging se resolve pelo dump dele, nunca por essa cópia.

#### Trava de restauração

É a mesma (§3.8.6), e cada banco tem a sua. Na produção:
- api parada por mais de 1 hora só volta com liberação registrada do operador; nenhum script a libera;
- o ensaio de fechar e liberar é feito no staging (P-653) antes de a produção receber jogadores;
- dump de um ambiente nunca é restaurado no outro. Os remotos separados reduzem o engano, mas os dois ficam na mesma máquina: conferir o nome do remoto antes de restaurar.

#### Branches: `staging` e `main` (M4-T50)

```
branch da task ──PR──► staging ──CI verde──► staging atualizado (automático até a M4-T47; depois, por comando do PO)
                          └──PR aprovado pelo PO──► main ──comando do PO na VPS──► produção
```

- **As duas são protegidas do mesmo jeito** (D-243): só por PR, com `ci-backend-ok`, `ci-mobile-ok` e `ci-site-ok` verdes, sem force-push e sem apagar, também para o dono. "Aprovado pelo PO" é ele fazer o merge: o GitHub não obriga, porque os PRs saem da conta dele (SEC-R282-01).
- **A branch padrão do GitHub passa a ser a `staging`.** O deploy é disparado por `workflow_run`, que [só existe e só roda pela versão do arquivo na branch padrão](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#workflow_run), com a referência dela. O ambiente `staging` do GitHub [confere essa referência](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments#deployment-branches-and-tags): com a `main` de padrão, um ambiente que só aceita `staging` recusaria todo deploy. Além disso, PR novo já nasce apontado para o lugar certo. O clone da produção precisa pedir a `main` por extenso.
- **PR de `staging` para `main`: só por merge commit**, imposto por uma regra do GitHub na `main` (o repositório aceita os três tipos). Squash e rebase dão o mesmo conteúdo, mas a `main` perde a ligação com a `staging`, e o PR seguinte repete commits antigos e entra em conflito.
- **O app de produção** (`FLAVOR=prod`) sai de um commit da `main`; o de teste, da `staging`. O site é conteúdo de produção: depois da M4-T47, é publicado a partir de `/srv/limiar-prod`.
- **Duas barreiras no disparo** (SEC-R308-05): com a `staging` de padrão, `github.ref` é ela em **todo** `workflow_run`, inclusive no que veio de um push na `main`. Além do filtro `branches:`, no ramo `workflow_run` do `if`, o job exige também `github.event.workflow_run.head_branch == 'staging'`. O ramo do botão continua exigindo `github.ref` na `staging` e o job `botao` verde.
- **Trocar o destino de um PR** não roda o CI de novo (SEC-R287-01). Os três workflows passam a rodar também na troca de destino, e nela o `mudou` roda tudo (SEC-R314-01): o verde antigo vale até a rodada nova terminar, e o merge só vem depois dela.

**Deploy do staging, antes e depois da M4-T47** (MV-3; **decisão do PO**, D-269). É o caminho mais simples e sem custo:
- **Até a M4-T47:** continua automático, como hoje.
- **Antes de a produção subir:** o automático é desligado de vez. A chave sai da VPS, os segredos saem do GitHub e o `deploy-staging.yml` sai do repositório. Só pausar pela variável não basta.
- **Depois:** o PO atualiza o staging na VPS com o mesmo `deploy.sh <commit da staging>`. Chamado por alguém num terminal, ele confere sozinho se o `ci-backend` aprovou aqueles arquivos, mostra o que muda e pede confirmação: sem o Actions, ninguém mais faz isso.
- **Depois da M4-T47, sem terminal o `deploy.sh` recusa:** o modo do Actions sai do script junto com o workflow.
- **A conferência do CI na VPS**, no staging e na produção, usa a consulta pública do GitHub, sem token na máquina. Sem resposta, recusa. O `conferir-ci.sh` não serve ali: ele pede token e obedece à pausa do automático.
- **O registro do que rodou no staging é escrito pelo `deploy.sh`**, e não pelo Actions, então a conferência da produção vale nos dois modos. Por isso o staging nunca é atualizado por fora dele.
- O código da `staging` continua rodando como root nessa hora: o PO lê o que mudou antes de confirmar.

**Correção urgente em produção:**
1. Branch `fix/` a partir da `main`, PR direto para a `main`, CI verde e merge do PO. Só para o que não pode esperar a `staging`.
2. Na VPS, `deploy-producao.sh --urgente "<motivo>" <commit>`.
3. **Logo depois, PR da `main` para a `staging`**, também por merge commit. Com conflito, ele é resolvido numa branch a partir da `staging`. Enquanto a correção não voltar, o conteúdo das duas difere, e o script recusa a versão normal seguinte: esquecer não passa em silêncio.

**Ordem da virada** (sem deploy indevido e sem perder PR aberto; o PO confirma cada mudança no GitHub e na VPS):
1. Combinar uma pausa nos merges, listar os PRs abertos e esperar a fila do deploy esvaziar. Pôr `DEPLOY_STAGING` diferente de `ligado`.
2. Merge do PR da M4-T50 na `main`, com o deploy pausado.
3. Criar **primeiro a regra de proteção** para o nome `staging`, igual à da `main`, e só então a branch, **nesse mesmo commit**: assim ela nunca existe desprotegida. Se a regra impedir criar a branch, ajustar só a exceção de criação, nunca tirar a proteção. Na `main`, acrescentar a regra que só aceita merge commit.
4. Trocar a branch padrão para `staging`. No ambiente `staging`, aceitar só a branch `staging`.
5. Apontar cada PR aberto para a `staging` e conferir com a lista do passo 1. As duas branches são iguais nesse momento, então a diferença de nenhum PR muda.
6. Na VPS, rodar o `deploy.sh` à mão com esse commit. O script antigo, que está lá, ainda confere contra a `main`, e o commit está nas duas: ele o aceita e deixa no lugar o script novo. Sem este passo, o primeiro deploy da `staging` seria recusado. Depois, pôr o clone do staging na branch `staging`.
7. Religar `DEPLOY_STAGING` e provar com um merge pequeno na `staging`, que tem de subir, e com o PR seguinte para a `main`, que **não** pode disparar nada. O botão do deploy recusa até o `ci-backend` ficar verde uma vez na `staging`.

**Desfazer a virada**, se algo der errado: pausar `DEPLOY_STAGING`; voltar a branch padrão e o ambiente `staging` para a `main`; levar à `main` o que só a `staging` tiver; apontar os PRs abertos de volta; reverter na `main` o PR da M4-T50; e atualizar a VPS à mão. O script que está lá só aceita commit da `staging`, então é preciso pôr o clone do staging de volta na `main` e seguir o roteiro "Atualizar" do README. É a única exceção à regra de só atualizar o staging pelo `deploy.sh`.

#### Como uma versão chega à produção

O merge na `staging` leva ao staging (sozinho ou por comando do PO, acima). O merge na `main` **não atualiza nada**: diz que a versão está aprovada. Quem a põe no ar é o PO, com um comando na VPS:

1. Em `/srv/limiar-prod`, o PO roda `infra/deploy-producao.sh <commit da main>` (M4-T46).
2. O script **recusa** se: não houver um terminal com alguém digitando; o ambiente não for `Production`; o commit não estiver em `refs/remotes/origin/main`, por extenso e sem tags (D-250); for mais velho que o que está no ar; o `ci-backend` não tiver aprovado aqueles arquivos na `staging` (ou na `main`, se for urgente); houver arquivo alterado à mão; ou o commit não tiver passado pelo staging.
3. **"Passou pelo staging" são duas conferências:**
   - **Veio da `staging`:** o conteúdo inteiro do commit (a *tree* do git) é igual ao de algum commit da linha principal de `refs/remotes/origin/staging` (`--first-parent`). Compara conteúdo porque o commit do PR para a `main` é sempre novo:

     | Tipo de merge | O que a `main` recebe | A conferência |
     |---|---|---|
     | Merge commit (o único usado) | commit novo, que tem o topo da `staging` como segundo pai | passa |
     | Squash ou rebase | commits novos, sem ligação com a `staging` | passa, mas não se usa (acima) |
     | Correção direta na `main`, ou ainda não devolvida | conteúdo que a `staging` não tem | recusa |

   - **Rodou lá:** o `deploy.sh` registra em `no-ar-historico`, na pasta de estado dele, cada commit que ficou no ar no staging, e um deles tem de ter iguais todos os arquivos que o `ci-backend` olha. Como as duas cópias estão na mesma VPS, o script lê esse registro direto, **só como dado**: arquivo comum, linhas de 40 letras, nunca executado nem incluído. As conferências de git usam o clone da produção, nunca o do staging. Um commit que só mudou docs ou o app não gera deploy e passa pelo anterior.
   - **O CI, na consulta pública,** vale se algum dos 100 últimos commits verdes do `ci-backend` na branch tem aqueles arquivos iguais: a versão aprovada costuma ser mais velha que o topo da `staging`. No `deploy.sh` segue valendo só o último.
4. Com `--urgente "<motivo>"`, só as duas conferências do item 3 são dispensadas. O motivo é obrigatório, sem quebra de linha nem caractere de controle, e fica no registro da VPS. O script lembra de devolver a correção para a `staging`.
5. Ele mostra a versão no ar, a nova, os commits entre elas e as migrações que vão rodar. **A aprovação final é o PO comparar o commit com o da tela do GitHub e digitar o começo dele**, em até 10 min. Não há opção para pular: a segunda fase do script (`--continuar`), chamada à mão, recusa.
6. Segue a ordem do staging: backup terminado, código, imagens, drain, monitor, api parada, migração, api nova, papéis do banco e `smoke.sh`. Falhou antes de parar a api, a antiga continua. Falhou depois, volta a imagem anterior, no banco já migrado.
7. **Diferença do staging:** se o monitor alertar, o script guarda o log e pede nova confirmação. A confirmação é digitar `TROCAR`, diferente da primeira. Sem ela, reinicia a api antiga e para.
8. **Aviso no Telegram a cada versão**, com o commit e se foi urgente (SEC-R308-08). Se o Telegram não aceitar, a versão fica e o script diz que o aviso não saiu.

**Versão ruim que passou em tudo** (SEC-R308-09): o script não aceita commit mais velho, nem com `--urgente`. O PO volta a imagem anterior pelo roteiro "Voltar para a imagem anterior da api" (o limite de 1 hora vale para a api **parada**, ou para uma imagem anterior à trava) e, em seguida, faz um PR de reversão para a `main` e o sobe com `--urgente`. A reversão também volta para a `staging`. As migrações não voltam; a imagem anterior roda no banco novo.

**O que é barreira e o que é cuidado.** O terminal, a confirmação e o registro do staging barram **engano**: um programa com a chave SSH do PO também abre um terminal e digita, e quem tem root escreve no registro. A barreira é o acesso: a chave que entra na produção exige toque ou biometria **a cada uso** (MV-4, SEC-R308-04).

O GitHub não tem chave, segredo nem workflow da produção, e o `infra/deploy.sh` continua respondendo `RECUSADO` na pasta dela (`04` A6). **Enquanto o deploy automático estiver ligado**, quem faz merge na `staging` chega a root na máquina, sem passar pela `main` nem pelo PO: por isso ele é desligado antes de a produção existir (MV-3). Mudança no `.env`, na borda ou no cron é feita à mão, com o PO.

#### Decisão: mesma VPS do staging (P-797)

| | (a) Mesma VPS do staging: **escolhida pelo PO** | (b) VPS separada: recomendada na comparação |
|---|---|---|
| **Risco** | **Alto.** Quem faz merge na `staging` manda no staging como root, e portanto na produção. Um build, um disco cheio, uma mudança no proxy ou uma restauração por causa do staging atinge quem joga | O staging e os outros projetos ficam fora do alcance |
| **Trabalho** | Sem máquina nova. Mexer no proxy de todos os projetos e cumprir as condições abaixo | Preparar uma máquina e manter dois sistemas atualizados |
| **Custo** | Nenhuma mensalidade nova, se a memória couber | Mais uma mensalidade de VPS |

O PO escolheu (a) em 2026-12-27 e a confirmou no mesmo dia, em definitivo, **por custo** (P-802, D-269), depois de ler o veto do Security e a recomendação por uma VPS própria.

**O veto continua** (D-268, [`p798-producao-security-review.md`](reviews/p798-producao-security-review.md)). Ele só cai quando o **Security** conferir as sete condições, antes de existir qualquer dado de jogador na produção:

| | Condição | Onde |
|---|---|---|
| MV-1 | Só o PO chega a root: inventário de contas, chaves, painéis e serviços com poder de administrador ou controle do Docker, sem nenhum de outra pessoa nem de automação | M4-T51; repetida na abertura da M4-T47 |
| MV-2 | O código de outros projetos, ou de outra pessoa, não escolhe o que roda com poder sobre a máquina: nem disco montado, nem modo privilegiado, nem acesso ao Docker | M4-T51 |
| MV-3 | O staging não recebe root pelo GitHub: deploy automático desligado e chave retirada | abertura da M4-T47 |
| MV-4 | Acesso do PO por chave com toque a cada uso, uma chave reserva guardada e o console da hospedagem testado | M4-T51 |
| MV-5 | O painel da borda é só do PO, com segundo fator e fora da internet aberta | M4-T51 |
| MV-6 | Memória medida e limite em todos os projetos | M4-T51 |
| MV-7 | **Aceite por escrito do PO** do que sobra: o sistema é o mesmo, então uma falha dele, da borda ou da conta da hospedagem atinge tudo; e uma máquina que já foi compartilhada não pode ser provada limpa sem reinstalar. **Ainda falta:** escolher a VPS não é esse aceite | PO |

**As condições valem enquanto a produção estiver nesta máquina.** Conta, chave, projeto ou acesso ao painel novo passa antes pelo Security, e a M4-T16 confere de novo.

**Abertura da M4-T47, nesta ordem:**
1. Pausar o deploy automático e esperar a fila esvaziar.
2. Tirar a chave da VPS e os segredos do GitHub.
3. Remover o workflow e o modo do Actions do `deploy.sh`.
4. Provar o deploy do staging à mão.
5. Repetir o inventário da MV-1 e comparar com o da M4-T51: contas, grupos e regras de administrador; chaves SSH de todas as contas e configuração do SSH; tarefas agendadas e serviços; containers (modo privilegiado, discos, acesso ao Docker, portas); contas e tokens do painel da borda; o clone do staging; e os deploys do intervalo, cada um ligado a um merge que o PO reconhece.
6. O Security confere MV-1 a MV-7.
7. Só então montar a produção.

Os passos 5 e 6 se repetem se passarem **mais de 7 dias** entre a conferência e o primeiro container da produção, ou se algum acesso mudar.

Aprovar o deploy no ambiente do GitHub **não** substitui nenhuma delas: a aprovação e a mudança dessa regra podem ser feitas com a mesma credencial que faz o merge. As evidências vão ao Security fora do repositório, que é público.

**Mudança futura para uma VPS separada:** o domínio e os nomes são os mesmos, então o app não muda. É preciso preparar a máquina e a borda dela, parar a api, levar o banco, liberar a trava de restauração e trocar o DNS. O registro do staging deixaria de estar na mesma máquina: a conferência "rodou lá" precisaria de outro caminho. A hospedagem no Brasil e as cópias semanais têm de continuar como a Política diz (§4.7 e §9), ou ela muda antes. Pede task própria.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-000 | Versão inicial (protocolVersion 1) | Backend & Engine Dev |
| 2026-12-04 | M1-T3 | §2.3: `HandState`/`PlayerHand` alinhados ao engine (stack, ordem de ação, escolha pendente; `Start`/`Apply` com `EngineContext`) | Backend & Engine Dev |
| 2026-12-04 | M1-T5 | §2.3: relógio de `Apply` via `EngineContext.NowMs`; fase `HitOrStay` turno a turno (comando `HitOrStay`, eventos `TurnStarted`/`PlayerHit`/`PlayerStayed`/`HitPhaseEnded`) | Backend & Engine Dev |
| 2026-12-04 | M1-T4 | §2.3: `BettingState`, `Pots`, `PlaceBet`/`BettingRules.Legal` e encadeamento Betting(1) → HitOrStay → Betting(2) (sem mudança no contrato SignalR) | Backend & Engine Dev |
| 2026-12-04 | M1-T8 | `Engine/Table/`: `TableEngine` puro (`TableState`, comandos `SitDown`/`LeaveTable`/`Rebuy`/`RebuyTimeout`/`StartHand`/`PlayHand`/`HandCleanup`), liquidação Showdown/Payout e comando interno `Forfeit` da mão. Eventos de domínio novos (`PlayerForfeited`, `PlayerRemoved`, `RebuyOffered`, `ShowdownRevealed`, `PotsAwarded`, `HandEnded`…) mapeiam 1:1 para §3.6; sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-05 | M2-T3 | `Server/Tables/`: `TableActor` (`Channel` com leitor único, sem locks), `TurnScheduler` (1 `TurnTimeout(turnId)` pendente; disparo antigo descartado, AFK-05), bots com atraso uniforme 2.000–4.000 ms e decisão semeada por `BotSeed` (fluxo SHA-256, só para bots), `IClock`/`SystemClock`, `HandCleanup`/`RebuyTimeout` agendados, início automático com ≥ 4 prontos. Saída: `TableUpdate` com `stateVersion` +1 por evento (§3.2). Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-05 | M2-T5 | `Server/Hubs/`: `TableHub` (`[Authorize]`, identidade = claim `sub`), porta `ITableGateway` (fake nos testes; real na M2-T6), `CommandIdempotencyCache` (`userId`+`commandId`, 60 s), `ConnectionRateLimiter` (10/s deslizante; cada comando recusado = 1 excesso; 3º em 60 s → `Abort`), JSON estrito (`HubJson`: `UnmappedMemberHandling.Disallow`, enum só por nome), `AddLimiarHub()`/`MapLimiarHub()` (JWT por `?access_token=`, keep-alive 10/30 s, mensagem ≤ 4 KB). `Resync`/`SyncClock` sem `commandId` respondem com `commandId` vazio (`00000000-…`). Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-05 | M2-T4 | `Server/Projections/`: `Projector` (`TableUpdate` → `OutboundFrame` já serializado com `ContractJson`, destinatário `Group`/`Player`/`GroupExcept`), `EventRouting` (todo `DomainEvent` mapeado; nenhum é omitido: eventos internos e de assento saem como `SeatChanged` sem `cards`/`isYou`, `RebuyOffered` vira `SeatChanged` para os outros), `IFrameDispatcher`, `ProjectingEventSink`; `playerId` público opaco por mesa (`IPlayerDirectory`). Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-05 | M2-T7 | `Server/Matchmaking/`: `Matchmaker` actor único (§4 passos 1–6; exclusão por `device_hash` e rede IPv4 /24 ou IPv6 /64; bots até 4 após 10 s; fila do tier com troca bot → humano no `HandCleanup` via `TableActor.ReleaseBotAtCleanupAsync`/`ResumeStart`, início segurado ≤ 3 s), `Server/Tables/TableRegistry.cs`, `Server/Wallet/` (`IWalletService`/`IEscrowStore` + `InMemory*`). Chave de cash-out em memória: `cashout:{tableId}:{seat}:{stateVersion}` (a de §5 regra 3 repete se dois jogadores entram e saem do mesmo assento sem mão entre eles; revisar no M4). Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-05 | D-024 | §3.5: `Legal.allInAmount` passa a `int64 \| null` (null = all-in indisponível por BET-05; nunca `0`) e tabela com o significado de `null` em `minBet`/`minRaiseTo`/`maxRaiseTo`/`allInAmount`; `playerId` opaco (HMAC por mesa). §3.6: `TableSnapshot.reveal { deadline, readySeats, yourChoice }` em `Dealing.ChoosingReveal` (PROJ-07); regras de entrega já implementadas na M2-T4 (internos → `SeatChanged`, `RebuyOffer` só ao dono, `PlayerRemoved` grupo + removido, `TurnStarted` superado com `legal: null`). `protocolVersion` continua **1**: ainda não existe cliente do protocolo (app no M3, headless na M2-T10), então nenhuma versão distribuída quebra. Código (`Contracts`, schemas, `Projector`) em task posterior | Backend & Engine Dev |
| 2026-12-05 | M2-T6 | Integração (D-023): `SignalRFrameDispatcher` (grupo da mesa = membros em memória `playerId` interno → conexão, não grupo do SignalR; fila limitada por conexão, 512 frames, com leitor único que envia em ordem; fila cheia fecha a conexão e ela volta com snapshot), `ConnectionRegistry` (§3.1: conexão nova substitui a antiga, que recebe `SessionReplaced` com `tableId: ""`, `stateVersion: 0`, `payload: {}` como último envelope e é fechada), `TableSubscriptions` (entrada no grupo + `TableSnapshot` lidos juntos na thread da mesa: sem buraco nem duplicata de versão; ao conectar e ao sentar, inclusive saindo da fila; sai do grupo ao receber o próprio `PlayerRemoved`), `SnapshotBuilder` (mesmo caminho do snapshot automático e do ack do `Resync`; os eventos > V podem chegar antes do ack do `Resync`: o cliente os guarda e descarta os ≤ V), `TableGateway` (`handId` ≠ mão atual → `STALE_TURN`; `LeaveTable`/`Rebuy` pelo Matchmaker), DI no `Program` (`PlayerDirectory:Secret` ≥ 32 bytes obrigatório; `ForwardedHeaders` só com `ForwardedHeaders:KnownProxies`/`KnownNetworks` configurados, senão o middleware nem entra; `Matchmaking:ExcludeSameNetwork`). Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-06 | M2-T8 | `Server/Tables/TableActor.Cash.cs`: livro de fichas por mesa (INV-02 conferida a cada lote), `LeaveTable`/`Rebuy` condicionais ao ocupante e pré-checagem da recompra antes do débito. Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-06 | D-030 | §5 regras 5 e 6 (`fix/recompra-replay-sem-debito`, SEC-T8-01/02): `IWalletService` com replay marcado (`WalletResult.Replayed`), chave presa ao conteúdo, `FindTopUpAsync`, estorno grava a recusa na chave e `GetTableNetAsync`; Matchmaker com `INV-02-LEDGER` a cada fim de mão. Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-07 | D-033 | §1, §6 e §7: borda num proxy Caddy compartilhado da VPS (`infra/proxy`), com rede própria por projeto (`edge-limiar`) e IP fixo do proxy; o compose do Limiar só sobe a api (sem porta publicada) e o site vai em `infra/limiar.caddy` (`install-site.sh`). A api confia no `X-Forwarded-For` só do IP do proxy (SEC-T12-06; sai o `ASPNETCORE_FORWARDEDHEADERS_ENABLED`). Os limites de memória continuam os do perfil de 2 GB mesmo numa VPS maior. Sem mudança no contrato | Backend & Engine Dev |
| 2026-12-16 | D-050 | §3.7 auth guest (M4-T3): validação do corpo, bônus de cadastro 1× por `device_hash` pela `idempotency_key` `signup:{hex}`, 3 guests/IP (IPv6 /64)/24 h, refresh com rotação e reuso → revoga todos, `link` = 501, rate limit 10/min/IP, corpo de erro REST, claim `device_hash`, validação de vida do JWT e `tester_` (SEC-T16-01). §5: `users.signup_ip_hash`/`signup_net_hash` + índice `ix_users_signup_ip` (o limite por IP precisa de onde contar; o hash com pepper evita guardar IP em claro). Rotas novas, sem quebra: `protocolVersion` continua 1 | Backend & Engine Dev |
| 2026-12-16 | D-051 | §5 (M4-T2, P-70, P-71; Security aprova, toca o ledger): `ix_ledger_ref`; `house_ledger` (banca com lançamentos, 02 §6) e `wallet_operations` (conteúdo, conta e desfecho de cada chave); append-only imposto por trigger em `chip_ledger`/`house_ledger` (P-71); regra 2: escrow gravado pelo Matchmaker e `hand_history` pelo `PersistenceWorker`, banca sem mudança no payout; regra 3: chave do cash-out com `stateVersion` (P-70, o código já usava); regra 4: chave e ordem do crash recovery; regra 5: chave presa à conta e replay sem saldo (SEC-T8-08 a/b), estorno e desfecho na mesma transação (C2); regra 6: uma consulta por fim de mão (SEC-T8-08 d). Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-16 | D-057 | M4-T25 (correções do Security do lote T2/T3/T19, D-052, D-053, D-056): §3.1 a conexão do hub fecha no `exp` do JWT (SEC-M4L-04); §3.7 janela de tolerância de 60 s no reuso de refresh (D-053); §5 `refresh_tokens.replaced_by`/`revoked_reason` (migração `RefreshReuseWindow`; revogados antigos ficam `reuse`), `ix_wallet_operations_table`; regra 3: id de mesa conferido no banco e replay no cash-out = crítico (SEC-M4L-02); regra 4: trava de instância única (SEC-M4L-03); regra 7 nova: falha da carteira no laço do Matchmaker (tentativas, quarentena fora do laço, timeout de 5 s; SEC-M4L-01); `reason` do `chip_ledger` como parâmetro tipado (SEC-M4L-07 b); §7 deploy depende da trava. Sem mudança de regra de `01`/`02`/`04`; sem quebra de contrato (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-16 | D-055 | §3.7 (M4-T5): `/api/rewards/*` só existem com `ConnectionStrings:Limiar` (como o auth guest). `dailyLogin.streakDay` = dia do resgate de hoje se `claimedToday`, senão o dia que o próximo resgate vale; `nextAmount` = o que o próximo resgate paga; `ads.nextAvailableAt` = `null` até a M4-T7. Resgate: log + carteira + `chip_ledger(daily_login)` numa transação (trava só a linha de `wallets`, sem `wallet_operations`; cache de saldo do `PgWalletService` atualizado por `NotifyBalance`, SEC-M4L-08), `idempotency_key = 'daily:{userId}:{AAAA-MM-DD}'`, dia UTC do relógio do servidor; conta sem carteira (ou `sub` não uuid) → `401`. Sem mudança de regra de `02`; sem quebra de contrato | Backend & Engine Dev |
| 2026-12-16 | D-058 | §7 (M4-T15; Security aprova, toca o ledger): PostgreSQL no compose de staging e produção (perfil `db`), papéis `limiar_owner`/`limiar_app` (SEC-M4L-05), migração como passo do deploy (P-76: script SQL idempotente + `psql`, `MigrateOnStartup` desligado), `Persistence:EnforceProductionProfile` e backup diário fora da VPS (`rclone`). Sem mudança no contrato SignalR/REST | Backend & Engine Dev |
| 2026-12-16 | D-060 | §3.7 (M4-T9; Security revisa, toca o ledger): contrato da loja detalhado (erros, chave idempotente presa à conta e ao item, `rarity`/`type`); seed dos 18 itens por migração (`ShopSeed`, `Seed/cosmetics.sql`); itens grátis concedidos no cadastro | Backend & Engine Dev |
| 2026-12-18 | D-063 | §3.7 (M4-T7; Security revisa, toca SSV e ledger): contrato de `/api/ads/session` e `/api/ads/admob/ssv` detalhado (ordem da verificação, `400`/`503`/`200`, formato do callback, chaves em cache, `ad_unit` permitido, crédito numa transação com chave `ad:{transaction_id}`, slot decidido no crédito, sessão aberta reaproveitada, intervalo contado do último crédito, rate limit 30/min/usuário); `ads.nextAvailableAt` do status deixa de ser sempre `null` (D-055). Sem mudança de regra de `02`; sem quebra de contrato (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-18 | D-068 | §5 regra 7 (`fix/buyin-replay-apos-falha`, SEC-M4L2-01, veto D-065; Security aprova, toca o ledger): buy-in (humano e bot) com replay depois de uma tentativa que lançou é incerto: estorno `revert:` + recusa `SERVER_DRAINING`, nunca senta; o replay tratado como sucesso fica só para cash-out, recompra e estornos. §3.4: `SERVER_DRAINING` também é a recusa do assento por falha da carteira. Sem quebra de contrato (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-18 | D-075 | §3.3 `Rebuy` e §5 regras 5 e 7 (M4-T18, P-94, condições C1 e C3 do Security; Security aprova, toca o ledger e o hub): chave da recompra `rebuy:{userId}:{commandId:D}` com o `commandId` tipado do hub, idempotente até o ledger sem prazo; **recompra incerta** (débito ou estorno sem resposta, estorno com erro): desfecho "estorno pendente" em memória devolvido como recusa, assento retido (stack fora do escrow, cash-out adiado, `INV-02-LEDGER` adiada) e estorno repetido fora do laço; contador `UncertainRebuys`. Sem mudança no contrato SignalR nem no banco | Backend & Engine Dev |
| 2026-12-19 | D-080 | §5 regras 6 e 7 (M4-T20; o Backend aprova, toca o ledger): apontam para a reação de `04` A7 (D-079): `INV-02-LEDGER` violada, cash-out recusado pela carteira e estorno de recompra recusado **suspendem** a mesa (sem mão nova nem dinheiro novo, escrow congelado, cash-out pago pelo escrow; o recusado volta com `{chave}:e`) em vez de só logar. Sem mudança no contrato SignalR nem no banco (`protocolVersion` 1) | Security & Anti-Cheat |
| 2026-12-19 | D-084 | §5 regras 2, 6 e 7 (`fix/assento-retido-escrow`, P-146/SEC-R112-01, P-160/SEC-R117-01, P-161/SEC-R117-03 e 04, P-165; Security revisa, toca o ledger): assento retido gravado **por delta** na instrução do fim de mão (linhas com mão-base, uma por candidata depois de uma gravação incerta), sem gravação à parte quando o estorno responde; `INV-02-LEDGER` com **duas leituras** por fim de mão (ledger antes de gravar: diverge → suspende sem gravar; escrow depois) e 4404 da mesa quando `ledger ≠ escrow`; gatilho 4 fora do laço paga o débito pela devolução do escrow; quem saiu na mão tem o valor devido gravado no escrow até o assento ficar livre. Sem migração (o `UPDATE` usa `stack` e `hand_number`, já concedidos ao `limiar_app`) e sem mudança no contrato SignalR (`protocolVersion` 1). Condição C1 da revisão do #122 (D-088): o comentário de `ix_ledger_ref` diz 2 leituras por fim de mão | Backend & Engine Dev |
| 2026-12-20 | D-091 | §7 (M4-T27, P-150; Security revisa, toca a rota admin): `GET /admin/integrity` (contadores de `04` A7.4, só rede interna, sem dado de jogador) e `infra/monitor/integrity-watch.sh` (alerta para 4401, 4402 e 4404 no host da VPS, sem dependência nova). O drain e a rota nova ficam em §7 (o pedido da task os chamava de "§9"). Sem mudança no contrato SignalR | Backend & Engine Dev |
| 2026-12-20 | D-100 | §5 regras 2, 4, 6 e 7 e §7 (M4-T29, D-094/D-098; Security revisa, toca o ledger, o crash recovery e a rota admin): regras 2, 6 e 7 alinhadas ao código da D-090 (P-185: escrow atrasado, regravação antes do cash-out com as duas conferências, lado do ledger com o que está em voo e só o do escrow adiado, recusa do escrow sem repetir, leitura do ledger no encerramento da mesa suspensa, sempre, com `ledger final − Σ 4404 já dados` (P-202, SEC-R128-02, depois do `04` A7.3 da D-099); sai "P-162, aberta"); regra 4: o crash recovery confere o ledger de cada mesa recuperada e dá o 4404 da diferença (P-186); regra 7: chave do buy-in só do servidor (`buyin:{mesa}:{assento}:{nonce}`, `JoinRequest` sem chave; P-136) e a regravação do escrow atrasado como uma rodada por mesa, uma tentativa e leituras curtas (P-201, SEC-R128-01); §7: `conservationViolations` (gatilho 1 acumulado, P-192) e `bootedAtMs` em `/admin/integrity`, monitor por contador com `curl -K -` e aviso de quarentena (P-204), job `monitor` no CI (P-194). Sem migração e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-21 | D-105 | §3.7 (`fix/me-equipped`, P-211 e SEC-M4L2-05 a/b; Security revisa, toca rota autenticada): formato de `equipped` no `GET /api/me` (`type` → `sku`); `401` no catálogo, na compra e no equipar para conta sem linha em `users`; `equip` nunca responde `204` sem efeito (`503 EQUIP_UNAVAILABLE`). Sem migração, sem permissão nova no banco e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-21 | D-111 | §3.7 (`fix/sku-invalido-log-equipar`, P-246 e P-247; Security revisa, toca rota autenticada): `sku` fora de `[a-z0-9_]{1,40}` na compra e no equipar → `400 INVALID_REQUEST` antes do banco (antes, `500` em alguns casos); o `503 EQUIP_UNAVAILABLE` passa a gravar `LogError` sem dado do jogador. Sem migração e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-22 | D-115 | §7 (`fix/monitor-alerta-pendente`, P-257, SEC-R137-02 e 03; Security revisa, toca o alerta da INV-02): o alerta que o webhook não aceitou fica pendente (registro único, gravado antes de o estado avançar) e é reenviado sem heartbeat até a entrega; violação no log é avisada com a api fora do ar; monitor com `--wait` entre o drain e a troca do container. Sem mudança no contrato SignalR nem em código do servidor | Backend & Engine Dev |
| 2026-12-22 | D-119 | §5 regra 4 (`fix/ledger-recuperacao-interrompida`, P-256, SEC-R137-01; Security revisa, toca o ledger e o crash recovery): o crash recovery confere o ledger de cada mesa logo depois da última devolução dela, e não mais depois de todas, então uma recuperação interrompida não deixa mesa esvaziada sem 4404; última devolução gravada sem resposta também é conferida; janela que resta descrita (P-297). Sem migração e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-22 | D-123 | §7 (`fix/p288-p289-monitor`, P-288 e P-289, SEC-R151-01 a 04; Security revisa, toca o alerta da INV-02): leituras do monitor com prazo de até 10 s; só `2xx` é entrega; escrita do pendente conferida; trava que não abre sai 2; sem `ALERT_WEBHOOK_URL` o pendente é registrado uma vez e mantido. Sem mudança no contrato SignalR nem em código do servidor | Backend & Engine Dev |
| 2026-12-22 | D-127 | §7 e §5 regras 4 e 6 (`fix/p317-monitor-contadores-sem-log`; Security revisa, toca o alerta da INV-02): P-317 (SEC-R160-01): o monitor lê e compara os contadores mesmo com a leitura do log falha ou fora do prazo, sem andar a janela do log, saindo 2 e sem heartbeat; P-217 (texto; o código vem no PR dela): a leitura do ledger sem resposta, no crash recovery e no encerramento da mesa suspensa, vira o 4404 da mesa "ledger não conferido", sem valor. Sem mudança no contrato SignalR nem em código do servidor neste PR | Backend & Engine Dev |
| 2026-12-22 | D-132 | §7 (`fix/p337-p338-alerta-monitor`, P-338, SEC-R165-01; Security revisa, toca o alerta da INV-02): o monitor sai 2 sempre que o log não foi lido, também quando só reenvia um alerta pendente; P-337 (SEC-R164-01) é só o texto do 4404 "ledger não conferido" do encerramento, que passa a apontar para `04` A7.3. Sem mudança no contrato SignalR nem em fichas | Backend & Engine Dev |
| 2026-12-22 | D-136 | §3.1, §3.3, §3.4 e §4 (`fix/p03-p08-limites-e-filas`, P-03, P-08 e parte da P-14: SEC-T12-03, SEC-T8-04, SEC-T8-05, SEC-H40-03, SEC-H46-01 e 03; Security revisa, toca hub, concorrência e ledger): limites por usuário e por IP que não zeram na reconexão (`429` antes do WebSocket), limite próprio de `Rebuy`, teto da idempotência (com reserva por usuário, SEC-R176-01) e dos pedidos de clientes na fila da mesa, limite de mensagens que não chegam ao hub, e espera máxima do Matchmaker na mesa com desistência atômica. §3.7: `415` nas rotas `POST` da loja (P-271, D-138; código em outro PR). Mesmos códigos de erro; `protocolVersion` 1, sem mudança nos schemas | Backend & Engine Dev |
| 2026-12-23 | D-141 | §5 regras 1, 5 e 7 (`fix/p137-p68-fichas-buy-in`, P-137 = SEC-FX-02 e P-68; Security revisa, toca o ledger e a concorrência): o estorno do buy-in toma a trava da chave original, espera o commit em voo e grava a recusa na chave de um buy-in que não gravou nada; ordem única das travas escrita; o humano só senta por `TableActor.SitAsync`, depois do débito. Sem migração e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-23 | D-147 | §4 e §5 regras 4 e 5 (`fix/p402-p362-escrow-orfao-mesa-travada`, P-402 = SEC-R180-01 e P-362; Security revisa, toca o ledger e a concorrência): o escrow que um processo morto deixou depois do crash recovery volta ao jogador no pedido seguinte dele, nunca o de uma mesa deste processo; alerta 4405/4406 da mesa que trava aplicando um comando, com a espera sem prazo mantida, avisado pelo monitor do host (§7); a ordem das travas depende da serialização do Matchmaker (SEC-R180-02, texto). Sem migração e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-23 | D-152 | §3.7 e §5 regra 4 (`fix/p418-p417-crash-recovery-anuncio`, P-418 = SEC-R187-01 e 02 e P-417; Security revisa, toca o ledger): o crash recovery relê a linha que muda durante ele, até 5 vezes, e o 4404 dele leva `ledger − escrow que resta`; a devolução do escrow órfão paga o stack lido sob a trava; a sessão de anúncio devolve o escrow órfão em vez de recusar. Também o texto da trava do `hand_history` (P-432, D-154; código em outro PR). Sem migração neste PR e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-23 | D-157 | §5 regra 4 (`fix/p437-recovery-fim-de-mao`, P-437 = SEC-R192-01; Security revisa, toca o ledger): o crash recovery espera, até 5 s, as escritas que o processo morto deixou em andamento em `table_escrow` antes de listar o escrow, então um fim de mão ainda executando não mistura mais duas mãos; vencido o prazo, registra e segue como antes. Sem migração, sem permissão nova e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-23 | D-163 | §3.7 e §5 regra 8 (`fix/p119-saldo-compra-limite-lobby`, P-119 em parte: SEC-M4L2-05 c, SEC-M4L2-08 e SEC-R141-03; Security revisa, toca saldo e limites): a compra na loja atualiza o cache de saldo depois do COMMIT, e movimentações cruzadas da mesma conta releem o saldo em vez de aceitar a ordem de chegada; `/api/me`, `/api/wallet` e `/api/rooms` com 120 req/min por usuário, em balde próprio. Sem migração, sem mudança no ledger e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-23 | D-167 | §3.4, §5 regras 4, 6 e 7 e §7 (`fix/p119-trava-quarentena`, resto de servidor da P-119: SEC-M4L2-06 e SEC-M4L2-07; Security revisa, toca o ledger): sem a trava de instância não há débito novo (conferida no banco antes e depois de cada um; recusa `SERVER_DRAINING`, reversível) nem devolução de escrow órfão, e a queda dela é vista na hora; a `INV-02-LEDGER` vale nos dois lados com assento em quarentena ou retido; assento parado por mais de 5 min vira alerta (`longHeldSeats` em `GET /admin/integrity`). Também, a pedido do Orquestrador: §3.7 com as releituras do saldo na volta da mesa (P-483, #207) e §5 regra 9 com o ajuste manual de fichas (P-152, D-169, #211). Sem migração e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-24 | D-181 | §1, §6 e §7 (`docs/borda-coolify-staging-fora-do-coolify`, P-39, P-16, P-113): a borda do staging é o Traefik do Coolify, com as rotas versionadas em `infra/traefik`; o Caddy de `infra/proxy` fica para VPS sem Coolify; a api tem IP fixo na `edge-limiar`; o compose repassa `Ads__AdMob__AdUnitIds__0/1`. Diagrama corrigido para PostgreSQL 17. Sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-24 | D-178 | §3.5: `displayName` do assento deixa de ser placeholder (`Jogador_NNN`): humano com o nome da conta, bot com nome de um elenco fixo do mesmo gerador (SEC-R226-01), estável no assento e sem repetição na mesa (M4-T35, D-176). Sem mudança de formato no fio; `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-24 | D-177 | §3.7, §3.8 e §5.1 novas (`docs/m4-t33-spec-conta`, M4-T33, P-522; Security revisa: auth, ledger e dados pessoais): vínculo da conta convidada ao Google Play Games e ao Game Center com prova validada no servidor, entrada em aparelho novo, conflito sem somar saldos, exclusão de conta pelo app e pela web, limites para a compra de fichas (M4-T39) e prazos de guarda (P-78, P-114 b, P-525). Só a spec: o código vem em outro PR. `protocolVersion` continua 1 | Backend & Engine Dev |
| 2026-12-24 | D-186 | §7 (M4-T36, P-190 e P-524; Security revisa): o alerta do monitor sai pelo `sendMessage` do Telegram no lugar do POST de texto puro; log de erro do proxy Caddy com IP mascarado e `access_token` coberto. Sem mudança no contrato SignalR nem em código do servidor | Backend & Engine Dev |
| 2026-12-24 | D-197 | Código da M4-T33 (Security revisa: auth, ledger, dados pessoais): §3.8 implementada, com as duas regras do pedido pela web aprovadas pelo PO; §3.7: conta suspensa é recusada **sem revogar a chave** (P-565) e o acesso em uso cai em até 15 s (P-566 a); §3.8.6: lista de exclusões de hora em hora e reaplicação na restauração (P-541), prazo do Google nos backups (D-192); §3.8.8: prazos dentro da função do banco; §4, §5 (DDL, regra 5) e §5.1 com o esquema final e `limiar_expire_deletion_wait`. `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-24 | D-198 | §3.7 (P-560, SEC-R236-01; Security revisa, toca SSV): o `ad_unit` do SSV é comparado pelo número do bloco, com as duas formas aceitas na configuração; lista inválida, ou ausente fora de Staging/Development, recusa em vez de aceitar tudo (logs `4208`, `4210` e `4211`). Sem mudança de contrato (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-25 | D-207 | §5 regras 4 e 5 (`fix/p581-deadlock-ledger`, P-581; Security revisa, toca o ledger e a concorrência): ordem única das travas garantida no banco: o buy-in toma a trava do assento antes da conta, e o fim de mão trava os assentos em ordem crescente, então o que já executa não mistura mais duas mãos no crash recovery (P-616). Sem migração e sem mudança no contrato SignalR (`protocolVersion` 1) | Backend & Engine Dev |
| 2026-12-25 | D-208 | M4-T39, etapa 1 (spec; Security revisa: ledger, dados pessoais, entrada anônima nova): §3.9 nova (rotas, travas, consulta ao Google e à Apple, estados da compra, avisos e varredura, reembolso com dívida, comandos do PO, exclusão, recibo como fato na exclusão pela web, P-573) e §5.2 nova (tabelas, travas, funções, grants); §3.7 (rotas e `chipDebt`), §3.8.6 (conta suspensa recebe o que já pagou; conta saindo não), §3.8.7, §3.8.8 (prazos) e §6. Testes IAP-34 a IAP-47. Correções da revisão do Security (SEC-R244-01 a 12). `protocolVersion` igual; sem dependência nova | Backend & Engine Dev |
| 2026-12-25 | D-211 | §3.9.6 e §5.2 (decisão do PO, P-638; Security revisa, toca ledger): no Google, o 2º pagamento da mesma abertura não credita nem é consumido, e gera alerta; índice único parcial e IAP-48. Junto: os três pontos do Security para a etapa 2 (SEC-R244-13 a 15) e a P-620 marcada como aprovada | Backend & Engine Dev (decisão do PO) |
| 2026-12-25 | D-208 | M4-T39, etapa 2 (código; Security revisa: ledger, dados pessoais, entrada anônima): §3.9 e §5.2 passam a descrever o que está no código. Diferenças da spec: `limiar_purge_purchases` separada, consumo repetido a cada 10 min, `UNIQUE` violado relê e decide, alertas só pela api, logs `4813` e `4814`, ordem das travas com o assento da D-207 | Backend & Engine Dev |
| 2026-12-25 | D-208 | M4-T39, revisão do Security no código (Security revisa): §3.9.6 a §3.9.8 e §3.9.12, com falha isolada na varredura, leitura do corpo dos avisos, pedido sem valor, janela da Apple, ordem do ledger nas fichas não gastas e pendente esquecida pela loja | Backend & Engine Dev |
| 2026-12-25 | D-214 | P-572 (Security revisa: dados pessoais e partida da api): §3.8.6 e §5.3, trava de restauração: a api não abre num banco cuja última batida tem mais de 1 hora, e a liberação é explícita e registrada; banco preso não exporta a lista; tabelas `server_heartbeat` e `restore_releases`. P-634: §3.8.3, o corpo do `switch` é de até 1 KB, como no código | Backend & Engine Dev |
| 2026-12-25 | D-214 | P-572, revisão do Security (`docs/reviews/p572-252-security-review.md`): §3.8.6 e §5: a liberação confere a data da lista reaplicada e a da mais nova, exige a api parada e registra as saídas explícitas; banco sem contas não exporta; limites escritos | Backend & Engine Dev |
| 2026-12-25 | D-214 | P-572, reconferência do Security (SEC-R572-08 a 10): §3.8.6: saída para banco restaurado sem lista nenhuma, o que cada saída explícita dispensa, e banco sem contas com listas anteriores avisa o monitor | Backend & Engine Dev |
| 2026-12-25 | D-216 | §3.9.2, §3.9.6 e §3.9.15 (P-620; Security revisa): na Apple, `finish: true` em todo estado final gravado, inclusive recusada e `other_account`, porque a transação não finalizada impede comprar o mesmo pacote de novo; `false` nas recusas com cobrança que podem ser erro nosso, com a tabela por caso, até a Apple devolver o dinheiro; resposta da Apple sem preço → `503` em vez de recusa; IAP-12 e IAP-49; correções da revisão do Security (SEC-R255-01 a 04). Google igual. Sem migração; `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-26 | D-218 | §3.9.6, §3.9.9, §3.9.15 e §5.2 (P-659; Security revisa, toca ledger): comandos `compra creditar` e `compra liberar` para a recusa em dúvida da Apple; coluna `released_at`, função `limiar_credit_doubtful_purchase` e exceção no trigger (migração `PurchaseSupport`); IAP-50 a IAP-52. §7 (P-651): os 64 MB do site na tabela e a soma refeita. `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-26 | D-222 | §3.8.6 e §7 (P-97; Security revisa): perfil de produção do banco ligado por padrão em `Production`, desligar só com `false` explícito e aviso no log; §5 (P-87, SEC-M4L-06): a carteira do PostgreSQL só aceita o id no formato canônico | Backend & Engine Dev |
| 2026-12-26 | D-223 | P-654 (Security revisa): §5.3, o backup diário respeita a trava de restauração: banco preso, sem a trava ou ilegível não gera dump nem apaga cópia antiga. P-692 (SEC-PRE-02): §3.8.6, destino com arquivos que o `crypt` não abre não passa por "nunca houve lista" | Backend & Engine Dev |
| 2026-12-26 | D-228 | §3.4, §3.5 e §3.6 (Security revisa, toca a projeção): o app para de fazer conta de fichas. Valores finais de fichas em `AntesPosted`, `BetPlaced` e `BettingRoundEnded` (P-28); `SeatChanged.handCleared` (P-29); `HandEnded.payoutAt` (P-30); `halfPotTo`/`potTo` no `Legal` (P-40, conta em `01` §5.2.1); o estouro da própria mão (P-50) segue sem sinal do servidor (`04` A2.1); `error.reason` na recompra (P-142) e `ServerNotice TABLE_SUSPENDED` (P-151). Campo ou motivo no lugar de evento ou código novo porque o app instalado e o da `main` seguem funcionando sem mudança. `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-26 | D-229 | P-690, P-694 e P-695 (Security revisa): §7, `/admin` só por loopback, de dentro do container da api; §5.3 e §7, perfil de produção do banco ligado por padrão em todo ambiente que não seja `Development` nem `Staging`, com aviso no log para nome desconhecido; §3.9.9, §3.9.10, §3.9.15 e §5.2, a compra em dúvida grava quem a apresentou (migração `PurchasePresenter`) e o ensaio do `compra creditar` avisa devolução parcial, dívida e suspensão; IAP-53. `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-26 | D-231 | §3.6 (Security revisa, toca a projeção): `TableSnapshot.ending { payoutAt, nextHandAt }` com a mão liquidada, `null` nas outras fases, mesmos valores do `HandEnded` (P-710). Opcional no schema; `protocolVersion` igual | Backend & Engine Dev + Mobile & Game Feel Dev |
| 2026-12-26 | D-234 | P-685 (SEC-R259-02; Security revisa): §5.3, o backup diário com o banco sem nenhuma conta, depois de já ter havido backup com contas, falha, avisa o monitor e não faz dump; produção nova segue com sucesso. `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-26 | D-237 | §2.2 e §4: os bots entram 5 s depois do 1º humano sentado, antes 10 s (decisão do PO no playtest do iPhone); o protocolo não muda | Backend & Engine Dev |
| 2026-12-26 | D-240 | §6 e §7 (Security revisa): deploy automático do staging pelo GitHub Actions, com chave SSH restrita a `infra/deploy.sh`; produção continua à mão. O merge do PO vale como a confirmação dos passos no staging | Backend & Engine Dev (pedido do PO) |
| 2026-12-27 | D-245 | §7: sai o perfil de 1 GB, que não comporta o site e a borda (P-663); o mínimo é 2 GB. Os limites do compose não mudam | Orquestrador (decisão do PO) |
| 2026-12-27 | D-250 | §7 (Security revisa): correções da revisão do deploy automático (P-753, P-754): nomes completos no git, espera do backup, pasta de estado e prazo dos logs, texto neutro do monitor, botão preso ao `ci-backend` verde e à pausa, fila sem cancelamento; PR com destino fora da `main` roda todo o CI | Backend & Engine Dev |
| 2026-12-27 | D-255 | §3.9.6, §3.9.9, §3.9.10, §3.9.15 e §5.2 (Security revisa): compra anulada sem conta que a Apple volta a dar por paga vira compra em dúvida, e o `compra creditar` a resolve (P-661); `compra creditar --trocar-de` troca a conta de um crédito manual, com dívida para a conta errada que já gastou (P-662; decisão do PO, D-259); IAP-54 a IAP-57. `protocolVersion` igual | Backend & Engine Dev |
| 2026-12-27 | D-261 | Estrutura do monorepo: o `ci-backend` monta as imagens `api` e `migrate` pelo compose, migra um PostgreSQL novo e exige `/health` 200 (`infra/ci-imagens.sh`, P-780). Sem mudança no contrato nem no servidor | Backend & Engine Dev |
| 2026-12-27 | D-267 | §7.1 nova (P-793; Security revisa): desenho do servidor de produção: nomes, rede, rota, banco e segredos próprios, memória, backup, alerta, trava de restauração e versão que só entra por comando do PO na VPS; produção na mesma VPS do staging e api em `api.limiar.mastsoft.tech` (decisão do PO, P-797), com as condições e as opções para a P-798; branch `staging` protegida para o staging e `main` para a produção (decisão do PO), com a ordem da virada e a correção urgente. Só spec: nada montado. Sem mudança no contrato | Backend & Engine Dev (pedido do PO) |
| 2026-12-27 | D-269 | §7 e §7.1 (P-801, P-802; Security revisa): produção na mesma VPS em definitivo, por custo (decisão do PO), com o veto da D-268 até MV-1 a MV-7 conferidas; proposta para a MV-3 (deploy automático do staging desligado antes de a produção subir; depois, por comando do PO). Correções SEC-R308-02 a 09: chaves das lojas novas, conferência do `.env` da produção, segunda barreira no disparo, ordem e volta da virada, aviso no Telegram a cada versão e o que é barreira ou só cuidado. Sem mudança no contrato | Backend & Engine Dev (pedido do PO) |
| 2026-12-27 | D-270 | §7.1: condições C1 a C8 da revisão do Security do #311: conferência do ambiente da produção dentro do script que a chama, segunda barreira só no ramo `workflow_run`, `deploy.sh` sem modo do Actions depois da M4-T47, consulta pública do CI, ordem da abertura da M4-T47 com o inventário repetido, condições permanentes, segredo do Google da conta, virada e limite de 1 hora da trava corrigidos. A MV-3 passa de proposta a decisão do PO (D-269); a MV-7 ainda falta. Sem mudança no contrato | Backend & Engine Dev (Security revisa) |
| 2026-12-27 | D-271 | §7 (deploy automático do staging): a branch é a `staging`, e o `deploy.sh` num terminal confere o CI e pede confirmação (M4-T50; desenho já na §7.1). Sem mudança no contrato | Backend & Engine Dev |
| 2026-12-28 | D-272 | §7.1 (M4-T45): a tabela de nomes diz como rede da borda, alias da api, rota e imagens se separam no repositório (`LIMIAR_EDGE_NETWORK`, `LIMIAR_API_ALIAS`, `traefik/gerar-rota.sh`), e a conferência ganha o nome do script. Descreve o que foi feito; sem regra nova e sem mudança no contrato | Backend & Engine Dev |
| 2026-12-28 | D-278 | §7 e §7.1 (M4-T46; Security revisa): `deploy-producao.sh`, a parte comum em `deploy-comum.sh`, o registro `no-ar-historico`, o CI da produção entre os 100 últimos verdes, a segunda confirmação `TROCAR`; o prazo e os títulos só visíveis (P-809), o `mudou` na troca de destino (P-808) e as pastas do deploy no `.env` (P-834) | Backend & Engine Dev |
| 2026-12-28 | D-281 | §7 e §7.1 (correções de segurança antes da M4-T47; Security revisa): o deploy vai até o fim depois da confirmação (SEC-R324-01), a aprovação da produção leva o número do processo (SEC-R324-02), a conferência do ambiente protege os dois sentidos e compara segredos, monitores e bot (SEC-R320-01, 02, 07 e SEC-R324-05), recusa de cron avisa o monitor (SEC-R320-03) | Backend & Engine Dev |
| 2026-12-30 | D-305 | §§2, 3.3, 3.6 e 4. Bots em 3 s, contagem e pagamento de 3 s cada, `results` no evento e no snapshot, saída por mão e opção privada. Contrato aditivo, revisão do Security | Backend & Engine Dev |
| 2026-12-31 | D-308 | §3.10 nova: nick, amizades, código e link (lote S1, desligado por padrão) e requisitos da mesa privada, sem contrato. Contrato REST aditivo; aprovação do Security e do Game Designer pendente | Orquestrador (pedido do PO) |
| 2026-12-31 | D-312 | §3.10 revista pelo parecer do Security (SEC-S1-02 a 08 e 10 a 15), do Game Designer e do QA: nome gerado nunca em Amigos, nick e regras exigidos, ids no corpo, recusa por par, resposta igual para todo estado do outro, denúncia guardada; veto a fichas em mesa privada | Orquestrador (parecer do Security) |
| 2026-12-31 | D-314 | §3.11 nova: sala de espera sem fichas, bots por escolha do anfitrião, convite preso à conta e push de convite (APNs direto no iOS, FCM no Android), desligados por padrão. Revisão do Security pendente | Orquestrador (pedido do PO) |
| 2026-12-31 | D-315 | §3.10.2: `nextChangeAt` do `429 NICKNAME_COOLDOWN` fica na raiz do corpo (resolve P-940) | Orquestrador |
| 2026-12-31 | D-316 | §3.10 e §3.11 revistas pela S1-T3 (SEC-S1-40, 42, 43, 45, 46 e 48 a 51): nick reservado e ofensivo por trecho, nick anterior na denúncia, teto de pedidos por par, chave própria da sala, releitura no banco, limites persistidos, `memberId` em bloqueio e denúncia, respostas que faltavam, teto e ambiente do aparelho | Orquestrador (parecer do Security) |
| 2026-12-31 | D-317 | §3.10.8 e §3.11: entrada na sala por link aberto (prazo, troca, cancelamento, lotação, tirar da espera, mesmo aparelho recusado; SEC-S1-52 e 53), convite por notificação só para amigos, só Novato com entrada de 200, bots de elenco próprio sem "Bot" no nome. C10 refeito pelo Security; o veto a fichas continua | Orquestrador (decisão do PO, recebida pelo Maestro) |
| 2026-12-31 | D-318 | §3.10.8: C1, C2, C3 e C5 sem teto nem espera, por decisão do PO com risco aceito por ora; configuração desligada quando couber; denúncias com o PO em até 2 dias. O veto do Security continua até a reavaliação | Orquestrador (decisão do PO, recebida pelo Maestro) |
| 2026-12-31 | D-320 | §3.10.4: presença só entre amigos. §3.11: nick de quem convida no texto da notificação, com opção de esconder para quem recebe. Security confirma na próxima revisão prevista | Orquestrador (decisão do PO, recebida pelo Maestro) |
| 2026-12-31 | D-321 | §3.10.2: o nick aparece no lobby, no Perfil e para os amigos; na mesa pública continua o nome gerado. "Jogador sem nick" no lugar de "sem apelido" | Dev Full Stack (decisão do PO) |
| 2026-12-31 | D-322 | §3.10.10 nova (S1-T10, SEC-S1-01; Security revisa): moderação do social por comandos do PO, sem HTTP, com ensaio, registro que não se edita, `403 SOCIAL_SUSPENDED` e `403 NICKNAME_LOCKED`, aviso por contagem e testes MOD-01 a MOD-16. Com os ajustes da revisão (SEC-S1-54 a 59): o suspenso continua na lista dos amigos, sem sinal, e a vítima pode agir. Contrato aditivo | Dev Full Stack |
| 2026-12-31 | D-325 | §3.10.4, §3.10.10 e §3.11 (S1-T12; Security revisa): servidor da sala de espera. Só acrescenta: `yourMemberId`, `version`, `refreshAfterMs`, `blockedPresent`, `link`, `tier` e `buyIn` na sala, `muted` no convite, `404` sem corpo = desligado, social suspenso fora da sala, saída por 10 min sem pedido, teto de encontros por dia, sentido do par nos limites, correções da revisão do Security (SEC-S1-80 a 88: aparelho do cadastro e das sessões, trava por sala, tetos de salas, pessoas e links, `503 ROOM_BUSY` e `ROOMS_FULL`, redação da presença em §3.10.4 e SOC-23), nick e regras exigidos também para criar e aceitar, tabelas e prazos | Dev Full Stack |
| 2026-12-31 | D-326 | §3.10.2, §3.10.7 e §3.10.10 (S1-T10b; decisões do PO; Security revisa): apagar nick não trava mais e zera a espera, sai o `403 NICKNAME_LOCKED`; decisão guardada enquanto a suspensão durar e no mínimo 40 dias, e a denúncia decidida sai com ela; contestação 30/5/10; filtro de nick novo. §3.11: tetos da sala, 10 min sem sinal e teto de entradas deixam de ser provisórios. A revisão SEC-S1-150 a 155 reforça o filtro e recusa repor um nick apagado enquanto a decisão estiver em vigor. Compatível com a api anterior | Dev Full Stack (decisão do PO) |
| 2026-12-31 | D-329 | §3.10.3 e §3.11.2 (S1-T9b; Security revisa): App Links (via Activity de passagem fora dos recentes) e Universal Links só para `/amigo` e `/sala` (com e sem barra no fim), validação estrita sem log do app (nota sobre log do Android), proteção em partida e sala de espera, último link prevalece, prazo de 10 min em memória, descarte na troca de conta e com social desligado, `/preview` só no toque em Ver sala para link do sistema e publicação condicional de `/.well-known/` no site | Dev Full Stack |
| 2026-12-31 | D-330 | §3.10.4 (S1-T18): `GET /api/friends` informa `online` a partir das conexões do hub e da janela de 60 s em memória. Usa a consulta existente de amizades ativas. A presença indisponível omite o campo. SOC-23 pela rota. | Dev Full Stack |
| 2027-01-01 | D-334 | §3.12 nova (S1-T7; Security revisa antes do código): partida privada com fichas. Confirmação de cada pessoa, débito do grupo numa transação só, conferência única na entrada e na recompra, P-967, regras de jogo e de fim, bots sem recompra e com cota por partida, `kick` só na espera, chave de parada, registro de 180 dias, sinais, rotas e PRV-01 a PRV-30. Item 4 do C10 retirado pelo Security. Revista pelos SEC-S1-177 a 184: ordem das travas, estorno por assento, início segurado sem prazo, trava de ambiente, limites nomeados, alerta 4815. Decisões do PO de 2027-01-01: limite de perda de 1.200 em 24 h, dívida e conta salva. Tudo desligado e com o veto de pé | Dev Full Stack |
