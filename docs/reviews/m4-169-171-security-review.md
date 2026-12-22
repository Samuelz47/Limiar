# Revisão de segurança: #169 (alerta e monitor da INV-02) e #171 (testes de vazamento e de espera), antes do merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · **Data:** 2026-12-22 · **Decisão:** D-134
**SHAs revisados:** #169 em `5f7b897` e #171 em `8cddb06`, sobre a `main` em `654695e`. Commit novo em qualquer um dos dois pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #169 | P-337: texto do 4404 "ledger não conferido" do encerramento; P-338: saída 2 do monitor sem o log | o diff inteiro (6 arquivos), o `integrity-watch.sh` inteiro e o encerramento da mesa suspensa no `Matchmaker` |
| #171 | P-339: vazamento para quem espera a mão; P-333 e P-332: esperas dos testes | o diff inteiro (6 arquivos, só `backend/tests`), o `Projector` e o `FrameChecks` inteiros, a quarentena e a retenção no `Matchmaker` |

**Critérios:** `m4-164-165-security-review.md` §2.2 e §3.4; regras de ouro 3, 5 e 6; `04` A2, A6, A7 e B2.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio / Baixo | **0** | — |
| Info | **2** | §2.2 (aceita) e §3.3 (resolvida neste PR) |

| PR | Veredito |
|---|---|
| **#169** | **Aprovado.** SEC-R164-01 e SEC-R165-01 resolvidas. Nenhuma ficha, leitura ou repetição mudou |
| **#171** | **Aprovado.** SEC-R167-01 resolvida: o teste novo falha com o vazamento. Nenhuma asserção ficou mais fraca |

**Veto:** nenhum. **Condição para o merge:** nenhuma; o CI está verde nos dois SHAs. **Ordem:** #169 e #171, em qualquer ordem entre si, e depois este PR, porque o `04` daqui descreve os dois.

**`AGENTS.md` §7.6:** nenhum dos dois conta como ocorrência (nada Médio ou maior).

## 2. #169: alerta e monitor

### 2.1 Os pontos conferidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Fichas, leituras e repetições | **Nada muda.** No servidor, só a frase do alerta | diff |
| O texto novo leva à conta certa? | **Sim.** Aponta para "Conferir a mesa à mão" (`04` A7.3) e avisa que o 4404 de assento sem escrow não está no ledger | leitura |
| O monitor ainda pega o alerta? | **Sim.** Ele procura o EventId, que não mudou | leitura |
| "Nenhum número no alerta" ficou mais fraco? | **Não.** A exceção é só o trecho exato `04 A7.3` | leitura |
| Sai 2 sempre que o log não foi lido | **Sim**, com alerta novo, com reenvio aceito e com reenvio recusado | teste do script; mutações |
| Continua saindo 1 quando o log foi lido e há alerta | **Sim**, também com a api fora do ar ou o disco cheio | mutações |
| Tabela do deploy, `infra/README.md` e `03` §7 | **Batem com o script** | leitura |

### 2.2 Info, aceita: "nem todo alerta anterior dela se desconta"
A regra do `04` A7.3 manda descontar só o que **já foi ajustado** à mão. A frase entre parênteses pode sugerir que os outros alertas se descontam mesmo sem ajuste. O alerta manda seguir a regra, e ela é clara, então não peço mudança. Se alguém mexer nessa linha, basta tirar o parêntese.

## 3. #171: testes

### 3.1 O teste da P-339 prova o que diz?

| Mutação no `Projector` | Testes antigos de `ProjectionLeakTests` | Teste novo |
|---|---|---|
| Quem espera recebe as cartas do primeiro assento da mão | passam (12 de 12) | **falha** |
| Quem espera recebe as cartas do último assento, ou as do vizinho | passam | **falha** |
| Quem espera recebe lista vazia no lugar de `null` | passam | **falha** |
| O frame público leva cartas | falham | **falha** |
| Quem está na mão recebe as cartas do vizinho | falham | **falha** |

**Sim.** O caso coberto é o único que existe: quem senta no meio de uma mão fica `Waiting` e vira `Active` no fim dela, então só quem está `SittingOut` está sentado e fora da mão quando as cartas saem.

### 3.2 As esperas novas escondem alguma falha?

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Asserções | **Nenhuma removida nem afrouxada.** O diff só acrescenta esperas e testes | diff |
| `Captura_A` (P-333) | **Igual.** Um frame depois do `SessionReplaced`, ou a falta dele, derruba o teste antes e depois do PR | 2 mutações na conexão, nos dois |
| `MatchmakerHarness` (P-332) | **Não esconde bug.** 6 de 7 mutações na quarentena e na retenção são pegas **pelos mesmos testes** com o harness antigo e com o novo; a sétima passa nos dois (§3.3) | 81 testes com o antigo e 83 com o novo, por mutação |
| Chamada que nunca responde | O teste falha em 20 s, com a contagem | leitura |
| Decoradores da carteira e do escrow | Repassam todos os métodos das duas interfaces | leitura |
| `AppHost.AnyMemberBehind` | A mesma condição de antes, só extraída | leitura |

Os dois testes do harness falham sem a espera nova. Eles não provam a **ordem** interna da contagem (tirar a chamada da conta antes de acordar quem esperava também passa). Isso só poderia trazer de volta a instabilidade, não esconder um erro.

### 3.3 Info, resolvida aqui: a chave da quarentena não tinha teste
Fazendo a quarentena repetir o cash-out com uma chave **nova**, nenhum teste que rodei falhava, com o harness antigo ou com o novo. A lacuna é anterior ao #171, e o código está certo. Mesmo com o erro, ninguém receberia em dobro, porque o primeiro cash-out já tirou o escrow. Mas a chave é a primeira proteção (regra de ouro 5), e agora tem teste: `Review171SecurityTests`.

## 4. Mutações

| Alvo | Mutações | Pegas |
|---|---|---|
| #169, `integrity-watch.sh` (saída final) | 4 | 4 |
| #171, `Projector` | 6 | 6 |
| #171, conexão substituída | 2 | 2 |
| #171, quarentena e retenção | 7 | 6 pelos testes do PR e 1 só pelo teste novo desta revisão |

## 5. Spec (`04`)

- **A7.3 e A7.4:** saem o aviso do texto errado (P-337) e a exceção da saída 1 (P-338).
- **A6, reação à INV-02:** P-337 e P-338 conferidas. Segue **desmarcado** (falta a P-190); a evidência deve sair com o monitor do #169.
- **B2, PROJ-01:** cita quem está sentado e espera a próxima mão.

## 6. Testes e evidência

- **Prévia do merge** (#169 + #171 sobre a `main`), sem conflito: `dotnet build -c Release` com 0 avisos e 0 erros; 1.257 testes verdes (Server 801, Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14), com PostgreSQL real.
- **`test-integrity-watch.sh`** verde no `5f7b897`.
- **Esta branch:** 799 testes do servidor verdes. O teste novo passa na `main` de hoje e com os dois PRs juntos.
- **Repetição dos testes tocados pelo #171** (`FrameCaptureTests`, `MatchmakerHarnessTests`, `ProjectionLeakTests`): 9 rodadas, 3 por vez, sem falha.

**Não verificado:**
- **VPS:** nada rodou lá.
- **Repetições do QA no #171:** o corpo do PR ainda não trazia o número quando fechei esta revisão.

## 7. Pendências

| # | O quê | Situação |
|---|---|---|
| P-337, P-338 | texto do alerta e saída do monitor | **conferidas pelo Security**; fecham no merge do #169 |
| P-339, P-333, P-332 | testes de vazamento e de espera | **conferidas pelo Security**; fecham no merge do #171 |

Nenhuma pendência nova. P-357 a P-361 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-22 | D-134 | Revisão antes do merge do #169 e do #171: os dois aprovados, sem veto e sem pendência nova; `04` A6, A7.3, A7.4 e B2; teste `Review171SecurityTests` | Security & Anti-Cheat |
