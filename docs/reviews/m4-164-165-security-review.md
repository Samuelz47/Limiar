# Revisão de segurança: #164 (4404 "ledger não conferido") e #165 (monitor sem o log), antes do merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-22 · **Decisão:** D-129
**SHAs revisados:** #164 em `3d6d98e` e #165 em `ad20eb8`, sobre a `main` em `d33e05d`. Commit novo em qualquer um dos dois pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #164 | P-217: 4404 da mesa, sem valor, quando a leitura do ledger fica sem resposta | o diff inteiro (6 arquivos), o `EscrowRecoveryService` inteiro e, no `Matchmaker`, o fim de mão, a suspensão, o cash-out e o encerramento |
| #165 | P-317: o monitor lê os contadores mesmo sem o log; texto do `03` §5 e §7 | o diff inteiro (6 arquivos) e o `integrity-watch.sh` inteiro |

**Critérios:** `m4-155-156-security-review.md` §2.2, `m4-159-160-security-review.md` §3.3; regras de ouro 5 e 6; `04` A6 e A7.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **2** | SEC-R164-01, SEC-R165-01 (a causa é anterior ao #165) |
| Info | **1** | P-322 (**aceita**) |

| PR | Veredito |
|---|---|
| **#164** | **Aprovado.** SEC-R128-04 e SEC-R155-01 resolvidas. Nenhuma ficha, leitura ou repetição mudou |
| **#165** | **Aprovado em `ad20eb8`.** SEC-R160-01 resolvida. A condição que dei para o `a72146d` (§3.3) foi cumprida |

**Veto:** nenhum. **Condição para o merge:** nenhuma pendente; o CI está verde nos dois SHAs. **Ordem:** #164, #165 e, por último, este PR. O `03` do #165 e o `04` daqui descrevem o código do #164.

**`AGENTS.md` §7.6:** #164 no Opus 5.6 · medium, #165 no Sonnet 5.6 · medium. **Nenhum conta como ocorrência** (nada Médio ou maior).

## 2. #164: ledger não conferido

### 2.1 Os pontos conferidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Fichas, leituras e repetições | **Nada muda.** Só a linha de log, o retorno interno da conferência e o resumo do boot | leitura; teste do PR conta as leituras |
| Um 4404 por mesa não conferida, nenhum em mesa que bate | **OK** | testes do PR; mutações |
| O texto sugere valor? | **Não.** "diferença desconhecida", sem número além do id da mesa | teste do PR; mutações |
| O monitor pega o alerta? | **Sim, com a api de verdade.** A leitura ficou sem resposta, a devolução seguinte falhou e o processo caiu. O 4404 já estava no log, e o monitor avisou `4404×1` com a api fora do ar | processo real, PostgreSQL 17 e o monitor do #165 |
| Carta ou token no log | **Nenhum.** A exceção do banco já ia para o log antes | leitura; busca no log do teste acima |
| `RecoveryLedgerAuditTests` ficou mais fraco? | **Não, ficou mais rígido.** Antes pedia um `Critical` com o texto. Agora pede que ele seja o único, com o 4404 e o começo exato | leitura; mutações |
| Segundo 4404, com valor, no boot seguinte | **Não leva a ajuste em dobro por si só**, porque o primeiro não tem valor. O risco está em conferir à mão cedo demais: §2.4 | teste do PR e teste novo |

### 2.2 Finding

#### SEC-R164-01 — Baixo — O alerta de encerramento manda descontar 4404 que não se descontam
- **Onde:** `Matchmaker.AuditClosedAsync`: "os 4404 que ela já tenha dado continuam valendo e têm de ser descontados do ledger final".
- **O erro:** o 4404 de **assento sem escrow** é de fichas que nunca foram debitadas. Não está no ledger, e o próprio código o deixa fora da soma (P-202).
- **Medido:** mesa suspensa com um assento sem escrow, 4404 de 390 fichas e ledger final 0. Com a leitura respondida, nada mais sai, o que é o certo. Sem resposta, quem seguir o texto faz 0 − 390 e conclui que a mesa pagou 390 a mais.
- **Impacto:** um ajuste manual errado, se alguém seguir o texto ao pé da letra. Exige assento sem escrow **e** banco sem resposta. Hoje não há ferramenta de ajuste (P-152).
- **Correção (P-337, BE):** trocar o trecho por algo como "conferir pela regra do `04` A7.3". A regra certa já está lá.
- **Por que não segura o merge:** na `main` esse alerta nem chega ao operador, e a regra do `04` entra com este lote.

### 2.3 Decisão da P-322: aceita, Info
**O caso:** a última mão é gravada, a leitura do lado do escrow não responde e a mesa fecha sem ter sido suspensa. Ninguém repete a conferência, e sai só um `Critical` sem EventId.

**Por que não precisa de 4404:** essa leitura protege o caminho em que o **escrow** paga. No fechamento normal quem paga é o valor da mesa, já conferido com o ledger antes de gravar.

| Escrow gravado errado | O que acontece no fechamento | Alerta |
|---|---|---|
| 50 a mais | O cash-out paga o valor da mesa e o excesso some com a linha do escrow. O ledger volta a 0 | nenhum, e nenhum é devido |
| 50 a menos | A carteira recusa o cash-out e a mesa é suspensa | 4401, 4402 e o 4404 de 50 no encerramento |
| Qualquer um, com queda antes de fechar | O crash recovery paga o escrow e confere o ledger da mesa | 4404 com valor |

As duas primeiras linhas estão no teste novo `P_322_*`, com a leitura sem resposta em **todas** as mãos.

**O que sobra:** erros que se compensam entre dois assentos, com a leitura sem resposta e uma queda antes de a mesa fechar. A soma continua certa, mas um jogador recebe a parte do outro sem alerta. Exige um bug no escrow e duas falhas seguidas; aceito.

### 2.4 Conferir a mesa à mão
O 4404 sem valor pede uma conferência manual, e não havia regra para ela. Agora está no `04` A7.3. A diferença da mesa é o ledger **menos o escrow que ainda vai voltar**:

```sql
SELECT -COALESCE((SELECT SUM(delta) FROM (
         SELECT delta FROM chip_ledger WHERE ref_id = :'mesa' AND reason IN ('table_buyin', 'table_cashout', 'crash_refund')
         UNION ALL SELECT delta FROM house_ledger WHERE ref_id = :'mesa') l), 0)
       - COALESCE((SELECT SUM(stack) FROM table_escrow WHERE table_id = :'mesa'), 0) AS diferenca;
```

No `psql`: `\set mesa t1`. No teste novo, com a recuperação pela metade, o ledger sozinho mostra 900 e a consulta mostra 100, que é o valor certo antes e depois do boot que termina a mesa.

A consulta usa os mesmos motivos da `m4-155-156-security-review.md` §2.3.

## 3. #165: monitor sem o log

### 3.1 Os pontos conferidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Alerta perdido? | **Nenhum.** O contador avisa na hora, e o que ficou no log sai quando ele volta, inclusive o 4404 | teste do PR; `docker compose` real com o arquivo de log ilegível |
| A base dos contadores avança sem o alerta guardado? | **Não.** Com o canal fora, o pendente é gravado antes. Sem conseguir gravar, a base fica parada e o alerta se repete | cenários combinados; mutações |
| A janela do log anda com a leitura falha? | **Não** | teste do PR; mutações |
| Heartbeat | **Não sai** com o log falho, com ou sem alerta | teste do PR; mutações |
| Prazo | **Cabe no minuto do cron.** Log e contadores pendurados: 16 s medidos. O pior caso pelos limites é 35 s, com o webhook também pendurado | medição; leitura |
| Falso alerta com a api fora ou reiniciada | **Nenhum.** Fora: sai 2 sem avisar. Reiniciada com contadores em 0: base refeita, sem aviso. Reiniciada com contador em 1: avisa, e está certo | cenários combinados |
| `03` §5 e §7 | **Batem com o código dos dois PRs** | leitura |

### 3.2 Código de saída: fica 2
Eu tinha sugerido 1 (`m4-159-160` §3.3). **O brief está certo e retiro a sugestão.** O deploy lê o 1 como "guarde o log e troque o container" e o 2 como "não troque ainda". Sem ter lido o log, trocar é justamente o que não se pode fazer: um 4404 que só existe nele se perderia.

### 3.3 Condição dada durante a revisão, já cumprida
O `build-test` do `a72146d` falhou no CI: o teste do script passou dos 60 s que `Review127MonitorScriptTests` lhe dava. O `ad20eb8` sobe esse limite para 180 s, só nesse teste, e roda os três casos de prazo em paralelo. O teste foi de 33 s para 18 s, com os mesmos 150 casos, e a falha de um caso paralelo continua derrubando o teste. O script de produção não mudou.

### 3.4 Finding

#### SEC-R165-01 — Baixo — Reenviar um pendente com o log ainda falho sai 1
- **Onde:** fim do `integrity-watch.sh`: a saída 2 só vale quando o alerta é novo na rodada (`new && ! logs_ok`). O reenvio já saía 1 antes do #165.
- **Medido:** o contador sobe com o log e o canal fora: sai 2, certo. Na rodada seguinte, com o log ainda falho, sai **1**, com um 4404 parado no log sem ser lido.
- **Impacto:** se essa rodada for a do deploy, a tabela do `infra/README.md` libera a troca do container, e o 4404 se perde com o log. A diferença continua no ledger.
- **Correção (P-338, BE/infra):** `(( logs_ok )) || exit 2` no lugar da condição atual. Testei: só dois casos do teste do script mudam, e passam a esperar 2 ("T15 reenvia mesmo sem o log" e "T22 canal volta: entrega").
- **Por que não segura o merge:** já é assim na `main`, e exige log ilegível, canal fora e deploy ao mesmo tempo.

## 4. Os testes dos PRs provam as correções?

| Alvo | Mutações | Pegas |
|---|---|---|
| #164 (`Matchmaker`, `EscrowRecoveryService`, `IntegrityLog`) | 16 | 16 |
| #165 (`integrity-watch.sh`) | 9 | 9: oito pelo teste do script e uma (usar o log lido pela metade) só pelo `SEC_R160_01_*` em C# |

**Sim.** O teste novo da P-322 também falha quando tiro a conferência de encerramento.

## 5. Spec (`04`)

- **A7.3:** a "Lacuna aberta" sai. Entram o 4404 sem valor, a regra para conferir a mesa à mão e a P-322 aceita.
- **A7.4:** o limite do monitor sem o log reescrito, com a saída 2.
- **A6, reação à INV-02:** P-217 e P-317 conferidas. Segue **desmarcado** (falta a P-190); a evidência deve sair com o monitor do #165.

## 6. Testes e evidência

| Teste novo (`Security/Review164SecurityTests.cs`) | Casos | O que prova |
|---|---|---|
| `P_322_*` | 2 | §2.3 |
| `Manual_check_*` | 1 | §2.4, no PostgreSQL real |

Os três **não dependem do código dos PRs**: passam na `main` de hoje e depois dos merges.

- **Prévia do merge** (#164 + #165 + estes testes sobre a `main`), sem conflito: `dotnet build -c Release` com 0 avisos e 0 erros; 1.254 testes verdes (Server 798, Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14); `test-integrity-watch.sh` verde.

**Não verificado:**
- **VPS:** nada rodou lá.
- **Encerramento da mesa suspensa e `IsEmptiedAsync` num processo real:** só pelos testes. O processo real cobriu a conferência do crash recovery.
- **P-259/P-82 (testes instáveis):** o PR não estava aberto quando fechei esta revisão.

## 7. Pendências

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-337 | SEC-R164-01: o 4404 de encerramento não deve mandar descontar todos os 4404 | Baixo | BE | — |
| P-338 | SEC-R165-01: sair 2 sempre que o log não foi lido, também no reenvio | Baixo | BE/infra | — |
| P-322 | **aceita** (Info); não entra na lista | — | — | — |
| P-217, P-317 | **conferidas pelo Security**; fecham no merge do #164 e do #165 | — | — | — |

P-339 a P-341 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-22 | D-129 | Revisão antes do merge do #164 e do #165: os dois aprovados, sem veto; SEC-R164-01 e SEC-R165-01 → P-337 e P-338; P-322 aceita; `04` A6, A7.3 e A7.4; testes `Review164SecurityTests` | Security & Anti-Cheat |
