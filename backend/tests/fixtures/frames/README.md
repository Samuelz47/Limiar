# Fixtures de frames (M2-T11)

20 mãos gravadas pelo fio real do servidor (SignalR sobre WebSocket do `TestServer`: matchmaking, mesa, `Projector`, dispatcher), uma visão de **um assento** por arquivo. Servem ao Mobile em **M3-T3** (todo payload de `docs/03` §3 desserializa sem erro) e **M3-T5** (o `TableStore` reproduz o arquivo e chega a um estado igual ao snapshot final).

## Formato

JSON Lines, UTF-8, uma linha por frame recebido:

```json
{"seq":1,"to":"u0-c1","kind":"event","frame":{ ...EventEnvelope de 03 §3.2... }}
```

| Campo | Significado |
|---|---|
| `seq` | 1..n, contíguo, na ordem de chegada ao jogador dono do arquivo |
| `to` | conexão: `u<i>-c<n>` (usuário `i`, `n`-ésima conexão; `n` > 1 só nas reconexões) |
| `kind` | `event`: um `Event` empurrado pelo servidor. `ack:Resync`: a resposta de um `Resync` (`{"ok":true,"payload":<envelope TableSnapshot>}`) |
| `frame` | o JSON exato do fio (`event`) ou do ack (`ack:Resync`; o snapshot vai em `frame.payload`) |

Regras de replay (03 §3.2): o 1º frame de cada conexão é um `TableSnapshot`; depois, só `stateVersion == última + 1` é aplicado. `SessionReplaced` encerra a conexão (`to` muda na linha seguinte, que começa por um novo `TableSnapshot`). **A última linha de todo arquivo é um `ack:Resync` com o snapshot final**, pedido depois da mão: o estado do replay tem de ser igual a ele (o `Resync` no meio do arquivo, quando houver, também). A mão está liquidada no snapshot final (`phase` = `Showdown` ou, em W.O., `Payout`; sem `turn`); no 12 é `WaitingForPlayers` (a gravação vai até o `HandCleanup`, onde sai o `RebuyOffer`).

Regra de ouro 3: o arquivo é o que **aquele assento** pode ver. Carta fechada de outro assento só tem `faceUp`; `slot` só do dono; `legal` só na vez dele; `total`/`busted`/`rank` só em `ShowdownRevealed`; `playerId` opaco (`p_` + 12 hex), sem id interno e sem indício de bot.

## Mesa de todas as fixtures

4 humanos (`u0`..`u3`, nenhum bot), sala `rookie` (ante 10), assento = índice do usuário (o dono do arquivo `i` é o assento `i`), mão nº 1, relógio virtual (`serverTime` fixo 1796320800000: os prazos nos payloads são o que o servidor calculou, e o tempo não corre durante a gravação), `handId` determinístico. O que o servidor sorteia fora do RNG semeado (`tableId`, `playerId` opaco, `displayName` sorteado (no fio, `Adjetivo_Animal_NNN`, M4-T35) e `avatarSku` de placeholder) (e o `serverTime` do `SessionReplaced`, que o Hub carimba com o relógio real) é normalizado na gravação para valores fixos (`tf1xture00001`, `p_000000000001`…, `Jogador_101`…, na ordem de aparição no arquivo), para o arquivo ser reproduzível byte a byte. Buy-in 600 de todos, salvo onde a coluna diz outro.

## Cenários

| Arquivo | Assento | Seed | Buy-ins | O que cobre |
|---|---|---|---|---|
| `01-wo-rodada1` | 0 | 1 | 600 ×4 | **W.O.** na 1ª rodada (uma aposta, todos desistem; sem compras nem showdown, `PotsAwarded.byForfeit`) |
| `02-wo-rodada2` | 1 | 1 | 600 ×4 | **W.O.** na 2ª rodada, depois das compras |
| `03-showdown-sem-apostas` | 2 | 1 | 600 ×4 | check nas duas rodadas, ninguém compra, showdown de 4 |
| `04-aposta-call-compra` | 3 | 13 | 600 ×4 | aposta + calls, 1 compra cada, sem estouro |
| `05-raise` | 0 | 1 | 600 ×4 | bet, raise e calls até o showdown |
| `06-compras-multiplas` | 1 | 26 | 600 ×4 | várias voltas de compra (até 2 cartas por jogador), sem estouro |
| `07-estouro-unico` | 2 | 10 | 600 ×4 | **estouro**: exatamente um estourado no showdown |
| `08-todos-estourados` | 3 | 1 | 600 ×4 | **todos estourados**: os 4 do showdown estouram (D-004) |
| `09-baralho-vazio` | 0 | 1 | 600 ×4 | **baralho vazio**: `HitPhaseEnded.reason = deckEmpty` (01 §5.5) |
| `10-side-pot-um-allin` | 1 | 1 | 200, 600 ×3 | **side pot**: um all-in curto + aumento, 2 potes |
| `11-side-pot-dois-allins` | 2 | 1 | 200, 400, 600, 600 | **side pot**: dois all-ins de tamanhos distintos, 3 potes |
| `12-allin-recompra` | 0 | 2 | 200, 200, 600, 600 | o dono perde o all-in, fica com 0 e recebe `RebuyOffer` (só ele); termina no `HandCleanup` |
| `13-aposta-nao-paga` | 1 | 1 | 1000, 600 ×3 | all-in maior que os stacks dos outros: `uncalledReturned` no `BettingRoundEnded` |
| `14-empate-divide-pote` | 2 | 19 | 600 ×4 | empate no 1º lugar: pote dividido entre 2 vencedores |
| `15-fold-rodada2-showdown` | 3 | 1 | 600 ×4 | desistente na rodada 2: showdown só com 3 (desistente fora de `ShowdownRevealed`) |
| `16-afk-escolha-carta` | 0 | 1 | 600 ×4 | **AFK**: `u2` não escolhe a carta, revelação `auto` + `AfkStrike` |
| `17-afk-remocao` | 1 | 1 | 600 ×4 | **AFK**: `u2` estoura revelação e aposta, 2º strike, `PlayerRemoved(afk)` |
| `18-afk-compra` | 2 | 1 | 600 ×4 | **AFK**: `u1` não age na compra, `PlayerStayed.auto` |
| `19-reconexao-janela-revelacao` | 3 | 1 | 600 ×4 | **reconexão** na janela de revelação: `SessionReplaced` na conexão `c1`, snapshot com `reveal` na `c2` |
| `20-reconexao-compras-resync` | 0 | 1 | 600 ×4 | **reconexão** durante as compras + `Resync` no meio da mão (`ack:Resync` no meio do arquivo) |

O baralho é sorteado (o servidor não aceita baralho armado), então cada cenário é um roteiro de decisões + uma **seed** do RNG do jogo procurada até a mão cumprir o cenário; a seed fica fixa em `FrameFixtureScenarios.Found`.

## Regravar

Código: `backend/tests/Limiar.Server.Tests/Fixtures/`.

```bash
cd backend
# conferir (padrão do CI): regrava em memória e compara byte a byte com estes arquivos
dotnet test tests/Limiar.Server.Tests -c Release --filter "FullyQualifiedName~Fixtures"
# sobrescrever estes arquivos (mudou o contrato, o motor ou o roteiro)
LIMIAR_FIXTURES_UPDATE=1 dotnet test tests/Limiar.Server.Tests -c Release --filter "FullyQualifiedName~Regenerated"
# procurar de novo a seed de um cenário (prefixo opcional) e colar o resultado em `Found`
LIMIAR_FIXTURES_SEARCH=1 LIMIAR_FIXTURES_ONLY=14 dotnet test tests/Limiar.Server.Tests -c Release --filter "FullyQualifiedName~FrameFixtureSearch"
```

Mudança de contrato (`docs/03`) ou de motor que altere o fio: o teste de comparação falha até as fixtures serem regravadas e o Mobile avisado.
