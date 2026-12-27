# Revisão do Security: deploy automático do staging (P-751)

**Agente:** Security & Anti-Cheat · **Decisão:** D-246 · **Resultado:** sem veto. O deploy automático pode continuar ligado **no staging**. Nenhum achado Crítico ou Alto, 1 Médio, 7 Baixos e 2 Info. Há três condições de release (abaixo)

Revisão pós-merge, na `main` em `e545cfb`. Nada em `infra/`, `.github/` ou `backend/` mudou desde o `10ed4e7`.

| PR | Entrega | Veredito | SHA do PR | Merge |
|---|---|---|---|---|
| #282 | Workflow `deploy-staging`, `infra/deploy.sh`, `infra/test-deploy.sh`, README (D-240) | **Aprovado com condições de release** | `f04fdcf` | `cb23f93` |
| #284 | `deploy.sh` não desliga mais o perfil do banco | **Aprovado** | `5ab1b2b` | `2a3c175` |
| #287 | CI com resultado final em todo PR e proteção da `main` (D-243) | **Aprovado** | `dabc85d` | `10ed4e7` |

## A resposta central

**Quem consegue fazer merge na `main` manda no staging como root.** O `deploy.sh` do commit novo roda como root na VPS, e isso é próprio do desenho: quem controla o Docker já é root.

A proteção da `main` (D-243) melhorou muito o quadro: exige PR e os três resultados, vale também para o dono e proíbe force-push e apagar a branch. Mas ela impede **acidente**, não **uma credencial em mãos erradas**:
- pede **0 aprovações**: quem abre o PR também pode fazer o merge;
- os três resultados saem do workflow **do próprio PR**, então um PR que altere o workflow pode dá-los como verdes.

Hoje a regra "só o PO faz o merge" está no `AGENTS.md`, e não no GitHub. De fora do repositório não achei caminho: PR de fork não chega ao deploy, nem à chave.

## Achados

| ID | Sev. | Achado e cenário | Correção proposta | Pendência |
|---|---|---|---|---|
| SEC-R282-01 | **Médio** | Nenhuma etapa do GitHub obriga uma pessoa a aprovar. Cenário: uma credencial com escrita no repositório (conta do PO, app ligado a ela ou sessão de agente enganada por um texto) abre um PR, faz o merge e, minutos depois, o código dela roda como root na VPS, que tem outros projetos do PO | O PO como **revisor obrigatório** do ambiente `staging` (grátis em repositório público), sem "prevent self-review" e sem permitir que administrador pule a regra. Custa um toque no celular por deploy. Exigir 1 aprovação no PR não serve: os PRs saem na conta do PO, que não pode aprovar o próprio. Outra saída é o PO aceitar o risco por escrito | P-752 |
| SEC-R282-02 | Baixo | O `deploy.sh` usa nomes curtos (`main`, `origin/main`), e o git prefere uma **tag** com o mesmo nome. (a) Uma tag `main` no repositório faz todo deploy legítimo ser recusado. (b) Se houver uma tag `origin/main` no clone da VPS, a conferência "só commit da `main`" passa a olhar a tag. Um `git pull` à mão pode trazê-la. As duas exigem escrita no repositório, e a proteção da `main` não cobre tags | `git fetch -q --no-tags origin +refs/heads/main:refs/remotes/origin/main` e `refs/remotes/origin/main` por extenso nas comparações, com os dois casos no `test-deploy.sh` | P-753 |
| SEC-R282-03 | Baixo | Se outro backup estiver rodando (o diário das 04:17), o `pg_dump.sh` sai **0** sem fazer dump, e o deploy segue para a migração sem backup terminado | O `deploy.sh` espera a trava do backup, ou o `pg_dump.sh` ganha um `--wait` que falha se não conseguir | P-753 |
| SEC-R282-04 | Baixo | `/var/lib/limiar-deploy` nasce `755`, e o `api-falha.log` (dado de mesa) fica legível por qualquer usuário da VPS até o `chmod`. As cópias `api-<data>.log` não têm prazo para sair | `install -d -m 700` na pasta e apagar cópias com mais de 30 dias. Não usar `umask 077` no script inteiro: o `git merge` criaria arquivos que os containers não leem | P-753 |
| SEC-R282-05 | Baixo | O botão **Run workflow** não confere o CI e não obedece à pausa `DEPLOY_STAGING`: põe no ar o topo da `main` mesmo com o `ci-backend` vermelho ou ainda rodando | Conferir o `ci-backend` do commit antes do SSH (`actions: read`), ou escrever no README que o botão pula o CI e a pausa | P-754 |
| SEC-R282-06 | Baixo | O `concurrency` fica no workflow, antes do `if`. Pela documentação, uma execução nova cancela a que está **na fila**, mesmo que ela própria vá ser pulada (CI vermelho, ou branch `main` de um fork). Um deploy bom se perde até o próximo merge. Só disponibilidade | `queue: max` no grupo, ou `concurrency` no job, provado num ensaio | P-754 |
| SEC-R282-07 | Baixo | Cadeia de suprimento: `checkout`, `setup-dotnet` e `upload-artifact` (do GitHub) por tag `v4`; imagens base por tag; NuGet sem lock file. A VPS baixa e monta tudo isso sozinha | SHA fixo nas actions do `ci-backend`; digest nas imagens base; `packages.lock.json` com `--locked-mode`. As actions não alcançam a chave: ver "Cadeia de suprimento" | P-754 (actions), P-756 (imagens e NuGet) |
| SEC-R282-08 | Info | O log público mostra o número de mesas abertas, a hora da troca e `o monitor saiu 1`, isto é, que há alerta de integridade no staging | Trocar a linha do monitor por texto neutro no log público. O resto é aceito no staging | P-753 |
| SEC-R282-09 | Info | "As migrações só acrescentam" sustenta a volta à versão anterior, mas nada confere isso. As 12 atuais cumprem na prática. Uma futura que apague coluna deixaria a api antiga no ar com erro | Teste que reprova `DropColumn`, `DropTable` e `RenameColumn` no `Up`, com exceção declarada | P-756 |
| SEC-R287-01 | Baixo | O resultado fica preso ao commit, não ao destino do PR. Um PR aberto para a branch X, que muda só docs, fica verde sem testes. Se o destino virar `main`, ele leva junto o código de X, e o GitHub não roda o CI de novo. Efeito limitado: o `ci-backend` roda inteiro no push da `main`, antes do deploy. O app não tem essa segunda barreira | No `mudou`: se o destino não for `main`, `roda=sim` | P-754 |

O usuário `deploy`, a regra de `sudo` e o dono de `/srv/limiar` não estão no `infra/README.md`. Sem eles não dá para dizer, pelo repositório, se a chave está mesmo contida. Entra na conferência da VPS (P-755).

## Condições de release

1. **P-752 decidida pelo PO:** revisor obrigatório no ambiente `staging`, ou risco aceito por escrito.
2. **P-755:** os comandos da VPS e a conferência do GitHub com o resultado esperado.
3. **Produção fora do alcance deste deploy.** Se a produção ficar na mesma VPS do staging, quem controla o staging controla a produção, e o SEC-R282-01 passa a **Alto**. Nesse caso a P-752 deixa de ser opcional. O texto está no item novo do `04` A6.

As P-753, P-754 e P-756 não bloqueiam o release.

## A execução de 2026-12-26 19:12 (merge do #287)

Execução `51995261626`, evento `workflow_run`, commit `10ed4e7`, sucesso em 26 s.

- **Atualizou?** Sim, pelo log: a VPS aceitou o commit, fez o backup (cerca de 9 s), montou as imagens, passou pelo drain, trocou em cerca de 10 s e disse `no ar: 10ed4e7…`. Essa linha só sai depois de api saudável, papéis do banco e `smoke.sh`. **O disparo pelo merge está provado.**
- **Ressalva:** entre o `2a3c175` e o `10ed4e7` nada mudou em `backend/` nem em `infra/`, e a montagem levou 1 s. A api foi **reiniciada com o mesmo código**. No deploy pelo botão, das 18:25, a montagem levou 3 s, sinal de que também veio do cache. Ou seja, pelo log, nenhum deploy automático trocou ainda a api por código novo. O primeiro merge que mexer no `backend/` é que prova isso.
- **Vazou algo?** Não. Nos logs das duas execuções com SSH (o texto do job e o do sistema) não há IP, chave, impressão digital, token nem senha: os três segredos aparecem como `***`. Nenhum artefato foi publicado.

## O que foi conferido

### Workflow (`deploy-staging.yml`)
- **PR de fork:** barrado três vezes no `if` (evento `push`, mesmo repositório, `ref` da `main`). O workflow roda sempre pela versão da `main`, então um PR não consegue alterá-lo para si.
- **`permissions: {}`:** o log confirma que o token só tem `Metadata: read`. Não há checkout nem action de terceiros no job da chave.
- **Chave:** entra por variável de ambiente, vai para uma pasta temporária `700` apagada no fim, com a chave do servidor fixada e `StrictHostKeyChecking=yes`.
- **`COMMIT`:** é um hash dado pelo GitHub, passado entre aspas. Texto do autor do PR não entra no comando.

### VPS (`deploy.sh` e comando forçado)
- **Injeção:** seis pedidos hostis (`;`, `$( )`, crases, aspas, `--continuar`, vazio), em `bash` e `sh`, chegaram ao script como **um argumento só**. A validação do hash recusa todos.
- **Vazamento da chave:** o dono dela só consegue pedir um commit que já está na `main`. Commit mais velho não faz nada, então não há volta forçada a versão antiga.
- **Corrida:** fila no GitHub e trava na VPS. O segundo deploy é recusado.
- **Falha no meio:** antes de parar a api, a antiga segue no ar. Depois, volta a imagem anterior. A queda da conexão não interrompe o script (lido, não ensaiado).
- **Depois de uma falha**, os arquivos da VPS já são os do commit novo, com a api antiga no ar. Os crons (backup, monitor) rodam os scripts novos até o próximo deploy. Aceito no staging: o monitor avisa se um deles falhar.
- **Ordem:** o backup vem antes do código novo e da migração, como pede o SEC-R259-01.

### CI (`mudou` e `ci-*-ok`)
- **Podem ficar verdes sem testar?** Num PR comum para a `main`, não. Os casos são dois: PR que altera o próprio workflow (SEC-R282-01) e PR empilhado (SEC-R287-01).
- O script do `mudou`, rodado fora do CI, acertou: mudança no backend, só docs, arquivo movido para fora do backend, arquivo apagado, só permissão alterada e `.gitattributes` tentando esconder a diferença.
- O script do `ci-*-ok` foi rodado com 8 combinações: só fica verde com tudo aprovado, ou com tudo pulado e `roda=nao`. Cancelado, falho ou pulado fora de hora reprova.
- Nos três workflows, a lista do `push` é igual à do `mudou`, e o `ci-*-ok` espera todos os jobs.
- **Fora da lista do `ci-backend`:** o `deploy-staging.yml`, que nenhum CI olha, e o `infra/smoke.sh`, que o deploy roda como root e só o `ci-site` testa. Um PR que mexa só no `deploy-staging.yml` fica verde sem teste nenhum: o PO deve ler a diferença (P-754).
- A proteção não exige branch atualizada com a `main`. O `ci-backend` roda de novo no push, antes do deploy.

### Cadeia de suprimento
- Uma action comprometida no `ci-backend` pode dar um resultado falso, mas não alcança a chave, que só existe no job do deploy. O código ainda precisaria estar na `main`.
- Um workflow alterado num **PR de fork** roda com token de leitura e sem segredo. Numa **branch do próprio repositório**, ele pode pedir um token com escrita e dar os três resultados como verdes: é o SEC-R282-01. O ambiente `staging` só aceitar a `main` é o que mantém a chave fora do alcance dele (conferir na P-755).

## Prova e leitura

| Provado nesta revisão | Só lido, ou pela documentação do GitHub |
|---|---|
| `test-deploy.sh` verde (29 casos) e 8 mutações no `deploy.sh`, todas pegas | Regra do ambiente `staging` e onde ficam os segredos: a API não abre esses dados para esta sessão |
| SEC-R282-02 com git 2.43 local: a tag `main` trava o deploy; com a tag `origin/main` no clone, um commit de fora passa. A correção proposta barra os dois casos e passa no teste atual | Que o GitHub leve um commit de fora até a VPS por esse caminho: não testado |
| SEC-R282-03: com a trava ocupada, o `pg_dump.sh` sai 0 sem dump | SEC-R282-06: documentação; o efeito em execução pulada não está escrito lá |
| SEC-R282-04: pasta `755` e arquivo `644` antes do `chmod`, com `umask 022` | `umask` do `sudo` na VPS |
| SEC-R287-01: o PR de prova #288, com destino numa branch, teve os três resultados verdes com todos os testes pulados | Que a troca de destino não rode o CI: a documentação só lista `opened`, `synchronize` e `reopened` |
| Proteção da `main`, lida pela API: 3 resultados exigidos, 0 aprovações, vale para administradores, sem force-push | SEC-R282-01 de ponta a ponta: não foi tentado, de propósito |
| Logs das duas execuções com SSH, sem dado sensível | Tudo o que está dentro da VPS |

Nada foi feito na VPS, nenhum deploy foi disparado e nenhuma configuração do GitHub mudou.

## Para o PO rodar depois (P-755)

### Na VPS, como root
Os comandos só leem. Não cole a saída em lugar público.

| # | Comando | O que esperar |
|---|---|---|
| 1 | `cat /var/lib/limiar-deploy/no-ar; git -C /srv/limiar rev-parse HEAD` | Os dois iguais: `10ed4e7…`, ou o de um deploy mais novo |
| 2 | `cd /srv/limiar/infra && docker inspect "$(docker compose ps -q api)" --format '{{.State.StartedAt}} {{.State.Health.Status}}'` | Hora do último deploy (o de 26/12 foi às 19:13 UTC) e `healthy` |
| 3 | `grep -E 'deploy:\|cópia remota\|FALHOU' /var/log/limiar-deploy.log \| tail -20` | `cópia remota conferida` antes de cada `troca`, e `no ar:` no fim |
| 4 | `find /srv/limiar ! -type l \( ! -user root -o -perm /022 \) \| head` | **Nada.** Se listar arquivo, outro usuário pode trocar o que o root executa: avise o Orquestrador |
| 5 | `stat -c '%U %a %n' /srv/limiar/infra/.env /var/log/limiar-deploy.log /var/lib/limiar-deploy` | `root 600`, `root 600` e `root 755` (vira `700` com a P-753) |
| 6 | `id deploy; sudo -l -U deploy` | Sem o grupo `docker`, e só `NOPASSWD: /srv/limiar/infra/deploy.sh`. Se vier `ALL`, qualquer outra chave desse usuário é root: avise |
| 7 | `cut -c1-60 ~deploy/.ssh/authorized_keys` | A linha do Actions começa com `restrict,command="sudo -n /srv/limiar/infra/deploy.sh`. Nenhuma linha que você não reconheça |
| 8 | `git -C /srv/limiar tag -l; git -C /srv/limiar remote -v` | Nenhuma tag, e o endereço sem token dentro |

### No GitHub (dá para fazer no celular, pelo navegador)
1. **Settings → Environments → staging:** só a branch `main`; "Allow administrators to bypass" desligado; os três segredos aqui, e **nenhum** deles em Settings → Secrets → Repository secrets.
2. **Settings → Actions → General:** token padrão em leitura; "Allow GitHub Actions to create and approve pull requests" desligado; aprovação exigida para workflows de quem é de fora.
3. **Se a P-752 for aceita:** no mesmo ambiente, "Required reviewers" com a sua conta e "Prevent self-review" **desligado**. Um deploy à espera segura os seguintes: aprove ou recuse o mais antigo primeiro.
4. **Settings → Tags ou Rulesets:** opcional, bloquear a criação das tags `main` e `origin/*` até a P-753 entrar.
