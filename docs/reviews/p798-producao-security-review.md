# Revisão do Security: servidor de produção (#308, P-793) e decisão da P-798

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-27 · **Decisão:** D-268

| O quê | Resultado |
|---|---|
| #308 (só spec), em `7ea7ac4` | **Aprovado com condições.** Revisão pós-merge: ele entrou na `main` em `10dd1b7` antes de ela terminar. 1 Alto, 3 Médio, 4 Baixo, 1 Info |
| Produção na mesma VPS do staging, como o desenho está | **Veto.** A M4-T47 não começa na mesma VPS enquanto as condições MV-1 a MV-7 não estiverem conferidas |
| Recomendação | **Produção numa VPS própria.** Retira o veto sem mudar o deploy do staging |
| M4-T50 (branches) | Pode seguir, com SEC-R308-05 e 06 |
| M4-T45 e M4-T46 | Esperam a escolha da VPS, que muda o tamanho das duas |

## Achados

| ID | Sev. | Achado e cenário | Correção | Pendência |
|---|---|---|---|---|
| SEC-R308-01 | **Alto** | Na mesma máquina, quem faz merge na `staging` alcança o banco, os segredos e as compras da produção. O `03` §7.1 já diz isso. Falta dizer que a aprovação no GitHub não resolve (ver "Por que não basta aprovar no GitHub") | Decisão da P-798, abaixo | P-798, P-802 |
| SEC-R308-02 | Médio | O §7.1 diz que as chaves das lojas "saem do staging quando entram na produção". Mudar a **mesma** chave de lugar não a protege: quem a leu no staging continua com ela. A do Google pode reembolsar compras (`03` §3.9.13) | Produção com chaves **novas** (conta de serviço do Google e chave de In-App Purchase da Apple). As do staging são **revogadas** na loja, e não só apagadas do `.env` | P-803 |
| SEC-R308-03 | Médio | Esquecer uma linha no `.env` da produção não dá erro. Sem `COMPOSE_PROJECT_NAME`, o projeto é `limiar` e o volume é o `limiar_pgdata`: o banco do staging, se estiver na mesma máquina. Sem `ASPNETCORE_ENVIRONMENT`, a api sobe como `Staging`, com token de tester ligado, e o `deploy.sh` **aceita** a pasta, porque trata vazio como staging. Um `COMPOSE_PROJECT_NAME` no terminal vence o do `.env` | Os scripts da produção recusam se faltar ambiente, nome do projeto, imagens, rede, alias, IPs, `BACKUP_DIR`, `ALERT_STATE_DIR` ou `ALERT_LOG`. Eles limpam as variáveis `COMPOSE_*` herdadas e conferem o nome em `docker compose config`. O `deploy.sh` passa a exigir `Staging` escrito (conferir antes que o `.env` do staging tem a linha) | P-801 |
| SEC-R308-04 | Médio | "Um terminal com alguém digitando" não prova que há uma pessoa: um programa com acesso à chave SSH abre um terminal e digita o commit | A chave que entra na produção exige toque físico ou biometria **a cada uso**. O texto passa a dizer que o terminal e a confirmação barram engano | P-801 |
| SEC-R308-05 | Baixo | Com a `staging` de branch padrão, `github.ref` é `refs/heads/staging` em **todo** `workflow_run`, inclusive no disparado por push na `main`. Sobra uma só barreira no GitHub, o filtro `branches:` | Acrescentar `github.event.workflow_run.head_branch == 'staging'` ao `if` do job `deploy`, com o caso no `test-deploy.sh` | P-801 |
| SEC-R308-06 | Baixo | Virada: (a) a `staging` existe por instantes sem proteção; (b) "só por merge commit" é combinado, porque squash e rebase estão ligados no repositório; (c) falta o caminho de volta | (a) Criar a regra de proteção pelo nome **antes** da branch. (b) Regra na `main` que só permita merge commit. (c) Escrever a volta: pausar, branch padrão e ambiente de novo na `main`, reverter o PR da T50 e atualizar a VPS à mão | P-801 |
| SEC-R308-07 | Baixo | "Rodou no staging" vale contra engano, não contra ataque (abaixo). E ler arquivo ou clone do staging como root, na produção, pode virar execução de código | Ver "Quanto vale o registro" | P-801 |
| SEC-R308-08 | Baixo | `--urgente` dispensa a passagem pelo staging, e só o registro da própria máquina mostra o uso | Aviso no Telegram a **cada** versão de produção, com o commit e se foi urgente. Motivo obrigatório, sem quebra de linha nem caractere de controle | P-801 |
| SEC-R308-09 | Info | O script recusa versão mais velha que a do ar, inclusive com `--urgente`. É certo, mas o §7.1 não diz como desfazer uma versão ruim que passou na conferência | Apontar o roteiro "Voltar para a imagem anterior" e o PR de reversão com `--urgente` | P-801 |

## O que foi pedido para olhar

**Ordem da virada (M4-T50): certa.** O deploy está pausado no merge do passo 2. As duas branches são iguais quando os PRs mudam de destino. O script antigo aceita o commit no passo 6, porque ele está nas duas, e deixa o novo no lugar. O CI do passo 2, se terminar depois da troca da branch padrão, é barrado pela pausa e pelo filtro da branch. Faltam só os ajustes de SEC-R308-05 e 06.

**`workflow_run` e branch padrão: certo.** A documentação confirma as três partes: o workflow roda pela versão da branch padrão, com a referência dela, e o `branches:` olha a branch da execução que o disparou.

**Quanto vale o registro "rodou no staging".** Quem o escreve é quem tem root pelo staging. Portanto, ele e a conferência do `ci-backend` pegam esquecimento, e não alguém mal-intencionado. A barreira de verdade é o PO ler o que mudou e autorizar. Regras para o registro:
- lido só como dado: linhas de 40 letras, arquivo comum, nunca executado nem incluído por outro script;
- as conferências de git usam o clone da própria produção, nunca o do staging;
- em VPS separada, ele não vem por SSH entre as máquinas. O script pode consultar no GitHub, sem chave, os deploys do ambiente `staging` que terminaram bem.

**`--urgente`: aceito**, com SEC-R308-08. Continua exigindo commit na `main`, CI verde e a confirmação do PO.

**Isolamento na mesma máquina.** Nomes, redes e bancos separados evitam colisão. Não são barreira de segurança: root vê tudo.

## Por que não basta aprovar no GitHub

A revisão D-246 propôs o PO como revisor obrigatório do ambiente `staging`. **Isso barra engano, mas não a credencial roubada que aquele achado descreve**, e corrijo a proposta aqui:
- a aprovação [também pode ser dada pela API](https://docs.github.com/en/rest/actions/workflow-runs), com o mesmo escopo `repo` que faz o merge;
- quem administra o repositório [muda as regras do ambiente](https://docs.github.com/en/rest/deployments/environments) com esse mesmo escopo.

Ela só vira barreira se os PRs saírem de **outra conta**, sem administração, e a do PO ficar fora do computador que os abre. Aí o GitHub também pode exigir a aprovação dele no PR. É uma melhoria boa em qualquer cenário, e não condição.

## Decisão da P-798

| Opção | Resolve? |
|---|---|
| Aprovação do PO no ambiente `staging` | **Não.** Pelo motivo acima, e porque o commit aprovado roda como root ao lado da produção |
| Desligar o deploy automático e tirar a chave | **Em parte.** Fecha o caminho do GitHub. Não trata os outros projetos da máquina nem o painel que administra a borda |
| Isolar o staging sem root, com Docker próprio | **Em parte.** Fecha o caminho do staging, com o mesmo limite, e exige desenho e prova novos |
| **VPS própria para a produção** | **Sim.** Nada do staging nem dos outros projetos roda ao lado dos dados de jogadores |

As três primeiras olham só para o deploy do Limiar. Numa máquina compartilhada, a conta é maior:
- **quem controla o Docker controla a máquina** ([documentação do Docker](https://docs.docker.com/engine/security/)), e isso vale para qualquer projeto que publique ali e para quem pode mudar o código dele;
- **a borda abre o HTTPS**, e o token do jogador vai no endereço do WebSocket. Quem administra a borda está dentro do círculo de confiança, mesmo sem tocar no Limiar.

### Caminho recomendado: VPS própria

O veto não se aplica se a máquina:
1. for nova, só da produção, sem painel, sem outro projeto e sem chave de automação;
2. usar a borda Caddy do repositório (`infra/proxy`), que já existe para VPS sem painel;
3. não aceitar nenhuma chave guardada no staging, nem guardar chave para entrar nele;
4. for acessada como em MV-4;
5. ficar no Brasil e com as cópias que a Política promete (§4.7 e §9).

A conta da hospedagem controla as duas máquinas: segundo fator ligado. Com a produção fora, **o risco aceito em D-249 volta a valer para o staging**, e a P-752 fecha.

### Se o PO mantiver a mesma VPS

Existe configuração aceitável, mas só com **todas** as condições, conferidas pelo Security antes de qualquer dado de jogador:

| | Condição |
|---|---|
| MV-1 | Só o PO chega a root. Inventário de contas, chaves, painéis e serviços com poder de administrador ou controle do Docker, sem nenhum de outra pessoa nem de automação |
| MV-2 | O código de outro projeto, ou de outra pessoa, não escolhe o que roda com poder sobre a máquina: nem disco montado, nem modo privilegiado, nem acesso ao Docker |
| MV-3 | O staging não recebe root pelo GitHub: deploy automático desligado e chave retirada, ou staging isolado sem root, com prova |
| MV-4 | Acesso do PO por chave com toque a cada uso, uma chave reserva guardada e o console da hospedagem testado |
| MV-5 | O painel da borda é só do PO, com segundo fator e fora da internet aberta |
| MV-6 | Memória medida e limite em todos os projetos, para que um não derrube o outro |
| MV-7 | Aceite por escrito do que sobra: o sistema é o mesmo, então uma falha dele, da borda ou da conta da hospedagem atinge tudo. E uma máquina que já foi compartilhada não pode ser provada limpa sem reinstalar |

Dá mais trabalho do que uma VPS própria, e ainda protege menos.

## Correções para o Orquestrador repassar (P-801)

1. **`03` §7.1, "Decisão":** trocar as opções da P-798 pela decisão D-268 e pôr as condições acima no lugar das três atuais.
2. **`03` §7.1, "Banco e segredos":** "as chaves das lojas são **novas** na produção, e as do staging são revogadas na loja". O mesmo na M4-T49, com a prova da revogação no DoD.
3. **`03` §7.1, "Nomes próprios", e M4-T45:** SEC-R308-03, com um teste para cada linha que faltar. Incluir a limpeza de imagens do `deploy.sh`, que filtra pelo projeto `limiar` por extenso. Em VPS própria, a parte de colisão da M4-T45 pode sair.
4. **`03` §7.1, "Como uma versão chega à produção", e M4-T46:** SEC-R308-04, 07, 08 e 09. O PO compara o commit mostrado com o da tela do GitHub antes de digitar.
5. **`03` §7.1, "Ordem da virada", e M4-T50:** SEC-R308-05 e 06.
6. **M4-T47:** depende da P-802 e desta decisão. Em VPS própria, sai a parte do Traefik e entra a preparação da máquina.

## Prova e leitura

| Provado nesta revisão | Só lido, ou pela documentação |
|---|---|
| SEC-R308-03: `docker compose config` com o arquivo da `main`, sem o nome do projeto (volume `limiar_pgdata`), sem o ambiente (`Staging`, token de tester ligado), com o nome no `.env` (volume `limiar-prod_pgdata`) e com o do terminal vencendo | O `deploy.sh` aceitar a pasta com o ambiente vazio |
| Proteção da `main` e métodos de merge do repositório, lidos pela API | `workflow_run`, aprovação pela API e regras do ambiente: documentação do GitHub |
| | A virada das branches de ponta a ponta |
| | Tudo o que está dentro da VPS: esta revisão não a acessou |

Nada foi feito na VPS nem na configuração do GitHub.
