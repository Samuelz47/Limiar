# Revisão do Security: lote D-227

**Agente:** Security & Anti-Cheat · **Decisão:** D-230 · **Resultado:** nenhum veto e nenhum achado Médio, Alto ou Crítico. Os dois PRs estão aprovados, sem condição

O veredito vale só para o SHA da tabela. Commit depois dele pede nova conferência da diferença.

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #267 | `/admin` só local (P-690), ambiente errado com perfil de produção (P-694) e quem apresentou a compra em dúvida (P-695) | **Aprovado**, CI verde | `0f66813` |
| #268 | Contrato servidor–app sem conta de fichas no app (P-28, P-29, P-30, P-40, P-142, P-151) | **Aprovado**, CI verde | `2b98b88` |

**Ordem de merge:** os dois PRs juntos, porque o texto do `docs/03` do código do #267 (D-229) está no #268. Este PR vem depois deles.

## Achados

| ID | Sev. | Achado | Correção pedida |
|---|---|---|---|
| SEC-R267-01 (P-720) | Baixo | A Política §4.3 lista os dados da compra e não diz que gravamos a conta que **apresentou** uma compra em dúvida, que pode não ser a dona dela | Uma frase na §4.3, antes de publicar a Política |
| SEC-R267-02 (P-721) | Info | Com o ambiente escrito errado **e** sem banco, a api sobe com a carteira em memória. Conferido com `Prod`: o aviso sai no log, e o login de convidado e o `/dev/token` respondem `404`, então nenhum jogador entra | Aceito na v1.0 |
| SEC-R267-03 | Info | O #267 sozinho deixa o código à frente do `docs/03` | Os dois PRs entram juntos |
| SEC-R268-01 (P-740) | Info | O `04` ficou atrás do contrato: A2.3 diz que o erro tem "só `code` e texto genérico", e agora há `error.reason`; A7.2 não cita o aviso aos jogadores da mesa suspensa | O Security acerta as duas linhas depois do merge do #268 |

## Respostas pedidas

### #267

- **Trava de quem apresenta:** a ordem é chave da transação, conta que apresenta, conta dona, carteira e compra. As duas contas são travadas com `FOR SHARE`, que não briga consigo mesma, e a exclusão trava uma conta só. Não há ciclo.
- **`limiar_finalize_deletion` e trigger:** recriados a partir do texto anterior, só com o acréscimo. A função continua fechada a todos menos o `limiar_app`.
- **`UPDATE` nas três colunas novas:** o `limiar_app` consegue tirar a conta gravada, mas não trocá-la nem repô-la, e segue sem poder escrever `user_id`. O dado não credita nada: é um aviso para o PO.
- **Exclusão de conta:** **anonimiza**. A conta que apresentou vira nula na mesma transação da exclusão. A hora fica, e outra conta não ocupa o lugar. Conta que já está saindo não é gravada. A lista de exclusões reaplicada depois de um backup passa pela mesma função.
- **`/admin` em loopback:** drain, monitor e roteiros já chamam `127.0.0.1` de dentro do container, e continuam funcionando.

### #268

- **Campos novos:** todos vêm de fichas e ações, que já eram públicas. Nenhum depende de carta. `status` segue a mesma regra do assento.
- **`handCleared`:** um por mão, com o mesmo frame para todos, sem cartas e com `handId` nulo.
- **`halfPotTo` e `potTo`:** só no `Legal` de quem está no turno, e sempre dentro do mínimo e do máximo legais. A **fórmula** é regra de jogo nova (`01` §5.2.1): quem a aprova é o PO, no merge, e não o Security.
- **App da `main`:** ignora campo desconhecido, então os campos novos não o afetam. O `ServerNotice` `TABLE_SUSPENDED` tem `stateVersion` 0, e o app o descarta sem mexer na mesa. O jogador só vê o aviso quando o app passar a usá-lo.
- **Aviso da mesa suspensa:** só para as conexões dela, com texto genérico, sem gatilho nem valor. Saber dele no meio da mão não dá vantagem, porque o dinheiro volta pelo escrow já gravado.
- **`error.reason`:** lista fechada de dois valores, só na resposta a quem pediu a recompra.
- **P-50 (estouro da própria mão):** **confirmo a decisão, não entra.** O `04` A2.1 já deixa o dono somar as próprias cartas para exibir, e o app usa a soma só no tremor, no som e na vibração. Um sinal do servidor antes do showdown criaria um dado oculto novo para proteger, sem ganho. A P-50 pode sair.

## O que foi conferido

- **#267:**
  - Corrida própria de 40 rodadas com 18 operações juntas (contas cruzadas, crédito, reembolso, login, `revisar` e exclusão de uma ou das duas contas): nenhum deadlock, no máximo 1 crédito por compra, carteira igual ao ledger e nenhuma conta excluída no registro.
  - Api rodando em container (a imagem de runtime do projeto, com o binário publicado aqui): o drain e os contadores pelo comando do roteiro respondem; o host e um container vizinho recebem `404`, também com `X-Forwarded-For: 127.0.0.1`. `test-integrity-watch.sh` verde.
  - Seis mutações (trava, exclusão, trigger, só dúvida aberta, `/admin` e ambiente), todas pegas.
- **#268:**
  - Dois jogadores na mesma mesa pelo WebSocket real: 73 frames públicos idênticos byte a byte e 4 `handCleared`. Os atalhos apareceram em 26 turnos do próprio jogador e em nenhum frame do outro.
  - Violação real injetada, durante a mão e entre mãos: um aviso só, antes do `PlayerRemoved`, sem `Resync`.
  - Os 20 arquivos de frames gravados só ganharam os campos anunciados.
  - Seis mutações (fim da mão, teto do atalho, aposta devolvida, aviso a todas as mesas, sem aviso e valor que depende de carta), todas pegas.
- **Os dois PRs juntos, com este:** sem conflito de texto com a `main` em `e8d7cd1`. O backend dos dois PRs combinados passou em 2.024 testes, 0 falhas, inclusive os 205 do `Limiar.Engine.Tests`. Este PR só mexe em docs.

## Não provado

- Nada foi feito em VPS, loja ou banco reais, e nenhum ensaio saiu de localhost.
- `/admin` por `[::1]`: o container do ensaio não tem IPv6. Coberto só por teste.
- O app não foi rodado aqui. A tolerância do app da `main` foi conferida por leitura do código e pelo CI do #268, com os DTOs já regenerados.
- O `limiar.caddy` não foi validado com o Caddy; só os comentários mudaram.
