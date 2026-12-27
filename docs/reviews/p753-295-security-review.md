# Revisão do Security: correções do deploy automático (#295, P-753 e P-754)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-27 · **Decisão:** D-251 · **Resultado:** **em andamento**. Sem veto na primeira leitura, nenhum achado Médio ou maior; três correções pedidas ao autor

| PR | Entrega | Veredito | SHA revisto |
|---|---|---|---|
| #295 | Correções da revisão D-246 (`p751-deploy-security-review.md`) no `deploy.sh`, no `pg_dump.sh` e nos workflows (D-250) | **Pendente** das correções abaixo | 1ª leitura em `f7a6b94`; correções ainda não conferidas |

A P-752 (aprovação manual) foi aceita como risco pelo PO (D-249) e não foi reaberta.

## Os achados da D-246

| ID | Situação | Como foi conferido |
|---|---|---|
| SEC-R282-02 (nomes curtos no git) | fechado | Tag `main` na origem e tag `origin/main` no clone. Voltar a qualquer um dos nomes curtos reprova o teste |
| SEC-R282-03 (migração sem backup) | fechado, **a partir do 2º deploy** | `pg_dump.sh` de verdade com a trava ocupada: espera e faz o próprio dump; no fim do prazo sai 1, e código, api e banco ficam como estavam. O cron segue saindo 0 |
| SEC-R282-04 (pasta e logs) | fechado | Pasta `700`, também a que já era `755`. A limpeza só alcança arquivo `api-*.log`, direto na pasta e com mais de 30 dias |
| SEC-R282-05 (botão sem CI e sem pausa) | fechado | Ver "O botão" |
| SEC-R282-06 (deploy bom perdido na fila) | fechado pela documentação | Ver "A fila" |
| SEC-R282-07 (actions por tag) | fechado no `ci-backend` | Os três SHAs, lidos com `git ls-remote` em `actions/*`, são os das versões do comentário |
| SEC-R282-08 (alerta no log público) | fechado | Log público igual com e sem alerta. O código de saída do monitor só vai para o log da VPS |
| SEC-R287-01 (PR empilhado) | fechado | O script do `mudou`, extraído dos três workflows: PR só de docs para a `main` não roda; para outra branch, roda; push, roda |

## Achados novos

| ID | Sev. | Achado e cenário | Situação |
|---|---|---|---|
| SEC-R295-01 | Baixo | As proteções dos workflows não tinham teste. Tirar do `if` do deploy a conferência do botão ou o `event == 'push'`, ou desfazer a regra do destino no `mudou`, deixava o CI verde. O `deploy-staging.yml` dispara o `ci-backend`, mas nenhum job olhava para ele | aberto: teste pedido neste PR |
| SEC-R295-02 | Info | O `conferir-ci.sh` lê a lista de caminhos do commit pedido. Se ela deixasse de citar o próprio `ci-backend.yml`, uma lista encolhida liberaria arquivo não testado (reproduzido). Exige merge na `main` | aberto: correção pedida neste PR |
| SEC-R295-03 | Baixo | Com a fila no job, a pausa `DEPLOY_STAGING` pode não segurar quem já espera: o `if` pode ser lido antes da fila, e a documentação não diz a ordem | aberto: aviso no README pedido neste PR |

## O botão (`conferir-ci.sh`)

A pergunta dele é "os arquivos que o `ci-backend` olha são iguais aos do último commit verde?". Isso resiste ao que foi tentado:

| Tentativa | Resultado |
|---|---|
| Topo que só mudou docs | passa, com razão |
| CI rodando, vermelho, ainda não criado ou pulado com `[skip ci]` | recusado |
| Execução de PR ou de fork | fora da consulta (`event=push`, `branch=main`) |
| Outro workflow com o mesmo nome | não conta: a consulta é pelo arquivo |
| Execução antiga, ou resposta atrasada do GitHub | só pode recusar: o conteúdo tem de ser igual |
| Paginação | usa só a execução verde mais recente |
| Só permissão mudada, arquivo oculto, arquivo movido para fora, `.gitattributes` escondendo a diferença | recusado |
| Lista em outro formato, GitHub sem resposta, commit fora do clone | recusado |
| Merge entre a conferência e o deploy | os dois usam o mesmo hash, e a VPS confere de novo que ele está na `main` |

**Deploy legítimo travado:** o botão recusa enquanto o último CI não ficar verde. Restam dois casos raros sem execução para repetir: `[skip ci]` e um push com mais de 3.000 arquivos. A saída é o próximo merge no `backend/` ou o roteiro "Atualizar", na VPS.

**Token:** só o job `botao` ganhou permissão, `contents: read` e `actions: read`. Ele não tem segredo nem ambiente. O job da chave segue com `permissions: {}`, sem checkout.

## A fila

`queue: max` existe na [sintaxe oficial](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax) e no [anúncio de maio de 2026](https://github.blog/changelog/2026-05-07-github-actions-concurrency-groups-now-allow-larger-queues): até 100 esperam sem se cancelar, e só não combina com `cancel-in-progress: true`. O `actionlint` 1.7.12 não a conhece. O leitor de workflows publicado pelo próprio GitHub (`@actions/workflow-parser` 0.3.62) aceita o arquivo, e recusa um valor ou uma chave inventada no mesmo lugar.

## Nada ficou mais fraco

- **Condição do `if`:** 14 casos no avaliador de expressões do GitHub (`@actions/expressions`), contra a versão da `main`. Só dois liberam: CI verde de push na `main`, e botão com a conferência aprovada, os dois sem pausa. Nenhum caso que era barrado passou a liberar.
- **Validação do commit, trava, ordem backup → código → migração e volta à versão anterior:** iguais, com os testes antigos verdes.

## Primeira atualização

Ensaiada com o `deploy.sh` e o `pg_dump.sh` da `main`, pasta `755` e um log de 40 dias: saiu 0, com o dump feito, o commit certo no ar, a pasta em `700` e o log velho apagado. **Nesse deploy o começo ainda é o do script antigo**, sem a espera do backup. Por isso, evite o merge perto das 04:17 no horário do cron da VPS.

## Prova e leitura

| Provado nesta revisão | Só lido, ou pela documentação |
|---|---|
| `test-deploy.sh` verde e 31 mutações nos scripts e workflows: 23 pegas e 8 não. Das 8, três são o SEC-R295-01, uma é a lista ilegível (teste pedido junto do SEC-R295-02) e quatro não mudam o resultado, porque outra barreira cobre | `queue: max` em execução real: dois merges seguidos |
| `conferir-ci.sh` contra a API de verdade: libera a `main` atual e recusa o commit deste PR | O caminho automático com o job `botao` pulado, no GitHub: só se vê no merge |
| `if`, `mudou`, SHAs das actions e primeira atualização, como descrito acima | Ordem entre o `if` e a fila |
| | Tudo o que está dentro da VPS |

Nada foi feito na VPS, nenhum deploy foi disparado e nenhuma configuração do GitHub mudou.

## O que o PO observa depois do merge

1. **Actions → `deploy-staging`:** `botao` **pulado**, `deploy` rodando e, no fim, `no ar: <commit>`. Se o `deploy` também aparecer pulado, avise o Orquestrador.
2. **Na VPS, como root:** `stat -c '%U %a' /var/lib/limiar-deploy` responde `root 700`.
3. **Run workflow na `main`:** `botao` diz `pode subir`, e o deploy diz `este commit já está no ar`.
4. **Nos próximos dois merges seguidos com `backend/` ou `infra/`:** o segundo espera, e nenhum aparece `Cancelled`.

## P-760

O `docs/04` foi corrigido sem marcar item: o MOB-08 em Swift roda no `ci-ios.yml`, e o log dele serve de saída do Xcode. Conferido na execução `52032351156` da `main`: `ageSignalTable()` passou e o build de release sem assinatura saiu. A prova em aparelho continua exigida (P-598, P-631).
