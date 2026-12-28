# Revisão do Security: correções antes de montar a produção (#327, D-281)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-28 · **Decisão:** D-282 · **Commit revisado:** `25591e3` (`25591e33e3cba35d6b850974eff18bd32f515110`)

| O quê | Resultado |
|---|---|
| #327 | **Aprovado**, com as duas condições de operação abaixo. 0 Crítico, 0 Alto, 0 Médio, 2 Baixo, 2 Info |
| Mudança de código antes do merge | **Nenhuma** |
| Findings das revisões do #320 e do #324 que ele leva | **Todos fechados** (tabela abaixo) |
| M4-T47 | Nenhum finding anterior do Security a segura mais no repositório. P-880 e P-881 entram no PR de abertura dela, que já muda o `deploy.sh`. O veto da D-268 a montar a produção continua até a conferência da MV-1 a MV-7 |

## Antes do merge

1. **CI verde no commit que entra**, com os três `ci-*-ok`. Está verde em `25591e3`. Commit novo pede CI novo e a leitura do que mudou.
2. **Ninguém mexendo na VPS na hora do merge**, porque ele dispara o deploy do staging. Só retomar depois de `no ar: <commit>`.
3. **Depois do deploy, só leitura:** rodar `/srv/limiar/infra/conferir-ambiente.sh`, que tem de responder `ok: Staging`. É a mesma conferência que os três crons do staging passam a fazer.

## Os findings anteriores

"Sem a correção" = desfiz só aquele trecho numa cópia e rodei o teste do PR.

| Finding | Pendência | Fechou? | Sem a correção |
|---|---|---|---|
| SEC-R324-01 (`Ctrl+C` no meio da troca) | P-855 | Sim | Falham os testes de `Ctrl+C` no drain e no smoke, nos dois scripts. Só sem o `stty`, falham os do staging (não rodei esse caso no da produção). Sem refazer o `trap` na 2ª fase, falha o de o terminal voltar, nos dois |
| SEC-R324-02 (aprovação que sobra) | P-856 | Sim | Sem o `$$`, a aprovação que sobrou sobe a versão, e 3 testes falham. Sem apagar antes da recusa, falham 4 |
| SEC-R324-05 (pastas do deploy no terminal ou no `.env`) | P-830 | Sim | Falha o teste das pastas do terminal. As do `.env` caem no caso da linha de baixo |
| SEC-R320-01 e 07 (staging com nome da produção; imagem e link equivalentes) | P-830 | Sim; restam escritas incomuns (SEC-R327-04) | Com a conferência antiga, falham 53 testes |
| SEC-R320-02 (segredos, monitores e bot repetidos) | P-831 | Sim | A mesma cópia acima falha também nestes casos |
| SEC-R320-03 (recusa calada nos crons) | P-832 | Sim. O `ALERT_HEARTBEAT_URL` obrigatório é regra do README, não do script: conferir na M4-T48 | Falham os 6 testes do aviso (3 scripts, 2 ambientes) |
| SEC-R320-04 (monitor sem o arquivo da conferência) | P-832 | Sim | Falha o teste próprio |
| SEC-R320-06 (`bash -x` mostra segredo) | P-832 | Sim | Falham os 2 testes do rastreio |
| SEC-R320-05 (rota vazia; comandos sem a conferência) | P-833 | Sim. Lido e coberto por teste de texto | Não desfiz |

## Achados novos

| ID | Sev. | Achado e cenário | Correção | Quando | Pendência |
|---|---|---|---|---|---|
| SEC-R327-01 | Baixo | **`Ctrl+S` ainda para o deploy no meio.** `deploy-comum.sh:61` desliga `Ctrl+C`, `Ctrl+\` e `Ctrl+Z`, mas não o `Ctrl+S`, que congela a tela. Provado num Linux (Ubuntu 24.04), com o `ate_o_fim` e o `diz` do PR: a linha seguinte do andamento fica presa, e nada mais roda até um `Ctrl+Q`. Se cair entre parar a api e subir a nova, o ambiente fica fora do ar enquanto a tela parece só parada. Já existia antes do PR, e nada se perde: o `Ctrl+Q` retoma. No macOS não se repete, porque lá a escrita não bloqueia | `stty -isig -ixon`, e religar os dois na saída. Provado na mesma prova: com `-ixon` o deploy segue. Um teste com `^S`. Até lá, dizer no README: tela parada, `Ctrl+Q` | PR de abertura da M4-T47 | P-880 |
| SEC-R327-02 | Baixo | **Um erro no `.env` da produção para o staging.** O staging recusa qualquer valor seu que apareça no `.env` da produção (`conferir-ambiente.sh:127-129`), sem ver de quem é o erro. Provado: com o `.env` do staging correto, uma linha `BACKUP_RCLONE_REMOTE=limiar-crypt:dumps` posta na produção fez o staging recusar com "é o da produção". Isso para o deploy, o backup, a lista de exclusões e o alerta de fichas do staging, e a mensagem aponta para o arquivo errado. Só há aviso se o staging tiver os três endereços de monitor | Quando o valor é o do staging por padrão (a lista que `_ca_conferir_env` já usa), quem está errada é a produção, e a conferência dela já recusa: no staging, não recusar. Com teste. Até lá, regra no passo 3 de "Montar a produção": a cada mudança no `.env` da produção, rodar a conferência **nos dois** clones | PR de abertura da M4-T47. Hoje não há dano: o clone da produção não existe | P-881 |
| SEC-R327-03 | Info | **O terminal pode ficar sem `Ctrl+C` num caso raro.** Se o `exec` da 2ª fase falhar (arquivo ausente ou sem permissão no commit novo), o bash sai sem rodar o `trap` de `EXIT`. Provado: `-isig` continua ligado. O README já dá a saída, `stty isig` | `shopt -s execfail` e, na linha depois do `exec`, `falhar` | Sem prazo | P-882 |
| SEC-R327-04 | Info | **Duas escritas incomuns ainda escapam no staging.** Provado: `P=limiar-prod` com `COMPOSE_PROJECT_NAME=${P}` passa, e o compose usa o projeto `limiar-prod`; `LIMIAR_API_IMAGE=limiar-prod-api@sha256:…` também passa. Nenhum roteiro escreve assim | No staging, recusar `$` nas linhas conferidas e cortar o `@sha256:…` antes de comparar | Sem prazo | P-882 |

A P-857 cresce um pouco: o `test-conferir-ambiente.sh` também passou a ler o `infra/README.md`, que segue fora da lista de caminhos do `ci-backend`.

## O que foi pedido para olhar

**Terminal (`stty` e `trap`).** Volta ao normal em sucesso, falha, recusa e `kill`; a única exceção achada é a SEC-R327-03. A 2ª fase refaz o `trap`, que o `exec` perde, antes de qualquer recusa própria. Um comando que volta a tratar o `Ctrl+C`, como o `docker compose`, não o recebe mais, porque o terminal não o gera.

**Janela fechada (`HUP`).** Provado nos dois scripts, no drain e no smoke, e na produção também durante o backup: o deploy vai até o fim e grava o `no-ar`. Na produção o aviso do Telegram também sai. No Linux, a 2ª fase da produção pode recusar se a janela cair antes dela (não provado aqui): o código novo já está na pasta, a api antiga segue no ar, a aprovação é apagada e basta repetir o comando. Se o monitor alertar com a janela fechada, não há quem confirme: a api antiga é reiniciada e nada muda.

**Aprovação ligada ao `$$`.** Entre gravar e ler só há o `exec`, no mesmo processo, com a trava presa e numa pasta `700` do root. Reaproveitar exigiria uma aprovação que sobrou e um processo novo com o mesmo número. Trocar o arquivo exige ser root, e quem é root não precisa dele. Um `--continuar` à mão no meio de outro deploy pode apagar a aprovação dele: o deploy recusa, sem tocar na api.

**Vazamento.** O `.env` do outro ambiente é lido só como texto. Nenhum valor vira argumento de programa, a não ser caminho de pasta (`readlink`), que não é segredo. As recusas mostram só o nome da linha, também no Actions, que é público.

**Recusa errada no staging.** Com as chaves que o Orquestrador leu na VPS (`LIMIAR_DOMAIN` e `BACKUP_RCLONE_REMOTE`, nenhuma com valor da produção), o staging passa. Passa também com o modelo da produção ao lado e com o clone dela sem `.env`. O caso que resta é a SEC-R327-02. Nenhum roteiro do README depende de `BACKUP_*` ou `ALERT_*` no terminal, a não ser do `BACKUP_LOCK_WAIT`, que continua valendo.

**`/fail` pelo stdin do `curl`.** Não achei como injetar opção. Tentei aspas, `\n`, `\"`, `-o` e `file://` com um `curl` de verdade e um servidor local: nenhuma opção foi aceita e nenhum arquivo foi escrito.

**Primeiro deploy, do script antigo para o novo.** Simulado com os arquivos da `staging` (`b2f30af`): sobe e sai 0. Com um `.env` que só o script novo recusa, para antes de tocar em container e diz que a api antiga segue no ar. À mão, com `Ctrl+C` no drain, também termina.

**Testes antigos.** Nenhum foi afrouxado. No `test-deploy.sh`, as pastas do teste passaram do terminal para o `.env`, porque o terminal deixou de valer, e as conferências são as mesmas. No `test-deletions.sh` mudou só o texto esperado. No do monitor, o `ps` no lugar do `/proc` ainda exige ver o `curl` antes de dizer que o token não aparece.

## Prova e leitura

| Provado nesta revisão | Não testado |
|---|---|
| Testes do PR: conferência 140 casos, deploy 131, deploy da produção 104, exclusões 208, monitor 196. Nenhuma falha | `Ctrl+C` com o `docker compose` de verdade: usei um substituto que volta a tratar o sinal, como ele |
| Um trecho desfeito por vez (tabela dos findings) | Envio real ao Telegram e aos monitores |
| `Ctrl+C`, `Ctrl+S`, janela fechada, `kill` e `exec` que falha, em terminal simulado | O `.env` real e o resto da VPS, que não acessei |
| Injeção no `curl`, escapes no `.env` e o primeiro deploy | Suíte .NET e montagem de imagens: só pelo CI |

Os testes rodaram num macOS com bash 5 e ferramentas GNU, mais substitutos temporários de `script` e `sed -i`, fora do repositório; a prova do `Ctrl+S`, num container Linux sem rede. Nada foi corrigido, mergeado nem comentado no #327.
