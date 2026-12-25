# Revisão de segurança: lote D-206

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Início:** 2026-12-25 · **Decisão:** D-210

**Veto:** nenhum. Todos os achados Médios e Baixos foram corrigidos na própria branch e conferidos de novo. A revisão do código da M4-T39 (#246) vai num documento seguinte.

## Resumo

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #244 | M4-T39, etapa 1: spec da compra de fichas no servidor (`03` §3.9 e §5.2) | **Aprovado** (só a spec; o código terá revisão própria) | `a800e94` |
| #245 | P-581: ordem única das travas no ledger | **Aprovado** | `4131e12` |
| #246 | M4-T39, etapa 2: por ora, só a spec da D-211 | Spec **aprovada**; aguarda o código | `b6bd1c1` (spec) |
| #243 | M4-T34: conta no app, parte de auth | **Aprovado**; o iOS só por leitura | `f39c670` |

A aprovação vale para o SHA da tabela; commit depois dele pede nova conferência.

| ID | Severidade | O que é | Situação |
|---|---|---|---|
| SEC-R244-01 | Médio | A mesma abertura aceitava vários pagamentos, mesmo vencida: um app adulterado passaria pela dívida, pela suspensão e pela trava do comprador novo em silêncio | corrigido (credita, com flag e alerta; IAP-46) |
| SEC-R244-02 | Médio | A spec não dizia que o número gravado é o da resposta da loja, nem fixava uma chave de trava por loja: cabia crédito em dobro | corrigido (IAP-09) |
| SEC-R244-03 | Médio | O recibo do app entrava na URL da consulta sem limite de caracteres | corrigido (IAP-47) |
| SEC-R244-04 | Baixo | Limpeza das aberturas e abate da dívida travavam as mesmas compras em ordens diferentes: deadlock reproduzido em PostgreSQL 16 | corrigido (sem chave estrangeira; ordem de `id`; IAP-36) |
| SEC-R244-05 | Baixo | A marca que suspende compras era gravada depois do COMMIT e podia se perder | corrigido |
| SEC-R244-06 | Baixo | Recusa da nossa credencial podia virar "recibo inválido" para quem pagou | corrigido (IAP-40) |
| SEC-R244-07 | Baixo | Reavaliar SKU desconhecido contradizia as colunas imutáveis | corrigido (nada é gravado; `503` e alerta) |
| SEC-R244-08 | Baixo | Restaurar um backup devolveria fichas de reembolso pago fora da loja e religaria chaves | corrigido (venda desligada; lista de comandos; `compra conferir`) |
| SEC-R244-09 | Baixo | Loja que perdesse a configuração pararia de receber reembolsos sem aviso | corrigido (4809) |
| SEC-R244-10 | Baixo | Conferência da cadeia da Apple incompleta, e aviso não separado da transação assinada que todo aparelho tem | corrigido (IAP-34) |
| SEC-R244-11 | Baixo | Mudanças de estado sem conta e recusas dos comandos do PO não escritas | corrigido |
| SEC-R244-12 | Baixo | Staging e produção dividiriam os avisos da loja | corrigido (`03` §3.9.13) |
| SEC-R244-13 a 15 | Info | Reembolso de SKU retirado da tabela; alerta repetido na varredura; conferência da lista de comandos na restauração | escritos na spec (#246); conferir no código |
| SEC-R243-01 | Médio | Conta que já existia era vinculada sem toque ao perfil de jogos do aparelho, e o vínculo não se desfaz: o dono do perfil passaria a abri-la | corrigido (pergunta antes; nunca sem toque) |
| SEC-R243-02 | Baixo | Vincular, trocar ou excluir valia para a conta em uso quando o pedido saía da fila, não para a do toque | corrigido |
| SEC-R243-03 | Baixo | A nota de exclusão sem resposta não dizia de qual conta era | corrigido |
| SEC-R243-04 | Baixo | Activity do SDK do Play Games exportada, sem uso no app (P-633) | corrigido (removida; o build recusa outra) |
| SEC-R243-05 | Baixo | O SDK oferecia criar perfil do Play Games na abertura, fora do que a Política diz | corrigido |
| SEC-R243-06 | Baixo | Sem rede na renovação, o `SALVAR` sumia sem salvar nem avisar | corrigido |
| SEC-R245-01 | Baixo | Sem a ordenação dos assentos no fim de mão, os testes novos continuavam passando, porque o índice já lê em ordem | corrigido (caso sem índice) |

## #244: spec da compra de fichas

Lida inteira contra `02` §8, `03` §3.8 e §5 e a documentação da Apple e do Google (consultada em 2026-12-25). O DDL proposto foi executado num PostgreSQL 16 local, antes e depois da correção.

| Ponto | Conclusão |
|---|---|
| Crédito sem pagamento | Só a consulta à loja credita. Pendente, preço 0, oferta e teste fora da janela não creditam |
| Crédito em dobro | Estado mudado na transação do lançamento, chave `iap:{id}` e `UNIQUE` por loja e número, que sobrevive à exclusão |
| Conta errada | A conta sai do `intentId`, aleatório e preso no servidor. Quem envia recibo alheio só faz a compra ir para o dono, sem saber quem é |
| Avisos | Autenticidade conferida antes do banco; o aviso nunca muda ficha por si. Aviso repetido, velho ou fora de ordem não tem efeito |
| Reembolso e dívida | Débito, dívida e estado juntos; a carteira é travada antes das compras. No Google, reembolso é final |
| Travas | A compra entra no fim da ordem da §5 regra 5. Conferir de novo no código, contra o que a P-581 deixar |
| Privilégios | A api não apaga compra nem muda conta, SKU, fichas ou aparelho. A exclusão segue nas funções do dono |
| Idade | Vem do app e pode mentir; cumpre o dever de idade, não protege ficha (aceito pelo PO) |
| Cobertura | IAP-01 e IAP-06 a 33 têm desenho; IAP-34 a 47 são novos |

**O que só a loja real prova** está em `03` §3.9.14 (P-621), exigido antes do release.

**P-620:** o PO aprovou as três escolhas, com o apoio do Security. (a) Reembolso parcial da loja só avisa. (b) A compra recusada no Google espera os 3 dias, porque servidor que não devolve dinheiro sozinho dá menos poder a uma chave roubada. (c) Conta saindo não recebe; o app avisa antes de excluir se há compra pendente (M4-T40), porque na Apple o dinheiro não volta sozinho.

**P-638, decidida pelo PO (D-211):** no Google, o 2º pagamento da mesma abertura é recusado e o dinheiro volta em 3 dias. Spec conferida no #246: a carteira travada serializa os dois pagamentos, e um índice único parcial é a última barreira. O app pede uma abertura nova a cada compra (M4-T40).

## #245: ordem das travas (P-581)

| Ponto | Conclusão |
|---|---|
| Causa | Confirmada: o buy-in esperava o assento com a conta na mão, e o fim de mão travava os assentos na ordem da lista ou do plano |
| Ordem nova | Assento antes da conta no buy-in; assentos em ordem crescente no fim de mão. Lidas todas as operações do ledger, a exclusão, a loja, as recompensas, os anúncios, a limpeza e os SQL manuais: nenhuma espera um assento com a conta na mão |
| Janela forçada | Os testes do autor falham no código antigo com `40P01` (o ciclo de três e dois dos três planos) e passam no novo. A repetição do `P_137` não prova nada, e o autor diz isso |
| Carga do Security | 16 tarefas em 3 assentos, com a mesma chave 3 vezes ao mesmo tempo e uma exclusão no meio. Novo: 14.973 operações, 0 deadlocks, nenhum efeito duplo, ledger = carteiras = bancas. Antigo: 11.486 operações, 180 deadlocks |
| `Review196SecurityTests` (D-160) | Nada afrouxado. O arquivo antigo falha no código novo porque a mistura de duas mãos que ele forçava não acontece mais; as asserções de carteira, 4404, chaves e conservação são as mesmas |
| Compra de fichas (`03` §5.2 do #244) | Coerente: a compra entra depois da conta e nunca espera um assento. Conferir de novo no código |

## #243: conta no app, parte de auth

Lidos a sessão, o controlador, as rotas, o canal nativo, os manifestos e o código da activity exportada no SDK 22.1.0. Testes do Security no Flutter 3.50.4. **O iOS foi revisado só por leitura: nunca compilou (P-631).** Nada rodou em aparelho (P-630).

| Ponto | Conclusão |
|---|---|
| Refresh | Um pedido por vez, inclusive com vincular, trocar e excluir no meio; a resposta perdida da exclusão não vira conta nova |
| Canal nativo | Só a prova sai: o código de uso único no Android; no iOS, a assinatura e o id persistente. Nada do jogador é lido nem vai para log |
| Tokens e notas | No Keychain e no Keystore, sem backup; as notas locais só guardam o id da conta |
| Conta suspensa | `403` mantém os tokens e não cria outra conta; o `403` do perfil não bloqueia a conta em uso |
| Conflito | Os dois saldos vêm do servidor, com o aviso do que se perde; nada é somado |
| Ids do build | O release sem ids falha, e o guarda recusa os fictícios do CI. No release, os dois vão na linha de comando |
| **P-633** | **Decidida: remover.** A activity só reabre o app e encerra o processo; não expõe dado, mas qualquer app podia chamá-la |
| Política × SDK | Não batiam: o kit coleta uso e diagnóstico na abertura, também de quem recusa. Textos com o Orquestrador (P-632) |

**P-639 (nova, Baixo):** a v1.0 não desfaz um vínculo com o perfil errado. Decidir depois do lançamento se o atendimento faz isso à mão.

## P-623: id interno da compra no ledger da conta excluída

**Decisão do Security: aceita, com condições.** O `chip_ledger` não se edita, e trocar o id da compra na exclusão não cortaria a ligação, porque o valor e a data do lançamento casam com os da compra. O que fica é dado **pseudonimizado**, não anônimo: o número da transação leva ao comprador no console da loja.

1. A spec (`03` §3.9.10) e a Política de Privacidade dizem isso com clareza. A correção da Política entra na P-624, antes do release.
2. O comando do PO que acha uma compra de conta excluída mostra "conta excluída", nunca o id.
3. A ligação acaba quando o registro da compra é apagado, no prazo de `03` §3.8.7.
