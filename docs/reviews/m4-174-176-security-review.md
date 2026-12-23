# Revisão de segurança: #174 (`415` na loja) e #176 (limites de taxa, filas e espera do Matchmaker)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · **Data:** 2026-12-22 · **Decisão:** D-139
**SHAs revisados:** #174 em `14e57ab` e #176 em `1e7307b` (primeiro em `0dde2b6`; depois só a diferença, que corrige o SEC-R176-01). Commit novo no #176 pede nova conferência.

| PR | Entrega | O que foi lido |
|---|---|---|
| #174 | P-271 (SEC-R146-01): `415` para `charset` diferente de `utf-8` nas duas rotas `POST` da loja | o diff inteiro (2 arquivos), `Program.cs` e `AuthEndpoints` |
| #176 | P-03 (SEC-T12-03), P-08 (SEC-T8-04 e 05) e parte da P-14 (SEC-H40-03, SEC-H46-01 e 03) | o diff inteiro (35 arquivos), os caminhos de entrada, saída, recompra, estorno, quarentena, drain e encerramento do `Matchmaker`, e, no app, `HubClient`, `SignalRTransport`, `LifecycleController`, `CommandOutbox` e o código do `signalr_netcore` 1.4.4 |

O #174 foi mergeado (`a969da1`) durante a revisão, antes do veredito. O código que entrou é idêntico ao SHA revisado.

**Critérios:** regras de ouro 1, 5, 6 e 8; `04` A1, A4, A6 e A7; `03` §3.1, §3.3, §3.7, §4 e §5.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto | **0** | — |
| Médio | **1, corrigido no próprio #176** | SEC-R176-01 (P-377) |
| Baixo | **0** novos | a P-362, da sessão dona, fica confirmada como Baixo |
| Info | **3** | §3.5, aceitos, sem pendência |

| PR | Veredito |
|---|---|
| **#174** | **Aprovado.** SEC-R146-01 resolvido, sem finding |
| **#176** | **Aprovado**, em `1e7307b`. O SEC-R176-01, achado em `0dde2b6`, foi corrigido antes do merge. Nenhuma ficha é criada nem perdida, e os findings da P-03, da P-08 e o SEC-H40-03 estão resolvidos |

**Veto:** nenhum. **Condição para o merge:** nenhuma. **Ordem:** #176 e depois este PR.

**`AGENTS.md` §7.6:** o #174 (Sonnet 5.6 · low) não conta como ocorrência. O #176 já foi feito no Opus 5.6 · medium, então o Médio não devolve nenhuma linha.

## 2. #174: `415` na loja

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Ordem autenticação → limite → recusa → corpo | **Certa.** `401` sem sessão; 30 recusas `415` e depois `429`; o `415` sai sem o corpo ter chegado e sem `100 Continue` | bytes crus num socket, Kestrel real |
| `Content-Type` que o parser não aceita | **Não dá `500`.** Ele segue adiante e o ASP.NET responde `415` sem ler o corpo, como diz o comentário do código | 25 cabeçalhos por rota (malformado, repetido, vazio, com aspas, com escape, fora do ASCII, de 20 KB): só `400`, `415` ou `431` |
| Combinações que ninguém listou | **Nenhuma exceção** | 20.000 cabeçalhos sorteados, com semente fixa, direto no código das duas rotas |
| Log | **Nada do texto do cliente**, nem em escopo ou exceção | os mesmos 25 cabeçalhos, nos filtros de log de produção |
| Compra e idempotência | **Iguais.** A recusa não gasta a chave; 8 pedidos juntos com a mesma chave debitam uma vez; carteira e ledger batem | PostgreSQL real |
| App | manda `application/json; charset=utf-8`, aceito | leitura |

Os quatro testes `SEC_R174_*` falham na `main` anterior ao #174 e passam com ele. A linha do `03` §3.7 vem no #176 e bate com o código.

## 3. #176: limites, filas e Matchmaker

### 3.1 Fichas: a desistência cria ou perde alguma?

**Não.** A mesa e o Matchmaker disputam cada comando uma vez só. Se o Matchmaker ganha, a mesa descarta o comando quando chega a ele, e o débito volta pelo mesmo estorno que já existia.

| Caso | Resultado | Como foi conferido |
|---|---|---|
| Desiste da entrada depois do débito | estornada, ninguém senta quando a mesa volta | testes do PR, em memória e no PostgreSQL |
| Idem, com a carteira sem responder ao estorno | assento em quarentena; o buy-in volta **uma** vez, com e sem o commit perdido | teste novo, nos dois |
| Desiste da recompra com o estorno falhando | vira recompra incerta (D-075) e se acerta depois | teste do PR |
| Mesmo `commandId` depois da desistência | devolve a recusa gravada na chave, com a mesa presa ou não; nunca aplica | teste do PR; sorteio abaixo |
| Desiste da saída | o jogador continua sentado; a saída seguinte paga uma vez | teste do PR |
| A mesa já está aplicando quando o prazo vence | o Matchmaker espera e **não** estorna | teste novo, determinístico (o do PR era uma corrida) |
| Tudo misturado | fichas conservadas, `INV-01`, `INV-02` e `INV-02-LEDGER` sem violação, cada recompra aplicada no máximo uma vez, e só quando alguma resposta foi "ok" | teste novo: 60 pedidos por semente, com mesa que trava antes, durante e depois, e carteira que falha antes ou depois do commit. 23 sementes em memória e 5 no PostgreSQL |

### 3.2 Os outros pontos pedidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Mensagem interna descartada pela fila com teto | **Nunca.** O teto conta só pedido de cliente; a fila continua sem limite para o resto | leitura; teste do PR com a fila cheia |
| A idempotência reexecuta? | **Não.** No teto ela recusa o comando novo e não expulsa entrada viva. `RATE_LIMITED` só sai de recusas sem efeito, por isso pode ser esquecido | leitura dos caminhos que devolvem o código; mutações |
| Limites que zeram na reconexão | **Não zeram** | testes do PR |
| Jogador legítimo barrado atrás de NAT/CGNAT | **Não** no uso normal: 600 conexões por IP, e quem estoura o próprio limite não gasta o do IP | testes do PR; exceção no §3.5 |
| Estado por usuário e IP com teto | **Sim**, 20.000 chaves por limite, com varredura | leitura; teste do PR |
| `429` na conexão, visto do app | **Tenta de novo, com espera crescente** (até 10 s). Mostra "reconectando", não "sessão inválida", e o token não é descartado | leitura do app e do `signalr_netcore`: a conexão recusada lança antes de abrir. Não rodei o app |
| Fila cheia prende o jogador na mesa? | **Não.** `LeaveTable` vai pelo Matchmaker e não conta no teto da fila. Só é recusado por excesso do próprio usuário, por mesa sem resposta (pode repetir) ou pelo SEC-R176-01 | leitura |
| Dois aparelhos se alternando | **Sem laço.** O app substituído para e só volta por toque em `JOGAR AQUI`. 20 trocas seguidas cabem no limite; a recusada não derruba a conexão em uso | leitura; teste do PR |
| `SEC_H40_03_*` reescrito | **Correto.** Mantém as asserções que ainda valem (não chega ao hub, não gasta o limite de comandos, erro genérico, sem log) e troca só "não derruba" por "a 31ª fecha" | diff |
| Log 4109 | sem IP e no máximo uma linha por minuto e por chave | leitura; teste do PR |

### 3.3 SEC-R176-01 — Médio, corrigido — poucas contas travavam os comandos de todos
Descrição do que havia em `0dde2b6`:
- **Onde:** `CommandIdempotencyCache`, no teto total (`IdempotencyMaxTotal`, 50.000).
- **Cenário:** cada conta pode guardar 300 comandos por minuto, isto é, 5 por segundo, metade do limite de comandos dela. **167 contas** enchem o total com cerca de 835 mensagens pequenas por segundo. Elas nem precisam estar sentadas: um comando recusado também ocupa vaga.
- **Impacto:** todo comando **novo** de **qualquer** jogador é recusado com `RATE_LIMITED` enquanto o ataque durar: aposta, compra de carta, saída, recompra. Quem está na mão perde o turno por tempo e as fichas que já apostou, e depois é removido por AFK. No teste, a vítima teve **240 de 240** comandos recusados.
- **Por que Médio:** nenhuma ficha é criada e nada vaza, mas o jogo inteiro para. O custo é preparar as contas: são 3 guests por IP (ou por /64 de IPv6) a cada 24 h, então 56 redes num dia, ou uma só ao longo de 56 dias. Uma faixa IPv6 comum já tem /64 de sobra.
- **É novo neste PR:** antes, o mesmo volume só ocupava memória (cerca de 25 MB, pela estimativa do PR).
- **Correção (P-377, `1e7307b`):** cada usuário tem uma reserva de 100 comandos por minuto. Com a área comum (50.000) cheia, só quem ainda não usou a própria reserva guarda comando novo, numa área à parte de 100.000. O total nunca passa de 150.000 entradas, cerca de 40 MB pela medição da sessão dona, e a api tem limite de 900 MB. Entrada viva continua sem ser expulsa.

**Conferência da correção:** li a diferença inteira (4 arquivos). `SEC_R176_01_*` invertido, com os números de produção: a vítima, a 1 comando por segundo, tem **0 de 180** recusas contra 167 contas e também contra 1.000 contas no máximo do próprio limite, e o total respeita o teto. O `03` §3.3 bate com o código.

### 3.4 P-362 — Baixo, confirmado, pode ficar fora do release
Se a mesa trava **enquanto aplica** um comando, o laço do Matchmaker espera sem prazo, e ninguém entra, sai nem recompra em mesa nenhuma. Desistir ali criaria fichas, então esperar é o certo. Só um bug causa isso, porque aplicar é memória pura, sem I/O. Antes do #176 qualquer mesa lenta já fazia o mesmo, então o risco **diminuiu**. O teste novo fixa o comportamento.

Quando a P-362 for feita, sugiro um alerta: hoje, nesse estado, nada é logado e o `/health` continua `ok`.

### 3.5 Info, aceitos
- **Limite por IP num IP compartilhado:** cerca de 30 contas no mesmo IP conseguem gastar as 600 conexões e atrasar quem divide aquele IP. O efeito fica nesse IP, não derruba quem já está conectado, e o app volta sozinho.
- **Token roubado:** quem tem o access token pode gastar as conexões do dono e atrasar a volta dele, até o token vencer (15 min). Antes já podia derrubá-lo em laço.

- **Idempotência com contas demais:** a correção encarece o ataque, não o torna impossível. Para recusar todos de novo seriam precisas perto de 1.170 contas ativas ao mesmo tempo (167 com 300 comandos e 1.000 com 100), mais que a meta de 1.000 conexões do servidor. Nesse tamanho já é ataque de volume contra a VPS.

## 4. Mutações no #176

Feitas em `0dde2b6`; a correção não tocou nesses trechos, exceto o teto da idempotência, que ganhou testes próprios.

| Mutação | Pega por |
|---|---|
| A mesa aplica um comando cancelado | testes do PR e desta revisão |
| Desiste com a mesa já aplicando | teste novo; no PR, só pela corrida |
| Recompra abandonada sem estorno | testes do PR e desta revisão |
| Entrada abandonada sem estorno | testes do PR e desta revisão |
| A idempotência expulsa entrada viva no teto | teste do PR |
| `RATE_LIMITED` fica guardado | teste do PR |
| Quem estourou o próprio limite gasta o do IP | teste do PR |
| A vaga da fila da mesa não volta | testes do PR |

## 5. Spec (`04`)

- **A4:** entram os limites de taxa e filas do hub.
- **A6:** sem item novo; o SEC-R176-01 foi corrigido antes do merge.

## 6. Testes e evidência

- **Prévia do merge** (`1e7307b` + `main` em `bef5a33` + esta branch): `dotnet build -c Release` sem avisos e 1.330 testes verdes (Server 874, Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14), com PostgreSQL real.
- **CI** verde nos SHAs revisados.
- **Os testes `SEC_R176_*` só compilam com o #176 na `main`.**

**Não verificado:**
- **Simulador de 10.000 mãos × 5 seeds:** não refiz; o PR não toca o motor nem os bots.
- **Teste de carga com os limites novos:** não foi refeito por ninguém (P-363).
- **App real e VPS:** nada rodou neles.

## 7. Pendências

| # | O quê | Severidade | Dono | Situação |
|---|---|---|---|---|
| P-377 | SEC-R176-01: teto total da idempotência recusava todos os jogadores | Médio | BE | **conferida**; fecha no merge do #176 |
| P-362 | mesa que trava enquanto aplica prende o laço do Matchmaker | Baixo | BE | severidade confirmada; fora do release |
| P-271 | `415` na loja | Info | BE | fechada no #174, conferida |
| P-03, P-08 | limites, filas e espera do Matchmaker | Médio / Baixo | BE | conferidas; fecham no merge do #176 |
| P-14 | SEC-H40-03, SEC-H46-01 e 03 | Info | BE | conferidos; resta o SEC-H46-02, na M4-T16 |

P-378 a P-386 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-22 | D-139 | Revisão do #174 (aprovado) e do #176 (aprovado; SEC-R176-01, P-377, corrigido antes do merge); `04` A4; testes `Review174SecurityTests` e `Review176SecurityTests` | Security & Anti-Cheat |
