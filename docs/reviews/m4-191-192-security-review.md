# Revisão de segurança: #191 (trava de idade no histórico de mãos) e #192 (crash recovery e anúncio com escrow órfão)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-23 · **Decisão:** D-155
**SHAs revisados:** #191 em `28083bc` e #192 em `bd76182`. Commit novo em qualquer um pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #191 | P-432: o banco recusa apagar mão com menos de 7 dias; P-433: teste do `SystemClock` estável | o diff inteiro, `roles.sql`, `grants.sql`, o passo `migrate`, `infra/backup/` e todo uso da tabela |
| #192 | P-418: o crash recovery relê a linha que muda e o 4404 dele desconta o escrow; P-417: o anúncio devolve o escrow órfão | o diff inteiro, o `LedgerService`, o `EscrowRecoveryService`, as duas carteiras, a rota de anúncio e, no `Matchmaker`, o laço e a devolução |

**Critérios:** regras de ouro 1, 4, 5 e 6; `04` A2.3, A4, A5, A6 e A7; `03` §3.7 e §5.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **1** | SEC-R192-01 (P-437), anterior ao #192 |
| Info | **0** | — |

| PR | Veredito |
|---|---|
| **#191** | **Aprovado.** O `limiar_app` não apaga, não envelhece e não desprotege mão recente |
| **#192** | **Aprovado.** Cada escrow é pago uma vez, e o 4404 do boot traz só a diferença real |

**Veto:** nenhum. **Condição para o merge:** nenhuma. **Ordem:** #191, #192 (o `03` dele já descreve o trigger) e depois este PR.

**`AGENTS.md` §7.6:** o #191 (Sonnet 5.6 · medium) não conta como ocorrência, porque não teve finding.

## 2. #191: trava de idade (P-432)

| Pergunta | Conclusão | Como foi conferido |
|---|---|---|
| Outro caminho de `DELETE` (`MERGE`, CTE, bloco `DO`, `search_path`, fuso) | o trigger recusa todos | teste novo, com os papéis reais |
| Envelhecer a mão (`UPDATE`, `ON CONFLICT DO UPDATE`, `MERGE … UPDATE`) | sem privilégio | testes do PR e novo |
| Desligar ou trocar (trigger, função, regra, tabela temporária, `SET ROLE`) | sem privilégio | testes do PR e novo |
| `CASCADE` | não existe: nenhuma chave estrangeira toca a tabela | teste novo, no catálogo |
| `ended_at` nulo, no futuro ou de uma transação antiga | nulo é proibido; os outros dois ficam protegidos | teste do PR; leitura (`now()` é o início da transação, então só protege mais) |
| `INSERT` com `ended_at` antigo | a api comprometida ainda grava uma mão **falsa** que pode apagar; a verdadeira fica | leitura |
| Relógio da api × do banco | vale o do banco. Com a api adiantada e `RetentionDays` = 7, a rodada apaga o que o banco já libera e não falha | teste do PR; mutação |
| Migração sem Designer | o EF a descobre pelos atributos, como a `ShopSeed` | script do `dotnet ef`; `SchemaTests` |
| Passo `migrate` | como `limiar_owner`, num banco no esquema da `main` com 40 mãos: subiu, repetiu sem efeito, desceu e subiu de novo | execução à mão |
| Backup e restauração | o dump leva o trigger e a função; o `restore-test.sh` passa, e carregar os dados não esbarra no trigger | execução à mão |

**Teste do relógio (P-433):** ainda prova que o callback dispara, que não dispara na hora e que o cancelamento funciona, porque as duas mutações o derrubam. A folga de "disparou antes" foi de 1 para 20 ms. Aceito: um timer adiantado em menos de 20 ms deixa de ser pego.

## 3. #192: crash recovery (P-418)

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Linha relida paga uma vez | só credita apagando o escrow, sob a trava dele e na mesma transação | leitura; testes do PR; sorteio novo |
| Sorteio | cada escrow pago uma vez, fichas conservadas, todo 4404 com a perda real | teste novo no PostgreSQL: 8 mesas por semente, com fim de mão, recompra, cash-out ou buy-in em voo, saindo durante ou depois do boot; 4 sementes |
| Boot preso | não: 5 tentativas por escrow, cada uma com o teto de 5 s do ledger | leitura; teste do PR |
| Stack pago | o lido sob a trava, no boot e na devolução do #187, em memória e no PostgreSQL | testes do PR; mutações |
| Repetir a devolução com outro valor | reconhece o próprio pagamento; a chave não se prende ao valor | teste do PR; mutação |
| Diferença real | continua no 4404, com o valor exato, mesmo com escrow restante | testes do PR; sorteio novo; mutação |
| `SEC_R187_01_*` e `SEC_R187_02_*` | **invertidos** | leitura e execução |
| `Review180SecurityTests` | **nada afrouxado**: só o caso do fim de mão mudou, de "pulado e devolvido no pedido seguinte" para "devolvido no boot". As conferências de saldo, pagamento único e fichas são as mesmas | leitura do diff |

### 3.1 SEC-R192-01 — Baixo (P-437, anterior ao #192): gravação do fim de mão ainda executando
O PR apontou o caso por leitura; aqui ele foi **reproduzido**.
- **Cenário:** a api cai e o banco ainda **executa** o `UPDATE` do fim de mão, com um assento já gravado e outro não. O boot paga o assento atrasado pelo stack antigo, e o outro sai pelo novo. No teste, o jogador que perdeu 300 as recebe de volta e o que ganhou também fica com elas: **300 fichas a mais**. Com o ganhador no assento atrasado, é o contrário: **300 a menos**.
- **O que limita:** a diferença é de no máximo o que a mão moveu, e o 4404 sai com o valor certo (negativo quando sobram fichas).
- **O #192 não aumenta a chance nem o valor** (por leitura): antes, o assento gravado era pulado no boot e devolvido depois, com o mesmo stack novo.
- **Por que Baixo:** o `UPDATE` leva milissegundos e a api, segundos para voltar. Precisa de o banco travar nesse meio, e ninguém de fora provoca isso.
- **Correção sugerida, fora do release:** no começo do `RecoverEscrowAsync`, numa transação própria antes da listagem:

```sql
LOCK TABLE table_escrow IN SHARE ROW EXCLUSIVE MODE;
```

Ela espera toda escrita que já começou na tabela, e o `limiar_app` já pode executá-la. Testei: os saldos ficam certos (700 e 1.300). **Precisa de um teto** (`lock_timeout`, uns 5 s): vencido, registrar no log e seguir como hoje. Sem ele, um commit preso prende o boot: os testes que seguram um commit durante a partida falharam assim.

`SEC_R192_01_*` documenta o comportamento atual; na correção, inverter.

## 4. #192: anúncio com escrow órfão (P-417)

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Sentado, em quarentena, mesa suspensa, buy-in em voo | continuam `409 SEATED`, com o escrow intacto | testes do PR; mutação sem a guarda das mesas deste processo |
| Corrida com o Matchmaker | não há: a devolução passa pelo mesmo laço dos pedidos de mesa | leitura; testes do PR |
| Pedidos juntos | uma devolução, e todos abrem a sessão | teste do PR; sorteio novo |
| De quem é o escrow | só do `sub` do JWT, e a carteira confere o dono de novo | leitura; teste novo; mutação |
| Abuso da rota | 30 pedidos por minuto por usuário; quem está sentado nem chega ao laço. A espera tem teto de 10 s | leitura; execução à mão |
| Laço do Matchmaker preso (4405) | `409 SEATED` depois de 10 s, sem mexer no escrow. Os pedidos abandonados ficam na fila, no máximo 30 por minuto por usuário; quando o laço volta, o escrow é devolvido uma vez | execução à mão: 35 pedidos juntos deram 30 `409` e 5 `429`, e depois um pagamento só |
| Crédito do anúncio | não muda: slot, intervalo e limite diário são conferidos no SSV | leitura |

## 5. Mutações

| PR | Mutação | Pega por |
|---|---|---|
| #191 | trigger com 6 dias | testes do PR e desta revisão |
| #191 | trigger por `started_at` | **só** teste desta revisão |
| #191 | trigger ligado só para réplica | testes do PR e desta revisão |
| #191 | job sem o segundo limite (`LEAST`) | teste do PR |
| #191 | relógio que dispara na hora; cancelamento sem efeito | teste do PR |
| #192 | uma tentativa só por escrow | testes do PR e desta revisão |
| #192 | 4404 com o ledger inteiro | testes do PR e desta revisão |
| #192 | boot paga o stack da listagem | testes do PR e desta revisão |
| #192 | devolução sem conferir o dono do escrow, em memória e no PostgreSQL | **só** teste desta revisão |
| #192 | repetir a devolução exige o mesmo valor | teste do PR |
| #192 | sem a guarda das mesas deste processo | testes do PR |
| #192 | anúncio sem devolver | testes do PR |
| #192 | devolução fora do laço do Matchmaker | teste do PR |

## 6. Spec (`04`)

- **A2.3, A5 e A6:** o banco recusa apagar mão com menos de 7 dias. Nenhum item marcado.
- **A7.3:** o 4404 do crash recovery é `ledger − escrow`. O item 4 foi refeito: o que não se ajusta, o alerta que se repete e o valor negativo.

## 7. Testes e evidência

- **Combinação `main` (`b0ea15c`) + #191 + #192:** build sem avisos e 1.477 testes verdes localmente, com PostgreSQL 17 real.
- **CI** verde nos dois SHAs. O do #191 passou na segunda execução (P-447, §7.1).
- **Testes desta revisão:** `Review191SecurityTests` (14) e `Review192SecurityTests` (8). Só compilam com o #192 na `main`.

**Não verificado:** nada rodou em VPS, staging nem produção. A imagem do `migrate` não foi montada; o script que ela aplica foi.

### 7.1 P-447: `SEC_R176_random_stalls_…` falhou uma vez no CI do #191
- **Só a não-vacuidade falhou** (linha 115, semente 3: nenhuma recompra aceita). As conferências de fichas, do ledger e de recompra única vêm antes dela e passaram.
- **A causa é o tempo real no teste:** ele espera em passos de 10 ms do relógio da máquina e só então solta a mesa. Em 4 rodadas, a mesma semente 3 aceitou de 1 a 6 recompras. O #191 não toca esse caminho.
- **Correção sugerida:** no fim do sorteio, sem falhas nem travas, fazer uma recompra repetida com o mesmo `commandId` e contar uma aplicação só. A não-vacuidade deixa de depender do sorteio.

## 8. Pendências

| # | O quê | Severidade | Dono | Situação |
|---|---|---|---|---|
| P-432 | SEC-R185-01: `DELETE` do `hand_history` sem limite de idade | Baixo | BE | conferida; fecha no merge do #191 |
| P-433 | teste do `SystemClock` instável | Info | BE / QA | conferida; fecha no merge do #191 |
| P-418 | SEC-R187-01 e SEC-R187-02: linha pulada no crash recovery | Baixo | BE | conferida; fecha no merge do #192 |
| P-417 | anúncio recusado a quem tem escrow órfão | Info | BE | conferida; fecha no merge do #192 |
| P-437 | SEC-R192-01: fim de mão ainda executando no boot | **Baixo** | BE | aberta pelo #192; severidade definida aqui; não bloqueia o release |
| P-447 | `SEC_R176_random_stalls_…` instável por tempo real | **Info** | Security / QA | causa confirmada aqui; só o teste, não bloqueia o release |

P-452 a P-456 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-155 | Revisão do #191 e do #192: os dois aprovados, sem veto; P-437 reproduzida e classificada como Baixo (SEC-R192-01); `04` A2.3, A5, A6 e A7.3; testes `Review191SecurityTests` e `Review192SecurityTests` | Security & Anti-Cheat |
