# Revisão de segurança: #185 (retenção do histórico de mãos) e #187 (escrow órfão e mesa travada)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-23 · **Decisão:** D-150
**SHAs revisados:** #185 em `49beb87` e #187 em `b256cf0`. Commit novo em qualquer um pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #185 | P-80: job que apaga o `hand_history` depois de 30 dias; `DELETE` para o `limiar_app` | o diff inteiro (5 arquivos), o `PersistenceWorker`, os jobs de A5 e todo uso da tabela em código, testes, `infra/` e consultas |
| #187 | P-402: devolve o escrow que ficou depois do crash recovery; P-362: alerta da mesa travada | o diff inteiro, o `LedgerService` até o crash recovery, o `EscrowRecoveryService`, a trava de instância e, no `Matchmaker`, entrada, fila, tentativas da carteira e espera pela mesa |

**Critérios:** regras de ouro 1, 5, 6 e 7; `04` A2.3, A5, A6 e A7; `03` §4 e §5.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **2** | SEC-R185-01 (P-432); SEC-R187-02 (P-418, anterior ao #187) |
| Info | **2** | SEC-R185-02, resolvido no `04` A5; SEC-R187-01, junto da P-418 |

| PR | Veredito |
|---|---|
| **#185** | **Aprovado.** O `DELETE` é o mínimo que o `GRANT` permite e fica aceito com registro |
| **#187** | **Aprovado.** A devolução só alcança mesa de outro processo, paga uma vez e não cria fichas |

**Veto:** nenhum. **Condição para o merge:** nenhuma. **Ordem:** #185 (já na `main`), #187 e depois este PR.

**`AGENTS.md` §7.6:** o #185 (Sonnet 5.6 · medium) não conta como ocorrência, porque não teve finding Médio ou maior.

## 2. #185: retenção do `hand_history`

### 2.1 O `DELETE` do `limiar_app`

| Pergunta | Conclusão | Como foi conferido |
|---|---|---|
| É o mínimo? | **Sim**, no nível da tabela: sem `UPDATE` nem `TRUNCATE`. Um `GRANT` não limita por idade da linha | `grants.sql`; matriz do `DbRolesTests`; mutação |
| O que muda com a api comprometida? | Ela já podia inserir mãos falsas, parar a gravação e desligar os jobs de A5. Agora também **apaga mãos já gravadas** | leitura; `SEC_R185_01_*` |
| O que limita o dano? | O backup diário fora da VPS, que a api não alcança. Ele ainda não está ligado (P-98) | `infra/backup/pg_dump.sh` |

**SEC-R185-01 — Baixo (P-432).** O banco não confere a idade da mão.
- **Cenário:** quem tomar a api apaga as mãos recentes, que são a prova numa disputa e a fonte dos jobs de A5.
- **Por que Baixo:** exige a api comprometida, e aí as fichas já estão em risco maior. Nenhum código do PR apaga mão recente.
- **Correção sugerida, fora do release:** uma migração com um trigger do `limiar_owner` que recusa mão com menos de 7 dias. É o padrão que já protege o ledger. As mais antigas ficam cobertas pelo backup.

```sql
CREATE FUNCTION limiar_keep_recent_hands() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN RAISE EXCEPTION 'hand_history: mão com menos de 7 dias não se apaga' USING ERRCODE = 'restrict_violation'; END $$;
CREATE TRIGGER hand_history_keep_recent BEFORE DELETE ON hand_history
  FOR EACH ROW WHEN (OLD.ended_at > now() - interval '7 days') EXECUTE FUNCTION limiar_keep_recent_hands();
```

Testei num PostgreSQL 17 com um papel sem posse da tabela: a mão recente é recusada, a velha é apagada, e o papel não desliga o trigger.

### 2.2 O job

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Corte | instante de `ended_at`; a mão no limite fica, em qualquer fuso da sessão, mesmo se começou antes do corte | teste novo; mutações |
| Janelas de A5 | com a retenção mínima (7 dias), as flags são **iguais** com e sem a purga | teste novo, com mãos a 1 ms do começo da janela |
| `PersistenceWorker` e jobs ao mesmo tempo | nenhuma mão nova se perde, nenhum resumo ilegível | teste novo: 3.000 mãos vencidas, 900 novas e os jobs juntos |
| Purga presa numa linha | só ela espera; o worker grava e os jobs leem | teste novo |
| Volume | 42 mil mãos vencidas de 100 mil (809 MB) em 10 s; pior lote, 27 ms; a inserção foi de 0,64 para 0,69 ms | medida com a mesma instrução, fora da api, nesta máquina |
| Falha repetida | logada (4602) e repetida a cada hora; a api segue. O monitor não lê o 4602: o efeito é só a tabela crescer | teste do PR; mutação |
| Logs | contagem, ou a exceção do banco; nenhum conteúdo de mão | leitura |

### 2.3 Quem depende de uma mão apagada

- **Dinheiro:** nada. A INV-02, o crash recovery, a conferência do id de mesa e o "conferir a mesa à mão" leem só ledger e escrow.
- **`infra/`:** o monitor não lê a tabela; o `restore-test.sh` só conta as linhas.
- **Consultas de economia:** a M4 usa 7 dias por padrão. Acima de 30 dias, o volume dos bots sai menor.
- **SEC-R185-02 — Info, revisão manual das flags:** a flag guarda só os ids das mãos. O revisor tem de 23 a 29 dias até elas sumirem. O `04` A5 passa a dizer isso.
- **Privacidade:** o backup remoto guarda mais 30 dias, então uma mão existe por até cerca de 60. A Política de Privacidade (P-64) precisa citar os dois prazos.

## 3. #187: escrow órfão (P-402)

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Mesa viva, suspensa, em quarentena, com buy-in em voo ou já encerrada, **deste processo** | **nunca é alcançada**: todo id criado aqui fica em `_ownTables` antes do primeiro buy-in, e não sai | leitura; testes do PR; sorteio desta revisão; mutações |
| Sorteio | cada escrow órfão pago uma vez, fichas conservadas, nenhum alerta | teste novo: 50 passos por semente, com commits de mesas mortas junto com os pedidos, e buy-ins e cash-outs deste processo sem resposta. 24 sementes em memória e 24 no PostgreSQL; 4 ficam no CI |
| Duas tentativas ou outro caminho com a mesma chave | um pagamento só: paga apagando o escrow, sob a trava dele | testes do PR; teste novo, 12 corridas no PostgreSQL |
| Commit antigo ainda em voo **durante** o pedido | o buy-in novo vai para a quarentena, o estorno dele não toca o escrow da mesa morta, e o pedido seguinte devolve e senta | teste novo no PostgreSQL |
| Ledger = escrow | conferido depois de cada devolução; diferença ou falta de resposta sai no 4404 | testes do PR; mutação |
| `SEC_R180_01_*` | **invertido**, e ganhou o caso do commit de fim de mão | leitura e execução |
| Motivo no ledger: `table_cashout`, não `crash_refund` | **aceito**: as somas da mesa, a conservação e as consultas de economia tratam os dois igual, e a chave `crash:` identifica a devolução | busca pelos dois motivos em código, scripts e consultas |
| "A mesa do outro processo está morta" | vem da trava de instância única, a mesma garantia do crash recovery. Não há risco novo | leitura |

### 3.1 SEC-R187-02 — Baixo (P-418, anterior ao #187): 4404 do boot com valor errado
- **Cenário:** o commit de um fim de mão sai durante o crash recovery. Ele pula as linhas e dá o 4404 com o ledger **inteiro** da mesa. No teste, o alerta pede ajuste de 1.200 fichas e não falta nenhuma.
- **Impacto:** as fichas voltam sozinhas no pedido seguinte do jogador. Se o operador já tiver ajustado pelo alerta, elas são pagas **em dobro**.
- **Por que Baixo:** exige a queda da api com o commit em voo e um ajuste manual sem conferir o escrow.
- **Correção sugerida:** no `EscrowRecoveryService`, conferir `ledger − escrow` (`AuditTableAsync`), como o #187 já faz. Até lá, o `04` A7.3 manda conferir o escrow antes de ajustar.
- `SEC_R187_02_*` documenta o comportamento atual; na correção, inverter.

### 3.2 SEC-R187-01 — Info: valor lido antes da trava
O próprio PR aponta isto. Se o escrow mudasse entre a leitura e a trava, nenhuma ficha seria criada:
- **Escrow menor:** a carteira recusa, e o pedido seguinte paga o valor novo.
- **Escrow maior:** a diferença some do escrow e sai no 4404.

Não achei caminho até lá: o crash recovery espera cada linha travada, então o que estava em voo nela já terminou. Quando a P-418 mexer no `LedgerService`, pagar o valor lido sob a trava.

## 4. #187: mesa travada (P-362)

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Espera sem prazo | **continua**: o comando que a mesa já pegou nunca é abandonado nem estornado | teste do PR (1 h travada); mutação |
| Conteúdo do alerta | mesa, um de 5 textos fixos e o tempo. Sem carta, jogador ou token; o que sai da VPS não leva a mesa | leitura das 5 chamadas; teste do script |
| Inundação do log | um 4405 e um 4406 por travamento. O laço é um só, então são no máximo 15 pares por minuto, e o monitor soma por rodada | leitura; mutação |
| Monitor | lê o 4405, guarda o pendente e ignora o 4406 | `test-integrity-watch.sh` verde |

**Fora do alcance do 4405:** a mesa que trava numa ação de jogador ou num timer sai do matchmaking pelo caminho da P-08, com log de erro e sem página. As outras mesas seguem.

## 5. Mutações

| PR | Mutação | Pega por |
|---|---|---|
| #185 | corte com `<=` | testes do PR e desta revisão |
| #185 | corte por `started_at` | **só** teste desta revisão |
| #185 | só um lote por rodada | testes do PR e desta revisão |
| #185 | retenção mínima de 1 dia | testes do PR e desta revisão |
| #185 | `UPDATE` também concedido | testes do PR e desta revisão |
| #185 | falha derruba o serviço | teste do PR |
| #187 | devolver sem olhar de quem é a mesa | testes do PR e desta revisão |
| #187 | poupar só as mesas ainda abertas | testes do PR |
| #187 | conferir o ledger contra 0, sem o escrow que resta | testes do PR e desta revisão |
| #187 | sem a devolução quando falta saldo | testes do PR |
| #187 | desistir da mesa que já pegou o comando | teste do PR |
| #187 | repetir o 4405 a cada prazo | teste do PR |

## 6. Spec (`04`)

- **A2.3:** por quanto tempo uma mão existe.
- **A4:** a mesa lenta cita o 4405.
- **A5:** prazo da revisão manual.
- **A6:** o `DELETE` do `hand_history` aceito; nenhum item marcado.
- **A7.3 e A7.4:** 4405 e 4406, e como conferir o 4404 do crash recovery antes de ajustar.

## 7. Testes e evidência

- **#185 em `49beb87`:** 1.390 testes verdes localmente, com PostgreSQL real. Os 6 desta revisão, à parte, também.
- **#187 em `b256cf0`:** 1.407 testes verdes localmente, com PostgreSQL real, e o `test-integrity-watch.sh` também. Os 15 desta revisão, à parte, também.
- **Prévia do merge** (`main` em `0cbc72a` + #187 + esta branch): build sem avisos; 1.443 de 1.444 testes verdes. O que falhou, `System_clock_fires_a_scheduled_callback_and_cancel_prevents_it`, usa o relógio real e rodou com a máquina carregada; passou nas 5 repetições seguintes e não toca código destes PRs (P-433).
- **CI** verde nos dois SHAs.
- **Os testes `SEC_R187_*` só compilam com o #187 na `main`.** Até lá, o CI deste PR fica vermelho no build do backend.

**Limite do sorteio:** a primeira versão dele deixava chegar atrasado um buy-in cuja repetição já tinha sido recusada, e aí sobrava escrow órfão numa mesa viva. No PostgreSQL isso não acontece: a repetição só responde com a trava da chave, que um COMMIT em voo ainda seguraria. Corrigi o modelo e conferi pela leitura do `LedgerService`.

**Não verificado:**
- **VPS, staging e produção:** nada rodou neles.
- **Volume real da purga:** a medida é desta máquina, com mãos sintéticas.

## 8. Pendências

| # | O quê | Severidade | Dono | Situação |
|---|---|---|---|---|
| P-80 | retenção de 30 dias do `hand_history` | Info | BE | conferida; fechada no #185 |
| P-99 | grants das tabelas novas | Info | BE | fecha com a P-80: não resta tabela sem decisão |
| P-402 | SEC-R180-01: escrow órfão | Baixo | BE | conferida; fecha no merge do #187 |
| P-362 | alerta da mesa travada | Baixo | BE | conferida; fecha no merge do #187 |
| P-417 | anúncio responde `409 SEATED` a quem tem escrow órfão | **Info** | BE | do #187; severidade definida aqui: recusa sem perda de fichas, e pedir uma mesa destrava |
| P-418 | SEC-R187-02 e SEC-R187-01: linha pulada no crash recovery | **Baixo** | BE | do #187; severidade definida aqui; não bloqueia o release |
| P-432 | SEC-R185-01: o banco não limita o `DELETE` pela idade da mão | Baixo | BE | **nova**; não bloqueia o release |
| P-433 | teste do `SystemClock` com relógio real falhou uma vez sob carga | Info | BE / QA | **nova**; só o teste, não bloqueia o release |

A P-114 (b), retenção do `ad_sessions`, continua aberta: não faz parte do #185. P-434 a P-436 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-150 | Revisão do #185 e do #187: os dois aprovados, sem veto; SEC-R185-01 (P-432) novo e SEC-R187-02 (P-418), ambos Baixo; `04` A2.3, A4, A5, A6, A7.3 e A7.4; testes `Review185SecurityTests` e `Review187SecurityTests` | Security & Anti-Cheat |
