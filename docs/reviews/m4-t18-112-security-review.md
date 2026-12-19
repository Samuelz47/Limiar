# Revisão de segurança pós-merge (C4): #112 (M4-T18, recompra idempotente até o ledger)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-19
**Base revisada:** `main` em `4e3c5ac` (merge do #113, que não toca nos arquivos revisados). O #112 entrou na `main` no merge `693b78c` com as condições C1–C3 e **sem a C4** (revisão do Security no PR, `docs/reviews/m2-t8-security-review.md` §7.4). Pendência **P-145**, lote D-077.

| PR | Entrega | Merge | Diff lido |
|---|---|---|---|
| #112 | M4-T18: C1–C3, P-94, D-075 | `693b78c` | `git diff cb9239c 693b78c` (`ITableGateway.cs`, `TableGateway.cs`, `TableHub.cs`, `Matchmaker.cs`, `03` §3.3 e §5 regras 5 e 7, 9 arquivos de teste) e o caminho da recompra no `LedgerService.cs`/`PgWalletService.cs` (M4-T2) |

**Critérios:** regras de ouro 1, 5 e 6; `04` A1, A4 e A6; `03` §3.3 e §5 (regras 3 a 7); as condições C1–C4 da M4-T18 (`06`, D-032); SEC-T8-07 e SEC-T8-08; a P-137 (SEC-FX-02).

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **1** | SEC-R112-01 |
| Baixo | **0** | — |
| Info | **3** | SEC-R112-02, 03, 04 |

| Item | Veredito |
|---|---|
| **#112 (M4-T18)** | **Aprovado com uma condição de release.** C1, C2 e C3 estão cumpridas no código e nos testes (§2–§4); esta revisão cumpre a **C4**. O desfecho "estorno pendente" fecha o SEC-T8-07: a repetição de um `commandId` nunca ouve "aplicada" sem a mesa ter aplicado, e nunca debita duas vezes |
| **SEC-R112-01 (Médio)** | O assento retido por uma recompra incerta continua jogando, mas o stack dele não vai ao escrow. Se ele perde fichas e o processo cai antes de o estorno responder, o crash recovery **cria** essas fichas (regra de ouro 6). Não é provocável pelo cliente (precisa da carteira sem resposta e de uma queda nessa janela). **Não veta o release**, mas a correção é **condição de release** (item de A6 proposto, §8). Pendência **P-146** (`fix/` depois da M4-T20: `Matchmaker.cs`) |
| **P-137 (SEC-FX-02)** | **Não alcança a recompra.** O estorno da recompra entra pela trava da chave original; um débito em voo é sempre visto (§5, provado com PostgreSQL real) |
| **P-94: teste do Pg (`dfe70a0`)** | **Correção real, não mascara defeito.** O teste esperava saldo cheio, mas "a" pode estar numa mão quando sai e perde o ante pela regra da mesa; o teste continua conferindo o débito estornado e a conservação (§4.2) |
| **P-141** | **Decidida (D-078): aceita.** O desfecho pendente em memória basta: depois de reiniciar, a chave nunca mais alcança uma mesa com o mesmo conteúdo (§6, provado) |
| **P-142 / P-143** | Voto: manter `SERVER_DRAINING` (P-142); o teste do bot é Baixo e não bloqueia o release (P-143) (§7) |

**Veto:** nenhum. O SEC-R112-01 é falha de ledger, mas exige falha de infraestrutura e não tem caminho pelo cliente; fica como condição de release no A6 (a M4-T16 só fecha com ele corrigido e o teste invertido).

## 2. C1: a chave vem do `commandId` tipado do hub → **cumprida**

| Ponto | Onde | Conferido |
|---|---|---|
| O hub recusa `commandId` ausente ou vazio antes de tudo | `TableHub.cs:171` (`RunIdempotent`) | `commandId is not { } id \|\| id == Guid.Empty` → erro de invocação; nada chega ao gateway |
| O `commandId` chega tipado ao gateway | `TableHub.cs:163` → `ITableGateway.SubmitAsync(…, Guid commandId, …)` | Parâmetro `Guid` (não `string`), sem conversão de texto do cliente |
| O usuário vem do assento, não do payload | `TableGateway.cs:56-57`, `UserOf(seat)` | `tables.FindUserId(seat.TableId, seat.PlayerId)`; o assento vem de `FindSeatOrLogAsync` (identidade da conexão, `04` A1 regra 5) |
| A chave é montada no servidor | `Matchmaker.cs:171-184` | `RebuyAsync(string userId, long amount, Guid commandId)`; `Guid.Empty` → `ArgumentException`; chave `rebuy:{userId}:{commandId:D}`. Não sobrou sobrecarga com `string?`: o único chamador é o gateway |
| Injetividade por usuário (SEC-T8-08 a) | `RebuyKey` | O `:D` tem formato fixo de 36 caracteres no fim: `rebuy:u:x:{g}` só decompõe de um jeito. No Pg o dono do escrow ainda tem de ser a conta gravada (`Matches`, `LedgerService.cs:353`) |
| Tamanho da chave | `LedgerService.MaxKeyLength = 100` | Com `userId` uuid: 79 caracteres; com `revert:`, 86. Cabe |
| Teste do gateway | `RebuyUncertainTests.C1_gateway_passes_the_commandId_to_the_rebuy_key`; `RebuyHubReplayTests` (hub real, 61 s no `FakeClock`) | O `commandId` aparece na chave do ledger; repetir dá a mesma resposta sem débito novo; outro `amount` dá `INVALID_AMOUNT` |
| Recompra do bot | `Matchmaker.cs` (fim de mão) | Não passa pelo `RebuyAsync`: chave `botrebuy:{tableId}:{seat}:{handNumber}`, gerada pelo servidor e nova (id de mesa conferido no banco, SEC-M4L-02) |

A P-136 (D-074) tira o `commandId` só da chave do **buy-in**. A da recompra continua com ele, como a C1 pede.

## 3. C2: suíte de carteira nas duas implementações, estorno na mesma transação → **cumprida**

| Ponto | Conferido |
|---|---|
| Suíte de contrato | `WalletContractTests` (abstrata) roda em `InMemoryWalletTests` e em `PgWalletTests` (Testcontainers): replay marcado, chave presa ao conteúdo e à conta, estorno que grava a recusa, falha que não grava, `GetTableNetAsync`, LED-01/LED-05 |
| Estorno e desfecho na mesma transação | `LedgerService.RevertTopUpAsync` (`:234-256`): crédito de volta, `UPDATE table_escrow`, `UPDATE wallet_operations SET outcome` e `INSERT` da chave `revert:` dentro de um `RunAsync` só. Falhou qualquer parte → nada grava |
| Só se desfaz o débito desta chave, deste conteúdo e desta conta, uma vez | `FindOpAsync(key)` + `Matches` + `debit.Outcome is null` + `e.Stack >= amount`; replay da chave `revert:` → `Ok` sem efeito |
| `RebuyReplayTests`, `RebuyKeyAbuseSecurityTests` | Verdes (§9) |

## 4. C3 (SEC-T8-07, P-94): desfecho "estorno pendente" → **cumprida**

### 4.1 Os caminhos

| Caso | Código | A repetição do mesmo `commandId` | Fichas |
|---|---|---|---|
| Débito sem resposta (3 tentativas) | `:672-683` → `Uncertain(retain: true, SERVER_DRAINING)` | `_pendingRebuys` antes da carteira (`:626`): `SERVER_DRAINING`; outro `amount`: `INVALID_AMOUNT` | Mesa não recebe nada; o estorno `revert:` fora do laço decide (gravado → estorna; não gravado → `NoDebit`, chave livre) |
| Mesa recusou, estorno sem resposta | `:714-718` → `Uncertain(retain: true, código da mesa)` | Código da mesa | Estorno repetido fora do laço até responder |
| Mesa recusou, estorno **recusado** pela carteira (só por bug) | `:703-713` → `Uncertain(retain: false)` | Código da mesa, para sempre (P-141) | O débito some no próximo fim de mão; a `INV-02-LEDGER` acusa (reação: M4-T20). **Não cria fichas** |
| Outra recompra no assento retido | `:630` | — | `SERVER_DRAINING`, sem débito |
| Depois de o estorno responder | `:795-838` | `Reverted`: a carteira guarda a recusa (regra 5). `NoDebit`: a chave fica livre e a repetição é a 1ª recompra de verdade (1 débito) | Grava o último stack guardado, faz o cash-out que esperava, solta o assento |

Conferências da ordem: o desfecho pendente é lido **antes** do `FindTopUpAsync` (a carteira ainda diz "débito feito"), e o `FindTopUpAsync` antes da trava do assento retido (assim a repetição de uma chave já resolvida devolve o desfecho gravado). O assento retido não é destruído: a saída põe `Quarantined` no assento (`:944-949`) e a mesa só fecha com todos os assentos `null`. A `INV-02-LEDGER` fica adiada enquanto houver assento retido (`:1208-1214`), sem falso positivo.

Os casos com `Fail` e com exceção estão nos testes (`RebuyUncertainTests` em memória, `PgRebuyUncertainTests` com PostgreSQL real, e `P_141_*` desta revisão para o `Fail` com o débito gravado).

### 4.2 O teste do Pg que falhou 2× no CI (`dfe70a0`): correção real

`PgRebuyUncertainTests.P_94_pg_lost_rebuy_debit_is_reverted_and_the_replay_is_refused_without_a_second_debit` esperava, no fim, o saldo cheio de "a" (`Expected: 100000`; o CI viu `99990`). O estorno no Pg é assíncrono; enquanto ele roda, o `AdvanceUntilAsync` anda o relógio, o timer de 10 s dos bots abre uma mão e "a" (que não joga, `HumansPlay = false`) entra nela com o ante. Saindo no meio, o ante fica no pote: a mesa decide `cashOut = 390`, e isso é a regra de `01` (sair no meio da mão perde o que pôs). Não é o estorno da recompra que falha.

A correção troca "saldo cheio" por "saldo = 100.000 − 400 + o cash-out que a mesa decidiu" (com o cash-out em [390, 400]) e confere a conservação depois do fim da mão. Ela **não esconde** um defeito do estorno: se o débito de 100 não fosse estornado, o saldo seria 100 a menos que `− 400 + cashOut` e o teste falharia; se alguma ficha sumisse no caminho, a conservação falharia. Os passos anteriores do teste (2 lançamentos na chave, `outcome = SERVER_DRAINING`, escrow 400, Σ fichas igual ao concedido) seguem iguais.

Evidência: o teste rodou **12 vezes seguidas** junto com os outros de recompra incerta e com os desta revisão (11 testes por rodada): 12/12 verdes (§9). O caso de jogar uma mão com o assento retido e sair no meio está coberto em memória por `Retained_seat_keeps_the_uncertain_debit_across_hands_and_its_cash_out_waits_for_the_revert`.

## 5. P-137 (SEC-FX-02): não alcança a recompra

A P-137 é do buy-in: o estorno da quarentena é um **cash-out** com a chave `revert:{chave do buy-in}`, que trava só essa chave (`RunAsync(revertKey)`, `LedgerService.cs:266`), e por isso pode ler o escrow antes de o commit em voo do buy-in aparecer.

O estorno da recompra é outro método: `RevertTopUpAsync` entra por `RunAsync(key)` com a **chave original** (`:234`) e só depois trava `revert:{key}` (`:236`). Todo débito (`TopUpAsync`, `:193`) também toma a trava da chave original antes de qualquer leitura ou escrita, e a segura até o commit ou o rollback. Então:

- um débito que ainda pode gravar segura a trava da chave; o estorno espera e lê o resultado final;
- um débito que ainda não pegou a trava quando a tentativa desistiu não grava mais (o cliente não manda as instruções seguintes; a sessão no servidor aborta);
- o `FindTopUpAsync` sem trava, que o `RunRetentionAsync` faz depois de um estorno recusado (`:777-781`), só roda depois desse estorno ter visto o estado final sob a trava.

O caminho do buy-in incerto continua usando o cash-out `revert:` (a P-137 segue aberta, Baixo), mas nada da recompra passa por ele. Prova: `P_137_rebuy_revert_waits_for_a_debit_in_flight_on_the_original_key_and_undoes_it` (PostgreSQL real). O débito fica em voo (com a trava da chave, preso no `FOR UPDATE` da linha do escrow), o estorno começa depois e fica esperando a trava (`pg_locks`); solta a linha, o débito grava, o estorno acha o débito e o desfaz: escrow 400, saldo de volta, `outcome = SERVER_DRAINING`, Σ fichas igual.

## 6. P-141: decisão (D-078) → **aceita, sem método novo de carteira**

O desfecho "estorno pendente" vive só no `_pendingRebuys` do Matchmaker. Enquanto o processo vive, ele responde a recusa. Depois de reiniciar:

1. O crash recovery (`03` §5 regra 4) devolve todo escrow; ninguém está sentado. A repetição do `commandId` responde `NOT_SEATED`.
2. Sentado de novo, a mesa é **outra**: o Matchmaker só cria mesa com id que o banco não conhece (SEC-M4L-02, `IsTableIdUsedAsync` olha `wallet_operations`, ledgers e escrow), mesmo com o gerador recomeçando. A chave gravada guarda a mesa e o assento, então o conteúdo não bate e a carteira responde `INVALID_AMOUNT`, sem efeito.
3. Logo, "aplicada" nunca volta para uma recompra que não foi aplicada, e nenhuma ficha se move.

Um método de carteira que grave a recusa sem estornar só mudaria o texto da resposta depois de reiniciar (`INVALID_AMOUNT` → o código da recusa) e deixaria o ledger dizendo "recusada" para um débito que não voltou, o que atrapalha a auditoria da M4-T20. Não vale o código novo. Prova: `P_141_pending_outcome_lost_on_restart_never_answers_applied_for_the_old_commandId` (débito gravado, estorno recusado pela carteira, reinício com recovery e o mesmo gerador de id: `NOT_SEATED`, depois `INVALID_AMOUNT`, nenhum lançamento novo na chave).

O `_pendingRebuys` só cresce sem limite no caminho "estorno recusado" (bug) e é limpo nos outros (SEC-R112-03).

## 7. Votos nas P-142 e P-143

| Pendência | Voto do Security |
|---|---|
| **P-142** (`SERVER_DRAINING` para a recompra incerta) | **Manter.** Não vaza estado (é a mesma resposta do buy-in incerto, D-068, e da carteira fora do ar) e não muda o contrato (`protocolVersion` 1). O app trata `SERVER_DRAINING` na recompra como "tente de novo depois", sem texto de manutenção. Um código novo só traria custo de versão. A decisão final é de BE + MOB |
| **P-143** (recompra incerta de bot sem teste próprio) | **Baixo, não bloqueia o release.** O bot passa pelo mesmo `TopUpAndSubmitAsync` e pelo mesmo `Uncertain`; a diferença é só a chave (`botrebuy:`, gerada pelo servidor) e o pulo de nova recompra no assento retido (`:1174`). O teste pode usar uma costura de seed em vez de jogar mãos até o bot cair abaixo de 30% |

## 8. Itens de A6 (para a M4-T20, única do lote que edita o `04`)

Esta revisão **não edita o `04`**. Proposta para o checklist A6:

- [ ] **Novo:** findings da revisão C4 do #112 que bloqueiam o release fechados, com o teste invertido: **SEC-R112-01** (P-146), `Security/PostMerge112SecurityReviewTests.SEC_R112_01_*` passando a provar Σ fichas = concedido depois do crash recovery com o assento retido.
- Os demais itens de A6 não mudam com esta revisão (o 4, "CHECK/UNIQUE", segue marcado; o `UNIQUE` de `chip_ledger.idempotency_key` continua sendo o que torna a recompra única).

## 9. Evidência de execução

Na branch `docs/sec-review-112` (= `main` `4e3c5ac` + este documento + `Security/PostMerge112SecurityReviewTests.cs`), em `backend/`, com Docker (Testcontainers, PostgreSQL 17):

| O quê | Resultado |
|---|---|
| `dotnet build -c Release` | 0 avisos, 0 erros |
| `dotnet test -c Release` na `main` (antes do arquivo novo) | **1.110/1.110**: Contracts 69, Bots 82, Simulator 12, Persistence 87, Engine 200, Server 660 |
| `dotnet test -c Release` com o arquivo novo | **1.113/1.113**: Server 663 (3 novos) |
| `RebuyUncertainTests` + `PgRebuyUncertainTests` + `PostMerge112SecurityReviewTests`, 12 rodadas seguidas | 12/12 verdes (11 testes por rodada) |

Testes novos (`backend/tests/Limiar.Server.Tests/Security/PostMerge112SecurityReviewTests.cs`, coleção `pg`):

| Teste | Prova |
|---|---|
| `SEC_R112_01_retained_seat_losing_at_the_table_makes_crash_recovery_create_chips` | **Documenta o finding** (inverter na correção): assento retido, "a" perde o ante numa mão, queda do processo; Σ fichas = concedido + perda, antes e depois do `RecoverEscrowAsync`, e "a" recebe 400 quando a mesa dizia menos |
| `P_137_rebuy_revert_waits_for_a_debit_in_flight_on_the_original_key_and_undoes_it` | §5 |
| `P_141_pending_outcome_lost_on_restart_never_answers_applied_for_the_old_commandId` | §6 |

## 10. Findings

| ID | Sev. | Local | Achado | Cenário | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-R112-01 | **Médio** | `Matchmaker.cs:1143-1156` (`OnHandSettledAsync`: o assento retido fica fora do escrow), `:753-757` (`ScheduleRetention` não roda depois do dispose), `03` §5 regras 4 e 7 | Com o assento retido por uma recompra incerta, o jogador continua jogando, mas o escrow dele fica no valor de antes da retenção (com ou sem o débito incerto), enquanto o escrow dos outros assentos acompanha cada mão. O estado gravado deixa de valer `Σ escrow = Σ stacks da mesa`. Se o estorno responde, o Matchmaker grava o último stack e tudo volta a fechar. Se o processo cai ou é parado antes, o crash recovery paga o escrow como está | Banco instável: débito da recompra sem resposta (assento retido). O banco volta para os fins de mão dos outros antes do próximo ciclo do estorno (até 30 s de espera), e o retido perde fichas para a mesa (antes, apostas). O processo cai (OOM, `docker kill`, deploy forçado) nessa janela. O recovery devolve ao retido o stack antigo e mantém o ganho de quem venceu: **fichas criadas** (regra de ouro 6), sem alerta (a mesa some, e a `INV-02-LEDGER` estava adiada). No teste: Σ = concedido + perda. Se o retido ganhou, as fichas somem. O cliente não provoca a falha do banco; um conluio só lucra se acertar a janela. O drain do admin espera (a mesa não fecha com assento retido), mas um desligamento com mesa aberta não | (a) Gravar o assento retido **por delta**: guardar o último stack gravado e, a cada fim de mão, `stack = stack + (novo − último)` (o débito incerto continua no escrow e o recovery devolve stack + débito, se houve), ou (b) o assento retido não entra em mão nova até o estorno responder (sentado fora; o stack não muda, e o escrow continua certo nos dois desfechos). Inverter `SEC_R112_01_*` (Σ = concedido depois do recovery) e emendar `03` §5 regra 7 | **Condição de release** (item de A6, §8; P-146). Não é veto: precisa de falha de infraestrutura e não tem caminho pelo cliente |
| SEC-R112-02 | Info | `Matchmaker.cs:777-781` (`RunRetentionAsync`) | Um estorno recusado cuja chave já guarda a recusa `INVALID_AMOUNT` (mesa recusou com esse código) seria classificado como `RevertRefused` em vez de `Reverted` | Inalcançável hoje: depois de um estorno que gravou, repetir o estorno volta `Ok` (replay da chave `revert:`), e o `FindTopUpAsync` nem é chamado. A resposta ao cliente seria a mesma (`INVALID_AMOUNT`, da memória em vez do banco) | Nenhuma agora. Se o `RunRetentionAsync` mudar, classificar pelo `outcome` gravado, não pelo código | não |
| SEC-R112-03 | Info | `Matchmaker.cs:97` (`_pendingRebuys`) | O dicionário só perde a entrada em `Reverted`/`NoDebit`. No caminho "estorno recusado pela carteira" (bug), fica até o processo acabar | Cresce uma entrada por bug de carteira; o `UncertainRebuys` e o log crítico já sinalizam | Aceito (D-078, junto da P-141) | não |
| SEC-R112-04 | Info | `03` §5 regra 7 | A regra diz que o assento retido não grava o stack "porque somar o débito criaria fichas no recovery se ele não foi gravado", mas não diz que o recovery no meio da retenção também diverge pelas mãos jogadas | — | Emendar junto da correção do SEC-R112-01 | não |

## 11. Pendências

| Pendência | Situação depois desta revisão |
|---|---|
| **P-145** (esta revisão, C4) | Resolvida neste PR: C4 cumprida, #112 aprovado com o SEC-R112-01 como condição de release |
| **P-146** (nova) | SEC-R112-01: correção num `fix/` em `Matchmaker.cs` depois da M4-T20 (BE, Opus 5.5 · high, ledger); emenda de `03` §5 regra 7; teste invertido; item de A6 (§8, a M4-T20 acrescenta). Bloqueia a M4-T16 |
| **P-141** | Decidida (D-078): aceita, sem método novo de carteira. Sai na reconciliação |
| **P-137** | Segue aberta (Baixo, só o buy-in); confirmado que não alcança a recompra |
| **P-142, P-143** | Abertas, com o voto de §7 |

P-147 a P-149 ficam sem uso.

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-19 | D-078 | Revisão C4 do #112 (M4-T18, P-145): C1–C3 conferidas, **#112 aprovado**; SEC-R112-01 (Médio: assento retido fora do escrow → o crash recovery no meio da retenção cria ou perde fichas) vira condição de release (P-146, item de A6 proposto para a M4-T20); P-137 não alcança a recompra (o estorno trava a chave original); a correção `dfe70a0` do teste P-94 do Pg é real; **P-141 aceita** (desfecho pendente só em memória; a chave não alcança outra mesa depois do reinício); votos: P-142 manter `SERVER_DRAINING`, P-143 Baixo. Sem veto | Security & Anti-Cheat |
