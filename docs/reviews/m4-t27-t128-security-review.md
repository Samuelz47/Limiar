# Revisão de segurança: #127 (M4-T27, `/admin/integrity` e alerta) e #128 (`fix/escrow-atrasado`), pós-merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-20 · **Lote:** D-094 · **Pendência:** P-200 (+ P-191, P-155) · **Decisão:** D-095
**Base revisada:** `main` em `b5a6977` (merge do #130). O #127 entrou em `0856139` e o #128 em `71a4c4e`; nenhum dos dois arquivos de produção mudou depois. Os dois PRs pediram a revisão do Security (`AGENTS.md` §2.6: Hub/Admin e Ledger) e foram mergeados sem ela (reconciliação D-094). Esta é a revisão obrigatória, feita depois do merge.

| PR | Entrega | O que foi lido |
|---|---|---|
| #127 | M4-T27 (P-150, D-091): `GET /admin/integrity` (só rede interna), `infra/monitor/integrity-watch.sh` (cron do host: 4401/4402/4404 e contadores), `smoke.sh`, `03` §7 | o diff inteiro (9 arquivos). Também o que ele usa sem mudar: `Program.cs` (`ProxyTrust`, `UseForwardedHeaders`), `TableRegistry`, os contadores do `Matchmaker` e do `TableActor`, `infra/limiar.caddy`, `infra/docker-compose.yml` (`ForwardedHeaders__KnownProxies__0`, `wget` do healthcheck), `IntegrityLog` |
| #128 | `fix/` P-162 (SEC-R117-02) + P-181 + P-182 + P-183 (D-090): escrow atrasado regravado antes do cash-out, `LedgerMatches` com o que está em voo, 4404 de encerramento da mesa suspensa, `CHECK (stack >= 0)` → `EscrowRejectedException`; `04` A6/A7 | o diff inteiro (`Matchmaker.cs` +348/−82, `IEscrowStore`, `InMemoryEscrowStore`, `PgEscrowStore`, testes, `04`). Também o que ele chama sem mudar: buy-in, recompra e retenção (`TopUpAndSubmitAsync`, `OnRetentionDoneAsync`), `OnTableUpdateAsync` (livro por evento), `AttemptAsync`/`WalletAttempts`, `LedgerService` (timeout de 5 s), `RefundEscrowAsync`, `DestroyAsync` |

**Critérios:** regras de ouro 1, 3, 4, 5, 6 e 11; `03` §5 regras 2, 6 e 7 e §7; `04` A2.3, A6 e A7; DoD da M4-T27 (`06`); P-150, P-162, P-181..P-183, P-190..P-194.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **0** | — |
| Baixo | **3** | SEC-R128-01, SEC-R128-02, SEC-R127-01 |
| Info | **3** | SEC-R128-03, SEC-R127-02, SEC-R127-03 |

| Item | Veredito |
|---|---|
| **#127 (M4-T27)** | **Aprovado.** A rota só lê, só devolve números e fica atrás de duas barreiras (borda e api). O monitor não deixa sair da VPS mesa, chave nem valor. Os achados (SEC-R127-01..03) são de qualidade do alerta e não bloqueiam; o item do A6 continua esperando a evidência em staging (P-190) |
| **#128 (`fix/` P-162)** | **Aprovado.** Nenhum caminho cria fichas nem paga cash-out contra o escrow atrasado; as chaves continuam as mesmas; a regravação nunca alcança outro ocupante. Os achados (SEC-R128-01..03) são de vivacidade sob banco fora e de cobertura do alerta, para a M4-T29 (mesmo `Matchmaker.cs`) |
| **Conservação (regra 6)** | **OK.** Σ fichas = concedido em todos os cenários do #128 (ESC-01..08) e nos desta revisão; onde a reação não devolve sozinha, sai 4404 (exceto SEC-R128-02) |
| **Ledger e chaves (regra 5)** | **OK.** A regravação só mexe no escrow (`UPDATE` idempotente por `hand_number`), não no `chip_ledger`; o cash-out que esperava usa a mesma `cashout:{mesa}:{assento}:{versão}`; a devolução, `{chave}:e` |
| **Visibilidade (regra 3, A2.3)** | **OK.** `/admin/integrity` não tem mesa, usuário, carta nem token; o texto que vai ao webhook só tem EventId e contagens |
| **Autoridade (regra 1)** | **OK.** Nenhuma entrada nova de cliente; a rota é `GET` sem parâmetro e sem efeito |
| **Orçamento de infra (regra 11)** | **OK.** Cron + `bash` + `curl`/`wget`; sem dependência nova |

**Veto:** nenhum. O P-162 (condição de release do A6) está fechado como o `fix/` diz: o item marcado no A6 fica, agora conferido.

## 2. #127: `GET /admin/integrity`

### 2.1 Barreira

- **Borda:** `handle /admin/*` responde `404` com `X-Limiar-Edge: admin-blocked` (`infra/limiar.caddy`), conferido pelo `smoke.sh` novo.
- **Api:** o filtro do grupo `/admin` (o mesmo do `POST /admin/drain`, revisado na M2-T9) aceita só loopback, IPv4 privado e IPv6 local; desconhecido é externo; resposta `404` **vazia** (a rota "não existe" de fora). `AdminIntegrityTests` cobre IPv4/IPv6 externos, origem desconhecida e verbo errado.
- **Defesa em profundidade (provada nesta revisão):** o compose liga `ForwardedHeaders__KnownProxies__0` = IP fixo do Caddy, então atrás do proxy a api vê o IP do cliente. Mesmo que a regra da borda fosse contornada (caixa diferente, barra no fim — o roteamento do ASP.NET aceita `/ADMIN/Integrity` e `/admin/integrity/`), a resposta é `404` vazio. Sem `KnownProxies` o pedido vindo do Caddy pareceria interno (o IP dele é privado): a configuração do compose é parte da barreira e já é o padrão (`PROXY_IP`, SEC-T12-06).
- **Rede interna:** na `edge-limiar` só estão a api e o proxy; na `internal`, a api e o postgres. O monitor chama de **dentro** do container (`exec api wget 127.0.0.1`).

### 2.2 O que sai

Só os 10 campos de A7.4 (nomes fixos que o monitor lê): 7 totais desde o boot, 2 "agora" e `draining`. Nada de mesa, usuário, carta, token ou valor (`AdminIntegrityTests.Integrity_body_has_only_the_A74_counters`). Os contadores são `Volatile.Read`/`Interlocked`; a lista de mesas é cópia de um `ConcurrentDictionary`. A rota não escreve nada (provado: 20 leituras não mudam a resposta nem o drain). Saber "há N assentos em quarentena" não dá vantagem de jogo a ninguém e não é alcançável de fora.

### 2.3 Monitor (`infra/monitor/integrity-watch.sh`)

- **Nada sensível sai da VPS:** o texto do webhook só tem EventId, contagens e nomes de contador; mesa, chave e valor ficam no log local (`test-integrity-watch.sh` T3, que agora também roda no CI do backend por esta revisão).
- **Falha da rodada não avança o estado** (T7) e sai `2`; o silêncio do próprio cron só vira alerta com `ALERT_HEARTBEAT_URL` (opcional). Sem `ALERT_WEBHOOK_URL`, ninguém é acordado: é a P-190.
- **Injeção de alerta pelo log:** o padrão `[4401]` casaria com texto de usuário num log, mas nenhum log da api leva nome de exibição ou texto do cliente (conferido por busca); não vira finding.
- Achados: SEC-R127-01 (comparação pela soma), SEC-R127-02 (URL do webhook no `argv`), SEC-R127-03 (os contadores de observação não são vistos por ninguém).

## 3. #128: escrow atrasado (P-162) e o resto do `fix/`

### 3.1 O que foi conferido e está certo

| Afirmação do `fix/` | Conferido em | Resultado |
|---|---|---|
| Nenhum cash-out é pago contra o escrow atrasado | `CashOutAsync` (regravação antes; sem banco → quarentena com `awaitCatchUp`), `OnQuarantineDoneAsync` (`INVALID_AMOUNT` com escrow atrasado espera e repete com a mesma chave), `RunQuarantineAsync` (job `AwaitCatchUp` não vai à carteira) | OK (ESC-01, ESC-02) |
| A regravação nunca alcança outro ocupante | o espelho é por ocupante: buy-in recomeça (`[(0, buyIn)]`), `OnSeatFreed` e `Release` apagam; a remoção do espelho saiu de antes da quarentena para depois dela | OK (ESC-04) |
| A mesa inteira na mesma mão | `CatchUpAsync` grava todos os atrasados na mão mais nova do espelho; o fim de mão leva junto quem está fora da mão com linha atrasada | OK (ESC-01, ESC-03) |
| Assento retido continua por delta | `Rows` reaproveitado: uma linha delta por mão-base `< mão`; a base igual à mão (gravada sem resposta) não reaplica | OK |
| O livro bate na hora da regravação | o livro é atualizado **por evento** (`Book.With` antes de tratar cada evento), então só o cash-out que está saindo falta pagar (`unpaid`); o retido tem o `Retained` removido **antes** do `CashOutAsync`, sem contar o valor duas vezes | OK |
| Conferências antes e depois | lado do ledger antes de gravar (com o que está em voo), lado do escrow depois quando não adiado; divergência = gatilho 2, mesa suspensa, devolução pelo escrow para todos (mão anulada como no crash recovery) | OK (ESC-05) |
| P-183: recusa do escrow sem repetir | `AttemptAsync` não pega `EscrowRejectedException`; `PgEscrowStore` só converte `23514` (`CHECK`), que é determinístico | OK (ESC-08, `Pg_negative_delta_is_an_escrow_refusal`) |
| P-181: lado do ledger com o que está em voo | `LedgerMatches`: o desvio tem de ser uma soma de subconjunto do que está em voo (quarentena: 0 ou valor; retido: 0 ou débito; cash-out esperando retenção: sempre). Fichas sem débito deixam o ledger **abaixo** e nunca casam | OK (ESC-07); o limite do mascaramento é o SEC-R128-03 |
| P-182: nenhuma ficha some sem alerta | `AuditClosedAsync` no `DestroyAsync` da mesa suspensa | OK quando a mesa não teve 4404 antes; ver SEC-R128-02 |
| Concorrência | tudo que mexe no `Slot` roda no laço; os jobs fora do laço só postam mensagem | OK; o custo de rodar a regravação no laço é o SEC-R128-01 |
| `LedgerMatches` não explode | ≤ 6 quarentenas + ≤ 6 retenções por mesa → no máximo 4.096 somas | OK |

### 3.2 Caminhos de falha da gravação

| Falha | Antes do #128 | Depois |
|---|---|---|
| Gravação do fim de mão sem resposta (com ou sem commit) | o vencedor caía no gatilho 3 (`INVALID_AMOUNT`) e a mesa era suspensa (P-162) | escrow atrasado; regravação antes do cash-out; Σ = concedido sem suspensão |
| Leitura do ledger antes de gravar sem resposta | mão não gravada, sem marca | igual, e a mão entra no espelho como atrasada |
| `CHECK (stack >= 0)` | repetida 3× por mão, toda mão (P-183) | uma vez; gatilho 2; mesa suspensa |
| Erro **determinístico** que não é `CHECK` (ex.: permissão revogada por engano) | 3 tentativas e "sem resposta" | idem: a mesa fica atrasada e o cash-out espera até o banco voltar ou o próximo boot (crash recovery). Não cria nem perde fichas; o operador vê `QuarantinedSeats` (ver SEC-R127-03) |

## 4. Findings

### SEC-R128-01 — Baixo — A regravação do escrow atrasado roda dentro do laço global, uma por assento
- **Onde:** `Matchmaker.RunQuarantineAsync` (job `AwaitCatchUp` posta direto ao laço) → `OnQuarantineDoneAsync` → `ResumeAfterCatchUpAsync` → `CatchUpAsync` (leitura do ledger + gravação + leitura do escrow, cada uma com `WalletAttempts` = 3 de até 5 s no PostgreSQL).
- **Cenário:** banco que não responde (timeout, não recusa). Cada assento que espera a regravação volta a cada repetição da quarentena (1, 2, 5, 10, 30 s) e para o laço **global** — de todas as mesas — por até ~15 s por leitura. Com 2 ou mais assentos esperando, o laço fica ocupado a maior parte do tempo: entradas, saídas, recompras e fins de mão de todas as mesas atrasam. A regravação é da mesa, mas cada assento roda a sua, no mesmo instante. A SEC-M4L-01 (M4-T25) pôs a repetição da quarentena **fora** do laço exatamente por isso.
- **Efeito:** vivacidade sob banco fora. Não cria nem perde fichas. Os fins de mão já faziam 2 leituras no laço sob a mesma falha (P-180), então a classe existe; o #128 a amplia.
- **Prova:** `Review127128SecurityTests.SEC_R128_01_catch_up_retry_of_a_waiting_cash_out_blocks_the_global_loop` (com a leitura da regravação pendurada, o laço não responde a um `SyncAsync`); `…each_waiting_seat_runs_its_own_catch_up_…` (2 humanos e os bots: 22 leituras do ledger da mesma mesa em 60 s, até 4 no mesmo instante); controle `Property_plain_quarantine_retry_stays_outside_the_loop`.
- **Correção (P-201, BE, M4-T29):** uma regravação por **mesa** por rodada (os assentos esperando acordam juntos quando ela dá certo) e com **uma** tentativa curta no laço; ou a leitura e a gravação fora do laço com o espelho copiado, e só o resultado volta ao laço. Inverter as asserções marcadas.

### SEC-R128-02 — Baixo — O 4404 de encerramento é pulado se a mesa já teve um 4404
- **Onde:** `DestroyAsync` (`if (slot.SuspendedBy is not null && !slot.AdjustReported)`), `04` A7.3 (linha do 4404: "e nenhum 4404 antes nela").
- **Cenário:** um 1º defeito sai no 4404 (ex.: o da mesa no gatilho 2, `ledger − escrow = −50`). Depois da suspensão, um 2º defeito independente — o caso para o qual a P-182 existe: escrow atrás da mesa sem o Matchmaker saber — tira 30 do escrow de outro assento. A devolução paga o escrow, 30 fichas somem e o encerramento não confere: o único registro diz −50, e o ajuste manual feito por ele erra em 30.
- **Efeito:** a mesa já paginou (4402, 4404), então há alguém olhando; mas o número do alerta está errado e a promessa "nenhuma ficha some sem alerta" (A7, P-182) não vale depois do 1º 4404.
- **Prova:** `SEC_R128_02_closing_audit_is_skipped_after_an_earlier_4404_and_a_later_loss_goes_unreported` (ledger da mesa no fim = −20, um só 4404 de −50; Σ = concedido + 20).
- **Correção (P-202, BE + SEC, M4-T29):** o encerramento confere **sempre** e dá 4404 de `ledger final − Σ 4404 já dados na mesa` quando não for 0 (guardar a soma em vez do booleano); o SEC muda a linha do 4404 no A7.3 no mesmo PR. Inverter a asserção marcada.

### SEC-R128-03 — Info — O débito mascarado pela soma em voo é apagado do escrow do assento na mão
- **Onde:** `LedgerMatches` (comentário: "débito sem mesa só escapa se for igual a uma das somas, e aí o escrow ainda o guarda") e `04` A7.2 gatilho 2 ("Ledger maior: o escrow ainda tem o débito e a devolução o paga de volta").
- **Cenário:** o cash-out de "a" grava e perde a resposta (quarentena, mas já pago) e um débito sem mesa de **mesmo valor** entra no ledger e no escrow de "b", que está na mão. A tolerância do P-181 aceita a mão; a gravação **absoluta** do fim da mão põe o escrow de "b" de volta no stack da mesa. Quando a quarentena resolve, a mão seguinte acusa pelo lado do ledger e a devolução não paga o débito: ele sai no 4404 da mesa (+990 no teste), para ajuste manual.
- **Efeito:** nenhuma ficha some sem alerta; o caminho é o ajuste manual, não a devolução automática. Precisa de um bug que crie débito sem mesa (o caminho conhecido foi fechado na M4-T19) **e** de uma coincidência exata de valor.
- **Prova:** `SEC_R128_03_debit_masked_by_an_in_flight_sum_is_overwritten_in_an_in_hand_seat_and_comes_back_as_4404`.
- **Feito nesta revisão:** o `04` A7.2 (gatilho 2) diz isso. **Falta (P-203, BE, M4-T29):** corrigir o comentário de `LedgerMatches`. Sem mudança de comportamento pedida.

### SEC-R127-01 — Baixo — O monitor compara a soma dos contadores, e um deles cai sozinho
- **Onde:** `integrity-watch.sh`, bloco "2. contadores": `total` = soma dos 5 "sempre 0", `(( total < prev )) && prev=0` como sinal de reinício.
- **Cenários (todos com o log vazio, o caso que os contadores cobrem):**
  1. **alerta falso:** `conservationViolationsActiveTables` cai quando a mesa suspensa pelo gatilho 1 é encerrada (P-192); o script lê "reinício", zera a base e alerta de novo `suspendedTables=1` sem nada novo;
  2. **alerta perdido:** na mesma rodada a mesa do gatilho 1 fecha (−1) e outro contador sobe (+1, ex.: `cashOutReplays`): a soma não muda;
  3. **reinício:** base `ledgerViolations=1, suspendedTables=1`; a api reinicia e outra mesa é suspensa pelo gatilho 3 (`cashOutRefusals=1, suspendedTables=1`): soma igual, nada sai.
- **Efeito:** o log (4401/4402/4404) é a fonte principal e pega os três, salvo log perdido. O alerta falso gasta a confiança de quem é acordado.
- **Prova:** `Review127MonitorScriptTests.SEC_R127_01_*` (3 testes, o script de verdade com `compose`/`curl` falsos).
- **Correção (P-204, BE/infra, M4-T29):** estado **por contador** (alerta quando qualquer um sobe) e fora da conta o `conservationViolationsActiveTables` (ou o acumulado do Matchmaker da P-192); de preferência `/admin/integrity` devolver um identificador do processo (hora do boot) para o script saber do reinício sem adivinhar. Inverter as asserções marcadas.

### SEC-R127-02 — Info — A URL do webhook vai na linha de comando do `curl`
- **Onde:** `integrity-watch.sh`: `"$curl_cmd" … "$webhook"`.
- **Risco:** a URL de um tópico ntfy/Telegram/Slack é segredo (quem a tem posta alertas falsos ou, no ntfy, lê os verdadeiros) e fica em `ps`/`/proc/*/cmdline` para qualquer usuário do host durante a chamada. A VPS é compartilhada com outros projetos (D-033); os containers não veem os processos do host, então o risco é de quem tem shell na VPS.
- **Prova:** `SEC_R127_02_webhook_url_is_on_the_curl_command_line`.
- **Correção (P-204, junto):** `printf 'url = "%s"\n' "$webhook" | curl -K - …`. O `infra/.env` já é segredo (fora do git).

### SEC-R127-03 — Info — Os contadores de observação não chegam a ninguém
- `QuarantinedSeats`/`RetainedSeats` > 0 por mais de 5 min é "carteira instável" (A7.4), e com o #128 um cash-out pode esperar a regravação enquanto o banco do escrow não volta. O script lê esses campos e ignora (T1 do próprio teste: `quarantinedSeats=1` sai 0). Não é bug crítico, então não deve acordar ninguém de madrugada; mas hoje nem o log do cron registra. Sugestão (P-204, junto): uma linha de aviso no log do cron (sem webhook) quando ficarem > 0 por 5 rodadas seguidas.

## 5. Spec

- **`04` A7.4 (P-191):** a frase "a exposição dos contadores fora do processo é a P-150" virou o texto da rota e do monitor (com os limites da SEC-R127-01/03). O item da reação no A6 ganhou o texto novo e **continua desmarcado**: só marca com a evidência em staging (P-190, do PO).
- **`04` A6, item da P-162:** já marcado pelo #128; agora com "conferido pelo Security (D-095)".
- **`04` A7.2, gatilho 2:** o caso do SEC-R128-03.
- **`04` A5 (P-155):** a tabela descreve o que `Security/Jobs/*` faz: lado da conta no AFK farming (`removed` e `beneficiary`) e o mínimo de 10 mãos; multi-conta por aparelho conta contas **criadas** (por rede, as que **receberam** o bônus); SSV inválido agregado por hora (D-081, 4201 e 4202, teto de 256 chaves); `H_estimado` do chip dumping é o `H` de `01` §9.2 da visão do próprio jogador no fold, com os folds automáticos contados e marcados; só conta ↔ conta.
- **`03` §5:** continua atrás do código (P-185, M4-T29). Esta revisão não mexe no `03`.

## 6. Testes desta revisão

`backend/tests/Limiar.Server.Tests/Security/Review127128SecurityTests.cs` (9) e `Review127MonitorScriptTests.cs` (5), todos verdes:

| Teste | O que prova |
|---|---|
| `SEC_R128_01_catch_up_retry_…_blocks_the_global_loop` | **documenta**: o laço global parado na regravação (inverter na P-201) |
| `SEC_R128_01_each_waiting_seat_runs_its_own_catch_up_…` | **documenta**: uma regravação por assento, várias no mesmo instante (inverter na P-201) |
| `Property_plain_quarantine_retry_stays_outside_the_loop` | controle: a quarentena comum não para o laço (SEC-M4L-01) |
| `SEC_R128_02_closing_audit_is_skipped_…` | **documenta**: 30 fichas somem sem 4404 depois de um 4404 anterior (inverter na P-202) |
| `SEC_R128_03_debit_masked_…_comes_back_as_4404` | o limite do P-181: o débito mascarado volta pelo 4404, nunca some sem alerta |
| `Property_integrity_through_the_known_proxy_is_404_…` (3) | `/admin/integrity`, `/ADMIN/Integrity` e `/admin/integrity/` pelo proxy conhecido com cliente externo: `404` vazio; de dentro: `200` |
| `Property_integrity_is_read_only` | 20 leituras não mudam nada |
| `Property_monitor_own_test_suite_passes` | roda o `infra/monitor/test-integrity-watch.sh` no CI do backend (T1..T7, inclusive "nada de mesa ou chave sai da VPS"); a parte de CI da P-194 |
| `SEC_R127_01_*` (3) | **documentam**: alerta falso, alerta perdido e reinício (inverter na P-204) |
| `SEC_R127_02_webhook_url_is_on_the_curl_command_line` | **documenta** (inverter na P-204) |

Nenhum código de produção foi alterado.

## 7. Evidência

- `dotnet build -c Release`: 0 avisos, 0 erros.
- `dotnet test -c Release` (backend inteiro, PostgreSQL real por Testcontainers): **1.185 verdes, 0 falhas, 0 pulados** (Contracts 69, Bots 82, Simulator 12, Persistence 87, Engine 200, Server 735). Linha de base na `main` antes dos testes novos: 1.171 verdes.
- Saídas dos testes: `2 assento(s) esperando; leituras do ledger da mesa em 60 s: 22 em 10 instante(s), máx. 4 no mesmo instante`; `ALERTA INV-02 mesa t1: -50 fichas para ajuste manual …` / `ledger da mesa no encerramento: -20`; `ALERTA INV-02 mesa t1: 990 fichas para ajuste manual …` / `ChipsInSystem − concedido = -990`.

## 8. Pendências

| # | O quê | Dono | Onde |
|---|---|---|---|
| P-201 | SEC-R128-01 | BE | M4-T29 |
| P-202 | SEC-R128-02 (+ linha do 4404 no A7.3) | BE + SEC | M4-T29 |
| P-203 | SEC-R128-03: comentário de `LedgerMatches` | BE | M4-T29 |
| P-204 | SEC-R127-01, 02 e 03 (monitor) | BE/infra | M4-T29 |
| P-200 | esta revisão | SEC | resolvida neste PR |
| P-191 | texto do `04` A7.4 e do item do A6 | SEC | resolvida neste PR (o item só marca com a P-190) |
| P-155 | `04` A5 | SEC | resolvida neste PR |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-20 | D-095 | Revisão pós-merge do #127 e do #128 (P-200): os dois aprovados, sem veto; SEC-R128-01..03 e SEC-R127-01..03; P-201..P-204; `04` A5 (P-155), A7.4 e A6 (P-191), A7.2; testes `Review127128SecurityTests` e `Review127MonitorScriptTests` | Security & Anti-Cheat |
