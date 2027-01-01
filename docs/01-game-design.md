# 01 — Game Design (regras da mão e bots)

> Dono: **Game Designer & Economista**. Implementação: `Limiar.Engine` e `Limiar.Bots`. Todo exemplo numérico deste documento é um teste obrigatório (IDs em `04`).
>
> Base: regra de referência pública de um jogo de cartas de apostas (35 cartas, limite sorteado de 5 a 12, 3 cartas com 1 revelada, 2 rodadas de aposta), adaptada para cash game com side pots (ver §10, desvios). Nenhum texto do produto cita a origem da regra.

---

## 1. Visão geral

Cada **mão** é uma disputa independente. Um **limite** (5 a 12) é sorteado. Cada jogador recebe 3 cartas e escolhe 1 para mostrar. Há uma rodada de apostas. Depois, em turnos, cada um decide **Puxar** (hit: compra 1 carta aberta) ou **Parar** (stay). Há uma segunda rodada de apostas e, por fim, o showdown. Vence quem tiver a **maior soma sem passar do limite**. Se todos os jogadores em disputa estourarem, vence a **maior soma** entre eles.

Glossário:

| Termo | Definição |
|---|---|
| `L` | Limite da mão (inteiro 5..12) |
| `T` | Total do jogador = soma de todas as suas cartas (iniciais + compradas) |
| Válida | `T ≤ L` |
| Estourada | `T > L` (não elimina da mão: ainda pode puxar e ser salvo por −1) |
| Ante | Aposta obrigatória fixa por sala, paga por todos no início da mão (dinheiro morto, não conta como aposta da rodada) |
| Botão | Assento do "dealer" da mão; gira no sentido horário |
| Primeiro a agir | Primeiro assento ocupado e ativo no sentido horário após o botão |

---

## 2. Baralho

35 cartas, reembaralhadas (Fisher-Yates com CSPRNG) no início de **toda** mão.

| Valor | −1 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | **Total** |
|---|---|---|---|---|---|---|---|---|---|
| Cópias | 7 | 7 | 6 | 5 | 4 | 3 | 2 | 1 | **35** |
| Soma | −7 | 7 | 12 | 15 | 16 | 15 | 12 | 7 | **77** |

- Média por carta: 77 / 35 = **2,2**. Média de 3 cartas: 6,6.
- Não há naipes. Cartas com o mesmo valor são indistinguíveis para as regras.
- Com 6 jogadores, 18 cartas são distribuídas e sobram 17 para compras. Se o baralho acabar, a fase de compras termina (§5.5).

## 3. Sorteio do limite

- `L = 5 + RandomInt(0..7)`, distribuição uniforme (12,5% para cada valor de 5 a 12), via `IRandomSource`.
- É sorteado **depois** do ante e **antes** da distribuição, e revelado a todos imediatamente (evento `LimitRolled`).

---

## 4. Assentos, botão e ordem

- A mesa tem 6 assentos (0..5), numerados no sentido horário.
- Mínimo para iniciar uma mão: **4 jogadores** (humanos + bots) com stack > 0. Máximo: 6.
- O botão avança no sentido horário para o próximo assento ocupado a cada mão. Na primeira mão da mesa, o assento do botão é sorteado.
- **Ordem de ação** (vale para distribuição, Apostas 1, Compras, Apostas 2 e ficha ímpar): começa pelo primeiro a agir e segue no sentido horário.
- Quem entra com a mão em andamento só joga a partir da próxima mão.

---

## 5. Fluxo exato de uma mão

```
1. Ante          → todos pagam o ante (ou all-in com o que tiverem, se stack < ante)
2. Limite        → sorteia L e revela
3. Distribuição  → 3 cartas fechadas para cada jogador, 1 por vez em ordem, 3 voltas
4. Escolha       → cada jogador escolhe 1 das suas 3 cartas para mostrar (simultâneo, 10 s)
5. Revelação     → todas as cartas escolhidas são reveladas AO MESMO TEMPO
6. Apostas 1     → rodada de apostas a partir do primeiro a agir
7. Compras       → voltas de Puxar/Parar até todos pararem ou o baralho acabar
8. Apostas 2     → rodada de apostas a partir do primeiro a agir
9. Showdown      → cartas fechadas dos não desistentes são reveladas; ranking
10. Pagamento    → potes (principal + paralelos) distribuídos
```

Atalhos:
- Se, a qualquer momento, sobrar **1 jogador não desistente**, a mão termina e ele leva todos os potes **sem mostrar cartas** (pula direto para o Pagamento).
- Uma rodada de apostas é **pulada** se, no início dela, houver ≤ 1 jogador não desistente com fichas para apostar (os demais estão all-in).

### 5.1 Escolha da carta revelada
- O jogador envia `ChooseReveal { slot: 0|1|2 }`. Pode mudar a escolha até o fim da janela.
- A janela fecha quando **todos** escolherem ou após 10 s. Quem não escolheu tem uma carta escolhida **aleatoriamente** pelo servidor, e isso conta como estouro de tempo (§7).
- A revelação é simultânea: ninguém vê a escolha alheia antes de fechar a janela.

### 5.2 Rodadas de aposta (no-limit, com all-in)

Estado da rodada: `currentBet` (maior aposta da rodada, começa em 0, o ante não conta), `minRaiseIncrement`, `roundContrib[p]`.

| Ação | Disponível quando | Efeito |
|---|---|---|
| `Check` | `toCall == 0` | Passa a vez |
| `Bet(x)` | `currentBet == 0` | `ante ≤ x ≤ stack`. `currentBet = x`, `minRaiseIncrement = x` |
| `Call` | `toCall > 0` | Paga `min(toCall, stack)`. Se `stack ≤ toCall`, vira all-in |
| `Raise(to)` | `currentBet > 0` e o jogador ainda pode aumentar | `to ≥ currentBet + minRaiseIncrement` e `to − roundContrib ≤ stack`. `minRaiseIncrement = to − currentBet` |
| `AllIn` | Sempre que tiver stack > 0 | Coloca todo o stack. Conta como Bet/Raise se superar `currentBet` |
| `Fold` | `toCall > 0` | Desiste da mão; as fichas já colocadas ficam no pote |

- `toCall = currentBet − roundContrib[p]`.
- **Fold não é permitido quando Check é possível** (D-006).
- **All-in incompleto**: se um all-in aumenta `currentBet` em menos que `minRaiseIncrement`, a ação **não reabre** a rodada para quem já agiu. Essas pessoas só podem `Call` ou `Fold`, e `minRaiseIncrement` não muda.
- A rodada termina quando todo jogador não desistente e não all-in já agiu desde o último aumento completo e tem `roundContrib == currentBet`.
- **Aposta não paga** (uncalled): no fim da rodada, se o maior contribuinte colocou mais do que o segundo maior, a diferença volta ao stack dele antes de formar os potes.
- Valores são inteiros (fichas). Não há frações.

#### 5.2.1 Atalhos ½ POTE e POTE (D-228)

O servidor calcula os dois alvos; o app só os mostra e devolve em `Bet`/`Raise`. São o **total** da aposta do jogador na rodada, como `Raise(to)`:

```
alvo(fração) = currentBet + ⌊fração × (pote + toCall)⌋      fração = ½ ou 1
pote         = Σ handContrib de todos (antes + apostas, inclusive as da rodada em curso)
```

- O alvo fica entre o mínimo legal (`Bet` ou `Raise`) e o all-in (`roundContrib + stack`), então é sempre aceito. Quando o POTE passa do stack, o atalho vira o all-in.
- Metade ímpar arredonda para baixo.
- Sem aposta ou aumento com valor disponível (ação fechada por all-in incompleto, ou stack que não cobre o mínimo), os dois atalhos ficam indisponíveis.
- **Exemplo (BET-11):** ante 10, quatro jogadores. A, B e D têm 990 depois do ante; C tem 510.

| Vez de | `pote` | `currentBet` | `toCall` | ½ POTE | POTE | O que ele faz |
|---|---|---|---|---|---|---|
| A | 40 | 0 | 0 | 0 + 20 = **20** | 0 + 40 = **40** | Aposta 40 (POTE) |
| B | 80 | 40 | 40 | 40 + 60 = **100** | 40 + 120 = **160** | Aumenta para 160 (POTE) |
| C | 240 | 160 | 160 | 160 + 200 = **360** | 160 + 400 = 560 → **510** (all-in) | — |

### 5.3 Compras (Puxar/Parar)
- Participam todos os jogadores não desistentes, **inclusive all-in** (as cartas ainda decidem o pote).
- Em cada volta, na ordem de ação, cada participante que ainda não parou escolhe:
  - `Hit`: recebe 1 carta do topo, **aberta para todos**. Pode continuar nas voltas seguintes.
  - `Stay`: fica travado. Não compra mais nesta mão.
- Estourar **não** encerra as compras do jogador: ele pode continuar puxando na esperança de um −1.
- O jogador com `T == L` pode puxar (é permitido, mesmo sendo raro fazer sentido).
- A fase termina quando todos pararam ou o baralho acabou.

### 5.4 Showdown
- Revela as 2 cartas fechadas de todos os não desistentes, ao mesmo tempo.
- Status de estouro e totais **nunca** são enviados antes do showdown (dependem de cartas ocultas).

**Ritmo da mão (D-305).** O servidor liquida a mão assim que termina a decisão. Durante 3 s as cartas reveladas ficam disponíveis para contar, sem soma alheia, destaque do vencedor, som de vitória ou fichas finais na tela. Depois o resultado fica visível por 3 s. Exemplo: se a última ação ocorreu às 12:00:00, o resultado aparece às 12:00:03 e a limpeza ocorre às 12:00:06. Por desistência dos adversários, não há revelação. O resultado aparece às 12:00:00 e a limpeza ocorre às 12:00:03. Os prazos de ação e recompra permanecem iguais.

### 5.5 Baralho vazio
- Se o baralho acabar durante as compras, a fase termina imediatamente e quem não parou é tratado como `Stay`.

---

## 6. Ranking e empates

Função de ordenação (menor chave = melhor):

```
key(p) = ( T ≤ L ? 0 : 1,          // válidas antes de estouradas
           −T,                     // dentro do grupo (válidas ou estouradas): maior T
           −cardCount(p) )         // mais cartas vence
```

| Ordem | Critério |
|---|---|
| 1 | Mão válida vence mão estourada |
| 2 | Entre válidas: maior `T` |
| 3 | Entre estouradas (só importa quando todos os elegíveis estouraram): maior `T` (D-004) |
| 4 | Mesmo `T`: mais cartas (iniciais + compradas) vence |
| 5 | Empate total: divide o pote em partes iguais |

- **Ficha ímpar**: o resto da divisão inteira vai, 1 ficha por vez, para os vencedores empatados na ordem de ação (o primeiro após o botão recebe primeiro).
- O ranking é aplicado **por pote**, considerando só os elegíveis daquele pote.

---

## 7. Timer e AFK

| Situação | Ação automática no fim dos 10 s |
|---|---|
| Escolha de carta para revelar | Carta aleatória |
| Apostas com `toCall == 0` | `Check` |
| Apostas com `toCall > 0` | `Fold` |
| Compras | `Stay` |

- Cada ação automática incrementa `afkStrikes` do jogador. Qualquer ação voluntária zera o contador. O contador **atravessa mãos**.
- `afkStrikes == 2` → o servidor aplica a ação automática, depois **remove o jogador da mesa**: se ainda estiver na mão, ele dá fold (fichas já colocadas ficam no pote), o stack restante volta para a carteira e a conexão recebe `PlayerRemoved { reason: "afk" }` (D-008).
- Minimizar o app **não** dá fold: o assento continua, o timer corre normalmente e, ao voltar, o cliente recebe um snapshot.
- Bots nunca estouram o tempo (atraso de 2 a 4 s, ver §9).

## 8. Sair, entrar e recompra (cash game)

| Evento | Regra |
|---|---|
| Entrar | Buy-in entre o mínimo e o máximo da sala (`02`). Joga a partir da próxima mão |
| Sair ao fim (D-305) | O jogador continua na mão, inclusive se estiver all-in. Pode marcar ou desmarcar até a limpeza, enquanto for o ocupante da mesma mão. Marcado, recebe o resultado e sai com o stack final antes do próximo ante, mesmo se tiver zerado. A marca vale só para essa mão e não suspende a regra de AFK |
| Sair no intervalo (D-305) | Saída imediata vinculada à mão liquidada. Pedido que chegue durante outra mão não causa desistência e não movimenta fichas |
| Sair entre mãos | Stack volta para a carteira na hora |
| Sair durante a mão | Fold imediato se ainda não desistiu. O stack restante volta para a carteira. O assento fica livre ao fim da mão |
| Stack 0 ao fim da mão | Fica "sentado fora" e recebe `RebuyOffer` (10 s). Sem recompra → removido da mesa |
| Recompra/top-up | Só entre mãos. Stack final ≤ buy-in máximo da sala |
| Servidor cai no meio da mão | A mão é anulada. Cada assento volta ao stack do fim da última mão gravada. Quem já tinha saído não recebe o que deixou no pote (§8.1) |

### 8.1 Mão anulada em que alguém já tinha saído (P-79, D-225)

Se o servidor cai (ou suspende a mesa, `04` A7) no meio de uma mão, a mão é anulada: quem continua na mesa volta ao stack do início dela. Quem **saiu** nessa mão (por escolha ou AFK) já recebeu na carteira o stack menos o que tinha posto no pote, e essa contribuição **não volta**: nem para quem saiu, nem para os outros. Motivo: quem sai dá fold e já tinha perdido essas fichas; a regra nunca cria fichas e não exige guardar em disco a mão em curso.

- **Exemplo:** A, B, C e D começam a mão com 300. A põe 100 no pote e sai: a carteira recebe 200. O servidor cai. B, C e D voltam com 300 cada. No total há 1.100 das 1.200 fichas: as 100 de A saem de circulação.
- O crash recovery avisa o operador (4404) com esse valor. Por padrão não há ajuste manual.
- **Testes:** LED-05 (`04` B2) e `RecoveryLedgerAuditTests`.

### 8.2 Partida privada (D-334, desligada)

Mesmas regras da mão, com estas diferenças. O contrato está em `03` §3.12.

| Ponto | Partida privada |
|---|---|
| Entrada | 200 para todos, ante 10, todos sentam juntos. Ninguém entra no meio |
| Recompra | Só até 200: com 0, paga 200; com 150, paga 50 |
| Quem joga | Conta salva no Google ou na Apple, sem dívida de fichas e com perda de até 1.200 em 24 h na sala de amigos (`02` §7). Conferido quando a ficha entra, nunca no meio da mão |
| Bots | Só se o anfitrião marcou, até completar 4 lugares e no máximo 2 sentados. Entram com 200 e não recompram. Bot que quebra é trocado entre mãos por outro de 200, com nome novo, até 4 bots por partida (2 do começo e 2 trocas; configurável, de 0 a 4 trocas). Bot que entra no lugar de quem saiu conta nesse total |
| Fim | Menos de 4 lugares que não dá para completar, ou menos de 2 pessoas: a mão termina, todos recebem o stack e voltam à sala |

**Exemplo:** 2 pessoas e 2 bots, 800 fichas na mesa. Um bot quebra e entra outro: 1.000 na mesa. Mais um quebra e é trocado: 1.200, e a cota acabou. O terceiro quebra com os stacks em 720, 280 e 200: a partida acaba, 720 e 280 voltam às carteiras e 200 à banca (PRV-14).

---

## 9. Bots

### 9.1 Arquitetura
- Uma única função **stateless**: `BotPolicy.Decide(BotContext ctx) → PlayerIntent`.
- `BotContext` = a **mesma projeção filtrada** que um humano naquele assento recebe + `profile` + `IRandomSource` semeado com HMAC-SHA256 de `(handId, seat, turnId)` com um segredo do servidor (`04` A3): reprodutível por quem tem o segredo, imprevisível para quem só vê o `handId`.
- O `TableActor` agenda a intenção com atraso uniforme de **2.000 a 4.000 ms** e a envia pela mesma validação dos humanos.
- Perfil sorteado ao criar o bot: Conservador 40%, Agressivo 30%, Blefador 30% (configurável em `bots.json`).
- Ruído `ε = 5%`: com essa probabilidade, troca a decisão pela ação **adjacente** (Fold↔Call, Call↔raise mínimo, Hit↔Stay). Nunca faz all-in aleatório.

### 9.2 Variáveis que o bot calcula (só com informação visível)

| Variável | Definição |
|---|---|
| `T` | Total das próprias cartas (o bot conhece as 3 dele) |
| `U` | Multiconjunto não visto = baralho completo − próprias cartas − todas as cartas abertas dos outros |
| `meanU` | `ΣU / |U|` |
| `P_bust` | Se `T ≤ L`: `|{c ∈ U : T + c > L}| / |U|` |
| `P_neg` | `|{c ∈ U : c = −1}| / |U|` |
| `Est_i` | Estimativa do oponente i = soma das cartas abertas dele + (nº de cartas fechadas dele × `meanU`) |
| `Beat_i` | 1 se `Est_i > L`; senão 1 se `T > Est_i`; 0,5 se `T == round(Est_i)`; senão 0 |
| `H` (força) | Se `T > L`: 0. Senão `0,4 × clamp(T/L, 0, 1) + 0,59 × média(Beat_i)` sobre os oponentes não desistentes (máximo 0,99) |
| `PO` (pot odds) | `toCall / (pote_total + toCall)` |
| `pote_total` | Soma dos potes + apostas da rodada em curso |

### 9.3 Tabela de decisão

**Escolha de carta para revelar**

| Perfil | Regra |
|---|---|
| Conservador | Mostra a carta mediana |
| Agressivo | Mostra a maior carta (pressão) |
| Blefador | Se `H ≥ 0,60`, mostra a menor (esconde força). Senão, mostra a maior (finge força). Inverte com 20% de chance |

**Compras (Puxar/Parar)**

| Condição | Conservador | Agressivo | Blefador |
|---|---|---|---|
| `T == L` | Stay | Stay | Stay |
| `T ≤ L` e `P_bust ≤ limiar` → Hit | limiar 0,28 | limiar 0,27 | limiar 0,30 |
| `T ≤ L` e algum `Est_i` válido > `T` | limiar +0,05 | limiar +0,05 | limiar +0,05 |
| `T > L`, `T − L ≤ 2` e `P_neg ≥ 0,15` | Hit | Hit | Hit |
| `T > L` (outros casos) | Stay | Stay | Stay |

**Apostas** (vale para Apostas 1 e 2; `H` é recalculado)

| Situação | Conservador | Agressivo | Blefador |
|---|---|---|---|
| `toCall == 0` | Bet ¼ pote se `H ≥ 0,62`; senão Check | Bet ⅜ pote se `H ≥ 0,72`; Bet ½ pote se `H ≥ 0,90`; senão Check | Bet ⅜ pote se `H ≥ 0,62`; se `H < 0,35`, blefa Bet ⅜ pote com 25% de chance; senão Check |
| `toCall > 0`: aumentar | Raise para 2 × `currentBet` se `H ≥ 0,93` | Raise para 2 × `currentBet` se `H ≥ 0,95` | Raise para 2 × se `H ≥ 0,93`; blefa raise com 15% de chance se `H < 0,35` e ≤ 2 oponentes ativos |
| `toCall > 0`: pagar | Call se `H ≥ PO + 0,25` | Call se `H ≥ PO + 0,30` | Call se `H ≥ PO + 0,22` |
| `toCall > 0`: senão | Fold | Fold | Fold |
| All-in por força | Se `H ≥ 1,00` | Se `H ≥ 1,00` | Se `H ≥ 1,00` |

O all-in por força está **desligado** (D-103): `H` vai no máximo a 0,99, então o limiar 1,00 nunca é atingido. O bot só fica all-in pela regra dos 50% do stack, pelo valor limitado ao stack ou ao pagar uma aposta que o consome.

Regras de arredondamento e segurança:
- O valor de Bet/Raise é arredondado para múltiplo do ante e limitado a `[mínimo legal, stack]`.
- Se o Bet/Raise comprometer > 50% do stack restante, vira `AllIn`.
- Se a ação calculada for ilegal (cenário de borda), o bot usa a ação de timeout (§7). Isso é logado como `BOT_FALLBACK` e é bug a investigar.

### 9.4 Exemplo de cálculo do bot (teste BOT-01)
`L = 9`. Cartas do bot: 3, 4, 1 → `T = 8`. Cartas abertas dos 3 oponentes: 7, 5, 2 (2 fechadas cada).
- `U` = baralho − {3,4,1,7,5,2} → contagens: −1×7, 1×6, 2×5, 3×4, 4×3, 5×2, 6×2, 7×0 → `|U| = 29`, `ΣU = 77 − 22 = 55`, `meanU ≈ 1,897`.
- `P_bust` = cartas com `c > 1` = 5+4+3+2+2 = 16 → 16/29 ≈ **0,552** → todos os perfis dão **Stay**.
- `Est` = 7+3,79 = 10,79 (>L → Beat 1); 5+3,79 = 8,79 (T=8 < 8,79 e round=9 ≠ 8 → Beat 0); 2+3,79 = 5,79 (Beat 1). Média = 0,667.
- `H = 0,4 × 8/9 + 0,59 × 0,667 = 0,356 + 0,393 =` **0,749**.
- Com `toCall == 0`: Conservador **Bet ¼ pote** (0,749 ≥ 0,62); Agressivo **Bet ⅜ pote** (0,72 ≤ 0,749 < 0,90); Blefador **Bet ⅜ pote** (≥ 0,62).

### 9.5 Tempo dos bots: o que se aceita (P-06, D-225)

**Fica como está na v1.0:** o bot age entre 2,0 e 4,0 s (`bots.json` `thinkTimeMs`), não estoura o tempo, e a mesa só recebe bots 3 s depois do 1º humano sentado (até 4 assentos, `03` §4).

Um jogador atento pode desconfiar de quais assentos são bots (ex.: um assento que em 20 ações nunca passou de 4,0 s nem agiu antes de 2,0 s). Aceitamos porque o jogo já diz que há bots (`docs/release/faq.md`), nenhuma informação oculta vaza (o bot vê só a projeção do assento) e disfarçar exigiria código, com AFK falso ou esperas longas que atrasam a mesa de todos.

**Quando rever:** quem reconhece bots pode explorá-los, e o custo é da banca. Se o resultado da casa numa sala sair da faixa de `02` §5 (−5% a +5% do volume apostado pelos bots em 7 dias), o Game Designer ajusta primeiro `bots.json`; o tempo só muda se os dados mostrarem que a exploração depende dele.

- **Testes:** `Bot_acts_exactly_after_the_drawn_delay_within_2000_to_4000_ms` (`TableActorBotTests`) e `One_human_gets_three_bots_ten_seconds_after_sitting` (`MatchmakerTests`).

---

## 10. Algoritmo de potes (principal + paralelos)

Executado ao fim de cada rodada de apostas (para exibição) e no Pagamento (definitivo), sobre `handContrib[p]` = total colocado pelo jogador na mão (ante + apostas), **depois** de devolver apostas não pagas.

```text
function BuildPots(players):
    allInLevels = distinct(handContrib[p] for p in players if p.isAllIn and not p.folded)
    maxLevel    = max(handContrib[p] for p in players)
    levels      = sortAsc(allInLevels ∪ {maxLevel})
    pots = []; prev = 0
    for level in levels:
        amount   = Σ_p ( min(handContrib[p], level) − min(handContrib[p], prev) )
        eligible = { p : not p.folded and handContrib[p] ≥ level }
        if amount > 0:
            if eligible is empty: pots.last.amount += amount   // defensivo; não deve ocorrer (assert)
            else: pots.add(Pot(amount, eligible))
        prev = level
    merge pots consecutivos com o mesmo conjunto 'eligible'
    return pots          // pots[0] = pote principal

function Distribute(pots, ranking):
    for pot in pots:
        best    = melhores de 'ranking' restritos a pot.eligible (empates incluídos)
        share   = pot.amount / |best|   (divisão inteira)
        rest    = pot.amount mod |best|
        cada vencedor recebe share; os 'rest' primeiros em ordem de ação recebem +1
```

Invariante: `Σ pots.amount == Σ handContrib` e `Σ pagamentos == Σ pots.amount`.

**Quem sai da mão fora da vez** (sair durante a mão ou remoção AFK, §7–§8, D-016): dá fold mesmo com Check disponível e as fichas já colocadas ficam no pote como dinheiro morto. A aposta dele nunca volta como "não paga". Se ele era o maior contribuinte, `BuildPots` inclui também o nível da maior contribuição não desistente; o que passar desse nível entra no último pote (ramo `eligible is empty`). Na janela de escolha, ele ainda mostra 1 carta (escolhida ou aleatória, sem strike). Se a ação automática que deu o 2º strike encerrou a mão, a mão é liquidada antes e o cash-out leva o stack final.

**Resumo por assento (D-305).** A variação da mão é o recebido em todos os potes menos a contribuição efetiva, depois das devoluções. Quem desistiu tem resultado `Fold`. Quem venceu ao menos um pote sozinho tem `Win`. Quem só ganhou em divisão tem `Split`. Os demais têm `Loss`. É uma classificação para apresentação, sem alterar ranking ou distribuição. Ganhar um pote não implica lucro. No exemplo 1, D ganha 200, contribuiu com 260 e termina com −60 (`Win`). No exemplo 2, A recebe 103 e fica com +58 (`Split`), B recebe 327 e fica com +207 (`Win`) e E fica com −25 (`Fold`).

**Exemplo de saída ao fim.** Com 700, colocando 120 e recebendo 360, o jogador termina com 940 (+240). Se marcou a saída, as 940 voltam à carteira antes do próximo ante de 10. Se cancelou a tempo e a mesa está pronta, começa a mão seguinte com 940 e paga o ante normalmente.

### Exemplo 1 — 4 jogadores, dois all-ins (teste POT-01)
Ante 10, `L = 10`. Stacks iniciais: A 60, B 160, C 400, D 400. Contribuições finais na mão: A 60 (all-in), B 160 (all-in), C 260, D 260.

| Pote | Nível | Cálculo | Valor | Elegíveis |
|---|---|---|---|---|
| Principal | 60 | 60 × 4 | 240 | A, B, C, D |
| Paralelo 1 | 160 | (160−60) × 3 | 300 | B, C, D |
| Paralelo 2 | 260 | (260−160) × 2 | 200 | C, D |
| **Total** | | | **740** = 60+160+260+260 ✓ | |

Showdown: A = 10 (válida), B = 9, C = 12 (estourou +2), D = 7. Ranking: A > B > D > C.
- Principal 240 → **A**. Paralelo 1 (300) → **B**. Paralelo 2 (200) → **D** (válida vence estourada).
- Stacks finais: A 240, B 300, C 140, D 340 → soma 1.020 = soma inicial 60+160+400+400 ✓.

### Exemplo 2 — 5 jogadores, desistente, empate com ficha ímpar e todos estourados num pote (teste POT-02)
Ante 5, `L = 8`. Assentos: A=0, B=1, C=2, D=3, E=4. Botão = E, então o primeiro a agir é A.
Contribuições: A 45 (all-in), B 120 (all-in), C 200, D 200, E 25 (fold nas Apostas 1).

| Pote | Nível | Cálculo | Valor | Elegíveis |
|---|---|---|---|---|
| Principal | 45 | 45+45+45+45+25 | 205 | A, B, C, D |
| Paralelo 1 | 120 | 75 × 3 | 225 | B, C, D |
| Paralelo 2 | 200 | 80 × 2 | 160 | C, D |
| **Total** | | | **590** ✓ | |

Showdown: A = 8 com 4 cartas, B = 8 com 4 cartas, C = 10 (estourou), D = 9 (estourou). Ranking: A = B > C > D.
- Principal 205 → A e B empatam: 102 cada, sobra 1. A ficha ímpar vai para A (primeiro na ordem de ação) → **A 103, B 102**.
- Paralelo 1 (225) → **B** (única válida entre B, C, D).
- Paralelo 2 (160) → C e D estouraram; vence a maior soma (10 > 9) → **C 160**.
- Pagamentos: A 103 + B 327 + C 160 = 590 ✓. D e E não recebem nada.

### Exemplo 3 — Aposta não paga (teste POT-03)
Apostas 2: C aposta 300. D (stack 120) dá all-in de 120. Todos os outros desistem. A aposta não paga de C é 300 − 120 = **180**, que volta ao stack de C antes do `BuildPots`. O paralelo final entre C e D fica com 120 de cada.

### Exemplo 4 — Salvo pelo −1 (teste RANK-01)
`L = 6`. Jogador X: 3, 2, 2 → `T = 7` (estourado). Puxa −1 → `T = 6`, **válido com 4 cartas**. Jogador Y: 4, 1, 1 e para → `T = 6` com 3 cartas. X vence pelo desempate de quantidade de cartas.

---

## 11. Desvios da regra de referência (decisões)

| ID | Referência | Decisão v1.0 | Motivo |
|---|---|---|---|
| D-001 | 5 jogadores, 30 fichas, eliminação | Cash game 4–6, entra e sai | Formato mobile |
| D-002 | Ninguém aposta mais que o menor stack | No-limit com all-in e side pots | Requisito do produto |
| D-003 | Ante crescente com o número de rodadas | Ante fixo por sala | Cash game não tem progressão |
| D-004 | Fontes divergem quando todos estouram | Todos estourados: maior soma vence; empate → mais cartas; empate total → divide (decisão do PO, 2026-12-03) | Regra confirmada pelo PO |
| D-005 | Timers de 10 s/30 s | 10 s para tudo; escolha de carta no timeout = aleatória | Requisito do produto |
| D-006 | — | Fold proibido quando Check é possível | Evita erro de toque |
| D-007 | Raise mínimo de +1 ficha | Bet mínima = 1 ante; raise mínimo = último incremento (≥ ante) | Padrão no-limit; evita mini-raises infinitos |
| D-008 | — | Remoção por AFK = fold | Simplicidade e justiça com quem está na mão |
| D-009 | 2ª rodada começa no primeiro jogador | Mantido | Fidelidade à referência |
| D-010 | Vencedor por W.O. não mostra cartas | Mantido | Fidelidade à referência |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-03 | D-000..D-010 | Versão inicial | Game Designer |
| 2026-12-03 | D-004 (rev.) | Todos estourados: maior soma vence (antes: menor excesso). Exemplo 2 e RANK-03 atualizados | PO / Game Designer |
| 2026-12-04 | D-016 | §10: saída fora da vez (sair/AFK) = fold com dinheiro morto; nível da maior contribuição viva no `BuildPots`; ordem liquidação → remoção (M1-T8). Aguarda aprovação do GD | Backend & Engine Dev |
| 2026-12-05 | D-020 | §9.3: limiares dos 3 perfis recalibrados pelo simulador (M1-T14); média de `netPerHandInAntes` em 13 seeds × 10.000 mãos: −0,01 / +0,08 / −0,23 (antes: −7 / +9 / −3). Exemplo §9.4: Agressivo passa a apostar ¾ pote. `bots.json` e BOT-01 alinhados | Game Designer |
| 2026-12-21 | D-103 | §9.2–9.4: bots menos agressivos (P-56, M4-T22). Peso de `Beat` 0,6 → 0,59 (desliga o all-in por força), bets menores, raise 2× com limiar 0,93/0,95, call com margem maior. Mãos com all-in no simulador: 83% → 21%. Vale para as três salas. `bots.json` e BOT-01 alinhados | Game Designer |
| 2026-12-23 | D-174 | §9.1: a semente dos bots é HMAC-SHA256 com segredo do servidor (`04` A3), e não mais `hash(handId, seat, turnId)` (SEC-P09-02). Texto alinhado ao código; nenhuma regra muda | Backend & Engine Dev |
| 2026-12-26 | D-228 | §5.2.1: conta dos atalhos ½ POTE e POTE (P-40), com exemplo numérico (BET-11). Proposta do Backend, vale com o merge do PO; nenhuma regra de aposta muda | Backend & Engine Dev |
| 2026-12-26 | D-225 | Regras paradas: §8 e §8.1, mão anulada com saída não devolve a contribuição de quem saiu (P-79); §9.5, tempo dos bots e preenchimento aceitos na v1.0 (P-06). Nenhuma regra muda no código | Game Designer |
| 2026-12-26 | D-237 | Espera antes dos bots: de 10 s para 5 s (decisão do PO) | Game Designer (decisão do PO) |
| 2026-12-30 | D-305 | §§5.4, 8, 9 e 10. Espera de 3 s pelos bots, contagem de 3 s e resultado de 3 s, resumo por assento e saída protegida por mão | Game Designer (prévia 3 aprovada pelo PO) |
| 2027-01-01 | D-334 | §8.2 nova: diferenças da partida privada (entrada e recompra de 200, bots sem recompra e trocados até a cota, quando acaba); contrato em `03` §3.12 | Dev Full Stack (padrões do Orquestrador; Game Designer confere) |
