# Revisão de segurança: #196 (crash recovery espera o fim de mão em andamento) e testes da recompra (P-143, P-447)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-23 · **Decisão:** D-160
**SHAs revisados:** #196 em `6e9fe34` e o PR dos testes da recompra (P-143 e P-447) em `b7d1e64`. Commit novo em qualquer um pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #196 | P-437 (SEC-R192-01): o boot espera as escritas que o processo morto deixou em andamento no escrow | o diff inteiro, o `LedgerService`, o `EscrowRecoveryService`, `grants.sql` e o healthcheck do compose |
| testes da recompra | P-143: teste da recompra incerta de bot; P-447: teste que dependia do tempo real | o diff inteiro e, no `Matchmaker`, a recompra, a retenção do assento e a gravação do fim de mão |

**Critérios:** regras de ouro 4, 5 e 6; `04` A4, A6 e A7; `03` §5.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio / Baixo | **0** | — |
| Info | **1** | SEC-R196-01: o resíduo do `03` §5, **aceito**, sem pendência |

| PR | Veredito |
|---|---|
| **#196** | **Aprovado.** Um fim de mão que o banco ainda executava entra inteiro ou fica inteiro de fora |
| **PR dos testes da recompra** | **Aprovado.** Só testes, e nenhuma conferência de fichas foi afrouxada |

**Veto:** nenhum. **Condição para o merge:** nenhuma. **Ordem:** #196 antes deste PR, porque os testes daqui só compilam com ele.

**`AGENTS.md` §7.6:** o PR dos testes da recompra (Sonnet 5.6 · high) não conta como ocorrência, porque não teve finding.

## 2. #196: espera antes da listagem

| Afirmação do autor | Conclusão | Como foi conferido |
|---|---|---|
| A espera vem antes de toda listagem | certo, e a ordem importa: com ela trocada, um 4404 real se perde | teste à mão com a ordem trocada (§5) |
| O `ROLLBACK` não grava nada e não vaza nada | certo | teste do PR com pool de uma conexão; mutação |
| O `lock_timeout` é local | certo. Trocá-lo só para "de sessão" não muda nada, porque o `ROLLBACK` o desfaz; com `COMMIT`, vaza, e o teste do PR acusa | mutação |
| Vencido o prazo, o boot registra e segue | certo **até precisar da linha presa**: ali a devolução também vence e a partida cai, como antes do #196. O boot seguinte termina a mesa e dá o 4404 exato, uma vez | teste novo |
| O `limiar_app` executa o `LOCK` com os grants atuais | certo, sem migração | teste do PR com `roles.sql` e `grants.sql` reais |
| `SEC_R192_01_*` invertido sem afrouxar | certo: as conferências de saldo, alerta e fichas continuam, e entrou a de escrow vazio | leitura do diff; execução |

| Outros pontos | Conclusão | Como foi conferido |
|---|---|---|
| Escritas de todos os tipos em andamento | cada mesa sai por uma mão só: a nova inteira ou, se o banco abortou a gravação, a antiga inteira. O boot paga tudo, e o 4404 só leva a perda real | sorteio novo: 8 mesas por semente, 4 sementes |
| Deadlock com as escritas que ele espera | não há: o PostgreSQL desfaz o ciclo pela ordem da fila | teste novo |
| Backup ou outra leitura no meio | não atrasa o boot | teste novo |
| `VACUUM` ou `ANALYZE` manual na tabela | segura a espera, no máximo até o prazo, e o `Warning` o chamaria de escrita | leitura (modos de trava do PostgreSQL) |
| Healthcheck do deploy | a espera soma 5 s ao boot, 10 s se o banco não responder; o compose só dá a api por doente depois de cerca de 50 s | leitura |

## 3. SEC-R196-01 — Info, aceito: o que ainda pode misturar duas mãos

Os dois casos do `03` §5 foram **reproduzidos** no PostgreSQL 17:
- **(a)** o `UPDATE` do fim de mão passa dos 5 s;
- **(b)** o `UPDATE` só começa depois de solta a trava. No teste, ele chega durante a espera e entra na fila atrás dela.

Nos dois, um assento sai pelo stack antigo e o outro pelo novo. O 4404 traz a diferença exata, positiva ou negativa (±300 no teste), e nada além dela muda.

**Por que Info, e não Baixo como a P-437:** antes, bastava a gravação estar executando quando o boot pagava. Agora, o banco tem de ficar mais de 5 s parado bem na queda da api, ou receber a escrita e só começá-la depois da espera. A diferença é de no máximo o que a mão moveu, sempre sai no alerta, e ninguém de fora provoca isso.

**A alternativa não compensa:** pagar a mesa inteira numa transação fecharia os dois casos, mas troca a regra de um escrow por transação e cria deadlock com o próprio `UPDATE`, em troca de um caso já alertado. Se um 4404 desses aparecer em produção, a decisão é refeita.

**Para o operador:** a chave `crash:` leva a mão paga. Mãos diferentes na mesma mesa são o sinal da mistura (`04` A7.3, regra 4).

## 4. Testes da recompra (P-143 e P-447)

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Conservação, ledger e recompra única no `Review176SecurityTests` | **nada afrouxado**: são as mesmas asserções, depois do sorteio **e** da recompra final | leitura do diff |
| A asserção que saiu ("alguma recompra aceita no sorteio") | trocada por uma mais forte: a recompra final e a repetição dela respondem "ok", com um débito só no ledger e uma aplicação só na mesa | leitura; mutação |
| A não-vacuidade não depende mais do tempo real | certo para a recompra: sem as duas proteções contra a repetição, as 6 execuções falham na recompra final | mutação |
| O que ainda depende do sorteio | "alguma mesa não respondeu no prazo e alguma chamada à carteira falhou". Mínimo de 7 e de 15 em 18 execuções, 12 delas com a CPU carregada: folga suficiente | medição |
| O teste do bot acusa o defeito | sim, em memória e no PostgreSQL | 5 mutações (§5) |
| A semente escolhida (27) | se a partida mudar, o teste falha em vez de passar vazio | leitura das asserções |

## 5. Mutações

| PR | Mutação | Pega por |
|---|---|---|
| #196 | sem o `LOCK`; com um modo de trava que não espera escrita | testes do PR e desta revisão |
| #196 | prazo vencido derruba a partida | testes do PR e desta revisão |
| #196 | cancelar a partida conta como prazo vencido | teste do PR |
| #196 | `COMMIT` no lugar do `ROLLBACK` | testes da P-256; com o `lock_timeout` de sessão, também o do PR |
| #196 | sem o `lock_timeout` | nenhum. Inócua: o teto do cliente ainda encerra a espera, em 10 s |
| #196 | esperar **depois** da primeira listagem | **nenhum teste do repositório**. À mão, o 4404 de 100 fichas se perdeu. Precisa de um buy-in em voo e da resposta do último `COMMIT` perdida no mesmo boot, então não pedi teste |
| testes da recompra | o bot retido pede outra recompra; débito sem resposta tratado como recusa; a mesa recebe as fichas do débito incerto; chave sem o número da mão | teste do bot, nos 4 casos |
| testes da recompra | o fim de mão grava por cima do escrow retido | teste do bot, com o débito gravado |
| testes da recompra | sem a consulta da chave **e** sem o tratamento do replay | recompra final do `Review176SecurityTests`, nas 6 execuções |
| testes da recompra | só sem o tratamento do replay | nenhum destes testes: a consulta da chave ainda cobre o caso |

## 6. Spec (`04`)

- **A7.3, regra 4:** a P-437 deixa de ser causa em aberto do 4404 negativo; entram os dois casos que restam e como reconhecê-los.
- **A6:** nenhum item marcado.

## 7. Testes e evidência

- **Combinação `main` (`e84a6ff`) + #196 + `b7d1e64` + os testes daqui:** build sem avisos e 1.522 testes verdes localmente, nenhum pulado, com PostgreSQL 17 real.
- **CI** verde no #196 (`6e9fe34`); o do PR dos testes da recompra ainda não foi visto, porque ele não estava aberto. A revisão foi feita na branch `fix/p143-p447-testes-recompra`.
- **Testes desta revisão:** `Review196SecurityTests` (11).

**Não verificado:** nada rodou em VPS, staging nem produção. O #195 (app) não faz parte desta revisão nem da combinação.

## 8. Pendências

| # | O quê | Severidade | Dono | Situação |
|---|---|---|---|---|
| P-437 | SEC-R192-01: fim de mão ainda executando no boot | Baixo | BE | conferida; fecha no merge do #196 |
| P-143 | recompra incerta de bot sem teste próprio | Baixo | QA | conferida; fecha no merge do PR dos testes da recompra |
| P-447 | `SEC_R176_random_stalls_…` instável por tempo real | Info | Security / QA | conferida; fecha no merge do PR dos testes da recompra |

P-472 a P-476 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-160 | Revisão do #196 e do PR dos testes da recompra: os dois aprovados, sem veto; resíduo do `03` §5 aceito como Info (SEC-R196-01); `04` A7.3, regra 4; testes `Review196SecurityTests` | Security & Anti-Cheat |
