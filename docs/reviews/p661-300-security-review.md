# Revisão do Security: comandos de suporte da compra (#300, P-661 e P-662)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-27 · **Decisão:** D-258 · **Resultado:** **aprovado, sem veto**. Nenhum achado Médio ou maior; os cinco que valiam correção foram corrigidos neste PR

| PR | Entrega | Veredito | SHA revisto |
|---|---|---|---|
| #300 | Compra devolvida que voltou a valer vira compra em dúvida (P-661); `compra creditar --trocar-de` troca a conta de um crédito manual (P-662) (D-255) | **Aprovado** | 1ª leitura em `c87fbf1`; `18cf530` só traz a `main` (#298 e #299); correções conferidas em `0c04ecd`; texto da D-259 em `620b789`. Depois dele só entraram documentos do Security |

A dívida da conta errada que já gastou é decisão do PO (D-259), registrada em `02` §8.6.3 depois da 1ª leitura. O texto bate com o código, que não mudou por causa dela.

## Achados

| ID | Sev. | Achado e cenário | Situação |
|---|---|---|---|
| SEC-R300-01 | Baixo | A A4 nova não acusa uma divergência que a da `main` acusa. Compra do app, nunca trocada, com um lançamento a mais no `ref_id` dela em outra conta: com essa conta viva, as duas acusam; depois de ela ser excluída, só a da `main` (1 linha contra 0). A linha `outra conta` pulava toda conta excluída, e só a troca justifica a exceção | fechado: a conta excluída só fica fora se a compra já trocou de conta ou perdeu a dela. Compra de conta excluída segue sem alarme falso |
| SEC-R300-02 | Baixo | Na P-661, a conta que apresentou a compra se perdia. Com a compra `voided`, o app de quem pagou recebe `finish: true` e finaliza, sem nada gravado. Quando a Apple desfaz a devolução, a dúvida nasce sem `apresentada por`, nenhum app reenvia a transação, e o ensaio manda "abrir o app nessa conta", o que não resolve. O PO decide sem o melhor sinal de quem pagou (SEC-R262-01) | fechado: grava também na `voided` da Apple sem conta, sem marca de aparelho e fora de teste. A finalizada antes desta versão continua sem o dado, e o aviso e o roteiro dizem isso |
| SEC-R300-03 | Info | Se é a consulta do próprio `creditar` que descobre a volta do dinheiro, o alerta 4802 sai depois, "foi paga e não creditada", com a compra já creditada | fechado: o crédito confirmado dá o alerta por enviado; o ensaio, não. Vale para toda compra em dúvida |
| SEC-R300-04 | Info | Nenhum teste prendia a ordem das travas das dívidas de troca: sem elas no `LockWithDebtsAsync`, tudo seguia verde, inclusive a minha corrida | fechado: teste determinístico, que falha sem a trava |
| SEC-R300-05 | Info | O roteiro manda avisar as duas pessoas e não dizia para não contar a uma quem é a outra | fechado |
| SEC-R300-06 (P-784) | Info | O app diz "abateram a dívida de um reembolso" também quando a dívida é de troca. O valor está certo; só o motivo está errado | pendência |
| SEC-R300-07 (P-785) | Info | Com a D-259, a regra vale para quem recebeu fichas por engano nosso, mas os Termos (§4) só falam em corrigir "erro técnico" e não dizem que o já gasto vira dívida nem que ela impede compra nova | pendência: uma frase nos Termos antes do release |

## Um crédito líquido por compra

Escrevi um gerador próprio de operações, com o papel `limiar_app` no PostgreSQL 17: troca (pela conta certa e por uma qualquer), `creditar`, app, reembolso da Apple e desfeito, `iniciar`, `concluir --por fora`, `desfazer`, login, mesa, gasto, `revisar`, prazos e exclusão de conta. Depois de cada passo, ou de cada lote de 16 operações simultâneas, confere: carteira = Σ ledger; o que cada compra pôs, menos o que tirou = pacote (ou zero, se devolvida) + dívidas; conservação do sistema; conta excluída zerada; e a A4 do arquivo, vazia.

| Rodada | Operações | Trocas feitas (com dívida) | Violações | Deadlocks |
|---|---|---|---|---|
| Em sequência, 3 sementes | 900 | 71 (11) | 0 | — |
| Em corrida, `c87fbf1` | 2.400 | 119 (26) | 0 | 0 |
| Em corrida, com as correções (`0c04ecd`) | 2.400 | 103 (23) | 0 | 0 |
| Api da `main` (`4ae6f5a`) sobre a migração nova, com trocas já feitas, em corrida | 2.400 | 182 (24) | 0 | 0 |

A→B→A e A→B→C entram em todas. A segunda troca só passa com a dívida da primeira paga.

## Função, trigger e papel da api

- `limiar_swap_manual_credit` é `SECURITY DEFINER` do `limiar_owner`, com `search_path` fixo. Só o dono e o `limiar_app` executam.
- **Api comprometida, tentado com o papel dela:** mover compra do app pela função, apagar a abertura ou a marca do aparelho, trocar ou tirar a conta direto, voltar a compra a "dúvida" e creditar outra conta, subir a dívida, dívida negativa ou maior que o pacote, conta inexistente ou nula. Tudo recusado.
- **O que ela consegue:** trocar um crédito manual sem lançar no ledger, inventando ou zerando a dívida. A A4 acusa os dois. Não é poder novo: ela já podia inserir uma compra com dívida e escrever a carteira.

## "Só crédito manual"

A ausência de abertura prova que foi o PO. Os caminhos conferidos:

| Caminho | Resultado |
|---|---|
| Compra aberta no app | `intent_id` e a marca do aparelho entram juntos na criação, e a api não tem `UPDATE` de nenhum dos dois |
| Purga de aberturas com 180 dias | Apaga a abertura, não o `intent_id` da compra (não há chave estrangeira) |
| Exclusão de conta | Tira a abertura **e** a conta juntas |
| Purga da marca do aparelho | Só alcança compra de conta excluída, que já não tem conta |
| Aviso atrasado, ou banco restaurado sem a abertura | A compra nasce sem conta e em dúvida; só o PO a credita |
| Oferta paga (`not_paid`) com abertura | Guarda a abertura e não troca |

No gerador, nenhuma compra da Apple com conta e sem abertura existiu sem o `creditar` registrado, e nenhuma compra do app trocou de conta.

## P-661

Compra de conta excluída, de teste e do Google não viram dúvida. O alerta sai uma vez. O `finish` passa a `false` na dúvida, como em toda dúvida (D-216): o app que já finalizou não perde nada, e o que ainda tem a transação a segura até o PO decidir. Conta `deleting` não volta atrás, então uma recusa gravada nesse estado não tira o direito de ninguém. Continua valendo o que foi aceito no #262: 180 dias depois da exclusão a marca do aparelho some, e a compra dessa conta pode aparecer como dúvida.

## Travas

Ordem da troca: transação da loja → `users` da conta certa → as duas carteiras, por id → compras, por id. Comparei com login, vídeo, loja, mesa, crash recovery, exclusão, `revisar`, prazos e ajuste manual: nenhum trava duas carteiras, nem carteira depois de compra. A trava em `users` que a chave estrangeira pede no fim não conflita com a da exclusão.

## Migração e volta de versão

- Só acrescenta. O teste de migração do #299 passa com ela no CI, e a compra que já existia não muda.
- **O limite declarado é aceitável.** Na versão anterior, a dívida da troca é cobrada pela função do banco, então está certa quando a versão nova volta. Nesse intervalo ela não aparece no app nem impede compra nova.
- Outro limite, só do comando: na versão anterior, `reembolso iniciar` de uma compra trocada conta os 7 dias do crédito antigo e não reconhece a chegada das fichas. Durante uma volta de versão, não reembolse por comando uma compra trocada.

## Auditoria e dado pessoal

- A A4 separada por conta não deixa a troca esconder erro: crédito sem lançamento, dívida zerada sem cobrança e troca sem ledger são acusados antes e depois de uma segunda troca. A exceção era a SEC-R300-01, já corrigida.
- Excluída a conta errada, `swapped_from` e a dívida somem; excluída a certa, a compra fica sem conta. O código da conta errada segue em `security_flags`, no registro do comando do PO, que já guarda o da conta creditada e é mantido por decisão anterior.
- A lista que sai da VPS leva só a conta certa. O log da api não recebe o código da conta errada nem o número da transação (teste do autor).

## Mutações

21 mutações em `c87fbf1`, só com os testes do autor: 17 pegas. Das outras quatro:

- aceitar compra com abertura só na função, ou só no trigger: a marca do aparelho ainda recusa, e tirar as duas proteções é pego;
- deixar a função aberta a todos: o `grants.sql` fecha;
- travar as compras sem as dívidas de troca: lacuna de teste, SEC-R300-04. A minha corrida também não a pega: quem prova essa ordem é o teste novo.

Em `0c04ecd`, 7 mutações nas correções, todas pegas: tirar a trava das dívidas de troca, não gravar quem apresentou, gravar também a de teste ou a de conta que saiu, deixar o 4802 devido, e a A4 frouxa ou com alarme falso.

## Prova e leitura

| Provado nesta revisão | Só lido |
|---|---|
| As rodadas acima; as tentativas com o papel da api; os dois cenários de achado Baixo e o do alerta; 204 testes de compra, papéis e exclusão em `c87fbf1` e 207 em `0c04ecd` | Ordem das travas contra os caminhos fora do gerador (vídeo, loja, ajuste manual); purga de aberturas com 180 dias e banco restaurado, na tabela do crédito manual |
| 28 mutações, listadas acima | Compra real, aviso real da Apple e aparelho: P-621 |

Item do A6: a faixa passa a IAP-34..57. Nenhum item marcado.
