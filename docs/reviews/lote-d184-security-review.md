# Revisão de segurança: lote D-184

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-24 · **Decisão:** D-179

## Resumo

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #222 | M4-T33, spec: conta salva na loja, recuperar e excluir | **Aprovado** | `6b83fb9` |
| #221 | M4-T36: alerta no Telegram e IP mascarado | **Aprovado** | `7ee57a0` |
| #220 | M4-T38, spec: compra de fichas | **Aprovado** | `7de1a11` |
| #225 | P-507 e P-510: consultas de economia (pedido do Orquestrador) | **Aprovado** | `734915f` |
| #223 | P-502 e P-173: voltar do Android e bloco de teste próprio | **Aprovado** | `652e757` |
| #226 | M4-T35: nomes na mesa | **Aprovado** | `f2e44ad` |
| #227 | M4-T37: Política, Termos, FAQ e formulário de dados (pedido do Orquestrador) | **Aprovado** | `301937a` |
| #229 | P-509: flag procedente | **Aprovado** | `786db38` |

**Veto:** nenhum.

| ID | Severidade | O que é | Situação |
|---|---|---|---|
| SEC-R222-01 | Médio | Vincular a loja só com o JWT dava acesso permanente à conta a quem copiasse o token | corrigido |
| SEC-R222-02 | Médio | A exclusão pela web aceitava fatos que qualquer adversário de mesa vê | corrigido |
| SEC-R222-03 | Baixo | Duas contas do mesmo celular voltavam a sentar juntas depois de uma ser recuperada em outro | corrigido |
| SEC-R222-04 | Baixo | Refresh gravado depois da marcação da exclusão | corrigido |
| SEC-R222-05 | Baixo | Excluir e recriar apagava a suspensão de compra | corrigido |
| SEC-R222-06 a 08 | Info | Formato do id da Apple, prova presa depois de um `503`, permissão das funções e lista de exclusões | corrigidos |
| SEC-R220-01 | Médio | Aviso de reembolso repetido com saldo 0 dobraria a dívida | corrigido |
| SEC-R220-02 | Médio | O aviso da loja não precisava ser autenticado nem reconsultado | corrigido |
| SEC-R220-03 a 07 | Baixo | Aparelho declarado pelo app, tamanho da chave, ordem das travas, sandbox na revisão da Apple, janela do sinal de repasse | corrigidos |
| SEC-R220-08 | Médio | Reembolso pago por fora da loja: a consulta seguinte, que ainda diria "paga", devolveria as fichas | corrigido |
| SEC-R220-09 | Baixo | A conta que recebeu as fichas repassadas não era revista na hora do reembolso | corrigido |
| SEC-R221-01 | Baixo | O passo de guardar o token podia jogá-lo no histórico do terminal | corrigido |
| SEC-R221-02 | Info | O texto do erro do Caddy ainda pode levar um IP | aceito |
| SEC-R221-03 | Info | `--chat-id` lista também estranhos que escreveram ao bot | corrigido (texto) |
| SEC-R223-01 | Baixo | O staging aceitava um bloco de produção no experimento | corrigido |
| SEC-R226-01 | Médio | Nome de bot nunca reaparecia, então reencontrar um nome provava que é humano | corrigido |
| SEC-R226-02 | Info | O nome reserva sai sem log | aceito |
| SEC-R227-01 a 03 | Baixo | Reembolso depois de excluir a conta, reembolso desfeito e cópia da hospedagem mais velha que a lista de excluídos | corrigidos |
| SEC-R229-01 | Baixo | O comando de suspender aceitaria uma flag de reembolso | corrigido |

**P-560, Alto para o release (disponibilidade), fora do lote:** achada pela sessão do #223 e confirmada aqui. O Google manda no SSV só o número final do bloco ([exemplo oficial](https://developers.google.com/admob/android/ssv): `2747237135`), e `AdsEndpoints.cs:178` compara o texto inteiro com `ca-app-pub-…/…`. Com a lista preenchida, como a produção exige, nenhum vídeo creditaria. Falha fechada: não cria ficha. As revisões anteriores do Security não viram, porque os testes usam o formato longo. Vai para `fix/p560`.

## #222: conta (spec)

Conferido por leitura contra o código atual (`AuthStore`, `grants.sql`, `03` §5):

| Ponto | Conclusão |
|---|---|
| Prova do Google | certa: troca do código com a credencial do servidor e confirmação de que o token é deste jogo |
| Prova da Apple | certa: endereço fixo conferido antes da rede, cadeia fixada, bundle da configuração. O hash da assinatura ainda depende da prova em iPhone (P-540) |
| Repetição da prova em memória | basta: 10 min cobrem a janela de 6 min; sobra só o reinício |
| Fichas | vincular, entrar e trocar não criam lançamento; a exclusão zera a conta por `account_deleted` |
| Travas | sem ciclo. A sessão da task achou um que a revisão não tinha visto: o refresh de hoje trava o token antes da conta |
| Funções do `limiar_owner` | aprovadas, em vez de dar `DELETE` ao `limiar_app` |
| Bônus com chave `signup:{userId}` e `signup_marks` | aprovado: a unicidade passa para a chave primária da marca |

O código vem noutro PR e precisa de revisão inteira.

## #220: compra de fichas (spec)

Conferido por leitura, com as contas dos exemplos refeitas.

- **Conservação:** certa. A dívida fica fora da soma e o ajuste de mesa também.
- **Reembolso** (decisão do PO): em até 7 dias, sempre, mesmo com ficha gasta; depois, só com fichas não gastas. Os sete exemplos fecham. O servidor retira as fichas antes de o PO devolver o dinheiro.
- **Risco aceito:** "compra em A, passa para B, pede reembolso". Com a trava do comprador novo, aprovada pelo PO, cabem no máximo 240.000 fichas no 1º dia e 1.680.000 em 7 dias, por conta e por aparelho; app adulterado, que troca os dois, escapa. Ficha não vira dinheiro pelo jogo, e há dívida, sinal, aviso imediato e chave de desligar a venda.
- **Acesso ao comando de reembolso** (decisão do Security): linha de comando na VPS, como `limiar_app`, nunca rota HTTP.
- **Fora desta revisão:** a parte legal da `politica-das-lojas.md`.

## #225: consultas de economia

O ajuste de mesa fora das fichas novas **não esconde ficha criada**; antes, escondia. Provado no PostgreSQL (`Review225SecurityTests`): 500 fichas criadas com o id de uma mesa, e 200 pagas além do pendente, aparecem na diferença. Limite que já existia: a falta de uma mesa e o excesso igual em outra se anulam no total, e só o diagnóstico por mesa mostra.

## #221: Telegram e IP no log

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Token fora de argv, log, saída, erro e pendente | certo | teste do PR; mutações: URL na linha de comando e token no log, pegas |
| Os 13 testes do Security que usavam o canal antigo | adaptados sem perder asserção e sem `Skip` | comparação um a um; as mesmas mutações são pegas também por eles |
| Guardar o token pelo README | certo depois da correção | colagem repetida no terminal que antes falhava |
| Só `2xx` com `"ok":true` é entrega | certo | mutação |
| Filtro do Caddy | nenhum `access_token` nem cabeçalho vazou; IP mascarado nos campos | `caddy:2.10-alpine` real, com erros de rede provocados |
| SEC-R221-02 | no envio cortado pelo cliente, o texto do erro (`msg`) leva o IP inteiro. Exige queda no meio do corpo, e os nossos envios são mínimos | o mesmo teste |

## #223: voltar do Android e anúncio de teste

`prod` e `dev` não mudaram. O bloco próprio só vale no staging, com aparelho de teste registrado antes do pedido, e se o registro falha não há anúncio. O teste novo falha sem a recusa do bloco de produção. **Limite aceito:** o app não sabe se roda no aparelho registrado; o APK é só do PO.

## #226: nomes na mesa

Os bots passaram a usar um elenco fixo de 300 nomes, derivado do segredo do servidor: o nome de um bot também reaparece, e nunca está em duas mesas ao mesmo tempo.

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Nome repetido na mesa | quem chega muda de número, seja de quem for o nome em uso: não revela bot | leitura |
| Nome fora do gerador (token de teste) | nunca vai para a mesa | teste do PR |
| Entrar e sair | nome estável, sem repetição, e nada fica de quem saiu | teste novo (`Review226SecurityTests`), que falha sem a liberação do nome |
| Projeção | 56 testes de nome, projeção, vazamento, captura e arquitetura verdes | execução |

**Aceito:** a frequência com que os nomes reaparecem não é idêntica; e, com mais de umas 100 mesas com bots, o elenco esgota e os extras voltam a ter nome único (aumentar o `RosterSize`).

## #227: textos legais

Conferidos contra o `03` §3.8 e o `02` §8: dados, prazos, exclusão, compra e IP nos logs. A parte jurídica está fora desta revisão. O §11 dos Termos (suspensão e contestação) bate com o roteiro da P-509; só pode ser publicado depois de o PO aprovar os prazos dela.

## #229: flag procedente

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Papel `limiar_owner` | aceito: só dois arquivos, conferidos no roteiro e no SQL; a api continua sem poder suspender | teste do PR; leitura |
| Suspender e reativar com o jogador renovando o acesso | sem trava, sem ficha mudada, no máximo uma chave viva | teste novo (`Review229SecurityTests`) |
| Texto hostil nos parâmetros | é dado, não vira SQL | teste novo |
| Reviver chave roubada | não acontece: chave morta por roubo ou rotação continua morta | teste do PR |

**P-565, Médio, condição de release:** depois do primeiro aviso de suspensão, o app descarta a chave e abre outra conta, então reativar não devolve o acesso. Uma punição por engano pode ser definitiva. **P-566, Baixo:** o acesso aberto dura até 15 min 30 s, e o mesmo aparelho abre conta nova, sem fichas.

## Teste instável corrigido

`SEC_R192_dead_commits_…`, do Security, derrubou o CI do #226 sem relação com ele. Dois buy-ins simultâneos do teste liam o último jogador da mesma lista e podiam pegar o mesmo usuário; o segundo era recusado e o teste esperava por ele até estourar. Falhou 1 vez em 200 localmente; abrindo a janela de propósito, falha 2 de 4 sem a correção e 0 de 4 com ela. Nenhuma asserção mudou, e a falha de uma operação agora aparece com o erro dela.

**Não verificado:** nada rodou em VPS, staging, produção, aparelho nem nas lojas. Os comandos do Traefik (#221) só foram lidos.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-24 | D-179 | Revisão do lote D-184 | Security & Anti-Cheat |
