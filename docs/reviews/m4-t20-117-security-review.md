# Revisão de segurança: #117 (M4-T20, reação à violação da INV-02)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-19 · **Lote:** D-077
**Base revisada:** branch `m4-t20-reacao-inv02`, head `9cd4048` (CI verde), contra a `main` em `fdf727b` (merge do #116). **Atualização:** conferidos depois os heads `478919e` (merge do #116 e `P_141_*` ajustado) e `591b42c` (C1 e C2 aplicadas, merge do #115, testes desta revisão no repositório; §8, §9). Entre `9cd4048` e `591b42c` o código de `Matchmaking/` e `Tables/` não mudou: os findings de código continuam valendo como estão. O #117 foi escrito por outra sessão do agente Security, então esta revisão é independente e vale como a revisão obrigatória do Security no PR (`AGENTS.md` §3: PR que toca Hub/Ledger).

| PR | Entrega | Diff lido |
|---|---|---|
| #117 | M4-T20: `04` A7 (D-079), `03` §5 regras 6 e 7 (D-080), reação no código, INV02-R1..R5 | `git diff origin/main...9cd4048`: `Matchmaker.cs` (+256 −41), `TableActor.Cash.cs`, `IntegrityLog.cs` (novo), `Inv02ReactionTests.cs` (novo), `RebuyKeyAbuseSecurityTests.cs`, `03`, `04`, `STATUS.md`. Também o código que o diff chama e não muda: `TableActor.cs`/`.Drain.cs`, `InMemoryWalletService.cs`, `LedgerService.cs` (cash-out, estorno, `FindTopUpAsync`, `PersistHandAsync`) |

**Critérios:** regras de ouro 3, 5 e 6; `04` A1, A2, A6 e A7; `03` §3.4 e §5 (regras 2 a 7); DoD da M4-T20 (`06`); SEC-T8-02/03/07 (`m2-t8-security-review.md`); SEC-FX-01 (P-138); SEC-R112-01 (P-146).

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **2** | SEC-R117-01, SEC-R117-05 |
| Baixo | **3** | SEC-R117-02, 03, 04 |
| Info | **5** | SEC-R117-06, 07, 08, 09, 10 |

| Item | Veredito |
|---|---|
| **#117 (M4-T20)** | **Aprovado com condições (C1 e C2, §8), ambas cumpridas no head `591b42c`: liberado para o merge.** A reação faz o que a T20 pede: os quatro gatilhos suspendem a mesa, nenhuma reação cria fichas que o escrow não tenha, a devolução pelo escrow é idempotente e passa pelo ledger, e o SEC-T8-03 deixa de prender o usuário em `ALREADY_SEATED`. Nenhum cliente provoca a suspensão, e ela não vaza informação oculta |
| **SEC-R117-05 (Médio, C2)** | **O merge do #117 com a `main` atual quebra o CI.** O #117 conflita com a `main` no `STATUS.md`, e o teste `PostMerge112SecurityReviewTests.P_141_*` (do #116, já na `main`) falha com o #117: a suspensão tira o jogador da mesa e a repetição da chave volta `NOT_SEATED` em vez de `SERVER_DRAINING`. A propriedade do teste (nunca "aplicada", sem débito novo) continua valendo; o teste precisa do ajuste de uma linha (§5.3) |
| **SEC-R117-01 (Médio, C1)** | A A7 promete "nunca o número da mesa" e "não cria fichas, mesmo com o detector errado", mas no gatilho 2 a auditoria roda **depois** de gravar o escrow da mão: a devolução paga o número da mesa auditada, inclusive o excesso sem débito (o próprio INV02-R2 prova `Σ = concedido + 100`). No sentido contrário (débito que a mesa nunca recebeu), o débito não volta e não sai 4404. A condição C1 é só de texto; a correção de código vira a **P-160** |
| **SEC-R112-01 (P-146)** | **A A7 não piora.** Na mesa suspensa o stack guardado do retido para no mesmo ponto do escrow das outras cadeiras (`OnHandSettledAsync` sai antes de mexer em `Latest`), então a divergência do crash no meio da retenção é a mesma de antes, nem maior nem mais longa. Ressalva no SEC-R117-04 (o `Latest` anda mesmo quando a gravação do fim de mão falha), que vai para o `fix/` da P-146 |
| **Parecer do Backend sobre `03` §5 (D-080)** | **Viável, sem mudança de contrato** (`protocolVersion` continua 1). Detalhes e dois ajustes de texto em §7 |

**Veto:** nenhum. Não há caminho pelo cliente para criar fichas, tirar proveito da mesa suspensa ou ver informação oculta. Os findings de ledger (01 a 04) dependem de um bug de mesa ou de carteira, ou de falha de infraestrutura, e todos são **iguais ou melhores** do que antes do #117.

## 2. Conservação e ledger (regras de ouro 5 e 6)

### 2.1 Devolução pelo escrow (`RefundEscrowAsync`, `Matchmaker.cs:1372`)

- **Não cria fichas além do escrow.** O valor pago é o `stack` lido do escrow do assento, e a carteira só credita apagando esse escrow (`CashOutAsync`: `amount ≤ stack`, `DELETE table_escrow` na mesma transação, `LedgerService.cs:263`). Pagar duas vezes exigiria dois escrows.
- **Idempotente.** A chave é a do cash-out (`cashout:{mesa}:{assento}:{versão}`, única na mesa) ou a derivada `{chave}:e`. Uma repetição fora do laço lê o escrow **uma vez** e fixa o valor no job (`RunQuarantineAsync`, `AtEscrow → false`): a tentativa seguinte manda a mesma chave com o mesmo conteúdo, e um commit sem resposta volta como replay `Ok`. Confirmado no PostgreSQL (`Review117PgSecurityTests`, §9): `{chave}:e` gravado uma vez em `chip_ledger` e `wallet_operations`, a repetição manual é replay sem 2º crédito.
- **A mesma chave nunca vai à carteira com dois valores.** Um cash-out que entrou na quarentena antes da suspensão continua com o valor da mesa (o job guarda o pedido); um que esperava a retenção (`retention.Removal`) ainda não tinha ido à carteira e vai uma vez só, já pelo escrow.
- **`{chave}:e` não colide.** As chaves do servidor são `cashout:`, `revert:` (buy-in, bot, recompra), `crash:`, `rebuy:`, `botrebuy:`, `botbuyin:`, `buyin:` e os sufixos `:r` (SEC-M4L-02) e `:e`. `:e` só existe colado a uma chave de cash-out (`cashout:`, `…:r`) ou de estorno de buy-in (`revert:buyin:`, `revert:botbuyin:`) do servidor; com o id de mesa de 13 caracteres, a maior delas fica perto de 65, longe do limite de 100 (a recompra, com `commandId:D`, nunca recebe `:e`). O buy-in humano usa `Guid:N` gerado no servidor (o `TableGateway` não repassa chave do cliente). Mesmo uma colisão não pagaria nada: a devolução trata replay na 1ª tentativa como erro (4404), sem crédito.

### 2.2 Os quatro gatilhos, em fichas

| Gatilho | O que a devolução paga | Σ fichas | Provado por |
|---|---|---|---|
| 1 (INV-02 da mesa) | escrow do último fim de mão gravado (a mão da violação e as que estavam na fila são anuladas) | = concedido | INV02-R1 |
| 2 (`INV-02-LEDGER`), ledger < escrow | o escrow **auditado** = o número da mesa daquela mão, com o excesso | **concedido + excesso** | INV02-R2 (`+100`) — **SEC-R117-01** |
| 2, ledger > escrow | o escrow auditado, sem o débito que a mesa não recebeu | **concedido − débito**, sem 4404 | `SEC_R117_01_*` (§9) — **SEC-R117-01** |
| 3 (cash-out recusado) | escrow com `{chave}:e` | = concedido | INV02-R3, R5, `Review117PgSecurityTests` |
| 3 depois de falha de gravação do fim de mão | perdedor já pago pelo número da mesa; vencedor pelo escrow antigo | **concedido − pote** | `SEC_R117_02_*` — **SEC-R117-02** |
| 4 no laço | escrow com o débito | = concedido | INV02-R4, `RebuyKeyAbuseSecurityTests` |
| 4 fora do laço, com mão terminada na retenção | stack guardado, débito confirmado de fora | **concedido − débito** (4404) | `SEC_R117_03_*` — **SEC-R117-03** |

Nenhuma linha piora o que acontecia antes do #117: no gatilho 2 a mesa seguia jogando e pagando o número dela; no 3 o escrow ficava órfão até o crash recovery (mesmo valor); no 4 as fichas do débito sumiam sempre. A T20 limita o estrago a uma mão e avisa.

### 2.3 Por que o gatilho 2 paga o número da mesa (SEC-R117-01)

`OnHandSettledAsync` grava o escrow com os stacks da mão (`:1263` chama a auditoria **depois** do `PersistHandAsync`), e a suspensão congela esse escrow. Quando a divergência é "fichas na mesa sem débito" (o caso que o detector existe para pegar), o escrow já recebeu essas fichas e a devolução as paga. O A7.2 descreve isso na linha do gatilho 2 ("paga o excesso, como o crash recovery pagaria"), mas o parágrafo de abertura da A7 diz o contrário ("nunca o número da mesa", "não cria fichas, mesmo com o detector errado"), e o A7.3 define o 4404 como "fichas que a reação não devolve" sem que ele saia em nenhum dos dois sentidos do gatilho 2.

Correção de código possível (P-160): conferir o lado do **ledger** antes de gravar o escrow (`ledger == livro + pendentes` não depende do escrow) e, se divergir, suspender sem gravar: o escrow fica no último fim de mão bom mais os débitos depois dele, todos com lastro, e a devolução não cria nada. O lado do escrow continua depois da gravação. Custo: duas leituras por fim de mão em vez de uma (`03` §5 regra 6 fixou uma, SEC-T8-08 d). Não bloqueia: o caminho conhecido foi fechado pela M4-T19, e antes do #117 o excesso era pago sem limite.

## 3. Autoridade, abuso e visibilidade

**Um cliente não provoca a suspensão.** Para cada gatilho:

| Gatilho | O que o cliente controla | Resultado |
|---|---|---|
| 1 | nada que mude stack sem evento | só bug do engine |
| 2 | recompra (`commandId` tipado, chave do servidor), buy-in, saída | a auditoria é adiada com quarentena ou retenção e conta os pendentes; nenhum falso positivo nas suítes (o `MatchmakerHarness` falha todo teste com `LedgerViolations > 0`, ~670 testes) |
| 3 | o momento da saída | a carteira só recusa cash-out acima do escrow ou sem escrow. Acima do escrow só acontece depois de uma falha de gravação do fim de mão (SEC-R117-02), que o cliente não provoca |
| 4 | a recompra | o estorno só é recusado com conteúdo diferente, escrow sumido ou menor que o débito, e nada disso muda entre o débito e o estorno (mesmo laço) |

**Ninguém tira proveito da mesa suspensa.** Não entra dinheiro novo (recompra recusada antes do débito, sem assento novo nem bot; a troca bot → humano é desfeita pelo `OnDrain` e o humano vai para outra mesa). A mão em curso vai até o fim pelas regras de sempre e a anulação vale para todos os que saem depois da suspensão. Um jogador que perde a mão não ganha nada "esperando a suspensão", porque não consegue dispará-la. Conluio não muda isso.

**Visibilidade (regra de ouro 3).** A suspensão usa o drain da mesa: nenhum evento novo nem projeção nova. O `OnUnseated` manda ao próprio jogador o valor pago a ele. Os alertas 4401–4404 levam mesa, assento, chave, valores e códigos, sem carta nem token (`IntegrityLog.cs`); a chave da recompra tem o `userId`, como os logs que já existem.

**Disponibilidade.** Uma queda do banco no fim de uma mão, seguida da saída de quem ganhou, suspende a mesa (SEC-R117-02). Isso é falha segura, não DoS: precisa de falha de infraestrutura, e o operador é paginado.

## 4. Concorrência (`Matchmaker.cs`)

- **Tudo o que muda o `Slot` roda no laço.** `SuspendAsync` é chamado de `TopUpAndSubmitAsync`, `AuditLedgerAsync`, `OnTableUpdateAsync`, `CashOutRefusedAsync`, `OnQuarantineDoneAsync` e `OnRetentionDoneAsync`, todos mensagens do laço. Fora dele, `RunQuarantineAsync` e `RunRetentionAsync` só leem o escrow ou falam com a carteira e devolvem o resultado por mensagem. `SuspendAsync` é idempotente (`SuspendedBy`) e espera o `DrainAsync` da mesa como o drain global já faz.
- **Gatilho 1, ordem.** O `TableActor` grava `_cashViolations` antes de publicar o lote (`Account` dentro do `Apply`), e o Matchmaker lê o contador ao processar qualquer lote da mesa. Lotes anteriores ainda na fila são processados já com a mesa suspensa, então o fim de mão deles não é gravado (anulado, como o A7.2 item 4 diz). `_draining = true` (`TableActor.Cash.cs:177`) corre na thread da mesa, a mesma do `OnDrain`.
- **Corrida com fim de mão.** Depois da suspensão, `OnHandSettledAsync` sai antes de gravar e antes de mexer no `Latest` do retido; a recompra de bot para (`break`). O gatilho 4 no laço suspende antes do próximo `PotsAwarded`, porque o laço é sequencial.
- **Corrida com cash-out e quarentena.** O `Quarantine` passou a trocar o bloqueio quando o assento já estava `Quarantined` por outra chave (a devolução `{chave}:e` substitui a quarentena recusada). Conferi os três caminhos que chegam lá (laço com o assento ainda `Human`; repetição com `Quarantined(k)`; retenção com `Quarantined(cashOut)`): o assento só é solto pela chave que está no bloqueio, e a mesa só é destruída com todos os assentos vazios.
- **Crash recovery.** A suspensão não grava nada novo no escrow: o recovery do próximo boot paga o que estiver lá, que é o mesmo valor que a devolução pagaria. Nada fica em memória que o recovery precise.
- **SEC-R112-01.** Ver §1. A A7.1 registra corretamente que o crash no meio da retenção fica fora dos gatilhos.
- **SEC-R117-04 (Baixo).** `OnHandSettledAsync:1254` grava `retention.Latest` **antes** de tentar gravar o escrow da mão. Se a gravação falha, os outros assentos ficam na mão H−1 e o retido guarda H. Sem suspensão, o fim de mão seguinte iguala tudo. Com a suspensão, nada mais é gravado e a devolução paga pontos diferentes (o retido ganha ou perde a mão H sozinho). A mesma queda do banco que deixa o assento retido também derruba a gravação do fim de mão, então os dois andam juntos. O `fix/` da P-146 mexe exatamente nesse trecho: deve guardar o `Latest` só depois da gravação bem-sucedida (ou gravar o retido por delta, que resolve os dois).

## 5. Testes

### 5.1 INV02-R1..R5 injetam a violação de verdade

| Teste | Injeção | Confere |
|---|---|---|
| R1 | reflexão no `_current` do `TableActor`: +10 no stack de um jogador vivo, sem evento | sem mão nova, todos saem, `Σ = concedido`, 4401 + 4402, mesa destruída, usuário entra noutra mesa |
| R2 | `actor.RebuyAsync` direto (recompra sem débito) | `INV-02-LEDGER`, suspensão, recompra seguinte `SERVER_DRAINING` **sem lançamento**, `Σ = concedido + 100`, 4401 com `ledger − escrow = -100` |
| R3 | carteira roteirizada: 1º cash-out do assento `INVALID_AMOUNT` | `{chave}:e` no ledger, escrow apagado, `Σ = concedido`, reentrada sem `ALREADY_SEATED` |
| R4 | débito → a mesa recusa (gancho que inicia a mão) → estorno recusado | repetição devolve `WRONG_PHASE` (C3), suspensão antes do fim de mão, `Σ = concedido` |
| R5 | cash-out lança 3 vezes (quarentena) e na repetição volta `INVALID_AMOUNT` | devolução fora do laço, assento solto, `Σ = concedido`, reentrada |

Os cinco passaram 10 vezes seguidas (§9). Faltas, cobertas pelos testes desta revisão (§9): o gatilho 4 **fora do laço** (`SEC_R117_03_*`), o gatilho 2 no sentido "débito sem mesa" (`SEC_R117_01_*`) e o gatilho 3 no **PostgreSQL** (`Review117PgSecurityTests`). Os alertas são conferidos pelo texto da mensagem; o `EventId` e o nível são conferidos à parte (`Alert_event_ids_and_levels_are_fixed`), o que basta porque a mensagem só sai pelo `IntegrityLog`.

### 5.2 Reescrita de `RebuyKeyAbuseSecurityTests` (comparada com a `main`)

| O que o teste provava na `main` | Depois do #117 |
|---|---|
| nenhuma ficha criada (`Σ ≤ concedido`) | **mais forte**: `Σ = concedido` (os 100 voltam) |
| a repetição da chave devolve a recusa e não debita nem vai à mesa | mantido, igual |
| a `INV-02-LEDGER` acusa o débito que a mesa não recebeu | **perdido**: o gatilho 4 suspende antes, e a auditoria não roda na mesa suspensa. Nenhum outro teste cobria esse sentido do detector (`RebuyReplayTests:236` e o R2 cobrem o sentido contrário). Coberto de novo por `SEC_R117_01_*` |

Não enfraquece a reação; enfraquece a cobertura do detector num sentido, que esta revisão repõe (SEC-R117-08, Info).

### 5.3 Merge com a `main` (SEC-R117-05)

O head do #117 foi testado sem o #116. Na prévia do merge (`9cd4048` + `main` `fdf727b`, conflito do `STATUS.md` resolvido) a suíte do Server dá **672/673**: `PostMerge112SecurityReviewTests.P_141_pending_outcome_lost_on_restart_never_answers_applied_for_the_old_commandId` falha na linha 159 (`Expected: SERVER_DRAINING`, `Actual: NOT_SEATED`). O estorno recusado fora do laço agora suspende a mesa; a mesa só tinha "a", está entre mãos e drena na hora, então "a" sai e a repetição volta `NOT_SEATED`. É recusa, não "aplicada", e sem débito: a P-141 continua valendo. Ajuste conferido (a suíte inteira da prévia passa com ele, §9):

```csharp
// PostMerge112SecurityReviewTests.cs, P_141_*, no lugar da linha 159:
Assert.Equal(1, h1.Matchmaker.SuspendedTables); // gatilho 4 fora do laço (M4-T20): a mesa vazia drena e "a" sai
Assert.Equal(ErrorCodes.NotSeated, (await h1.Matchmaker.RebuyAsync(a, 100, Cmd.Id("p141"))).ErrorCode); // recusa, nunca "aplicada"
```

O CI do #117 ficou verde porque o conflito impede o GitHub de montar o commit de merge: ele testou só o head.

**Atualização (heads `478919e` e `591b42c`).** A pedido do Orquestrador, conferi a mudança que a sessão da T20 fez no `P_141_*`:

- **`478919e`:** `Assert.Equal(1, SuspendedTables)` e `expected = Registry.TryGetSeat(a) ? SERVER_DRAINING : NOT_SEATED`. **Legítima, não enfraquece a C3.** Os dois valores aceitos são recusa, nunca "aplicada". Nenhum dos dois caminhos chega à carteira: `RebuyCoreAsync` responde `NOT_SEATED` pelo registro, antes de tudo, e a recusa pendente sai de `_pendingRebuys`, antes do `FindTopUpAsync`. A conferência nova (`SuspendedTables = 1`) prova o gatilho 4 fora do laço. O que a asserção antiga provava ("a memória responde a recusa enquanto o jogador está sentado") continua provado por INV02-R4 (repetição com `WRONG_PHASE`, sentado) e pelos testes da P-94. Ressalva (SEC-R117-10, Info): o cenário é determinístico (um humano, entre mãos: a mesa drena e ele sai na hora), então o ramo `SERVER_DRAINING` era inalcançável, e a condicional aceitaria uma regressão que deixasse o jogador sentado com a mesa suspensa.
- **`591b42c`:** a asserção virou a estrita deste §5.3 (`NOT_SEATED` fixo, depois de `SuspendedTables = 1`), o que fecha o SEC-R117-10. O teste segue conferindo depois do bloco que a chave continua "débito feito" no banco (`FindTopUpAsync` = `Ok`) e, depois do reinício, que o número de lançamentos da chave não muda.

## 6. Spec (`04` A7 e A6)

A A7 está bem amarrada ao código em quase tudo (gatilhos, ordem, chaves, alertas, contadores, testes). Pontos que precisam de texto (condição C1, §8):

1. **Abertura da A7 × gatilho 2** (SEC-R117-01): "cada assento recebe o que o escrow tem, nunca o número da mesa. Não cria fichas, mesmo com o detector errado" não vale no gatilho 2, em que o escrow **é** o número da mesa auditada. Dizer que o gatilho 2 paga o escrow auditado (com o excesso, se houver) e que a garantia "não cria fichas" vale para os gatilhos 1, 3 e 4.
2. **4404 no gatilho 2**: o A7.3 diz que o 4404 sai para "fichas que a reação não devolve", mas no gatilho 2 nenhum dos dois sentidos emite 4404. Ou o código emite 4404 com `|ledger − escrow|`, ou o A7.3 diz que no gatilho 2 o registro do ajuste é o próprio 4401 (e a P-152 trata os dois sentidos: devolver o débito ao jogador ou registrar o excesso pago).
3. **A7.2, gatilho 4 fora do laço**: "o stack guardado é gravado" só acontece se uma mão terminou durante a retenção. Sem mão terminada, o escrow ainda tem o débito e a devolução o paga (sem 4404). O código já faz isso; o texto não diz.
4. **A7.2, gatilho 4, "a repetição devolve a recusa"**: depois que a suspensão tira o jogador, a repetição volta `NOT_SEATED` (§5.3). Continua recusa; dizer.
5. **A7.1, gatilho 3, `INVALID_AMOUNT`**: além de bug, a causa conhecida é a gravação do fim de mão que falhou (escrow atrás da mesa, `03` §5 regra 7). Registrar, e apontar a P-162.

**Itens novos do A6:** os dois são verificáveis. O da reação nomeia testes, `EventId`s e onde conferir (P-150, M4-T16). O do SEC-R112-01 nomeia o teste a inverter e a P-146.

## 7. Parecer do Backend sobre `03` §5 (D-080), regras 6 e 7

O `03` é do Backend & Engine Dev, e o D-080 foi escrito pelo Security; este é o parecer de viabilidade do ponto de vista do Backend.

| Ponto | Parecer |
|---|---|
| Contrato SignalR | **Não muda.** Nenhum evento, campo ou código novo para o cliente. A recompra na mesa suspensa recusa com `SERVER_DRAINING`, que já é código da recompra (P-94/P-142). A saída usa o drain da mesa (`PlayerRemoved` com `Left`, como o drain global). **`protocolVersion` continua 1.** O aviso ao cliente (`ServerNotice`) fica para a P-151; se ela criar um código novo, aí sim o contrato muda |
| Banco | Sem migração, tabela, coluna ou papel novo. A devolução usa `CashOutAsync` e a leitura do escrow por PK, que já existem. `{chave}:e` cabe em `idempotency_key` (≤ 100) |
| Custo | Nada a mais por fim de mão: a auditoria continua sendo uma consulta só (regra 6) e para de rodar na mesa suspensa. A devolução lê o escrow uma vez por assento, só na mesa suspensa. Cabe no orçamento da regra de ouro 11 |
| Viabilidade | O estado novo é um campo no `Slot` (`SuspendedBy`), dentro do laço único: não precisa de trava nem de persistência. Depois de um reinício, o crash recovery paga o mesmo escrow que a devolução pagaria |
| Texto da regra 6 | Correto ("Divergência: alerta e a mesa é suspensa… Mesa suspensa não confere mais a `INV-02-LEDGER`"). Se a P-160 for aceita, a regra passa a ter duas leituras por fim de mão e muda de novo |
| Texto da regra 7 | Correto para o gatilho 3 (no laço, qualquer recusa; na repetição, código ≠ `NOT_SEATED`) e para o gatilho 4 no laço. No gatilho 4 fora do laço, "o stack guardado é gravado" precisa da mesma ressalva do item 3 de §6 |
| §3.4 (`SERVER_DRAINING`) | A descrição do código ("deploy em andamento… falha da carteira no buy-in") não cita a mesa suspensa. Ajuste de texto opcional, sem quebra |

**Voto do Backend (dado por esta revisão, para o dono confirmar):** D-080 viável e sem quebra de contrato; aprovar com os ajustes de texto da C1.

## 8. Condições para o merge do #117

| # | Condição | Quem | Por quê |
|---|---|---|---|
| **C1** | Ajustes de **texto** na A7 (§6 itens 1 a 5) e na `03` §5 regra 7 (§7), no próprio #117. Sem mudança de código | sessão da T20 | A A7 é a spec que o A6 e a M4-T16 vão conferir; hoje ela afirma uma garantia que o código e o INV02-R2 contradizem (SEC-R117-01). Pendência **P-163** |
| **C2** | Trazer a `main` para o #117 (conflito no `STATUS.md`: manter as linhas da P-145 e da P-146 da `main` e acrescentar P-150..P-152) e ajustar a linha 159 do `P_141_*` como em §5.3. CI verde **com o merge** | sessão da T20 | Sem isso, o merge quebra a `main` (SEC-R117-05) |

Pedido (não condição): acrescentar ao #117 os testes desta revisão como `backend/tests/Limiar.Server.Tests/Security/Review117SecurityTests.cs`. Eles só compilam com o código do #117, por isso não entram como teste neste PR (**P-164**).

**Situação no head `591b42c` (conferida):**

| Condição | Situação |
|---|---|
| C1 | **Cumprida.** Os cinco itens de §6 estão na A7 (abertura, A7.1 gatilho 3, A7.2 gatilhos 2 e 4, A7.3 4404) e na `03` §5 regra 7, com a linha da D-079 no changelog do `04` |
| C2 | **Cumprida.** `main` trazida duas vezes (#116 em `d31e6e9`, #115 em `f8da604`), sem conflito; `P_141_*` com a asserção estrita (§5.3) |
| Pedido | **Atendido.** `Review117SecurityTests.cs` está no #117, idêntico ao desta revisão; a cópia em `docs/reviews/` saiu deste PR depois do merge do #117 (`dbfe0fe`; P-164) |

## 9. Evidência de execução

Em `backend/`, com Docker (Testcontainers, PostgreSQL 17), SDK .NET 10.0.405:

| Onde | O quê | Resultado |
|---|---|---|
| `docs/sec-review-117` (= `main` `fdf727b` + este relatório) | `dotnet build -c Release` | 0 avisos, 0 erros |
| idem | `dotnet test -c Release` | **1.113/1.113**: Contracts 69, Bots 82, Simulator 12, Persistence 87, Engine 200, Server 663 |
| #117 (`9cd4048`) | `dotnet build -c Release` | 0 avisos, 0 erros |
| idem | `dotnet test -c Release`, 1ª rodada | 1.115/1.116: `DrainTests.After_drain_no_new_seat_and_everyone_gets_ServerNotice_DRAINING` falhou uma vez (tempo do `ServerNotice` no SignalR; drain global, fora dos caminhos do #117). Isolado: 6/6 verdes |
| idem | 2ª rodada | **1.116/1.116** (Server 666) |
| #117 + `Review117SecurityTests.cs` | `Review117*` + `Inv02ReactionTests` + `RebuyKeyAbuseSecurityTests`, 10 rodadas | **10/10** (16 testes por rodada) |
| prévia do merge (#117 + `main` `fdf727b` + testes desta revisão) | suíte inteira | Server **672/673**: `P_141_*` falha (§5.3) |
| prévia do merge com o ajuste de §5.3 | suíte inteira | **1.123/1.123**: Contracts 69, Bots 82, Simulator 12, Persistence 87, Engine 200, Server 673 (663 da `main` + 6 do #117 + 4 desta revisão) |
| #117 (`478919e`, com o #116) | suíte inteira | **1.119/1.119** (Server 669) |
| prévia do merge `478919e` + `main` `de8841a` (#115) + testes desta revisão | suíte inteira | **1.139/1.139** (Server 689) |
| #117 (`591b42c`, C1 + C2 + testes desta revisão) | `dotnet build` / `dotnet test -c Release` | 0 avisos; **1.139/1.139** (Server 689) |

Testes desta revisão (`backend/tests/Limiar.Server.Tests/Security/Review117SecurityTests.cs`, trazidos pelo #117; rodados na branch dele):

| Teste | Prova |
|---|---|
| `SEC_R117_01_debit_the_table_never_received_is_caught_by_INV_02_LEDGER_and_left_out_of_the_refund` | Documenta: débito injetado no ledger e no escrow sem a mesa receber. A `INV-02-LEDGER` acusa (`ledger − escrow = 100`), a mesa suspende, a devolução não paga o débito (`Σ = concedido − 100`) e não sai 4404 |
| `SEC_R117_02_stale_escrow_after_a_failed_hand_persist_suspends_on_the_winner_cash_out_and_loses_the_pot` | Documenta: escrow atrás da mesa (gravação do fim de mão falhou). O perdedor sai antes e recebe o número da mesa; o cash-out do vencedor passa do escrow, vira gatilho 3 e ele recebe o escrow antigo: `Σ = concedido − 50`, sem 4404 |
| `SEC_R117_03_revert_refused_outside_the_loop_drops_a_confirmed_debit_to_manual_adjust` | Documenta: gatilho 4 fora do laço com uma mão terminada na retenção. O débito está confirmado no ledger (`FindTopUpAsync` = `Ok`), mas o stack guardado é gravado por cima e os 100 vão para o 4404 (`Σ = concedido − 100`) |
| `Review117PgSecurityTests.Trigger_3_pg_refused_cash_out_refunds_the_escrow_once_with_the_e_key` | Gatilho 3 no PostgreSQL: `{chave}:e` uma vez em `chip_ledger` e `wallet_operations`, chave ≤ 100, a repetição é replay sem 2º crédito, `Σ` no banco = concedido, reentrada sem `ALREADY_SEATED` |

## 10. Findings

| ID | Sev. | Onde | Defeito | Cenário | Correção | Bloqueia |
|---|---|---|---|---|---|---|
| SEC-R117-01 | **Médio** | `Matchmaker.cs:1263` (auditoria depois do `PersistHandAsync`), `04` A7 (abertura), A7.2 gatilho 2, A7.3 | No gatilho 2 a devolução paga o escrow auditado, que é o número da mesa: o excesso sem débito é pago e o débito que a mesa não recebeu não volta, sem 4404. A abertura da A7 garante o contrário | Bug desconhecido põe fichas na mesa sem débito (o caminho conhecido foi fechado pela M4-T19). Antes do #117: pagas sem limite; agora: pagas uma vez e a mesa para | Texto (C1). Código (P-160): conferir o ledger antes de gravar o escrow e suspender sem gravar; 4404 para `ledger ≠ escrow` | C1 (texto) |
| SEC-R117-05 | **Médio** | `PostMerge112SecurityReviewTests.cs:159` (na `main`), `STATUS.md` | O merge do #117 com a `main` não compila sem conflito e, resolvido, deixa um teste vermelho | §5.3 | C2 | **C2** |
| SEC-R117-02 | Baixo | `Matchmaker.cs:1041` (gatilho 3 no laço), `03` §5 regra 7 ("gravar o escrow do fim de mão que falha deixa o da mão anterior") | Depois de uma falha de gravação do fim de mão, o cash-out de quem ganhou passa do escrow e vira gatilho 3: a mesa suspende sem bug e a mão conta para quem saiu antes e é anulada para quem saiu depois (o pote some) | Banco fora por ~15 s no fim de uma mão, e o vencedor sai antes do fim da mão seguinte. Antes do #117 o resultado em fichas era o mesmo (escrow órfão até o recovery) | P-162: ao falhar a gravação, marcar o escrow da mesa como atrasado e regravar os stacks do último `PotsAwarded` antes de qualquer cash-out dela (ou tratar `INVALID_AMOUNT` com escrow atrasado como quarentena) | não |
| SEC-R117-03 | Baixo | `Matchmaker.cs:808` e `:859` (`OnRetentionDoneAsync`) | O `RevertRefused` só é decidido com o débito confirmado no ledger (`FindTopUpAsync` = `Ok`), mas o Matchmaker grava o stack guardado sem o débito e manda os 100 para o ajuste manual. Somar o débito confirmado não cria fichas | Carteira instável (débito sem resposta) + bug que recusa o estorno + uma mão no meio. O jogador fica sem o débito até o ajuste | P-161: gravar `Latest + débito` quando o débito está confirmado; sem 4404; teste INV02-R6 (gatilho 4 fora do laço) na A7.5 | não |
| SEC-R117-04 | Baixo | `Matchmaker.cs:1254` | O `Latest` do retido anda mesmo quando a gravação do fim de mão falha; com a suspensão, a devolução paga pontos diferentes | Mesma queda do banco que retém o assento derruba a gravação do fim de mão, e a mesa é suspensa antes da próxima | No `fix/` da P-146 (mesmo trecho): `Latest` só depois da gravação, ou retido por delta | não |
| SEC-R117-06 | Info | `Matchmaker.cs:1383`, `:978` | Na devolução que vai para a quarentena antes de ler o escrow, o `OnUnseated` anuncia o valor da mesa, e o jogador recebe o do escrow | — | Junto da P-151 (aviso ao cliente na mesa suspensa) | não |
| SEC-R117-07 | Info | `04` A7.4 | `ConservationViolations` conta lotes, não mesas: depois da 1ª violação, cada lote seguinte soma 1 (só o 1º alerta sai como 4401, os outros como `Warning`). "Sempre 0" continua valendo | — | Nenhuma (registrar se o contador for exposto na P-150) | não |
| SEC-R117-08 | Info | `RebuyKeyAbuseSecurityTests.cs` | A reescrita fortalece a conservação, mas tira a única prova de que a `INV-02-LEDGER` acusa "débito sem mesa" | §5.2 | `SEC_R117_01_*` repõe (P-164) | não |
| SEC-R117-10 | Info | `PostMerge112SecurityReviewTests.cs:159` (head `478919e`) | A asserção condicional aceitava `SERVER_DRAINING` ou `NOT_SEATED`; no cenário determinístico o 1º ramo era inalcançável | §5.3 | Asserção estrita. **Corrigido em `591b42c`** | não |
| SEC-R117-09 | Info | `Integration/DrainTests.cs` | `After_drain_no_new_seat_and_everyone_gets_ServerNotice_DRAINING` falhou 1 vez em 2 rodadas da suíte inteira no #117 (6/6 isolado). Não passa por código do #117; teste de tempo do SignalR | — | Observar; se repetir no CI, pendência de QA | não |

## 11. Pendências

| ID | O quê |
|---|---|
| **P-160** (nova) | SEC-R117-01: gatilho 2 sem criar fichas (ledger conferido antes de gravar o escrow; 4404 para `ledger ≠ escrow`); emendar `03` §5 regra 6 e `04` A7. BE + SEC; Médio; sugerido junto do `fix/` da P-146 (mesmo trecho de `Matchmaker.cs`) |
| **P-161** (nova) | SEC-R117-03: gatilho 4 fora do laço grava `Latest + débito` quando o débito está confirmado; teste INV02-R6; inverter `SEC_R117_03_*`. BE; Baixo; junto da P-146 |
| **P-162** (nova) | SEC-R117-02: escrow atrasado depois de falha de gravação do fim de mão não pode virar gatilho 3 nem anular a mão só para uma parte da mesa; inverter `SEC_R117_02_*`. BE + SEC; Baixo |
| **P-163** (nova) | Condições **C1** e **C2** do #117. **Resolvida no #117** (head `591b42c`, §8) |
| **P-164** (nova) | Testes desta revisão no repositório. **Resolvida no #117** (`Security/Review117SecurityTests.cs`); a cópia em `docs/reviews/` saiu deste PR depois do merge do #117 (`dbfe0fe`) |
| P-146 | Acrescentar ao `fix/` o SEC-R117-04 (`Latest` só depois da gravação) |
| P-151 | Acrescentar o SEC-R117-06 (valor anunciado na devolução que vai para a quarentena) |
| P-152 | O runbook do ajuste manual cobre os dois sentidos do gatilho 2 (devolver débito; registrar excesso pago) |

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-19 | D-082 | Revisão do Security do #117 (M4-T20): **aprovado com condições** C1 (texto da A7 e da `03` §5 regra 7, P-163) e C2 (merge da `main` e ajuste do `P_141_*`, SEC-R117-05). Sem veto. Findings: 0 Crítico/Alto, 2 Médio (SEC-R117-01: gatilho 2 paga o número da mesa auditada; SEC-R117-05: merge com a `main` quebra o CI), 3 Baixo, 4 Info. Parecer do Backend sobre D-080: viável, `protocolVersion` 1. A A7 não piora o SEC-R112-01. Pendências P-160..P-164. Atualização: C1 e C2 cumpridas no head `591b42c` (P-163 e P-164 resolvidas no #117); a mudança da T20 no `P_141_*` é legítima (SEC-R117-10, Info, corrigido) | Security & Anti-Cheat |
