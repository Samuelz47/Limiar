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
- [x] M2-T3: SEC-M1-01 (segredo obrigatório na semente dos bots; gerador de produção definido). **Fechado** (confirmação P-09, abaixo), com resíduos Info SEC-P09-01/02.
- [x] M2-T4: SEC-M1-02 (sem `isBot` no contrato) e SEC-M1-03 (showdown sem slot, na ordem da `SeatView`). **Fechados** (confirmação P-09).
- [x] M2-T4/T5: SEC-M1-06 (política de log) e SEC-M1-07 (`playerId` opaco). **Fechados** (confirmação P-09), com resíduo Info SEC-P09-03.
- [x] `fix/` antes do M2-T5: SEC-M1-05 (corrigido; testes em `LeavingIntentTests`).

## Confirmação do fechamento (P-09)

> **Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-06
> **Base:** `main` em `e37f959` (último merge: #45). Pendência de origem: **P-09** (`docs/STATUS.md`). As condições acima eram de aceite das tasks do M2, que já foram mergeadas; o fechamento não tinha sido registrado. A M2-T12 (#33) já tinha conferido o `BotSecret` (SEC-T12-10) e os bots indistinguíveis no fio (frames do cenário B), mas sem dizer "fechado" para os achados do M1.

### Veredito

| Achado | Veredito | Resíduo |
|---|---|---|
| **SEC-M1-01** (semente dos bots) | **Fechado** | SEC-P09-01, SEC-P09-02 (Info) |
| **SEC-M1-02** (`PlayerSeated.IsBot`) | **Fechado** | — |
| SEC-M1-03 (slot no showdown) | **Fechado** | — |
| SEC-M1-06 (política de log) | **Fechado** | SEC-P09-03 (Info) |
| SEC-M1-07 (`playerId` opaco) | **Fechado** | — |

Sem veto. Nenhum resíduo dá informação oculta ou fichas a um cliente.

### SEC-M1-01 → fechado

| Item da correção | Situação | Evidência |
|---|---|---|
| Semente com HMAC e segredo do servidor de ≥ 32 bytes (`04` A3, D-017) | Feito no caminho de produção. O `TableActor` sempre chama `BotSeed.Compute(handId, seat, turnId, _services.BotSecret)`. O `TableActorServices` recusa segredo nulo ou com menos de 32 bytes | `Tables/TableActor.cs:275`; `Tables/TableActorServices.cs:46-47` |
| Segredo da produção | `RandomNumberGenerator.GetBytes(32)` novo a cada processo. É **mais forte** que "lido da configuração", porque ninguém conhece o segredo (SEC-T12-10, aceito). O efeito colateral também é o do SEC-T12-10: mão de bot não é reproduzível depois de um restart | `Matchmaking/MatchmakingServiceCollectionExtensions.cs:51`; `ArchitectureSecurityTests.Production_wiring_uses_the_crypto_rng_and_a_32_byte_bot_secret` (≥ 32 bytes, não nulo, diferente entre dois processos) |
| Gerador dos bots em produção definido | `BotRandomSource`: fluxo SHA-256 em modo contador sobre a semente HMAC, com rejeição para não ter viés de módulo. O baralho, o limite e o botão continuam no CSPRNG. `SeededRandomSource` fora do servidor | `Tables/BotRandomSource.cs`; `ArchitectureSecurityTests.Server_never_references_the_seeded_rng_or_the_testing_assembly` |
| `secret` obrigatório em `BotSeed.Compute` | **Não feito**: o parâmetro continua opcional (`= default`). Só testes de `Limiar.Bots.Tests` chamam sem segredo, e o servidor, o simulador e o cliente headless passam o segredo. Vira **SEC-P09-01** (Info) | `Limiar.Bots/BotSeed.cs:13`; `grep BotSeed.Compute` |
| Texto de `01` §9.1 alinhado ao D-017 (GD) | **Não feito**: ainda diz `hash(handId, seat, turnId)`. Vira **SEC-P09-02** (Info, doc) | `docs/01-game-design.md` §9.1 |

### SEC-M1-02 → fechado

Foi escolhida a 2ª opção da correção: o campo continua no evento do engine, para uso interno, e o `Projector` não o mapeia.

| Item | Situação | Evidência |
|---|---|---|
| O contrato não tem onde carregar "é bot" | Feito. O `SeatDto` não tem o campo, e nenhum tipo, membro, parâmetro ou constante de `Limiar.Contracts` fala em bot | **Teste novo** `Limiar.Contracts.Tests/Security/BotFlagContractTests.No_contract_member_can_carry_a_bot_flag` (o teste de reflexão pedido). **Validado por mutação**: com `bool? IsBot` no `SeatDto`, o teste falha com `SeatDto.IsBot`, o campo de apoio e o parâmetro do construtor |
| `PlayerSeated` → `SeatChanged` sem a marca | O `Projector` monta o assento por `SeatProjection.Public`, que lê o estado e não o evento | `Projections/Projector.cs:213`, `:221-222` |
| `playerId` de bot no mesmo formato do de humano | Feito. Os dois saem do mesmo `NewPlayerId` (`p` + 16 hex do CSPRNG), e o id do fio é o opaco da mesa | `Matchmaking/Matchmaker.cs:367`, `:733`, `:812-816` |
| No fio | Os frames do cenário B mostram as mesmas chaves de assento para bot e humano, o mesmo formato de nome e nenhum `bot`/`isBot` no JSON | `Security/FrameCaptureTests.Captura_B_mao_com_bots_indistinguiveis`; `docs/reviews/m2-t12-security-review.md` §3 (cenário B) |
| Trava no engine | `EngineSecurityTests.Bot_flag_appears_only_in_PlayerSeated` continua valendo. O campo é interno, e o teste novo trava o outro lado | — |

O bot ainda pode ser inferido pelo comportamento (atraso de 2–4 s, sem AFK, entra 10 s depois). Isso é o SEC-T12-09 (P-06), fora do escopo do SEC-M1-02, que trata do dado no fio.

### SEC-M1-03, -06 e -07 → fechados (pela evidência da M2-T12)

- **SEC-M1-03**: o `ShowdownRevealed` no fio traz as cartas na ordem fechadas → revelada → puxadas, sem `slot` (`docs/reviews/m2-t12-security-review.md` §3, linha "Showdown"; `FrameCaptureTests.Captura_A_…`).
- **SEC-M1-07**: o `playerId` no fio é opaco (`p_<12 hex>`), diferente do `userId` (mesma revisão, linha "Entrada"; `03` §3.5).
- **SEC-M1-06**: os logs de `Tables/` e `Projections/` em Warning+ gravam só a mesa, o assento, o `turnId`, o tipo da mensagem, o código de erro e as somas de fichas. Nenhum grava `DomainEvent`, carta ou payload. No hub, o `HubLog` não grava payload (SEC-T12-04). O único resíduo é o SEC-P09-03.

### Findings da confirmação

| ID | Sev. | Local | Achado | Cenário | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-P09-01 | Info | `Limiar.Bots/BotSeed.cs:13` | `secret` continua opcional em `BotSeed.Compute`. A proteção do servidor está no `TableActorServices` (≥ 32 bytes), não na função | Um chamador novo no servidor que esqueça o segredo semeia bots com HMAC de chave vazia, e quem conhece o gerador prevê os blefes (o SEC-M1-01 original). Hoje não há esse chamador | Tornar `secret` obrigatório e recusar menos de 32 bytes na própria `BotSeed.Compute`. Os testes de `Limiar.Bots.Tests` passam um segredo fixo de teste. Barato, BE · Sonnet · low, junto de qualquer `fix/` que toque `Limiar.Bots` | não |
| SEC-P09-02 | Info (doc) | `docs/01-game-design.md` §9.1; `docs/04-security-and-qa.md` A3 | `01` §9.1 ainda diz `hash(handId, seat, turnId)`. O `04` A3 diz "segredo lido da configuração" e "recusa subir sem o segredo fora de `Development`", mas o código gera um segredo aleatório por processo (SEC-T12-10). As duas specs divergem do código e entre si | Quem implementar a partir de `01` (outro cliente, reescrita) volta ao SEC-M1-01 | GD: `01` §9.1 passa a dizer "HMAC-SHA256 com segredo do servidor (`04` A3)". SEC: `04` A3 registra o segredo aleatório por processo como o padrão aceito (SEC-T12-10). Um PR `docs/` com `D-xxx` | não |
| SEC-P09-03 | Info | `Tables/TableActor.cs:280` + `Limiar.Bots/BotPolicy.cs:134` | O `BOT_FALLBACK` grava em Warning a razão do fallback, que leva a ação e o valor que o bot **pretendia** (`"betting: Raise 120 ilegal (…)"`). Essa intenção nunca vira pública e deriva das cartas fechadas do bot. É um "comando" em log ≥ Info, o que o SEC-M1-06 pedia para evitar | Só quem lê os logs do servidor vê, e só quando a política do bot gera ação ilegal (bug). Nenhum cliente recebe | Gravar em Warning só o código (`betting`/`reveal`/`hit`) e deixar o detalhe em Debug | não |

### Execução dos testes

Na branch `docs/confirmacao-security-p09` (= `main` `e37f959` + este documento + `BotFlagContractTests.cs`), em `backend/`: `dotnet test tests/Limiar.Contracts.Tests -c Release`: **69 verdes** (68 + 1 novo). Nenhum código de produção foi alterado.
