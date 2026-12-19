# Revisão de segurança: #122 (`fix/assento-retido-escrow`: P-146, P-160, P-161, P-165)

**Revisor:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-19 · **Lote:** D-083
**PR revisado:** [#122](https://github.com/Samuelz47/Limiar/pull/122), head `074d242` (CI `build-test` verde) · **Base:** `main` em `ce63760`
**Escopo:** `Matchmaker.cs` (fim de mão, retenção, saída), `IEscrowStore`/`InMemoryEscrowStore`/`PgEscrowStore`, `LedgerService.PersistHandAsync`, `IntegrityLog`, testes invertidos e novos, `03` §5 (regras 2, 6 e 7) e `04` A7/A6 (D-084).

---

## 1. Resumo

**Veredito: aprovado com condições.** As três condições (C1–C3) são só texto e um teste pronto. Nenhuma pede código de produção. O #122 fecha o que prometia:

- **P-146 (SEC-R112-01):** o escrow do assento retido acompanha a mesa por delta, na mesma instrução e na mesma mão das outras cadeiras. O crash no meio da retenção agora paga o stack da mesa (mais o débito incerto, se ele foi gravado). Provado no PostgreSQL com e sem o débito gravado.
- **P-160 (SEC-R117-01):** o lado do ledger é conferido antes de gravar. Quando diverge, a mesa é suspensa sem gravar a mão, e o 4404 da mesa sai quando `ledger ≠ escrow`.
- **P-161 + SEC-R117-04:** o débito confirmado volta pela devolução do escrow, sem 4404, e o `Latest` saiu.
- **P-165:** a correção está certa. O caso da quarentena tem teste, e o do assento retido ganha um na C2.

Os desvios da lista de arquivos (`IEscrowStore`, `InMemoryEscrowStore`, `PgEscrowStore`, `LedgerService.PersistHandAsync`, `IntegrityLog`, `WalletContractTests`) são necessários e não passam do que o motivo pede. O delta só é atômico com as outras cadeiras se for a mesma instrução `UPDATE`, e o contrato do `IEscrowStore` precisa da linha com mão-base nas duas implementações.

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **0** | — |
| Baixo | **3** | SEC-R122-01, SEC-R122-02, SEC-R122-03 |
| Info | **3** | SEC-R122-04, SEC-R122-05, SEC-R122-06 |

**Sem veto.** A6: o item do SEC-R112-01 **pode ficar marcado** (§7). Proponho a **P-162** como condição de release, ou pelo menos o 4404 que falta nela (§7, P-182).

---

## 2. Conservação (regras de ouro 5 e 6)

### 2.1 O espelho `Slot.Escrowed` e o delta

O delta do retido é `stack da mesa − stack gravado sem débito incerto`, e vale só onde `hand_number = mão-base` (`Matchmaker.cs:1259`, `LedgerService.cs:305-325`). O espelho guarda, por assento, as mãos-base possíveis com o stack gravado. Conferi todas as escritas no `table_escrow` e se o espelho acompanha cada uma:

| Escrita no escrow | Efeito no banco | Espelho | Confere |
|---|---|---|---|
| Buy-in (humano `:527`, bot `:1597`) | `INSERT … hand_number 0, stack = buy-in` | `[(0, buy-in)]` | ✅ |
| Recompra aceita (`TopUpAsync`) | `stack = stack + x` (relativo) | `+x` em **todas** as mãos-base (`:724`) | ✅ |
| Recompra recusada pela mesa e estornada no laço | `+x` e depois `−x` | sem mudança | ✅ |
| Recompra incerta (débito ou estorno sem resposta) | `+x` ou nada | sem mudança (o débito fica de fora por desenho) | ✅ (o delta o preserva) |
| Estorno fora do laço (`RevertTopUpAsync`) | `stack = stack − x` com `FOR UPDATE` (relativo) | sem mudança | ✅ (comuta com o delta) |
| Fim de mão gravado | absoluto ou delta, `hand_number = n` | `[(n, stack)]` (`:1299`) | ✅ |
| Fim de mão sem resposta | `n` ou `n−1` (uma instrução) | acrescenta `(n, stack)` | ✅ (o banco casa só uma) |
| Cash-out / devolução | `DELETE` | removido no `SeatFreed` (`:976`) | ✅ (sem linha, nada casa) |

Com o espelho certo, o escrow do retido depois do delta é `stack da mesa + débito?`, que é ≥ 0. Por isso o `CHECK (stack >= 0)` só recusa a gravação quando o espelho tem bug (SEC-R122-05).

### 2.2 Caminhos pedidos

| Caminho | Análise | Prova |
|---|---|---|
| **Crash no meio da retenção** | O escrow do retido está na mão das outras cadeiras, com `stack da mesa + débito?`. O recovery paga isso, e o débito gravado volta para o dono. Σ = concedido | `SEC_R112_01_*` (Pg, com e sem débito); `RetainedSeatLeaverPgTests(crash: true)` (C2) |
| **Estorno que responde depois** | O estorno é `stack − x` relativo sob `FOR UPDATE`. O fim de mão é `stack + delta` relativo, e o `UPDATE` reavalia a linha depois de um commit concorrente (READ COMMITTED). A ordem não muda o resultado. `e.Stack < x` nunca vale, porque o escrow tem `stack da mesa + x` | `WalletContractTests.Persist_hand_delta_rows_*` (Pg), `RetainedSeatEscrowTests` |
| **Recompra repetida** | Com o assento retido, a recompra nova é recusada antes da carteira, e a repetição da chave incerta devolve a recusa guardada. O caminho não mudou no #122 | `RebuyUncertainTests` (inalterados no que importa) |
| **Mão anulada pela suspensão** | Mesa suspensa: o escrow congela, inclusive o do retido, e a devolução paga o escrow. O débito confirmado (gatilho 4 fora do laço) está no escrow e volta. Quem saiu no meio da mão anulada e já recebeu deixa a contribuição no pote, e ela sai no 4404 da mesa (`ledger − escrow > 0`). Nada é criado | INV02-R6, `SEC_R117_01_*`, `SEC_R117_03_*` |
| **Retido que sai no meio da mão** (P-146 × P-165) | `stack = devido` → delta `devido − gravado`, e o escrow fica `devido + débito?`. Com o estorno, o cash-out paga o devido. Com o crash, o recovery paga `devido + débito` | **Sem teste no #122** → `RetainedSeatLeaverPgTests` (C2); sem a linha `slot.Owed[...]` o escrow fica `100` em vez de `490` (mutação morta) |

**Conclusão:** nenhum caminho do delta cria ou perde fichas. A única forma de criar fichas que sobrou no gatilho 2 não vem do delta: é a auditoria adiada (SEC-R122-02).

---

## 3. Atomicidade e idempotência no PostgreSQL

- **Uma instrução, uma transação.** `PersistHandAsync` manda as linhas absolutas e as delta num só `UPDATE … FROM unnest($3, $4, $5)` em autocommit (`LedgerService.cs:312-320`). O `CHECK (stack >= 0)` derruba a instrução inteira. Isso está provado no Pg: em `Persist_hand_delta_rows_*`, a linha absoluta da cadeira 1 também não grava.
- **Repetição da mesma mão.** A linha absoluta exige `hand_number < n`, e a delta exige `hand_number = base AND base < n`. Depois de aplicar, `hand_number = n`, então nenhuma casa de novo. Se a 1ª tentativa do `AttemptAsync` aplicou e perdeu a resposta, a 2ª devolve 0 e conta como sucesso, e o espelho vai para `(n, stack)`. Isso está certo, porque o banco está em `n`.
- **Duas mãos-base candidatas.** As mãos são distintas (`!bases.Exists(b => b.Hand == handNumber)`, `:1306`), então no máximo uma linha casa. O Pg com duas linhas do `FROM` casando a mesma linha alvo escolheria uma ao acaso, mas isso não acontece. O `InMemoryEscrowStore` lança nesse caso, o que é mais estrito e serve de guarda nos testes.
- **Sem migração.** As colunas (`stack`, `hand_number`, `updated_at`) e o privilégio do `limiar_app` são os mesmos de antes.

---

## 4. P-160: corrida e custo de I/O

**Corrida.** A conferência antes de gravar (`:1277`), a gravação (`:1297`) e a conferência depois (`:1319`) rodam no laço único do Matchmaker. Os únicos escritores fora do laço que mexem no ledger e no escrow desta mesa são a quarentena (`RunQuarantineAsync`) e a retenção (`RunRetentionAsync`). Os dois só existem com `Quarantine.Count > 0` ou `Retained.Count > 0`, e aí a auditoria está adiada (`AuditDeferred`, `:1365`). O `QuarantineDone` e o `RetentionDone` só tiram o assento da lista depois de a operação ter feito commit. O crash recovery roda no boot, e os ids de mesa novos nunca repetem um que o banco conhece (SEC-M4L-02). **Não há corrida.**

**Custo.** Antes eram 1 escrita + 1 leitura por fim de mão; agora são **1 escrita + 2 leituras** (a mesma `AuditTableAsync`), dentro do laço. A condição SEC-T8-08 (d) da M4-T2 pedia "uma consulta só, ou auditoria fora do loop". A D-084 mudou a regra 6 de `03` para "duas vezes", mas o comentário do índice em `03:480` ainda diz "1 consulta por fim de mão" (**SEC-R122-01, C1**). **Parecer do Security:** aceito as duas leituras para a v1.0 (D-088). A leitura extra usa os mesmos índices, a mesa não muda de mão mais que uma vez a cada poucos segundos, e o custo real do laço será medido em staging (P-128/P-157). Há uma forma de voltar a uma ida ao banco, deixada como pendência Info (P-180): pôr a conferência do ledger no `WHERE` do próprio `UPDATE` e devolver o Σ do escrow no `RETURNING`/CTE. Isso também tira a janela entre ler e gravar.

**Falha da leitura antes de gravar** (`:1285`). Sem resposta do banco, a mão não é gravada, e o escrow fica no fim da mão anterior. Antes do #122, uma auditoria que falhava não impedia a gravação. Agora uma leitura que falha tem o mesmo efeito de uma gravação que falha: o escrow fica atrás da mesa, e isso alimenta a P-162 (**SEC-R122-03**). É a escolha conservadora (sem conferir, não grava), mas deixa a P-162 mais provável. Por isso proponho a P-162 no A6 (§7).

---

## 5. P-165

**A correção está certa.** O `SeatFreed` só sai no `Cleanup`, depois do `PotsAwarded` (`TableEngine.cs:244`), então o `Owed` é lido no fim da mão em que a pessoa saiu e limpo antes da mão seguinte. Quem sai com a mão já liquidada (fase `HandComplete`) não passa por outro `PotsAwarded`. Quem sai fora da mão (`Waiting`) não está no `PotsAwarded`. Quando o cash-out já foi pago no laço, não há linha e o `UPDATE` não casa. Na quarentena, o job de fora do laço e a gravação do fim de mão competem pela linha: as duas ordens dão `devido ≤ escrow`, e o cash-out paga o devido.

**Teste.** `RetainedSeatEscrowTests.Quarantined_mid_hand_leaver_*` cobre a quarentena. **Falta o retido que sai no meio da mão**, onde a linha do `Owed` vira delta. Escrevi o teste e rodei no Pg, com crash e sem crash. Ele passa no #122 e falha sem a linha da P-165 (`(1, 100)` em vez de `(1, 490)`). Vai como **C2**, com o arquivo no comentário do #122.

---

## 6. Testes invertidos, comparados com a `main`

| Teste | `main` (documentava) | #122 | Enfraquecido? |
|---|---|---|---|
| `SEC_R112_01_retained_seat_losing_*` (Pg) | escrow `(0, 400)`; Σ = concedido + perda antes e depois do recovery | escrow `(lastHand, 400 − perda)` (a mão das outras cadeiras); Σ = concedido antes e depois; saldo = `Balance − perda` | **Não.** Mais forte: confere a mão do escrow e o saldo de quem perdeu |
| `SEC_R112_01_*_debit_committed_*` (Pg, novo) | — | débito gravado: escrow `(lastHand, 500 − perda)`; recovery devolve débito e stack; Σ = concedido | Novo |
| `SEC_R117_01_*` | 4401 com `ledger − escrow = 100`; Σ = concedido − 100 | 4401 com `= 0` e "o fim da mão não foi gravado"; sem 4404; Σ = concedido | **Não.** As asserções de suspensão e escrow zerado continuam |
| `SEC_R117_03_*` | 4404 de 100; Σ = concedido − 100 | escrow do retido na mão das outras cadeiras; Σ = concedido no meio e no fim; 4401 `RevertRefused`; **sem** 4404 | **Não.** Ganhou asserções no meio |
| `INV02_R2_*` | Σ = concedido + 100; `ledger − escrow = -100` | Σ = concedido; "(sem esta mão)", `= 0`, sem 4404 | **Não** |
| `RebuyReplayTests` SEC-T8-02 | `LedgerViolations ≥ 1` | `== 1` e escrow `(0, 400)` (mão não gravada) | **Não.** Mais estrito |
| `RebuyUncertainTests` (retido atravessando mãos) | escrow `(0, 500)` | `(handB, stack da mesa + 100)` e Σ = concedido | **Não.** O resumo XML ainda diz "último stack no escrow" (SEC-R122-06) |
| `SEC_R117_02_*` | documenta P-162 | inalterado (continua documentando) | — |

O harness ganhou `wrapEscrow`, que só troca o escrow que o Matchmaker vê, e nenhuma asserção ficou mais frouxa.

---

## 7. A6 e a P-162

**Item do SEC-R112-01: pode ficar marcado.** O teste está invertido no PostgreSQL real, com e sem o débito gravado, e o caso da gravação que falha (com e sem commit) está coberto por `RetainedSeatEscrowTests`. A C2 completa o cruzamento com a P-165, mas não é condição deste item.

**P-162 adiada: proponho condição de release (P-182).** Hoje, depois de uma gravação de fim de mão que falha, o cash-out de quem ganhou passa do escrow e cai no gatilho 3. A mesa suspende sem bug, e o pote da mão some **sem 4404**. Isso contradiz o princípio da A7 de que toda ficha que a reação não acerta vai para o ajuste manual. O #122 deixa a P-162 mais provável, porque uma leitura de auditoria que falha também deixa o escrow atrás (SEC-R122-03). Item proposto para o A6, que o Security escreve no `04` depois do merge do #122:

> - [ ] **P-162 (SEC-R117-02)** fechada; ou, no mínimo, o gatilho 3 com escrow sabidamente atrás da mesa sai com o 4404 da diferença (nenhuma ficha some sem alerta). `SEC_R117_02_*` invertido.

O mínimo é barato: o espelho `Slot.Escrowed` já sabe quando o assento tem mais de uma mão-base, ou seja, quando o escrow pode estar atrás.

---

## 8. Spec: `04` A7 e A6 (dono: Security)

| Trecho | Bate com o código? |
|---|---|
| A7 abertura: "Isso não cria fichas, mesmo com o detector errado: no gatilho 2 o lado do ledger é conferido antes de gravar" | **Não por inteiro.** Vale só para mãos conferidas. Com a auditoria adiada (quarentena ou retido), o fim da mão grava sem conferir. Fichas sem débito que entram nessa janela vão para o escrow, e a devolução as paga quando a conferência volta (o 4404 da mesa registra `−100`). Prova: `SEC_R122_02_*`, que passa na `main` e no #122. **SEC-R122-02, C3** (texto) e P-181 (código) |
| A7 "Fora da A7" (crash no meio da retenção) | ✅ |
| A7.2 item 3 (escrow congelado, inclusive o delta do retido) | ✅ `:1236` |
| A7.2 gatilho 2 (antes: suspende sem gravar; depois: escrow gravado) e 4404 da mesa | ✅ `:1277-1325`, `:1411` |
| A7.2 gatilho 4 fora do laço (débito pela devolução, sem 4404) | ✅ `OnRetentionDoneAsync`, INV02-R6 |
| A7.3 4404 (mesa inteira no gatilho 2) | ✅ `IntegrityLog.TableManualAdjust` usa o `EventId` 4404 |
| A7.5 INV02-R2, R6, R7 | ✅ existem e estão verdes |
| A6 item SEC-R112-01 marcado | ✅ (§7) |

**Texto da C3** (sugestão para a abertura da A7, no #122):

> … Isso não cria fichas, mesmo com o detector errado, **nas mãos conferidas**: no gatilho 2 o lado do ledger é conferido antes de gravar o fim da mão (P-160, D-084), e a mesa é suspensa com o escrow sem ela. **Mãos gravadas com a `INV-02-LEDGER` adiada (quarentena, assento retido) não são conferidas: um excesso sem débito gravado nelas é pago pela devolução e sai no 4404 da mesa (SEC-R122-02, P-181).** A outra exceção é o lado do escrow do gatilho 2 …

---

## 9. Parecer de viabilidade técnica sobre `03` §5 (dono: Backend)

> O Security não edita o `03`. Esta seção é o parecer pedido sobre as regras 2, 6 e 7 da D-084.

- **Regra 2 (delta, mãos-base, P-165):** é viável e está implementada como escrita. A instrução única com `CASE` mantém o "tudo ou nada" que a regra 2 já exigia, e a duplicação de linhas por mão-base é limitada ao número de mãos seguidas em que a gravação falhou (ver SEC-R122-05).
- **Regra 6 (duas leituras):** é viável e o Security aceita para a v1.0 (D-088). **Corrigir o comentário de `03:480`** ("1 consulta por fim de mão" → "2 leituras por fim de mão, regra 6"), que contradiz a regra (C1). A otimização para uma ida ao banco é a P-180.
- **Regra 7 ("deixa o da mão anterior inteiro, ou esta inteira se gravou sem resposta"):** ✅ é o que o código faz.
- **Migração:** nenhuma.
- **`protocolVersion`: não muda (fica 1).** Nenhum DTO, evento ou código de erro do contrato SignalR/REST mudou. As mudanças ficam no servidor e no banco.

---

## 10. Condições para o merge do #122

| # | Condição | Quem | Tipo |
|---|---|---|---|
| **C1** | `03:480`: o comentário do `ix_ledger_ref` passa a dizer "2 leituras por fim de mão (regra 6, D-084)" | sessão do #122 | texto |
| **C2** | Acrescentar `backend/tests/Limiar.Server.Tests/Security/RetainedSeatLeaverPgTests.cs` (arquivo no comentário do #122): o retido que sai no meio da mão, com crash e sem crash, no Pg | sessão do #122 | teste pronto |
| **C3** | `04` A7, abertura: restringir "não cria fichas" às mãos conferidas e citar a exceção da auditoria adiada (texto em §8) | sessão do #122 | texto |

---

## 11. Evidência de execução

Ambiente: .NET SDK 10, Docker com `postgres:17-alpine` (Testcontainers), na branch do #122 (`074d242`).

```
dotnet build -c Release          → 0 Warning(s), 0 Error(s)
dotnet test -c Release --no-build
  Limiar.Contracts.Tests    69/69
  Limiar.Bots.Tests         82/82
  Limiar.Simulator.Tests    12/12
  Limiar.Persistence.Tests  87/87
  Limiar.Engine.Tests      200/200
  Limiar.Server.Tests      697/697   (inclui os testes Pg do #122)
```

Testes desta revisão:

| Teste | `main` (`ce63760`) | #122 (`074d242`) |
|---|---|---|
| `Review122SecurityTests.SEC_R122_02_*` (em memória; documenta) | ✅ passa | ✅ passa |
| `RetainedSeatLeaverPgTests(crash: true/false)` (Pg; C2) | — (falha: é o SEC-R112-01) | ✅ passa (3 rodadas) |
| Mutação: sem `slot.Owed[p.Seat] = p.CashOut` | — | ❌ `(1, 100)` ≠ `(1, 490)`: o teste mata a mutação |

Nenhum flake da P-82 apareceu nas rodadas.

---

## 12. Findings

| ID | Sev. | Onde | O quê | Cenário | Correção | Bloqueia merge? |
|---|---|---|---|---|---|---|
| SEC-R122-01 | Baixo | `Matchmaker.cs:1277`, `:1319`; `03:480` | INV-02-LEDGER faz 2 leituras por fim de mão dentro do laço, contra a SEC-T8-08 (d); o comentário do índice em `03` diz 1 | Custo do laço único: 3 idas ao banco por fim de mão de cada mesa (antes 2) | Aceito para a v1.0 (D-088). Texto: C1. Otimização: P-180 | **C1** |
| SEC-R122-02 | Baixo | `Matchmaker.cs:1365` (`AuditDeferred`), `04` A7 (abertura) | Com a auditoria adiada (quarentena/retido), o fim de mão grava sem conferir o ledger; um excesso sem débito vai para o escrow e a devolução o paga quando a conferência volta. A A7 promete "não cria fichas" sem essa exceção | Bug que põe fichas sem débito (sem caminho conhecido desde a M4-T19) na mesma janela de uma carteira instável. Sai 4404 da mesa com `−100` (não é silencioso) | Texto: C3. Código (P-181): conferir o lado do ledger também com a auditoria adiada, contra o livro + o que está em voo (cash-out em quarentena: valor conhecido; débito incerto: 0 ou o valor). Inverter `SEC_R122_02_*` | **C3** (texto) |
| SEC-R122-03 | Baixo | `Matchmaker.cs:1285` | Uma leitura de auditoria que falha agora impede a gravação da mão (antes só a gravação que falhava). O escrow fica atrás da mesa, o que alimenta a P-162 (pote some sem 4404) | Banco instável no fim de uma mão; o vencedor sai antes da mão seguinte | Junto da P-162; proposta de condição de release (P-182) | não |
| SEC-R122-04 | Info | `RetainedSeatEscrowTests` | P-165 sem teste no caminho do retido (delta `devido − gravado`) | — | `RetainedSeatLeaverPgTests` (pronto, mata a mutação) | **C2** |
| SEC-R122-05 | Info | `Matchmaker.cs:1295-1311`, `LedgerService.cs:305` | Defesa em profundidade: um delta negativo (só com bug no espelho) recusa a mão inteira de **todas** as cadeiras, de novo a cada mão, só com `LogCritical` (o erro do `CHECK` é tratado como "sem resposta", repetido 3 vezes, e as mãos-base crescem uma por mão enquanto falhar). Nenhum gatilho da A7 é acionado | Nenhum caminho conhecido | P-183: erro não transitório na gravação do fim de mão (violação de `CHECK`) suspende a mesa (gatilho novo ou o 2); limitar as mãos-base | não |
| SEC-R122-06 | Info | `RebuyUncertainTests.cs:122`; `Matchmaker.cs:1411` | (a) O resumo XML ainda diz "último stack no escrow" (o `Latest` saiu). (b) No 4404 da mesa com `persisted: false`, o valor mistura a divergência e a contribuição ao pote de quem saiu no meio da mão anulada; o operador não separa as duas | — | (a) Ajustar o texto quando mexer no arquivo. (b) O runbook do ajuste manual (P-152) precisa dizer como separar (somar os cash-outs da mão anulada no `chip_ledger`) | não |

---

## 13. Pendências (acrescentadas em `docs/STATUS.md` §3)

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-180 | SEC-R122-01: INV-02-LEDGER e gravação do fim de mão numa ida ao banco (conferência do ledger no `WHERE` do `UPDATE`, Σ do escrow no `RETURNING`/CTE); medir antes em staging | Info | BE | — |
| P-181 | SEC-R122-02: conferir o lado do ledger também com a auditoria adiada (livro + valores em voo); inverter `Review122SecurityTests.SEC_R122_02_*` | Baixo | BE + SEC | — |
| P-182 | A6 ganha o item da P-162 (§7): fechada, ou o gatilho 3 com escrow atrás sai com 4404. O Security escreve no `04` depois do merge do #122 | Baixo | SEC (texto) · BE (P-162) | M4-T16 (condição de release) |
| P-183 | SEC-R122-05: erro não transitório na gravação do fim de mão suspende a mesa; limitar as mãos-base do espelho | Info | BE | — |

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-19 | D-088 | Revisão do #122: aprovado com condições C1–C3 (texto do `03:480`, teste do retido que sai no meio da mão, texto da abertura da A7). Security aceita as 2 leituras da INV-02-LEDGER por fim de mão (revisita a SEC-T8-08 d) para a v1.0; item do SEC-R112-01 no A6 fica marcado; P-162 proposta como condição de release (P-182). Findings SEC-R122-01..06; pendências P-180..P-183 | Security & Anti-Cheat |
