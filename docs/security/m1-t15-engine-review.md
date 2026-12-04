# M1-T15 — Revisão de segurança do engine

> **Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-04
> **Base revisada:** `main` em `2baf23d` (após M1-T2, T3, T4, T5, T6, T7, T8, T9, T11, T13)
> **Escopo (`06` M1-T15):** RNG, `SeatView`, ausência de dados ocultos em eventos públicos. Referências: `04` A1–A3, `03` §2–3, `01` §5, §9.1.

## Veredito

**Aprovado para o gate M1.** Achados Crítico/Alto = **0** (DoD da task).

| Severidade | Qtde | IDs |
|---|---|---|
| Crítico | 0 | — |
| Alto | 0 | — |
| Médio | 2 | SEC-M1-01, SEC-M1-02 |
| Baixo | 3 | SEC-M1-03, SEC-M1-04, SEC-M1-05 |
| Info | 3 | SEC-M1-06, SEC-M1-07, SEC-M1-08 |

Os dois Médios são **latentes**: nada no M1 serializa eventos nem semeia bots em produção. Eles viram condição de aceite das tasks do M2 indicadas em cada achado. O Security bloqueia o merge dessas tasks se a condição não for cumprida.

## Método

1. Leitura linha a linha de `Engine/Rng`, `Engine/Cards`, `Engine/Events`, `Engine/Projection`, `Engine/Hand`, `Engine/Table`, `Engine/Betting/LegalActions.cs` e `Limiar.Bots/BotSeed.cs` / `BotContext.cs`.
2. Suíte existente rodada em Release: 269/269 verdes (Engine 190, Bots 79), incluindo o teste de não-interferência da `SeatView` (M1-T9, 10.000 seeds).
3. Experimentos descartáveis: `ToString()` de estado, eventos e comandos (o que iria para um log) e `ChooseReveal` de assento que já saiu da mão.
4. Testes de segurança novos (seção "Evidência"), validados por **mutação**: dois vazamentos injetados de propósito (estouro vazando em `PlayerStayed.Auto`; `ShowdownRevealed` emitido em W.O.) foram detectados; as mutações foram revertidas.

## Resultado por área

### RNG e baralho (`04` A3) — ✅
| Item | Resultado |
|---|---|
| CSPRNG em produção | `CryptoRandomSource` → `RandomNumberGenerator.GetInt32` (rejeição interna, sem viés de módulo). Bound ≤ 0 recusado. |
| Fisher-Yates | `ShuffledDeckProvider`: `i` de `n−1` a 1, `j ∈ [0, i]`. Correto e sem viés (DECK-02 verde). |
| Baralho novo por mão | `NewDeck()` cria o baralho ordenado e embaralha a cada chamada; `HandEngine.Start` chama uma vez por mão. |
| Limite | `L = 5 + NextInt(8)`, uniforme (LIM-01 verde). Sorteado depois do ante e antes da distribuição. |
| Fontes de aleatoriedade e tempo | Só `IRandomSource` e `EngineContext.NowMs`. Nenhuma referência a `System.Random`, `DateTime.Now/UtcNow`, `Stopwatch`, `Environment.TickCount`, `Guid.NewGuid` no IL do engine nem dos bots (teste novo). |
| `SeededRandomSource` fora de produção | Só em `Limiar.Engine.Testing`. O único `IRandomSource` do engine é `CryptoRandomSource` (teste novo, mais forte que o existente). |
| Ordem do baralho | Nunca aparece em evento nem na `SeatView` (só `DeckCount`). |

### `SeatView` (`04` A2.1/A2.2) — ✅
- Tipos distintos: `HiddenCard` (sem valor, slot ou id, instância única), `OwnClosedCard` e `OpenCard`, com construtores internos.
- Carta fechada alheia é sempre `HiddenCard`. Escolha pendente (`ChosenSlot`) só para o dono e só durante `ChoosingReveal`.
- Para os outros, a ordem é fechadas → revelada → compradas, sem `slot`: a posição não revela a escolha.
- Showdown só com ≥ 2 não desistentes; desistente nunca abre as fechadas; W.O. não abre nada.
- Sem `total`, `busted` ou `rank`; sem baralho.
- O teste de não-interferência de M1-T9 (10.000 seeds × 7 observadores) cobre qualquer campo futuro.
- `LegalActions` depende só de fichas e apostas (base de PROJ-05). As compras não têm restrição dependente de carta (estourado pode puxar).

### Eventos de domínio — ✅ com ressalvas
| Evento | Classe | Observação |
|---|---|---|
| `CardsDealt` | Oculto (`IContainsHiddenInfo`) | Cada `DealtHand` só para o dono; os outros só recebem `DeckCount`. |
| `CardsRevealed` | Oculto (`IContainsHiddenInfo`) | Valores públicos; `Slot` só para o dono. Inclui quem saiu durante a janela (SEC-M1-04). |
| `PlayerHit` | Público | Carta comprada é aberta (01 §5.3). |
| `ShowdownRevealed` | Público | Só com ≥ 2 não desistentes, exatamente eles. Carrega `RevealedSlot` (SEC-M1-03). |
| `PlayerSeated` | Público\* | Carrega `IsBot` (SEC-M1-02). |
| `RebuyOffered` | Individual | — |
| Demais (`HandStarted`, `AntesPosted`, `LimitRolled`, `RevealPhaseStarted`, `PlayerReady`, `TurnStarted`, `BetPlaced`, `BettingRoundEnded`, `PlayerStayed`, `HitPhaseEnded`, `AutoActionTaken`, `PlayerForfeited`, `PotsAwarded`, `HandEnded`, `AfkStrikeChanged`, `PlayerRemoved`, `SeatFreed`, `SeatStatusChanged`, `PlayerRebought`) | Público | Sem carta, slot, total, estouro, rank ou baralho. `PlayerReady` só sai na 1ª escolha (trocar a escolha não gera evento). Erros têm só código genérico. |

Verificação dinâmica (teste novo): em 3.000 mãos completas pela `TableEngine` (4–6 jogadores, stacks variados, all-ins, timeouts, saídas no meio da mão, W.O. e showdown), trocar entre si as cartas iniciais que ficaram fechadas **não muda nenhum evento público** até o `ShowdownRevealed` (ou até o fim, em W.O.), nem o `ToString()` de **nenhum** evento ou da `HandState`.

## Achados

### SEC-M1-01 · Médio · Semente dos bots previsível por especificação
- **Onde:** `01` §9.1 ("`IRandomSource` semeado com `hash(handId, seat, turnId)`"); `backend/src/Limiar.Bots/BotSeed.cs:13` (`secret = default`).
- **Problema:** `handId`, `seat` e `turnId` são públicos (envelope e `TurnStarted`). Se o servidor seguir `01` §9.1 ao pé da letra, ou chamar `BotSeed.Compute` sem `secret` (permitido pelo parâmetro opcional), quem conhecer o gerador reproduz cada sorteio do bot. Como o blefe e o ruído ε dependem de `H`, que vem das cartas fechadas do bot, ver um sorteio "sem blefe" seguido de aposta revela mão forte. É vazamento de informação oculta por canal lateral.
- **Hoje:** não explorável. Não existe servidor, e o código já prevê o segredo (HMAC-SHA256). Também não existe gerador semeado de produção para os bots: `SeededRandomSource` é proibido no servidor (`04` A3).
- **Correção:**
  1. Spec: `04` A3 atualizado neste PR (D-017): HMAC com segredo de ≥ 32 bytes, da configuração, nunca logado.
  2. **GD:** alinhar o texto de `01` §9.1 ao D-017.
  3. **BE (M2-T3):** tornar `secret` obrigatório em `BotSeed.Compute` (recusar < 32 bytes) e definir o gerador dos bots em produção. Opções: um PRNG próprio de `Limiar.Bots` semeado pelo HMAC, ou `CryptoRandomSource` em produção com a semente reprodutível só no simulador. O servidor não sobe sem o segredo fora de `Development`.
- **Prazo:** condição de aceite de M2-T3.

### SEC-M1-02 · Médio · `PlayerSeated` carrega `IsBot` e está documentado como "Público"
- **Onde:** `backend/src/Limiar.Engine/Table/TableEvents.cs:9`.
- **Problema:** `04` A2.1: "Perfil de bot / é bot: **nunca** sai do servidor". O evento é marcado como público. Se o `Projector` (M2-T4) mapear campo a campo, o cliente descobre quem é bot e pode explorar o perfil de jogo previsível.
- **Hoje:** não explorável (nada serializa eventos no M1; `04` A2.2 item 2 proíbe serializar `DomainEvent` direto).
- **Correção (BE):** tirar `IsBot` do evento, já que o `TableActor` lê isso de `SeatState`; ou manter o campo e ajustar a doc para "uso interno, filtrar no Projector". Em M2-T2/T4: o DTO `SeatChanged`/`Seat` não tem `isBot` (teste de reflexão), e o `playerId` de bot tem o mesmo formato do humano.
- **Trava:** `EngineSecurityTests.Bot_flag_appears_only_in_PlayerSeated`. Atualizar o teste quando a correção entrar.
- **Prazo:** condição de aceite de M2-T4.

### SEC-M1-03 · Baixo · `ShowdownRevealed` expõe o slot revelado
- **Onde:** `backend/src/Limiar.Engine/Table/HandSettlement.cs:50` (`RevealedSlot`, `Initial` na ordem dos slots); exemplo de `03` §3.6 (`ShowdownRevealed` lista as cartas na ordem dos slots).
- **Problema:** `04` A2.1 diz que o slot escolhido não é enviado aos outros, e a `SeatView` o esconde até no showdown. O evento e o exemplo do contrato o expõem. O dano é nulo, porque a distribuição é aleatória e o slot não diz nada sobre o valor. Mas são duas regras para a mesma coisa.
- **Correção:** `04` A2.1 esclarecido neste PR (D-017): slot oculto também no showdown. **BE (M2-T2/T4):** o `Projector` emite as cartas do showdown na ordem da `SeatView` (fechadas → revelada → compradas), sem `slot`. Corrigir o exemplo de `03` §3.6.

### SEC-M1-04 · Baixo · Carta de quem saiu durante a janela é revelada
- **Onde:** `backend/src/Limiar.Engine/Hand/RevealPhase.cs:68`.
- **Problema:** quem saiu na janela de escolha tem 1 carta revelada (escolhida ou aleatória). O comportamento segue INV-09, mas conflitava com a linha "Cartas de quem desistiu: ❌ nunca" de `04` A2.1. Todos recebem a informação ao mesmo tempo, então ninguém ganha vantagem indevida.
- **Correção:** `04` A2.1 esclarecido neste PR (D-017). A linha agora fala de cartas **fechadas** de quem desistiu, e a revelada de quem saiu na janela é pública. O código fica como está.

### SEC-M1-05 · Baixo · `ChooseReveal` aceito de assento que já saiu da mão
- **Onde:** `backend/src/Limiar.Engine/Hand/RevealPhase.cs:17` (sem checar `Folded`) e `backend/src/Limiar.Engine/Table/TableEngine.cs:162` (sem checar `SeatStatus.Leaving`).
- **Reprodução:** 5 sentados → `StartHand` → `LeaveTable(2)` → `PlayHand(ChooseReveal(2, 1))` é aceito e emite `PlayerReady{seat:2}`.
- **Impacto:** quem saiu escolhe a carta que será mostrada, em vez de uma aleatória, e gera um `PlayerReady` sem sentido. Não há ganho de informação nem de fichas. A defesa principal é o hub (`04` A1 regra 2: o `userId` precisa estar sentado), mas o engine deveria recusar sozinho, como `HitOrStay` já faz.
- **Correção (BE, `fix/`):** `RevealPhase.Choose` recusa `Folded` com `IllegalAction`. `TableEngine.Play` recusa intenção de assento `Leaving` com `NotSeated`. Teste de regressão com o cenário acima.

### SEC-M1-06 · Info · Logs: a proteção de hoje é acidental
- `ToString()` de `HandState`, `PlayerHand`, `CardsDealt` e `DealtHand` não mostra cartas só porque `ImmutableArray<T>` não sobrescreve `ToString()`. Os itens isolados mostram: `Reveal` imprime `Slot` e `Card`, `ChooseReveal` imprime `Slot`, `OwnClosedCard` imprime `Card`.
- **M2:** regra de log no `TableActor`/hub: nunca logar `DomainEvent`, comando ou itens de carta em nível ≥ Info (`04` A2.3). Logar só tipo, `seat`, `turnId` e código de erro.
- **Trava:** o teste de não-interferência compara o `ToString()` de todos os eventos e da `HandState`.

### SEC-M1-07 · Info · `PlayerId` é texto livre
- `SitDown.PlayerId` e `PlayerRemoved.PlayerId` aceitam qualquer string. `03` §3.5 exige id público opaco por mesa (≠ `userId`). **M2:** o `TableActor` passa o id opaco, nunca o `userId`.

### SEC-M1-08 · Info · Injeção do RNG
- `EngineContext` aceita qualquer `IRandomSource`. A garantia de CSPRNG em produção depende do servidor injetar `CryptoRandomSource` e do teste de arquitetura de `04` A3 (`Limiar.Server` não referencia `SeededRandomSource`), que entra no M2. `HandState`/`TableState` contêm o baralho e não podem ser serializados para fora do processo (`04` A2.2 item 2, A3).

## Evidência (testes novos)

| Teste | O que trava |
|---|---|
| `Limiar.Engine.Tests/Security/PublicEventLeakTests` | Não-interferência do fluxo de eventos públicos e do `ToString()` (3.000 mãos, 2 execuções cada); showdown só com ≥ 2 não desistentes, exatamente eles; W.O. sem cartas. Validado por mutação. |
| `Limiar.Engine.Tests/Security/EngineSecurityTests` | Só `CryptoRandomSource`/`ShuffledDeckProvider` em produção; IL do engine sem aleatoriedade ou tempo ambiente; eventos com carta = {`CardsDealt`, `CardsRevealed`, `PlayerHit`, `ShowdownRevealed`} e os 2 primeiros marcados como ocultos; `total`/`busted`/`rank` só no showdown; slot só em `CardsRevealed`/`ShowdownRevealed`; marca de bot só em `PlayerSeated`; nenhum evento expõe o baralho. |
| `Limiar.Bots.Tests/Security/BotsSecurityTests` | IL dos bots sem aleatoriedade ou tempo ambiente. |

Qualquer evento novo com carta, slot, total, estouro, rank ou marca de bot quebra a varredura e volta para revisão do Security.

## Condições para o M2 (o Security bloqueia o merge sem elas)
- [ ] M2-T3: SEC-M1-01 (segredo obrigatório na semente dos bots; gerador de produção definido).
- [ ] M2-T4: SEC-M1-02 (sem `isBot` no contrato) e SEC-M1-03 (showdown sem slot, na ordem da `SeatView`).
- [ ] M2-T4/T5: SEC-M1-06 (política de log) e SEC-M1-07 (`playerId` opaco).
- [x] `fix/` antes do M2-T5: SEC-M1-05 (corrigido; testes em `LeavingIntentTests`).
