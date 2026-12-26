# Revisão de segurança: trava de restauração (#252)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-25 · **Decisão:** D-214

| PR | Entrega | Veredito | SHA |
|---|---|---|---|
| #252 | P-572: a api não abre num banco que voltou no tempo; P-634: texto do `03` §3.8.3 | Aprovado com condições, sem veto | `f631a67` |
| #252 | Reconferência, com as correções de SEC-R572-01 a 07 | **Aprovado**; 01 a 07 fechados | `a5b85ca` |

A aprovação vale para o SHA da tabela. As condições da primeira leitura eram SEC-R572-01 e SEC-R572-02. A reconferência achou SEC-R572-08 a 10, corrigidos depois na mesma branch pelo Backend & Engine Dev: **essas três correções não foram reconferidas pelo Security**.

| ID | Severidade | O que é | Correção |
|---|---|---|---|
| SEC-R572-01 | Médio (condição) | `restaurado` aceitava lista mais velha que o próprio banco: com a batida de 5 dias e a lista de 30 min antes dela, liberou com a conta excluída `active`. A reaplicação também não vencia: uma cópia tirada entre a reaplicação e a primeira batida voltava como "reaplicada" | A data da lista fica na marca e em `restore_releases`. Recusa lista anterior à batida, reaplicação de mais de 24 h e, além do pedido, lista mais nova fora da VPS que a reaplicada. Saída registrada: `--sem-lista-mais-nova`. `DeletionListTests` e `test-deletions.sh` |
| SEC-R572-02 | Médio (condição) | `parada` dava como conferido quando a lista mais nova era bem mais velha que a batida, porque a exportação já estava parada (batida de 5 dias, lista de 12) | Lista de mais de 2 h antes da batida não prova nada: recusa, e só `--sem-conferir` passa. `test-deletions.sh` e `03` §3.8.6, exemplo 8 |
| SEC-R572-03 | Baixo | Banco migrado e sem contas exportava lista vazia com a data de hoje, que virava "a mais nova" | Sem contas, nada sai, e o monitor recebe sucesso. O roteiro manda comparar o número de linhas das últimas listas. `DeletionListTests` e `test-deletions.sh` |
| SEC-R572-04 | Baixo | Liberar com a api em loop de reinício a abria antes de as suspensões serem refeitas; `ps --status running` só a via em 3 de 40 leituras | Liberação e reaplicação recusam com a api `running` ou `restarting`, e o aviso das suspensões sai antes de gravar. `test-deletions.sh` |
| SEC-R572-05 | Baixo | A imagem anterior da api não bate: em 1 h a exportação recusa com a api no ar | Parágrafo no `infra/README.md` (a volta é temporária, o monitor avisa, como liberar depois) e limite no `03` |
| SEC-R572-06 | Baixo | Banco com contas e sem a marca não tinha saída | A reaplicação recria a marca com data velha, e o caminho é `restaurado`; `parada` recusa. `DeletionListTests` |
| SEC-R572-07 | Info | `lists_checked` ambíguo; `parada --sem-conferir` liberava batida de 60 dias; dois limites não escritos | Coluna `forced` separada; regra dos 40 dias também no `parada`, sem saída; limites no `03` §3.8.6. `DeletionListTests` |
| SEC-R572-08 | Médio | Já estava na `main` (#240). Em lista grande, a checagem de formato do `reapply-deletions.sh` falhava aberta (`tail … \| grep -q` com `pipefail`): uma linha com `\!` executava comando no container do postgres, mesmo sem `--confirmar` | O arquivo é lido uma vez, conferido por contagem, e só o que foi conferido vai ao `psql`; erro de leitura recusa. A mesma checagem no `export-deletions.sh` também recusa em erro. Os outros scripts de `infra/backup` não têm o padrão. `test-deletions.sh`, com lista hostil de mais de 1 MB |
| SEC-R572-09 | Baixo | Banco restaurado sem nenhuma lista não tinha saída honesta | `restaurado --sem-lista-mais-nova` dispensa a reaplicação só sem lista na VPS e no destino, com a regra dos 40 dias, o aviso da venda e o registro. `DeletionListTests` e `test-deletions.sh` |
| SEC-R572-10 | Info | O `03` dizia menos do que as saídas explícitas dispensam; banco sem contas com listas anteriores dava sucesso ao monitor | Texto acertado; a lista mais nova é mostrada mesmo com a flag; o monitor recebe falha. `test-deletions.sh` |

**Falta para o release:** o ensaio no staging descrito no item do `04` A6.

**Conferência das correções (D-224, 2026-12-26):** as correções de SEC-R572-08 a 10 foram conferidas e **aprovadas** em `155c115`; resta o SEC-PRE-02 (Baixo, P-692). Ver `pre-checagem-release-security-review.md` §3.
