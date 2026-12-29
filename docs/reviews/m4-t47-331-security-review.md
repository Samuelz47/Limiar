# Revisão do Security: abertura da M4-T47, parte do repositório (#331, D-284)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-29 · **Decisão:** D-285 · **Commit revisado:** `7b7c2e3` (`7b7c2e3ab8a0cc45607a783797e9a2d84b5957e9`)

| O quê | Resultado |
|---|---|
| #331 | **Aprovado com condições**, todas de operação. 0 Crítico, 0 Alto, 0 Médio, 2 Baixo, 2 Info |
| Mudança de código antes do merge | **Nenhuma** |
| MV-3 | O repositório fica pronto. Ela só se cumpre com a chave fora da VPS e os segredos fora do GitHub, conferidos na abertura |
| Antes de montar a produção | Corrigir a SEC-R331-01 e a 02. O PR delas serve de "próximo merge normal" do passo 9 |
| Montar a produção | O veto da D-268 continua até a conferência da MV-1 a MV-7 |

## Condições do merge

1. **Passos 1 a 3 feitos antes, nesta ordem.** No passo 3, a tabela do PR só confere o lado do GitHub. Conferir também na VPS: nenhuma conta aceita mais a chave da automação, e a regra que a deixava rodar o deploy como root sem senha também saiu.
2. **CI verde no commit que entra**, com os três `ci-*-ok`. Está verde em `7b7c2e3`. Commit novo pede CI novo e a leitura do que mudou.
3. **Nenhum outro merge entre o passo 1 e o 8.**

## Achados

| ID | Sev. | Achado e cenário | Correção | Quando | Pendência |
|---|---|---|---|---|---|
| SEC-R331-01 | Baixo | **`deploy.sh --continuar <commit>` à mão pula mais do que o PR diz.** Além do CI e da confirmação, pula o backup antes da migração, a trava de um deploy por vez e a conferência de que o commit existe. Provado num terminal, com a trava presa por outro processo e sem CI verde: um commit inventado (`aaaa…`) passou pela troca, saiu 0 e entrou no `no-ar` e no `no-ar-historico`. A produção confia nesse registro: pelo código, um commit de verdade anotado assim contaria como "rodou no staging". Já existia, e só quem é root e digita uma opção interna chega lá | Na 2ª fase, exigir a trava herdada (o fd 8 aberto) e a pasta no commit pedido. **Não quebra o passo 6**, como o PR temia: o script antigo já entrega o fd 8. Provado: antigo para novo e novo para novo sobem; à mão, recusa nos dois casos. Com teste | Depois do merge, **antes de montar a produção** | P-883 |
| SEC-R331-02 | Baixo | **O teste da MV-3 não roda no caso que ele vigia.** Um PR que só cria um workflow, ou só muda o `ci-ios.yml`, não está na lista do `ci-backend`: o `mudou` responde `roda=nao`, e o `ci-backend-ok` fica verde sem o teste. Provado com um workflow novo que usa SSH e segredo. Mesmo rodando, os dois testes não veem `toJSON(secrets)`, `secrets: inherit`, `scp` nem uma action local em `.github/actions`. Sem chave nem segredo, um workflow desses não chega à VPS: é a segunda barreira que falha, não a primeira | Pôr `.github/**` nas duas listas; reprovar a palavra `secrets` em qualquer forma, `scp`, `sftp` e `rsync`; ler também `.yaml` e `.github/actions` | Depois do merge, **antes de montar a produção** | P-895 |
| SEC-R331-03 | Info | **Commit novo com script que não carrega ainda prende o terminal.** A P-882 cobre o `deploy.sh` ausente ou sem permissão. Com o `deploy-comum.sh` ausente, ou erro de sintaxe no `deploy.sh`, o `exec` dá certo e o script morre antes de refazer o `trap`. Provado: sai 2, sem mensagem na tela e com o terminal sem `Ctrl+C`. Nenhum container é tocado. O `deploy-producao.sh` tem a mesma forma (lido). O CI pega antes | `bash -n` nos três scripts antes do `exec`, e `falhar` se um não passar. Provado: os dois casos passam a dizer que a api antiga segue no ar, e o terminal volta | Sem prazo | P-896 |
| SEC-R331-04 | Info | **Três frases do README a completar** (lido, menos a 2ª). (1) Uma cópia da hospedagem de antes da abertura traz de volta a chave da automação e o script que aceita rodar sem terminal; o texto só cita a MV-1. (2) "Um valor igual nos dois é recusado nos dois" vale para nomes, pastas e endereços; segredo, monitor e bot iguais só a produção recusa (provado). (3) Na cópia de antes da trava, o cron de exclusões de hora em hora pode mandar uma lista velha com a data de hoje antes do `migrate` | (1) Citar a MV-3 e tirar a chave de novo. (2) Dizer a diferença. (3) Parar os crons do staging antes do roteiro e religar no fim. Até lá, vale o que o README já manda: usar a lista mais nova gerada **antes** da restauração | Sem prazo | P-897 |

## O que foi pedido para olhar

**1. MV-3.** Nenhum dos quatro workflows que restam usa segredo, ambiente ou SSH, e todos têm só `contents: read`. No GitHub (só leitura) não há segredo de repositório, chave de deploy, webhook nem runner próprio; os segredos da VPS estão só no ambiente `staging`, e saem no passo 3. A `main` guarda o `deploy-staging.yml` até o passo 10, sem efeito: ele só dispara pela branch padrão. Repetir uma execução antiga pelo Actions ainda é possível, e o que a barra é a falta da chave e dos segredos, não a remoção do arquivo.

**2. Sequência da abertura.** Segura, e bate com a ordem do `03` §7.1. Simulei com os scripts da `staging` de hoje na VPS e os do PR no commit novo:

| Caso | Resultado |
|---|---|
| Tudo certo | Sobe, sai 0 e grava o registro. O passo 7 responde `RECUSADO` e 2 |
| CI ainda sem verde | Recusa, nada muda |
| Backup falha | Código e api antigos |
| Imagem não monta, monitor não lê o log, ou `$` no `.env` | Código novo na pasta, api antiga no ar. Com o `$` corrigido, repetir o comando conclui |
| Migração ou `smoke.sh` falha | Volta à imagem anterior. Depois do `smoke.sh`, repetir conclui |
| `git reset --hard` e PR de reversão | O script antigo volta, o `.env` fica igual, e o commit de reversão sobe à mão |
| Merge fora de hora, com o automático ainda ligado | Se ele chegar a disparar, troca o código e para antes dos containers. Repetir num terminal conclui |

O `reset` só serve **antes** da troca, como o PR diz.

**3. Recusa sem terminal.** Cumpre o que promete. `script`, `ssh -t` ou um cron que abra um pseudoterminal passam por ela, e a documentação já diz que o terminal barra engano, não ataque. O `--continuar` sem terminal para antes dos containers. A P-883 pode ficar para depois do merge, mas não para depois da produção.

**4. P-881.** Não abriu buraco nos valores conferidos. Valor próprio da produção repetido no staging, pasta dela dentro da do staging e IPs trocados continuam recusados no staging. Onde o staging agora se cala, a produção recusa. A exceção é uma linha `export` com espaço no `.env` da produção, que nenhum dos dois acusa: não faz dano, porque os scripts não leem essa forma, e o que o compose lê é conferido no resultado dele. Segredos iguais **nunca** foram recusados no staging, nem antes deste PR; a produção os recusa.

**5. P-880 e P-882.** Certas nos dois scripts. O terminal volta em sucesso, falha, recusa e `kill`; a sobra é a SEC-R331-03.

**6. P-807.** A ordem está certa: api parada, código, conferência, `migrate` (a trava passa a existir), exclusões, suspensões, liberação e só então a api. Provado: com a api parada o `deploy.sh` para sem tocar nela, e no fim, com ela no ar, o mesmo commit passa e entra no registro. O roteiro com banco de verdade eu só li.

**7. Testes.** Nenhum foi afrouxado. Saíram os do workflow e do `conferir-ci.sh`, que deixaram de existir; os outros passaram a rodar num terminal, com as mesmas conferências.

| Trecho desfeito | Falhas próprias |
|---|---|
| Recusa sem terminal, 1ª e 2ª fase | 2 (a 3ª do autor eu não separei) e 1 |
| `-ixon` | O do modo do terminal durante a troca, nos dois scripts. Os do congelamento só falham no Linux, onde não os rodei desfeitos |
| `ixon` na saída | 6 no staging e pelo menos 2 na produção |
| `execfail` | 4 no staging e 4 na produção |
| P-881; valor próprio da produção | 14; 8 |
| `$`; digest | 3; 2 |

**A falha local do autor existe igual na `staging`:** "staging: o terminal não o leva para a produção", pela mesma causa, o aviso do `docker compose` na primeira linha. No CI o teste passa.

**8. Texto público.** Nenhum IP público, segredo ou detalhe de acesso no diff, nos commits ou no corpo do PR. O README perde a linha que descrevia a chave.

## Prova e leitura

| Provado nesta revisão | Não testado, ou só pelo CI |
|---|---|
| Em Linux sem rede, no `7b7c2e3`: deploy 118, backup 532 e monitor 200, sem falha; conferência 180 de 181 (a falha acima) | `test-deploy-producao.sh` inteiro: só pelo CI, verde. Rodei à parte os blocos da P-880 (modo do terminal) e da P-882 |
| No macOS, com bash 5 e um substituto do `script`: a sequência da abertura, o `--continuar`, os scripts quebrados e os trechos desfeitos do deploy | O `Ctrl+S` com o Docker de verdade. No Linux, com docker falso, passa no teste do PR |
| Os workflows de prova contra os testes e contra o `mudou`, em Linux | A VPS, o `.env` real, a restauração com banco de verdade, a suíte .NET e as imagens (CI) |

O Docker da minha máquina parou no meio, por falta de disco, e por isso parte das provas rodou no macOS. Lá, a suíte do staging deu 116 de 118: uma falha vem do meu substituto do `script`, e a outra não investiguei; as duas passam no Linux e no CI. Nada foi corrigido, mergeado nem comentado no #331.
