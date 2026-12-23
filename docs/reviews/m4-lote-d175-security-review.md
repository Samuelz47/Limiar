# Revisão de segurança: lote D-175 (P-119, P-152/P-156, P-90, P-09/P-26)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-23 · **Decisão:** D-170
**SHAs revisados:** #208 em `2a6e09c` e em `ca0f050`. #210 em `93c7b5b` (falta conferir a correção do SEC-R210-01). #211 em `b5675a3`. #212 em revisão.

## #208: limpeza (P-09 e P-26)

**Veredito: aprovado** em `ca0f050`. Nenhuma correção exigida. A revisão foi feita em `2a6e09c`; a diferença até `ca0f050` é só o comentário do `BotSeed.cs`, conferida.

| Item | Conclusão | Como foi conferido |
|---|---|---|
| SEC-P09-01 | **Fechado no merge.** `BotSeed.Compute` exige o segredo e recusa menos de 32 bytes | teste do PR; mutação |
| SEC-P09-02 | **Fechado no merge dos dois PRs.** O `01` §9.1 (aqui) e o `04` A3 (PR da revisão) dizem o que o código faz | leitura dos dois textos e do código |
| SEC-P09-03 | **Fechado no merge.** Em Warning sai só `betting`, `reveal` ou `hit`; a intenção fica em Debug, desligado por padrão | teste do PR; mutação. A chamada dentro do `OnBotAct` só foi conferida por leitura: o fallback não é alcançável numa mesa real |
| SEC-T16-06 | **Fechado no merge.** Chave posicional, com `--help` ou como valor de opção pede a rotação e não é ecoada | teste do PR; ferramenta real; mutação |
| SEC-T16-07 | **Fechado no merge.** Espaço, aspas ou BOM nas pontas dão aviso, sem eco | teste do PR; ferramenta real, com os bytes do BOM no pipe; mutação |
| Segredo de teste com 32 zeros | aceito: o HMAC completa a chave com zeros, então as sementes esperadas não mudam. O servidor sorteia o dele no CSPRNG | valor fixo do teste; leitura |
| Bots iguais | relatório do simulador idêntico byte a byte ao da `main` (3.000 mãos, seed 42) | execução nas duas versões |

**SEC-R208-01, Info, aceito:** a chave colada com `--` na frente e com `=` no fim (`--<chave>=`) é recusada sem eco, mas sem o aviso de rotação, porque a ferramenta mede só o que vem depois do `=`. A chave que o `infra/README.md` manda gerar (`openssl rand -base64 48`) nunca termina em `=`.

## #210: relógio do aparelho errado no JWT (P-90)

**Veredito: aprovado com uma condição** em `93c7b5b`: corrigir o SEC-R210-01 antes do merge. Sem veto.

**SEC-R210-01, Baixo, a corrigir no PR: teste instável.** `503 com o relógio adiantado: 1 refresh em todo o backoff` estourou os 30 s em 2 de 5 execuções locais do arquivo. O teste termina com uma conexão em andamento, e o `tearDown` espera `hub.dispose()`. O `HubConnection.stop()` do `signalr_netcore` 1.4.4 nunca termina quando é chamado durante um `start()` que falha (60 de 60 tentativas, também na `main`). No app isso não prende nada: o `reconnectNow` não espera o `disconnect`, e ninguém chama `stop()` ou `dispose()` do hub.

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Tempestade de refresh | não acontece. Refresh desnecessário: no máximo 1 por abertura do app ou mudança do relógio | simulação sorteada, 4.000 sementes: relógio até 3 h errado para os dois lados, mudança com o app aberto, suspensão, rede fora, resposta perdida, hub e REST ao mesmo tempo |
| Só REST, sem hub, por 2 h | 7 ou 8 refreshes em quase todos os erros de relógio (−60 a +60 min). Entre +1 e +10 min sobe até 29, um a cada 4 min, longe do limite de 10/min por IP. Aceito: com o hub conectado, vale o relógio do servidor | varredura minuto a minuto |
| Reuso do refresh token | nenhum refresh aceito é reenviado e nunca há dois em voo. Resposta perdida na rede continua como antes (P-74) | a mesma simulação |
| Cliente preso | não. Com a rede de volta, conecta em até 6 tentativas de 10 s (o limite de 1 min depois de um `401` num par novo) | a mesma simulação |
| `401` como sinal | o servidor real responde `401` a JWT vencido, de outra chave ou ausente, e aceita o válido. Trocar o `JWT_KEY` passa a render um refresh por aparelho, em vez de esperar o vencimento | api local com JWTs fabricados |
| P-517: reconexão do pacote ligada | confirmada: sem política, o `HubConnection` usa a padrão. A lista vazia a desliga | leitura do pacote; testes do PR |
| Token no log | nenhum: o `onUnauthorized` só compara em memória | leitura |

Mutações na simulação: sem o descrédito do relógio e sem o `rejectAccess`, ela falha. O limite de 1 min é coberto pelo teste do PR.

## #211: ajuste manual de fichas e fila do anti-abuso (P-152 e P-156)

**Veredito: aprovado** em `b5675a3`. Nenhuma correção exigida.

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Repetir, desfazer, refazer | cada comando grava uma vez só; ajuste desfeito não volta com a mesma chave | testes do PR; teste novo |
| Pagar o mesmo pendente duas vezes | não acontece: o total ajustado nunca passou do pendente nem trocou de sinal | teste novo: 72 operações sorteadas, 6 ao mesmo tempo, com o servidor movendo as mesmas carteiras; pendente positivo e negativo |
| Conexão derrubada antes do COMMIT | nada gravado; repetir grava uma vez | teste novo |
| Valor errado, saldo negativo, conta de fora, mesa com escrow | recusados, nada gravado | testes do PR |
| Texto hostil nos parâmetros | é dado: não vira SQL nem comando do `psql` | teste novo |
| Papel `limiar_app` para o operador | **preferível ao `limiar_owner`**: não altera, apaga nem trunca o ledger, não desliga a trava e não edita `security_flags` | teste novo, 8 tentativas |
| Quem fez: servidor ou operador | dá para distinguir: o servidor nunca grava `admin_adjust` nem `manual_adjust`, e todo ajuste tem um registro com operador e motivo. O nome do operador é declarado, não provado | busca no código; teste novo |
| INV-02 | o servidor não conta o `admin_adjust`: a diferença dele não muda, não suspende mesa e pode repetir o 4404 com o mesmo valor. Quem zera é o pendente | teste do PR; leitura |
| `manual_adjust` e `flag_review` em `security_flags` (D-169) | **aceito.** Não entram nos jobs (a repetição é por `kind` e `subject`), na fila, em consulta existente nem em alerta | busca no código; teste novo |
| P-79: contribuição de quem abandonou a mão anulada | o roteiro segue o voto do Security (não devolver). Falta o voto do Game Designer | leitura |
| "Procedente" não suspende a conta | certo para a v1.0 (A5: sem ban automático); segue na P-509 | leitura |

**Info, aceitos, sem ação:**
- **SEC-R211-01:** os SQL não recusam outro papel; quem rodar como `limiar_owner` só fica registrado no campo `papel`. O roteiro manda usar `limiar_app`.
- **SEC-R211-02:** o §3 do roteiro diz que o servidor sempre soma no banco. Compra, login diário e anúncio gravam o saldo calculado, mas com a carteira travada (`FOR UPDATE`), então a conclusão vale.
- **Limite do desenho:** o pendente é da mesa. Um assento pago a mais e outro a menos no mesmo valor dão pendente 0, sem 4404. Registrado no `04` A7.3.
