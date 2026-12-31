# infra — staging e produção na VPS (M2-T13, borda D-033 e D-181, PostgreSQL M4-T15)

O Limiar sobe a `api` (`Limiar.Server`) e, com o perfil `db`, o `postgres` (seção "PostgreSQL", docs/03 §7), com
`docker compose` em `/srv/limiar/infra`. A borda (TLS, 80/443) não é dele: é o proxy da VPS. Há dois casos (D-181):

| Onde | Borda | Rotas do Limiar |
|---|---|---|
| **Staging** (VPS compartilhada, desde 2026-12) | **Traefik do Coolify** (container `coolify-proxy`), administrado no painel do Coolify | `traefik/limiar.yaml`, instalado à mão (seção "Staging: borda do Coolify") |
| **Produção** (na mesma VPS, ainda não montada; `03` §7.1) | O mesmo Traefik, com rede própria | A mesma rota, com outros nomes (seção "Montar a produção") |
| VPS sem Coolify | Caddy de `proxy/`, copiado para `/srv/proxy` | `limiar.caddy`, instalado pelo `install-site.sh` |

> ⚠️ **No staging, não suba `/srv/proxy` nem `/opt/proxy` e não rode `install-site.sh`:** são sobras do Caddy antigo. Um
> segundo proxy disputa as portas 80/443 com o Traefik e derruba todos os projetos da VPS.

```
Internet ──► borda da VPS (80/443): coolify-proxy no staging
               ├─ rede edge-limiar ─┬► limiar-api:8080   (este compose, /srv/limiar/infra)
               │                    └► limiar-site:8080  (site público, infra/site)
               └─ outras redes     ──► outros projetos   (cada projeto na sua rede)
```

Cada projeto fica numa rede própria com o proxy: a api do Limiar não enxerga os containers dos outros projetos, nem
eles a enxergam. Na `edge-limiar` ficam três: o proxy, a api e o site público. A api aceita `X-Forwarded-For` só do IP fixo
do proxy (`10.89.10.2`, SEC-T12-06).

`/admin/*` (drain e contadores) só responde a quem chama de **dentro do container da api**, por `127.0.0.1` ou `::1` (P-690):
`docker compose exec -T api wget … http://127.0.0.1:8080/admin/…`. Para o resto, inclusive outro container e o host da VPS, é
`404`. A borda também recusa.

| Arquivo | Para quê |
|---|---|
| `traefik/` | Borda do staging: `limiar.yaml` (modelo, as mesmas regras do `limiar.caddy`), `gerar-rota.sh` (o modelo com os valores do `.env` deste clone) e `edge-common.yaml` (referência); `limiar-site.yaml` é a rota do site público |
| `site/`, `smoke-site.sh` | O site público, `limiar.mastsoft.tech` (seção "Site público") |
| `proxy/docker-compose.yml` | Borda Caddy (VPS sem Coolify): o Caddy compartilhado, as redes `edge-<projeto>` (sub-rede e IP do proxy fixos) e o volume dos certificados |
| `proxy/Caddyfile` | Opções globais (e-mail ACME, admin só no localhost do container, h1/h2) e `import` dos sites |
| `proxy/.env.example` | `ACME_EMAIL` |
| `monitor/integrity-watch.sh` | Alerta de produção da reação à INV-02 (`04` A7): log 4401/4402/4404 e contadores de `/admin/integrity`, pelo cron do host; teste em `monitor/test-integrity-watch.sh` |
| `docker-compose.yml` | A api do Limiar e, nos perfis `db` e `migrate`, o `postgres` e o passo de migração: limites de memória (03 §7), healthcheck, rotação de logs, redes `internal` e `edge-limiar` |
| `postgres/` | `roles.sql` (papéis `limiar_owner`/`limiar_app`), `grants.sql` (o que a api pode), `pg_hba.conf`, `init/` (cria os papéis no 1º boot), `migrate/` (imagem do passo de migração), `verify-roles.sh` |
| `backup/` | `pg_dump.sh` (backup diário, cópia fora da VPS só para remoto `crypt` do `rclone`), `restore-test.sh` (restaura em um postgres descartável e confere) e `test-pg-dump.sh` |
| `limiar.caddy` | O site do Limiar na borda Caddy: TLS, hub **só WebSocket**, `/admin/*` fechado na borda. É modelo: `__LIMIAR_DOMAIN__` |
| `install-site.sh` | Só na borda Caddy. Gera o site com o `LIMIAR_DOMAIN`, instala em `/srv/proxy/sites/`, valida e recarrega o Caddy |
| `.env.example` | Variáveis do Limiar (`LIMIAR_DOMAIN`, `JWT_KEY`, `PLAYER_DIRECTORY_SECRET`, senhas do banco, backup). O `.env` nunca vai para o git |
| `.env.producao.example` | O `.env` da produção, com os nomes próprios dela e sem nenhum valor secreto |
| `conferir-ambiente.sh` | Recusa um `.env` de produção com linha faltando ou com valor do staging. Roda dentro dos scripts e na frente de todo comando à mão na produção; teste em `test-conferir-ambiente.sh` |
| `cron/limiar-prod` | Os crons da produção, para `/etc/cron.d/limiar-prod` |
| `smoke.sh` | Verifica TLS, redirecionamento, bloqueio de long polling/SSE, negotiate e Upgrade WebSocket |

## Primeiro deploy (VPS Ubuntu 24.04/Debian 12, x86)

1. **DNS:** registro `A` (e `AAAA`, se houver IPv6) de `staging.<dominio>` para o IP da VPS.
2. **Firewall:** liberar só 22, 80 e 443/TCP (por exemplo `ufw allow OpenSSH && ufw allow 80,443/tcp && ufw enable`).
   Se o painel do provedor tiver firewall próprio (a Hostinger tem), libere as mesmas portas lá.
3. **Docker:** `curl -fsSL https://get.docker.com | sh` (traz o plugin `docker compose`).
4. **Swap** (o `--build` compila o .NET na VPS e tem pico de memória):
   ```bash
   fallocate -l 2G /swapfile && chmod 600 /swapfile && mkswap /swapfile && swapon /swapfile
   echo '/swapfile none swap sw 0 0' >> /etc/fstab
   ```
5. **Código:** `git clone -b staging https://github.com/Samuelz47/Limiar.git /srv/limiar`
6. **Borda Caddy** (uma vez por VPS; **não** na VPS do staging, que já tem o Traefik do Coolify):
   ```bash
   cp -r /srv/limiar/infra/proxy /srv/proxy && cd /srv/proxy
   cp .env.example .env && chmod 600 .env    # edite ACME_EMAIL
   docker compose up -d                       # cria a rede edge-limiar
   ```
7. **Limiar:**
   ```bash
   cd /srv/limiar/infra
   cp .env.example .env
   sed -i "s|^JWT_KEY=.*|JWT_KEY=$(openssl rand -base64 48)|" .env
   sed -i "s|^PLAYER_DIRECTORY_SECRET=.*|PLAYER_DIRECTORY_SECRET=$(openssl rand -base64 32)|" .env   # depois edite LIMIAR_DOMAIN
   chmod 600 .env
   docker compose up -d --build
   ./install-site.sh      # só na borda Caddy; ele emite o certificado no primeiro acesso, o que leva alguns segundos
   ```
8. **Verificar:** `./smoke.sh`. Com um token válido, `ACCESS_TOKEN=<jwt> ./smoke.sh` exige `101 Switching Protocols`
   em `wss://staging.<dominio>/hubs/table` (o token vem do `Limiar.MintToken`, seção seguinte).

## PostgreSQL (M4-T15, P-76, P-86, P-88, D-058)

O `postgres` (17-alpine) é um serviço do compose no perfil **`db`**: sem `COMPOSE_PROFILES=db` no `.env` ele não sobe, e
a api sobe sem banco (sem `/api/auth/*`, carteira em memória). Só na rede `internal` (nenhuma porta publicada),
limite de 512 MB (03 §7), volume `pgdata`, logs rotacionados.

| Papel | Quem usa | O que pode |
|---|---|---|
| `postgres` (superusuário) | `docker compose exec` (backup, manutenção) | Só pelo socket do container; o `pg_hba.conf` não o deixa entrar pela rede |
| `limiar_owner` | **só o passo `migrate`** | Dono do banco e das tabelas: cria e altera o esquema |
| `limiar_app` | **a api** | Não é dono de nada. Sem `ALTER`/`DROP`/`TRUNCATE`/`CREATE`/`TRIGGER`; sem `UPDATE`/`DELETE` nos ledgers; `UPDATE` só nas colunas de `postgres/grants.sql`. Por isso não desliga o trigger append-only (`ALTER TABLE … DISABLE TRIGGER` exige ser dono; SEC-M4L-05) |

A api ainda confere sozinha: com `Persistence__EnforceProductionProfile` ligado (o compose liga; em `Production` já é o padrão, mesmo fora do
compose), ela **recusa subir** se a migração estiver ligada na partida, se o crash recovery estiver desligado ou se a conta conectada for superusuária,
dona das tabelas ou puder criar objetos.

### Subir o PostgreSQL (staging ou produção)

> **O staging está com o PostgreSQL ligado desde 2026-12-24** (P-88). Nunca rode duas apis no mesmo banco: a trava de
> instância única (M4-T25) recusa a segunda.
>
> Ligar o banco muda o ambiente: a carteira passa a ser a do PostgreSQL, e os tokens de tester (`sub` `tester_…`,
> que não é uuid) ficam **sem carteira** (saldo 0, buy-in recusado; P-81). Depois de ligar, o app `staging` entra pela conta
> guest (`/api/auth/guest`, M4-T4); o `Limiar.MintToken` segue valendo só para o `smoke.sh` e o flavor `dev`.

1. **Senhas** (uma vez; só `[A-Za-z0-9]`, porque a do `limiar_app` entra numa connection string). No `infra/.env`:
   ```bash
   cd /srv/limiar/infra
   {
     echo "COMPOSE_PROFILES=db"
     echo "POSTGRES_PASSWORD=$(openssl rand -hex 24)"
     echo "LIMIAR_OWNER_PASSWORD=$(openssl rand -hex 24)"
     echo "LIMIAR_APP_PASSWORD=$(openssl rand -hex 24)"
     echo "DEVICE_PEPPER=$(openssl rand -base64 32)"
   } >> .env && chmod 600 .env
   ```
   Em **produção** o `.env` sai do `.env.producao.example` ("Montar a produção"). Só existem três nomes de ambiente:
   `Production`, `Staging` e `Development`. Com outro (`Prod`), a api vale o perfil de produção do banco e avisa no log
   `AMBIENTE DESCONHECIDO` (P-694): corrija o `.env`. Guarde o `DEVICE_PEPPER`
   (trocá-lo "esquece" os aparelhos que já receberam bônus) e as senhas (cofre do PO). As senhas só valem no **primeiro boot
   do volume**: depois, trocar é `ALTER ROLE` (abaixo).
2. **Banco e papéis** (o 1º boot do volume roda `postgres/roles.sql`: cria `limiar_owner`, `limiar_app` e o banco `limiar`):
   ```bash
   docker compose up -d postgres && docker compose ps      # espere "healthy"
   ```
3. **Migrações, como `limiar_owner`** (o passo do deploy, P-76). Gera o script SQL das migrações do EF, aplica e reaplica o
   `grants.sql`. É idempotente e roda a cada deploy que mude o esquema; dois ao mesmo tempo viram um (advisory lock):
   ```bash
   docker compose run --rm --build migrate        # termina listando as migrações aplicadas
   ```
   A api **nunca** migra (`Persistence__MigrateOnStartup=false` e o perfil de produção). Esquema novo entra pelo `deploy.sh`,
   que faz o backup, este passo e a troca ("Atualizar").
4. **Api** (agora com `ConnectionStrings__Limiar` montada do `LIMIAR_APP_PASSWORD`, como `limiar_app`). Se a api já está no ar,
   isto troca o container: faça antes os passos 1 a 3 de "Atualizar" (build, drain e monitor).
   ```bash
   docker compose up -d --build api
   docker compose logs api | grep -E "conectou como|Crash recovery"   # "conectou como 'limiar_app'" e "nenhum escrow pendente"
   ```
5. **Verificar:**
   ```bash
   ./postgres/verify-roles.sh      # tenta o que o limiar_app NÃO pode (ALTER … DISABLE TRIGGER, TRUNCATE, DROP…): tudo "recusado"
   ./smoke.sh                      # borda; com o postgres, o /api/auth/guest passa a existir:
   curl -s -X POST https://staging.<dominio>/api/auth/guest -H 'Content-Type: application/json' \
        -d '{"deviceId":"smoke-device-0001","platform":"android","appVersion":"1.0.0"}'   # 200 + userId/accessToken/refreshToken
   ```
   (3 contas por IP em 24 h: o teste gasta uma.) O `verify-roles.sh` também mostra por qual papel as conexões abertas entraram:
   só `limiar_app`.

### Atualizar com o banco no ar
No staging, o `deploy.sh` faz isto ("Atualizar"), nesta ordem: **backup, código, imagens, drain, monitor, migração e troca**.
**Por que o backup vem antes do código** (SEC-R259-01): o código novo troca também o `pg_dump.sh`, e o novo pode recusar um banco que
ainda não migrou. Quem puxa o código primeiro fica sem backup logo antes de migrar.

Task nova que cria tabela ou escreve em coluna nova **precisa** conceder em `postgres/grants.sql` (a tabela nasce sem acesso
para a api) e na matriz do `DbRolesTests`.

### Backup diário, fora da VPS
`backup/pg_dump.sh` faz `pg_dump -Fc` do banco `limiar`, confere que o arquivo é legível e tem as tabelas do ledger, grava o
SHA-256, **envia para fora da VPS com o `rclone`** e confere a cópia baixando e decifrando (`rclone check --download`). Sem
destino configurado ele falha (backup só na própria VPS não conta). Guarda 7 dias no disco e 30 dias no destino.

**Só sai cifrado** (P-118, SEC-M4L2-04): o dump leva hashes de aparelho e de IP, hashes de refresh, o ledger inteiro e o
histórico das mãos. Antes do dump, o script **recusa** (exit diferente de 0 e ping de falha) tudo que não for um remoto do
tipo `crypt` com os dados cifrados: caminho local, remoto inexistente ou ilegível, remoto montado na linha (`:s3:…`,
`:crypt,…:`, `nome,opção=…:`), `alias` (mesmo apontando para um `crypt`), `crypt` com `no_data_encryption = true` e variável
de ambiente `RCLONE_CRYPT_*` ou `RCLONE_CONFIG_<NOME>_*` (com o hífen do nome, como o rclone lê). Não há variável para pular a checagem.

**Dois ao mesmo tempo:** o segundo diz `outro backup em andamento` e sai 0 sem dump. Para exigir um dump terminado (é o que o deploy
automático faz), rode `BACKUP_LOCK_WAIT=600 ./backup/pg_dump.sh`: espera até esse tanto de segundos e faz o próprio, ou sai 1.

**Banco preso não tem backup** (P-654). Com a trava de restauração fechada, o dump teria a data de hoje e o conteúdo velho. O script falha,
o monitor avisa e nenhuma cópia antiga é apagada, nem na VPS nem no destino. O log diz o motivo:

| No log | O que fazer |
|---|---|
| `trava de restauração fechada` | Libere ("A api não abre", abaixo), suba a api e rode `./backup/pg_dump.sh` à mão |
| `o banco não tem a trava de restauração` | `docker compose run --rm --build migrate` e rode de novo. Banco recém-restaurado: siga antes "Restaurar" |
| `não deu para ler a trava` | Veja se o postgres está no ar |
| `sem nenhuma conta, mas já houve backup com contas` | O banco foi trocado ou recriado: siga "Restaurar". Só se a produção recomeçou vazia de propósito, apague `.com-contas` e a pasta `exclusoes/` em `BACKUP_DIR` |
| `as contas sumiram durante o backup` | O banco foi trocado ou recriado: siga "Restaurar" |
| `a limpeza não rodou` | O dump de hoje foi guardado. Trate o motivo que vem na mesma linha |

Produção nova, ainda sem nenhuma conta, faz o backup e avisa sucesso (P-685). A marca `.com-contas` fica em `BACKUP_DIR`: numa VPS
nova, com o disco vazio, o script não tem como saber que já houve contas.

Resolva em dias: o bucket apaga as cópias aos 29 dias, com o banco preso ou não.

#### Criar o remoto crypt (PO, uma vez)
O `rclone.conf` usado é o do usuário do cron (aqui, `root`; `rclone config file` mostra o caminho). Os nomes abaixo são exemplos (o do `crypt` só com
letras, números, `_` e `-`).

1. **Antes de tudo, gere e guarde no cofre, FORA da VPS, duas frases longas e diferentes: a senha e o sal** (gerador do
   gerenciador de senhas, 32 caracteres ou mais). **Sem as duas o backup não se recupera**: nem o provedor, nem o projeto
   conseguem abrir o arquivo. Se a VPS morrer e elas só estiverem no `rclone.conf` dela, os backups estão perdidos.
2. `apt-get install -y rclone` (ou https://rclone.org/install/) e `rclone config`. Digite tudo no assistente, para nada
   ficar no histórico do shell:
   - `n` (novo), nome `limiar-nuvem`, o tipo do provedor e as credenciais dele (no projeto, Google Cloud Storage: ver abaixo);
   - `n` de novo, nome `limiar-crypt`, tipo `crypt`; `remote` = `limiar-nuvem:<bucket>/limiar`; nomes de arquivo
     `standard` (cifrados); **senha** e **sal** (`password` e `password2`) = os do passo 1, na opção de digitar;
   - **não** ligue `no_data_encryption` (opções avançadas): o script recusa.
3. `chmod 600 "$(rclone config file | tail -1)"`. As senhas ficam no arquivo só ofuscadas (reversíveis): quem lê o
   `rclone.conf` abre os backups. Não o copie para o bucket nem para o git.
4. Configure e rode a primeira vez à mão:
   ```bash
   echo 'BACKUP_RCLONE_REMOTE=limiar-crypt:dumps' >> /srv/limiar/infra/.env     # monitor BACKUP_PING_URL: obrigatório no Google Cloud (abaixo)
   /srv/limiar/infra/backup/pg_dump.sh         # "cópia remota conferida"
   rclone ls limiar-crypt:dumps                # limiar-<data>.dump e .sha256
   rclone ls limiar-nuvem:<bucket>/limiar      # os mesmos, com nomes ilegíveis
   ( crontab -l 2>/dev/null; echo '17 4 * * * /srv/limiar/infra/backup/pg_dump.sh >> /var/log/limiar-backup.log 2>&1' ) | crontab -
   ```
5. **Prove que o cofre basta:** faça o teste de restauração abaixo em outra máquina, criando os dois remotos do zero com a
   senha e o sal tirados do cofre (sem copiar o `rclone.conf` da VPS).

Se algum dump já tiver ido sem cifra para o destino, apague-o de lá (inclusive versões antigas, se o bucket versiona).

O dump é sem dono e sem ACL: a restauração recria os papéis (`roles.sql`) e reaplica o `grants.sql`. Ele não leva senhas de
papéis, mas leva dados pessoais pseudonimizados (os hashes de aparelho/IP são com pepper) e o ledger inteiro.

Teste do script (rclone de verdade sobre um diretório local; `compose` e `curl` falsos, sem Docker nem VPS):
`./backup/test-pg-dump.sh` (precisa do `rclone` instalado; roda no CI).

##### Google Cloud Storage como remoto de baixo (D-192)
Decisão do PO: nível grátis, região `us-east1` (Estados Unidos), na conta Google do projeto, com verificação em duas etapas.
A Política §9 descreve **exatamente** esta configuração: se mudar o provedor, a região ou o prazo, mude a Política junto.
Os nomes das telas são os do [console](https://console.cloud.google.com) em português e podem variar um pouco.

1. **Faturamento.** No cadastro, use **endereço de cobrança no Brasil**: é o que faz o contrato ser com a
   [Google Cloud Brasil](https://cloud.google.com/terms/google-entity). Pede cartão. Se o cadastro começar no **teste grátis de 90
   dias**, **ative a conta paga** antes de ele acabar, senão o Google [fecha a conta e para o
   projeto](https://docs.cloud.google.com/free/docs/free-cloud-features#free-trial-ends), e o backup para. Na conta paga, o
   [nível grátis](https://docs.cloud.google.com/free/docs/free-cloud-features#free-tier-usage-limits) continua e só se paga o
   que passar dele: **5 GB por mês** de armazenamento em `us-east1` (o Google pode mudar o nível, avisando 30 dias antes).
2. **Alerta de gasto** (Faturamento → Orçamentos e alertas → Criar): valor baixo (por exemplo, R$ 5 por mês), avisos por
   e-mail em 50% e 100%. **O alerta [só avisa](https://docs.cloud.google.com/billing/docs/how-to/budgets); não bloqueia a
   cobrança.**
3. **Projeto:** crie um (por exemplo, `limiar-backup`) ligado a esse faturamento. O
   [aditivo de dados](https://cloud.google.com/terms/data-processing-addendum) já faz parte dos termos; abra
   [IAM e administrador → Privacidade e segurança](https://console.cloud.google.com/iam-admin/privacy) e, se aparecer
   "Revisar e aceitar", aceite. Se a página pedir um e-mail para avisos, informe o do projeto (é para lá que vai aviso de
   incidente).
4. **Bucket** (Cloud Storage → Buckets → [Criar](https://docs.cloud.google.com/storage/docs/creating-buckets)):
   - nome único, sem dado pessoal; tipo de local **Região**, `us-east1`; classe **Standard**;
   - **ligue** a prevenção de acesso público; controle de acesso **Uniforme**;
   - em proteção de dados, **desmarque a política de exclusão reversível** (*soft delete*) e **não ligue** controle de versões
     nem retenção. Por padrão, o Google [guarda por 7 dias](https://docs.cloud.google.com/storage/docs/soft-delete) o que é
     apagado, e a Política promete 30 dias, não 37. Depois de criar, confira na aba de proteção do bucket;
   - depois de criar, em **Ciclo de vida → Adicionar regra**: ação **Excluir objeto**, condição **Idade: 29 dias**. É esta
     regra que cumpre os 30 dias da Política, porque a VPS não consegue apagar. São 29 porque o Google aplica a regra com
     algum atraso e [não garante a hora](https://docs.cloud.google.com/storage/docs/lifecycle). Com o backup parado por 29
     dias, **não sobra nenhuma cópia externa**: por isso o monitor do passo 8 é obrigatório.
5. **Conta de serviço** (IAM e administrador → Contas de serviço → Criar), nome `limiar-backup`. **Não dê papel no projeto**
   (pule esse passo). Depois, no **bucket** → Permissões → Conceder acesso: o e-mail da conta de serviço, com os dois papéis
   **Criador de objetos do Storage** (`roles/storage.objectCreator`) e **Leitor de objetos do Storage**
   (`roles/storage.objectViewer`) ([o que cada um permite](https://docs.cloud.google.com/storage/docs/access-control/iam-roles)).
   Assim a VPS envia e confere, mas não consegue apagar nem trocar cópia já enviada.
6. **Chave:** na conta de serviço → Chaves → Adicionar chave → Criar → **JSON**
   ([documentação](https://docs.cloud.google.com/iam/docs/keys-create-delete)). O arquivo baixado **é uma senha**: nunca no
   chat, no e-mail nem no git. Envie para a VPS e apague a cópia do computador (e da lixeira):
   ```bash
   ssh root@<vps> 'mkdir -p -m 700 /root/.config/rclone'              # no seu computador
   scp <arquivo-baixado>.json root@<vps>:/root/.config/rclone/limiar-gcs.json
   ssh root@<vps> 'chmod 600 /root/.config/rclone/limiar-gcs.json'
   ```
   Se o console disser que a criação de chaves está bloqueada, pare e peça ajuda (não mude a política por conta própria).
   **Se suspeitar que a VPS foi invadida, apague a chave no console.** Quem leu o `rclone.conf` também abre as cópias: crie
   um `crypt` com senha e sal novos, e guarde os antigos no cofre até as cópias antigas saírem.
7. **rclone** ([documentação](https://rclone.org/googlecloudstorage/)): no lugar do `n` (novo) `limiar-nuvem` do passo 2 da
   lista acima, acrescente ao `rclone.conf` (o caminho sai de `rclone config file`):
   ```ini
   [limiar-nuvem]
   type = google cloud storage
   service_account_file = /root/.config/rclone/limiar-gcs.json
   bucket_policy_only = true
   no_check_bucket = true
   ```
   (`no_check_bucket`: a conta de serviço não pode consultar nem criar bucket.) Depois crie o `limiar-crypt` como no passo 2,
   com `remote` = `limiar-nuvem:<nome-do-bucket>/limiar`, e siga os passos 3 a 5 (faça o passo 8, abaixo, antes do
   passo 4).
8. **No `.env`**, junto do `BACKUP_RCLONE_REMOTE` (passo 4 da lista acima):
   ```bash
   echo 'BACKUP_REMOTE_KEEP_DAYS=3650' >> /srv/limiar/infra/.env
   echo 'BACKUP_PING_URL=<url do healthchecks.io>' >> /srv/limiar/infra/.env
   ```
   A limpeza é do bucket: sem o `3650`, o script tenta apagar, é recusado e deixa um aviso de erro por dia no log (o backup
   não falha). No monitor, cadastre uma rodada por dia e o aviso por e-mail quando ela não chegar.
9. **Prove que a VPS não apaga**, na primeira vez e quando mexer nos papéis. O segundo comando **tem de falhar com 403**:
   ```bash
   date > /tmp/prova && rclone copyto /tmp/prova limiar-crypt:teste/prova
   rclone deletefile limiar-crypt:teste/prova          # 403; a regra do bucket apaga este arquivo depois
   ```
10. **Conferir o uso** (todo mês, junto do teste de restauração): `rclone size limiar-nuvem:<nome-do-bucket>` tem de ficar
    **abaixo de 5 GB** (com 30 cópias, cada uma pode ter até uns 160 MB); `rclone lsl limiar-crypt:dumps` sem cópia com mais
    de 30 dias; e Faturamento → Relatórios sem cobrança. Se o tamanho passar, avise antes de mexer no prazo de 30 dias, que
    está na Política.
11. **Teste em outra máquina:** crie uma segunda conta de serviço, `limiar-restauracao`, **só** com
    `roles/storage.objectViewer` no bucket. A chave dela nasce para o teste e é **apagada no console** no fim.

### Lista de contas excluídas, de hora em hora (P-541)
Um backup restaurado traria de volta quem excluiu a conta depois dele. `backup/export-deletions.sh` manda para fora da VPS a lista
das exclusões dos últimos 40 dias (código aleatório da conta e data, nada mais), pelo mesmo remoto `crypt`, em
`<remoto>/exclusoes/`. Cada envio é um arquivo novo e completo; quem apaga os antigos é o bucket, como nos dumps. Usa a
configuração do `pg_dump.sh`; não há nada a criar no Google.

**Ligar (uma vez, depois de o backup diário funcionar e de a migração da M4-T33 estar aplicada):**
```bash
/srv/limiar/infra/backup/export-deletions.sh                 # "ok: exclusoes, N linha(s), cópia remota conferida"; sem nenhuma conta no banco, "nada a exportar" (e falha, se já houve listas)
rclone lsl limiar-crypt:dumps/exclusoes                      # exclusoes-<data>.csv
echo 'BACKUP_DELETIONS_PING_URL=<url de OUTRO monitor, com aviso se passar 2 h sem chegar>' >> /srv/limiar/infra/.env
( crontab -l 2>/dev/null; echo '41 * * * * /srv/limiar/infra/backup/export-deletions.sh >> /var/log/limiar-exclusoes.log 2>&1' ) | crontab -
```
São uns 720 envios por mês, dentro das 5.000 operações de gravação do nível grátis. O teste (`./backup/test-deletions.sh`) roda
junto do `test-pg-dump.sh`.

### Compra de fichas (M4-T39, `docs/03` §3.9)
**Consoles e `.env`** (nada disso existe ainda; a prova real é a P-621). Os valores entram no `.env` da VPS, nunca no git; a lista está no
`.env.example`.
- **Google:** 1) num projeto do Google Cloud, ligue a *Google Play Android Developer API* e o *Pub/Sub*; 2) crie uma conta de serviço
  **só para a compra** e convide-a no Play Console, **só no app Limiar**, com ver dados financeiros e gerenciar pedidos, sem publicar
  versões; 3) crie o tópico, com `google-play-developer-notifications@system.gserviceaccount.com` como *Pub/Sub Publisher*, e a assinatura
  **push com autenticação** para `https://<domínio>/api/stores/google/notifications`, com o mesmo endereço como *audience*; 4) no Play
  Console, *Monetization setup*, aponte o tópico e escolha assinaturas, compras anuladas **e** todos os produtos avulsos.
- **Apple:** 1) *Users and Access → Integrations*: gere a chave de **In-App Purchase** (o `.p8` só baixa uma vez: guarde no cofre); 2) *App
  Information*: `https://<domínio>/api/stores/apple/notifications` em produção e em sandbox, **versão 2**.
- Depois do lançamento, o staging fica **sem** essas chaves e **sem** a assinatura do Pub/Sub: as lojas têm um app só, e ele receberia as
  compras da produção.

**Comandos** (na VPS, em `infra/`). Sem `--confirmar` é ensaio: mostra o que faria e não grava. Todo comando que muda algo pede
`--operador` e `--motivo` (sem dado pessoal).
```bash
lc() { docker compose exec api dotnet Limiar.Server.dll compra "$@"; }
lc achar --loja google --recibo GPA.0000-0000-0000-00000              # Apple: o número do pedido que está no recibo do jogador
lc reembolso iniciar  --id 7 --pedido-em 2027-03-08 --operador po --motivo 'pedido por e-mail'   # retira as fichas
#   … devolva o dinheiro: na loja, sempre com a opção de REVOGAR; ou por fora (Pix) …
lc reembolso concluir --id 7 --por loja --operador po --motivo 'devolvido no console'            # ou --por fora
lc reembolso desfazer --id 7 --operador po --motivo 'a devolução falhou'                          # as fichas voltam
lc revisar --conta <uuid> --operador po --motivo 'revisado, uso normal'                           # libera a suspensão
lc venda desligar --operador po --motivo 'motivo da pausa'                                        # vale na hora, sem reiniciar
lc sandbox ligar --dias 7 --operador po --motivo 'revisão da Apple'                               # desliga sozinho; no máximo 14 dias
```
Sempre `iniciar` **antes** de devolver o dinheiro, um por vez, da compra mais antiga para a mais nova. Os alertas `48xx` que chegam no
Telegram estão explicados em `docs/03` §3.9.12; o detalhe fica em `docker compose logs api | grep 'ALERTA COMPRA'`.

**Compra em dúvida na Apple (P-659, `docs/03` §3.9.9).** O alerta 4802 com `no_account` ou `not_paid` diz que alguém pagou e não
recebeu, e o pacote fica preso no aparelho. No Google não há o que fazer: o dinheiro volta em até 3 dias. Na Apple:
1. **Ache a compra.** Peça ao jogador o número do pedido (está no recibo que a Apple manda por e-mail) e o código da conta (Perfil do
   app). `lc achar` tem de mostrar `EM DÚVIDA` e o mesmo número de compra do alerta. Sem o contato do jogador, espere: não credite por palpite.
2. **Confira.** O recibo é prova de quem **pagou**, não da conta: peça o e-mail original da Apple encaminhado, não só um print. Valor, pacote
   e data têm de bater com a tela. Se a tela já mostra uma conta, só ela pode receber. O ensaio do `creditar` pergunta à Apple se o dinheiro está conosco.
   `apresentada por` é a conta do primeiro aparelho que trouxe a transação, e só o aparelho que comprou tem o número dela: é o melhor
   sinal de quem pagou, mas não é prova. Tem de ser a conta que o jogador informou. Se diz `nenhum app ainda`, peça que ele abra o app e olhe de novo.
   Se continuar assim numa compra que a Apple devolveu e depois desfez, o app já a encerrou e não a reenvia: decida só pelo recibo.
   Em `not_paid`, abra também o App Store Connect: o produto tem de ser *Consumable* e sem oferta. Corrija lá, ou a próxima compra cai no mesmo caso.
3. **Escolha:**
```bash
lc creditar --id 7 --conta <uuid> --operador po --motivo 'recibo e conta conferidos'     # fichas na conta; repita com --confirmar
lc liberar  --id 7 --operador po --motivo 'não deu para saber de quem é'                  # sem fichas; só solta o pacote
```
4. **Avise o jogador** para fechar e abrir o app: é aí que o pacote volta à venda. No `liberar`, o dinheiro **não** volta sozinho: ele pede
   em reportaproblem.apple.com.

- `ATENÇÃO: o pagamento é anterior à criação desta conta`: aparelho restaurado ou recibo de outra pessoa. Na dúvida, não credite.
- `quem apresentou a transação foi …, e não a conta indicada` ou `mais de uma conta apresentou`: pode ser quem trocou de conta no mesmo
  aparelho, ou um recibo alheio. Só credite se o jogador explicar e o e-mail original confirmar.
- `a Apple já devolveu N% do valor`: o comando credita o pacote **inteiro**. Se não for o caso, use `liberar`.
- `a conta tinha dívida`: o crédito paga a dívida primeiro, e o jogador vê menos fichas do que comprou. Avise-o.
- `compras suspensas` ou `a conta está suspensa`: o que foi pago é entregue assim mesmo, mas olhe o histórico antes.
- `a loja já devolveu o dinheiro`: não há o que creditar, e o pacote já está solto.
- Creditou e o reembolso chegou depois: o servidor retira as fichas sozinho. Creditou na conta errada: troque (abaixo).

**Creditou na conta errada (P-662).** O mesmo comando tira as fichas da conta errada e credita a certa, de uma vez. Só vale para crédito
que você fez com `lc creditar`; compra que o app creditou é de quem comprou e nunca troca de conta.
```bash
lc creditar --id 7 --conta <uuid certa> --trocar-de <uuid errada> --operador po --motivo 'uuid trocado no comando de ontem'   # repita com --confirmar
```
- Se a conta errada já gastou, sai o que ela tem e o resto vira dívida dela: tudo o que ganhar abate, e ela não compra enquanto dever. O
  ensaio mostra quanto. Avise as duas pessoas, sem dizer a uma o código, o nome nem o pagamento da outra.
- `repasse suspeito … a MESMA que vai receber`: as fichas podem já ter ido para a conta certa pela mesa. Não confirme; chame o Security.
- `a compra não tem mais conta`: a conta errada foi excluída. Só resta o jogador pedir o reembolso à Apple.
- Ao refazer os comandos depois de restaurar um backup, dois `creditar` da mesma compra são uma troca: vale a conta do último. Se a tela
  do `lc achar` ainda mostra a compra em dúvida, faça só ele, sem `--trocar-de`.

### Restaurar (roteiro, e teste em máquina limpa)
> **Nunca restaure uma cópia com mais de 40 dias**, nem do nosso backup nem da hospedagem: a lista de contas excluídas só cobre
> 40, e a Política de Privacidade promete isso. **Nunca abra a api num banco restaurado antes de reaplicar a lista.** A api também se
> recusa a abrir sozinha nesse caso ("A api não abre: trava de restauração", abaixo).

**Teste (rode uma vez por mês e depois de mudar o backup)**, em qualquer máquina com Docker e `rclone` com o `limiar-crypt`
configurado, sem tocar no banco real. Baixe **pelo remoto crypt**, que decifra (baixado direto do bucket, o arquivo vem
cifrado e o `restore-test.sh` recusa):
```bash
umask 077; mkdir -p /tmp/restore
rclone copy limiar-crypt:dumps /tmp/restore/ --include 'limiar-<data>.dump*'      # o dump e o .sha256
./backup/restore-test.sh /tmp/restore/limiar-<data>.dump
# sobe um postgres:17-alpine descartável, recria os papéis, pg_restore, grants.sql e confere: sha256, tabelas, 6 triggers
# append-only, carteira = Σ chip_ledger por conta, banca = Σ house_ledger, nenhum saldo negativo, limiar_app recusado. Termina com "Restauração ok."
rm -rf /tmp/restore                                                               # o arquivo baixado está decifrado
```
**Desastre real (VPS nova ou volume perdido):** 0) recrie o `limiar-crypt` com a senha e o sal do cofre e baixe o dump como
acima; 1) siga "Subir o PostgreSQL" até o passo 2 (volume vazio, papéis criados);
2) `docker compose exec -T postgres pg_restore -U postgres -d limiar --no-owner --no-acl --role=limiar_owner --exit-on-error < limiar-<data>.dump`;
3) `docker compose run --rm migrate` (aplica o que faltar e reaplica os grants); 4) **reaplique as exclusões** (abaixo), com a api
ainda parada (isso também desliga a venda de fichas: "Religar a venda", abaixo), e **refaça as suspensões** (abaixo); 5) **libere a trava**
como `restaurado` (abaixo) e `docker compose up -d api`: o crash recovery devolve às carteiras o escrow das mesas que estavam abertas no
backup (`crash_refund`). Ajuste feito depois do backup se perde: o RPO é de até 24 h.

**Reaplicar as exclusões:**
```bash
umask 077; mkdir -p /tmp/restore
for f in $(rclone lsf limiar-crypt:dumps/exclusoes | sort | tail -5); do echo "$f $(rclone cat limiar-crypt:dumps/exclusoes/$f | head -1)"; done
# vale a mais nova gerada ANTES da restauração. Compare o "linhas=" das cinco (item 1)
rclone copy limiar-crypt:dumps/exclusoes/exclusoes-<data>.csv /tmp/restore/
./backup/reapply-deletions.sh /tmp/restore/exclusoes-<data>.csv                  # confere: não grava nada
./backup/reapply-deletions.sh /tmp/restore/exclusoes-<data>.csv --confirmar      # grava
rm -rf /tmp/restore
```
1. **Desconfie de lista com muito menos linhas que as anteriores** (ex.: `linhas=0` depois de `linhas=30`): ela saiu de um banco errado ou
   vazio. Use a última com a contagem normal, e na liberação, `--sem-lista-mais-nova`.
2. **Leia o quadro antes de confirmar.** Muitas contas de uma vez, ou qualquer linha `suspeita`, pode ser uma lista adulterada por
   quem invadiu a api: pare e chame o Security. A linha suspeita nunca é aplicada.
3. Se saiu `em mesa, a api termina: N`, são contas com ficha em mesa no backup: a api as exclui sozinha minutos depois de abrir.
4. Perde-se quem excluiu depois da hora da lista (até 1 h) e os pedidos feitos pelo site que ainda estavam na espera: confira os
   e-mails de exclusão desde a data do backup e agende de novo.

**Religar a venda de fichas (P-622):** o `reapply-deletions.sh` deixa a venda e o sandbox **desligados** no banco restaurado, porque o
banco voltou no tempo e o dinheiro não. Suba a api e, antes de religar:
```bash
rclone copy limiar-crypt:dumps/compras/compras-<data>.csv /tmp/restore/          # os seus comandos dos últimos 40 dias
```
1. **Leia a lista e compare com os seus comprovantes** (Pix, consoles, e-mails). Uma api invadida poderia ter posto linhas nela: não
   refaça o que você não reconhece, e chame o Security. Ela não tem a última hora antes do desastre.
2. Refaça, na ordem, cada `reembolso-iniciar` e `reembolso-concluir` posterior ao backup (seção "Compra de fichas"). Um reembolso pago por
   fora é o caso que ninguém mais conhece: sem refazer, o jogador fica com o dinheiro e as fichas. Ache a compra pelo número da
   transação (`compra achar`): o id interno pode ter mudado. Refaça também cada `revisar`, `creditar` (a conta está
   na lista) e `liberar`.
3. `docker compose exec api dotnet Limiar.Server.dll compra conferir --dias 90`: pergunta às lojas sobre cada compra creditada. Repita se
   sair "sem resposta".
4. Compra feita **depois** do backup: na Apple a varredura a credita de novo sozinha, se a abertura estava no backup. No Google não há
   lista de compras pagas: ela só aparece pelo e-mail do jogador com o recibo. Confira no Play Console e devolva o dinheiro por lá.
5. `compra venda ligar`. O sandbox só se liga de novo se uma revisão da Apple estiver em andamento.

**Refazer as suspensões:** a conta suspensa **depois** do backup volta ativa, e o registro da suspensão some junto. Antes de abrir a
api, repita `conta-suspender.sql` para cada uma (`docs/release/ajuste-manual-de-fichas.md` §11), com a conta e a flag que quem opera
guardou fora do banco. Se a flag também não existe mais no backup, o comando recusa: chame o
Security antes de abrir a api. Reativação feita depois do backup também se perde: repita `conta-reativar.sql`.

**Cópia semanal da hospedagem (a VPS inteira):** ela sobe os containers sozinha. A api percebe que o banco voltou no tempo e **não abre**
(próxima seção). Mesmo assim, comece por `cd /srv/limiar/infra && docker compose stop api`, porque duas cópias escapam da trava: a
de menos de 1 hora e a feita **antes** de a trava estar no ar. Nesta última, com a api parada, atualize o código e rode o `migrate`
antes de reaplicar a lista: a trava passa a existir ali. Depois: exclusões, suspensões, liberar como `restaurado` e
`docker compose up -d api`. A regra dos 40 dias vale igual.

### A api não abre: trava de restauração (P-572, `docs/03` §3.8.6)
O log (`docker compose logs --tail 20 api`) diz `TRAVA DE RESTAURAÇÃO`: a última batida da api neste banco tem mais de 1 hora. Ou o banco
voltou de uma cópia, ou a api ficou parada esse tempo. Ela tenta de novo sozinha, sem mexer no banco, até você liberar. A lista de
exclusões de hora em hora também para de sair, e o monitor dela avisa. O backup diário também para, e não apaga nada.

**Alguém restaurou alguma coisa** (a VPS, o volume, um dump)? Na dúvida, trate como restaurado: reaplicar a lista não faz mal.
```bash
cd /srv/limiar/infra && docker compose stop api
# 1) reaplique as exclusões, com --confirmar, e refaça as suspensões ("Restaurar", acima)
./backup/release-restore-hold.sh restaurado --operador po --motivo 'cópia da hospedagem de 20/12'
docker compose up -d api                                     # 2) em até 1 hora; depois, "Religar a venda de fichas"
```
**Nada foi restaurado**, a api só ficou parada (manutenção longa, queda da hospedagem):
```bash
cd /srv/limiar/infra && docker compose stop api              # presa, ela fica reiniciando
./backup/release-restore-hold.sh parada --operador po --motivo 'manutenção de 3 h na hospedagem'
docker compose up -d api
```
Cada recusa diz o que fazer:

| `RECUSADO` | Próximo passo |
|---|---|
| a api está no ar ou reiniciando | `docker compose stop api` e repita |
| `parada`: há uma lista mais nova do que o banco poderia ter gerado | O banco voltou no tempo: siga o caminho `restaurado`. Exceções abaixo |
| `parada`: lista bem anterior à batida, nenhuma lista, ou destino ilegível | Não há prova. Só com certeza de que nada foi restaurado, repita com `--sem-conferir`; na dúvida, `restaurado` |
| `parada`: mais de 40 dias, ou banco sem a marca | Mais de 40 dias: pare e fale com o Security. Sem a marca: `restaurado` |
| `restaurado`: não reaplicada, ou reaplicada há mais de 24 h | `reapply-deletions.sh` com `--confirmar`. Se **nunca** existiu lista (a P-541 não estava ligada), `--sem-lista-mais-nova`: leia os dois avisos, rode o comando que desliga a venda e procure os pedidos de exclusão nos e-mails |
| `restaurado`: não deu para ler o destino, ou há arquivos que não abrem, e pode haver lista lá | Confira o `BACKUP_RCLONE_REMOTE` e a senha e o sal do `limiar-crypt` com os do cofre: com a senha errada, o rclone diz que a pasta não existe. Fora do ar, espere voltar. Só se ele se perdeu de vez, tire `BACKUP_RCLONE_REMOTE` do `.env` e repita |
| `restaurado`: a lista reaplicada é anterior à batida, ou existe outra mais nova | Reaplique a mais nova. Se não existe nenhuma que sirva, `--sem-lista-mais-nova`: quem excluiu depois da lista reaplicada **volta à vida**, então procure os pedidos nos e-mails |

Cada liberação vale uma vez e fica na tabela `restore_releases`, com quem liberou, por quê e se usou uma dessas saídas.

**Primeiro deploy da trava num banco que já tem contas (staging):** a marca nasce da última atividade dos jogadores. Se ninguém jogou na
última hora, libere uma vez. Depois do drain e do monitor ("Atualizar"):
```bash
docker compose build api && docker compose stop api
docker compose run --rm --build migrate
./backup/release-restore-hold.sh parada --operador po --motivo 'primeiro deploy da trava' --sem-conferir
docker compose up -d api
```
"A trava está aberta: nada a liberar" também serve. Produção nova, sem contas, não precisa disso. **Manutenção planejada de mais de
1 hora:** conte com a liberação no fim.

**Voltar para a imagem anterior da api** é só temporário: ela não bate. Depois de 1 hora a trava fecha com a api antiga **no ar**: ela
segue atendendo, mas a lista de exclusões para de sair e o monitor avisa. Enquanto isso, quem excluir a conta não entra em lista nenhuma:
volte para a versão nova o quanto antes. Na volta: `docker compose stop api`, `release-restore-hold.sh parada …` e
`docker compose up -d api`. Se você voltou também os scripts (`git checkout`), eles seguiram exportando, e a recusa pela lista mais nova é
esperada: nesse caso, e no primeiro deploy, use `--sem-conferir`. O backup diário também para depois de 1 hora. Para ter um dump nesse
período, libere como acima e rode `./backup/pg_dump.sh` à mão em até 1 hora.

### Excluir uma conta pedida pelo site (M4-T33, `03` §3.8.6)
O pedido chega por e-mail. A resposta é **sempre a mesma**, ache ou não a conta: "Recebemos o pedido. Se os dados baterem, a
exclusão sai em até 30 dias. Se quiser, mande o código da conta (Perfil do app) ou mais dados."
```bash
cd /srv/limiar/infra
lim() { local f=$1; shift; docker compose exec -T postgres psql -X -q -U limiar_app -d limiar "$@" -f - < "../docs/qa/$f"; }
lim conta-excluir-achar.sql -v conta=<código>                                             # com o código da conta
lim conta-excluir-achar.sql -v nome=<nome> -v mes=2026-12 -v loja=google                  # sem o código: dois fatos (mes, tema, loja)
lim conta-excluir-agendar.sql -v conta=<código> -v prova=<codigo|tema|recibo|mes-e-loja>  # ensaio; repita com -v confirmar=SIM
lim conta-excluir-agendar.sql -v conta=<código> -v desfazer=SIM -v confirmar=SIM          # o dono desistiu por e-mail
```
Só agende com `UMA conta`. A espera é de 7 dias, ou 30 quando a prova é só o mês e a loja. A api exclui sozinha no vencimento; quem
abrir o app nesse tempo pode cancelar, e um pedido sem o código cai se a conta for usada. Não guarde o e-mail no banco nem no git.

**Conta suspensa e pedido sem o código** (o comando mostra um `AVISO`): ela não abre o app, então nada segura o pedido de outra
pessoa. Com contestação aberta, **não agende**; se a contestação chegar depois, desfaça na hora com `-v desfazer=SIM`.

### Conta salva na loja (M4-T33, `03` §3.8.10)
No `.env`: `GOOGLE_GAMES_APPLICATION_ID`, `GOOGLE_WEB_CLIENT_ID` e `GOOGLE_WEB_CLIENT_SECRET` (os três ou nenhum: pela metade a api
não sobe) e, **só depois da prova em iPhone** (P-540), `APPLE_BUNDLE_ID`. Vazios, a loja responde `501` e o resto funciona. A api passa
a chamar `oauth2.googleapis.com`, `games.googleapis.com` e `static.gc.apple.com`. **Guarde o `DEVICE_PEPPER` fora da VPS:** sem
ele, todo vínculo com a loja se perde.

### Social e push (S1; `docs/03` §3.10 e §3.11)
Os dois nascem **desligados** e **ligar é decisão do PO** (inclui Política de Privacidade e formulários das lojas). Sem linha
nova no `.env`, nada muda. A sala privada não tem opção aqui: a api recusa subir com ela. Hoje nenhuma rota da api envia push:
ligar o push só valida as chaves, até o convite entrar.

Os comandos abaixo são os do staging. **Na produção**, em `/srv/limiar-prod/infra`, todo `docker compose` leva o prefixo
`./conferir-ambiente.sh` (por exemplo, `./conferir-ambiente.sh docker compose up -d api`) e `PUSH_DRY_RUN` não vale.

**Antes:** versão com as migrações do social no ar (`deploy.sh`) e PostgreSQL ligado. Toda troca da api segue "Trocar o
container da api" (build, drain, monitor).

**Social.** `printf '\nSOCIAL_ENABLED=true\n' >> .env` e `docker compose up -d api`.

**Chaves do push** (uma vez; o código só as lê por variável, em base64 numa linha). Nunca no git, em chat, PR ou captura. Copie o
arquivo do cofre para `/root` na VPS (`.p8` da chave de APNs; JSON de uma conta de serviço só para o FCM), e, em `infra/`:
```bash
chmod 600 /root/apns.p8 /root/fcm.json .env
sed -i '/^PUSH_APPLE_PRIVATE_KEY=/d;/^PUSH_FCM_SERVICE_ACCOUNT=/d' .env
printf '\nPUSH_APPLE_PRIVATE_KEY=%s\n' "$(base64 -w0 /root/apns.p8)" >> .env
printf '\nPUSH_FCM_SERVICE_ACCOUNT=%s\n' "$(base64 -w0 /root/fcm.json)" >> .env
shred -u /root/apns.p8 /root/fcm.json
```
Só um dos canais: faça só as linhas dele. Complete `PUSH_APPLE_BUNDLE_ID`, `PUSH_APPLE_TEAM_ID`, `PUSH_APPLE_KEY_ID` e
`PUSH_FCM_PROJECT_ID`: **cada canal por inteiro ou nenhum**, senão a api não sobe (mesmo desligada).

**Push.** Primeiro, no staging, `PUSH_DRY_RUN=true` e `docker compose up -d api`: a api sobe se as chaves forem aceitas, sem
entregar nada. Para entregar: `PUSH_ENABLED=true`, sem o `PUSH_DRY_RUN`, e `docker compose up -d api`.

**Desligar:** apague (ou ponha `false`) `SOCIAL_ENABLED` e `PUSH_ENABLED` e rode `docker compose up -d api`. Para retirar também
as chaves, apague as linhas `PUSH_APPLE_*` e `PUSH_FCM_*`.

**Conferir que está desligado** (não mostra chave nenhuma; **não** cole a saída inteira de `docker compose config` nem do `env`):
```bash
docker compose exec -T api printenv Social__Enabled Push__Enabled                      # false, false
docker compose exec -T api sh -c 'env | grep -cE "^Push__(Apple|Fcm)__[^=]+=."'       # 0 = nenhuma chave de push
curl -s -o /dev/null -w '%{http_code}\n' https://<domínio>/api/friends                 # 404
```

**Falhas de envio** saem no log da api (`docker compose logs api | grep 'Push '`). O monitor avisa no Telegram (`AVISO PUSH`, no
máximo 1 por hora por provedor e código) só as de configuração ou defeito: `Unauthorized`, `LoginRefused`, `Rejected` e
`Unexpected`. Não muda o resultado do monitor nem o deploy.

### Trocar senha de papel
```bash
docker compose exec -T postgres psql -U postgres -c "ALTER ROLE limiar_app PASSWORD '<nova>'"   # e edite LIMIAR_APP_PASSWORD no .env
docker compose up -d api                                                                        # recria a api com a connection string nova
```
(Com `ALTER ROLE limiar_owner …` é igual, sem recriar nada além do `.env`.)

### Teste sem a VPS (como esta task foi validada)
`docker compose -p limiartest --env-file <env de teste> up -d postgres`, `run --rm migrate`, `up -d api`, `verify-roles.sh` com
`COMPOSE_PROJECT_NAME=limiartest`. Os testes de CI (`DbRolesTests`, Testcontainers) rodam os mesmos `roles.sql`/`grants.sql`.

## Alerta da reação à INV-02 (M4-T27, P-150)
A api conta e loga a violação da INV-02 (`04` A7): `EventId` **4401**, **4402** e **4404** (`Critical`) página o operador. Sem
monitor, o `docker logs` ninguém lê; por isso o `monitor/integrity-watch.sh` roda no **host**, pelo cron, sem Prometheus, Grafana
nem agente (regra de ouro 11). A cada rodada ele (1) lê o log da api desde a rodada anterior atrás dos três `EventId` (o 4403 é
`Warning` e não paga) e (2) lê `GET /admin/integrity` por dentro do container (só `127.0.0.1`; `03` §7) e vê se algum contador
"sempre 0" **subiu**. Qualquer um dos dois dispara o alerta (exit 1); falha da própria rodada sai com 2 e aparece no log do cron. Sem o log lido sai **sempre** 2,
mesmo que um alerta tenha saído pelos contadores ou que um pendente tenha sido reenviado.
Se `/admin/integrity` não responde (api fora do ar ou em laço de reinício), a violação
achada no log **é avisada assim mesmo**, dizendo que os contadores não foram lidos; a mesma linha não volta nas rodadas
seguintes. Cada leitura (log e contadores) tem prazo de até 10 s, então uma api pendurada vale como api fora do ar.
Se é a leitura do **log** que falha ou passa do prazo, os contadores são lidos assim mesmo e o que subiu é avisado; a
rodada sai 2 (também quando só reenvia um pendente), sem heartbeat, e o log sem ler é lido na rodada seguinte (a mesma violação pode então gerar um segundo aviso).
O 4404 não tem contador: só chega quando o log volta.
O **4405** (`TableStuck`, `Critical`; P-362) vai pelo mesmo canal e também não tem contador: uma mesa travou aplicando um comando e
ninguém entra, sai nem recompra em mesa nenhuma. Não é violação da INV-02 e nenhuma ficha está em risco. Veja
`docker compose logs api | grep 'ALERTA MESA TRAVADA'`: se não veio o 4406 (destravou), guarde o log e reinicie a api à mão; o
crash recovery devolve os stacks do fim da última mão.
Se o Telegram não aceita (só `2xx` com `"ok":true` é entrega), o alerta fica **pendente** e vai de novo a cada minuto até o
canal aceitar, sem heartbeat e com exit 1 enquanto isso (2 se o log não foi lido); os alertas novos somam no mesmo registro,
então o canal que volta recebe **uma** mensagem.
O alerta vai para `ALERT_LOG` (`/var/log/limiar-integrity.alerts`), para o syslog (`logger`, prioridade `user.crit`) e, com
`TELEGRAM_BOT_TOKEN` e `TELEGRAM_CHAT_ID` no `.env`, para o Telegram (`sendMessage` do Bot API; M4-T36). O texto que sai da
VPS só leva EventId, contagens e contadores; mesa, chave e valores ficam no log local
(`docker compose logs api | grep 'ALERTA INV-02'`). Sem o Telegram configurado, **ninguém é acordado**.
O teste do script roda sem a VPS e sem Docker: `./monitor/test-integrity-watch.sh` (usa um Telegram falso local; `python3`).

### Ligar o alerta no Telegram (PO, uma vez)

> **O token do bot é uma senha.** Quem o tiver manda e lê mensagens pelo bot. Não cole o token em chat, PR, e-mail ou
> captura de tela, e não mande para nenhum agente. Vazou: no @BotFather, `/revoke`, e refaça o passo 3.

**1. Criar o bot** (no celular ou computador com o Telegram instalado)
1. Na busca do Telegram, abra **@BotFather** (o oficial tem o selo azul de verificado) e toque em **Iniciar**.
2. Mande `/newbot`.
3. Ele pede um nome: por exemplo, `Limiar Alertas`.
4. Depois pede um nome de usuário, que precisa terminar em `bot` e não pode existir: por exemplo, `limiar_alertas_x7_bot`.
5. A resposta traz o **token**, no formato `123456789:AA...`. Deixe essa conversa aberta para copiar no passo 3.

**2. Falar com o bot.** Toque no link `t.me/<usuario_do_bot>` da resposta do BotFather, depois em **Iniciar** (ou mande
`/start`). Sem isso o bot não pode escrever para você. O bot não responde nada: é esperado.

**3. Guardar o token na VPS** (terminal da VPS, depois do merge desta mudança):
```bash
cd /srv/limiar/infra        # o código já está no ar: o staging só é atualizado pelo deploy.sh ("Atualizar")
sed -i '/^TELEGRAM_BOT_TOKEN=/d;/^TELEGRAM_CHAT_ID=/d' .env
```
Agora cole **a linha abaixo sozinha** (junto com outra, o terminal pode engolir o comando e o token apareceria na tela), aperte
Enter, cole o token quando ela pedir (ele não aparece na tela nem fica no histórico) e aperte Enter de novo:
```bash
read -rsp 'Cole o token e aperte Enter: ' T; echo; chmod 600 .env; printf '\nTELEGRAM_BOT_TOKEN=%s\n' "$T" >> .env; unset T
```

**4. Achar o chat id** (o número da sua conversa com o bot):
```bash
./monitor/integrity-watch.sh --chat-id
```
Sai uma linha como `TELEGRAM_CHAT_ID=123456789`. Grave-a, trocando o número pelo seu:
```bash
echo 'TELEGRAM_CHAT_ID=123456789' >> .env
```
Se sair mais de uma linha (um estranho que achou o bot também aparece), o número certo é o que fizer a mensagem do passo 5
chegar no **seu** celular. Se disser `nenhuma conversa`, repita o passo 2 (o Telegram só guarda as mensagens por 24 h) e rode de novo. Para avisar um
grupo: ponha o bot no grupo, mande `/start@<usuario_do_bot>` lá e use o número negativo que aparecer.

**5. Testar o canal:**
```bash
./monitor/integrity-watch.sh --test; echo "saiu $?"
```
Esperado: a mensagem de teste no celular e `saiu 0`. Se sair `2`, a linha diz o que conferir (token, chat id ou `/start`).

**6. Instalar o cron** (como `root`; rodar de novo não duplica):
```bash
( crontab -l 2>/dev/null | grep -v 'integrity-watch.sh'; echo '* * * * * /srv/limiar/infra/monitor/integrity-watch.sh >> /var/log/limiar-integrity.log 2>&1' ) | crontab -
```
Opcional, para o silêncio do cron também virar alerta: `echo 'ALERT_HEARTBEAT_URL=<url do healthchecks.io>' >> .env`.

**7. Disparar o alerta de teste** (o caminho inteiro: log da api → cron → Telegram; não toca ficha nenhuma). Espere um
minuto depois do passo 6 e escreva uma linha falsa no log da api:
```bash
docker compose exec -T api sh -c 'echo "crit: Teste[4402]" > /proc/1/fd/1'
```
Em até 1 minuto chega no celular `ALERTA INV-02 [...] log: 4402×1 ...`. No minuto seguinte não chega mais nada.

**8. Evidência** (P-190, DoD da M4-T27 e item da reação em `04` A6). Cole no PR ou mande ao Orquestrador:
```bash
crontab -l | grep integrity-watch
tail -3 /var/log/limiar-integrity.alerts
tail -5 /var/log/limiar-integrity.log
```
mais uma captura da mensagem no celular e o resultado de "Conferir o log do Traefik" (seção da borda do Coolify).
**Nunca cole o `.env`, o token nem o chat do BotFather.**

A violação de verdade não tem rota que a provoque (fechada pela M4-T19); o `AdminIntegrityTests` do CI prova a rota e o
contador depois da violação injetada (INV02-R1). `./smoke.sh` confere que `/admin/integrity` dá `404` com
`X-Limiar-Edge: admin-blocked` pela borda.

**Estado entre rodadas** (`ALERT_STATE_DIR`, padrão `/var/lib/limiar-monitor`):
- `last_run`: de quando o log é lido na próxima rodada. Avança quando o log e os contadores foram lidos, ou quando o que o
  log mostrou já virou alerta. Não avança se a leitura do log falhou.
- `pending`: o alerta que o Telegram ainda não aceitou (contagem por `EventId`, quanto cada contador subiu; sem mesa, chave
  nem token; tamanho fixo). Entregue, vira `pending.sent` (só o último). Ilegível, o aviso sai dizendo isso. Sem
  Telegram configurado não se cria pendente, mas o que já existe **fica** (a rodada sai 1, ou 2 sem o log, sem heartbeat) até o canal voltar:
  dá para tirar o token ruim e pôr o certo depois. **Não apague `pending` à mão** sem antes anotar o que está nele.
- Os contadores "sempre 0" (`ledgerViolations`, `cashOutRefusals`, `suspendedTables`, `cashOutReplays` e
  `conservationViolations`) e o `longHeldSeats` (assento há mais de 5 min em quarentena ou retido, SEC-M4L2-07) são guardados e comparados **um a um** (arquivo `counters`, uma linha `contador=valor`): qualquer
  um que sobe alerta, mesmo que outro tenha caído. A base só avança quando `/admin/integrity` responde.
- A hora do boot da api (`bootedAtMs`, arquivo `boot`) detecta o reinício: se mudou desde a rodada anterior, a base dos
  contadores volta a 0. Numa api sem o campo, um contador que caiu faz o mesmo.
- `quarantinedSeats` ou `retainedSeats` > 0 por **5 rodadas seguidas** (arquivo `observe`) viram uma linha de `AVISO` no log
  do cron (`/var/log/limiar-integrity.log`), repetida quando a contagem chega a um múltiplo de 60 rodadas. Não vai ao Telegram,
  ao `ALERT_LOG` nem ao syslog e não muda o exit: é carteira ou escrow instável (`04` A7.4); confira o log da api.
- O estado no formato antigo (um número só, a soma dos contadores) é convertido na 1ª rodada: a leitura atual vira a base,
  sem alerta pelos contadores nessa rodada (o alerta pelo log continua valendo).

## IPs fixos na `edge-limiar` (P-16)

| Container | IP | Por quê |
|---|---|---|
| Borda (Traefik ou Caddy) | `10.89.10.2` | A api só aceita `X-Forwarded-For` desse IP (`PROXY_IP`). Com outro, todos os jogadores ficam com o IP do proxy e os limites por IP valem para o servidor inteiro |
| `api` | `10.89.10.10` (`API_EDGE_IP`) | Fora do `.2`: sem IP fixo, num reboot a api podia ganhar o `.2`, e a borda de todos os projetos não subiria |
| Site público | `10.89.10.11` (`SITE_EDGE_IP`) | O mesmo motivo |

Na produção, a rede é a `edge-limiar-prod`: borda em `10.89.20.2` e api em `10.89.20.10`.

Não é preciso recriar a rede: a api pega o IP fixo na próxima troca do container ("Atualizar"). Conferir:
```bash
docker network inspect edge-limiar --format '{{range .Containers}}{{.Name}} {{.IPv4Address}}{{"\n"}}{{end}}'
```
Na borda Caddy, o `proxy/docker-compose.yml` ainda reserva os IPs dinâmicos de `.128` para cima (`ip_range`).

## Token de tester (M3-T16)

O staging não tem `/dev/token` (só existe em Development com `DevAuth:Enabled`, SEC-T12-08) e o auth guest (M4-T3) só existe com o `postgres` ligado (seção "PostgreSQL"; no staging, ligado).
Para o app e o `smoke.sh` entrarem no hub, o `Limiar.MintToken` (`backend/tools/`) emite um JWT HS256 de tester
assinado com o `JWT_KEY` do staging, pelo mesmo emissor do servidor (`DevTokenIssuer`: mesmos `iss`, `aud` e claims).
Ele roda **na sua máquina** (SDK .NET 10), não na VPS: o servidor não ganha rota de emissão nenhuma.

| Regra | |
|---|---|
| Identidade | `sub` = `tester_<nome>` e `name` = `<nome>`. `--name`: 2 a 24 caracteres `[a-z0-9-]`, começando por letra |
| Vida | `--ttl <n>m\|<n>h\|<n>d`: padrão `24h`, **máximo `30d`** (acima disso, ou zero, a ferramenta recusa). O `exp` vai sempre no token |
| Chave | Só pela variável `Jwt__Key` ou por `--key-stdin` (pipe). Opção com cara de chave na linha de comando é recusada. A chave não aparece na saída nem em mensagem de erro |
| Saída | stdout recebe **só o JWT** (para `$(...)`); `sub`, `exp`, `iss` e `aud` vão para stderr |

No `.env`, o valor do `JWT_KEY` vai **sem aspas** (`JWT_KEY=abc…`, como o passo 7 gera). O compose tira as aspas, o
`grep | cut` abaixo não: a ferramenta assinaria com outra chave e o servidor responderia `401`. Ela avisa no stderr
quando a chave começa ou termina com espaço, aspas ou BOM.

```bash
# Na raiz do repositório, na sua máquina:
dotnet build -c Release backend/tools/Limiar.MintToken
mint=backend/tools/Limiar.MintToken/bin/Release/net10.0/Limiar.MintToken.dll

# A chave sai da VPS direto para o stdin da ferramenta (como no P-10): não passa por arquivo, variável do shell
# nem histórico. Ajuste a vida ao playtest: quanto menor, melhor.
TOKEN=$(ssh <usuario>@<vps> "grep -E '^JWT_KEY=' /srv/limiar/infra/.env | cut -d= -f2-" \
  | dotnet "$mint" --key-stdin --name ana --ttl 7d)

# Alternativa pela variável de ambiente (vale só para este comando):
TOKEN=$(Jwt__Key="$(ssh <usuario>@<vps> "grep -E '^JWT_KEY=' /srv/limiar/infra/.env | cut -d= -f2-")" dotnet "$mint" --name ana)
```

Usos:
- **Smoke com token** (DoD 7 da M3-T16): da sua máquina, `ACCESS_TOKEN="$TOKEN" infra/smoke.sh staging.<dominio>`.
  A última linha passa a ser `ok    wss /hubs/table com token: 101` e o script termina com `Tudo ok.`
  Com um token de outra chave ou vencido, o mesmo check dá `FALHA` com `401`.
- **App** (só o flavor `dev` lê o token, P-27; `staging` e `prod` usam a conta guest, M4-T4, que o servidor só tem
  com PostgreSQL ligado): `flutter run --dart-define=FLAVOR=dev --dart-define=SERVER_URL=https://staging.<dominio> --dart-define=ACCESS_TOKEN="$TOKEN"`.
  Um build de release confere os defines antes: `tools/check_release_defines.sh <args do flutter build>` (exige `FLAVOR=prod`, sem `ACCESS_TOKEN`).

Cuidados:
- O `--dart-define` embute o token no build: um APK de staging com token é dos testers e não se publica. Um token
  por tester, com a menor vida que servir.
- Não há revogação individual. **Rotacionar o `JWT_KEY` revoga todos** os tokens de tester (e os do headless): gere
  outro no `.env` (como no passo 7) e rode `docker compose up -d api` (derruba as mesas em curso: faça fora do horário
  de jogo). Faça isso quando um token vazar e ao fim de cada rodada de playtest; os testers pedem um token novo.
- Nunca commite token nem chave, nem em `docs/reports/` (use `<jwt>`). O `MintTokenTests` varre o repositório atrás de JWT.
- Só com a chave do **staging**. A produção não tem token de tester: o acesso lá é o auth guest (M4-T3).
- O servidor também barra (SEC-T16-01): token com `exp − nbf` acima de 30 dias, ou sem `nbf`/`exp`, dá `401` mesmo
  com a chave certa; `sub` `tester_…` só vale com `Auth__TesterTokens__Enabled=true` (o compose liga por padrão,
  `TESTER_TOKENS_ENABLED`), e a api não sobe com a flag ligada fora de Staging/Development.

Memória: o padrão do `.env` é o perfil de 2 GB do `03` §7 (api com 900 MB, heap de 768 MB), **mesmo numa VPS
maior**. Não aumente: a meta de capacidade e o teste de carga (M4-T14) medem esse teto, e ele protege os outros
projetos da máquina.

## Staging: borda do Coolify (D-181)

A VPS do staging é compartilhada, e quem publica 80/443 é o Traefik do Coolify. O Limiar **não** é um app do Coolify: o
deploy é o `docker compose` de `/srv/limiar/infra`, como no resto deste arquivo. Do Coolify ele usa só a borda.

| Na VPS | O que é |
|---|---|
| `/data/coolify/proxy/docker-compose.yml` | O Traefik, com a `edge-limiar` (`external`) e o IP fixo `10.89.10.2`. **Se alguém redefinir o proxy no painel, isso se perde** e o Limiar sai do ar |
| `/data/coolify/proxy/dynamic/limiar.yaml` | As rotas do Limiar: cópia de `traefik/limiar.yaml` com o domínio. O Traefik relê a pasta sozinho, sem reiniciar |
| `/data/coolify/proxy/dynamic/edge-common.yaml` | Regras de **todos** os projetos; `traefik/edge-common.yaml` é só referência |

Mudou o `traefik/limiar.yaml`: gere, compare e só então grave (com cópia do anterior), e rode o `./smoke.sh`. São sequências únicas
de propósito: se o `gerar-rota.sh` recusar, o arquivo sai vazio, e gravá-lo tira o staging do ar.
```bash
cd /srv/limiar/infra && D=/data/coolify/proxy/dynamic/limiar.yaml && N=/root/limiar.yaml.novo && traefik/gerar-rota.sh > "$N" && test -s "$N" && { diff "$D" "$N"; echo; }
```
Se o comando parou sem mostrar o motivo, a rota não mudou. Com a diferença certa na tela:
```bash
test -s /root/limiar.yaml.novo && cp "$D" /root/limiar.yaml.antes && cp /root/limiar.yaml.novo "$D" && ./smoke.sh     # deu errado: cp /root/limiar.yaml.antes "$D"
```

- **Não ligue o access log do Traefik** (`--accesslog`): o JWT do jogador vai na URL do WebSocket.
- O log de **erro** do Traefik também não pode gravar IP nem URL de jogador (P-524). O filtro do `proxy/Caddyfile` é só
  da borda Caddy; no staging, confira (abaixo).
- O app `limiar` que restou no painel do Coolify está parado e sem deploy automático. **Não clique em Deploy nele:** seriam duas
  apis com o alias `limiar-api`.

### Conferir o log do Traefik (P-524)
Só leitura, não muda nada. Rode ao ligar o monitor, depois de atualizar o Coolify e antes do release:
```bash
# 1) configuração: não pode haver accesslog, nem nível DEBUG/TRACE (o padrão, ERROR, serve)
docker inspect coolify-proxy --format '{{range .Config.Cmd}}{{println .}}{{end}}{{range .Config.Env}}{{println .}}{{end}}' \
  | grep -iE '^(--|TRAEFIK_)(accesslog|log[._])'
# 2) o que já está no log: só contagens
L=$(docker logs coolify-proxy 2>&1)
echo "tokens:  $(grep -c 'access_token' <<<"$L")"
echo "rotas:   $(grep -cE '/(hubs|api)/' <<<"$L")"
echo "ipv4:    $(grep -oE '\b([0-9]{1,3}\.){3}[0-9]{1,3}\b' <<<"$L" | grep -vcE '^(10\.|127\.|0\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.)')"
echo "ipv6:    $(grep -cE '\b[23][0-9a-f]{3}:[0-9a-f]{0,4}:[0-9a-f:]+' <<<"$L")"
unset L
```
Esperado: o passo 1 não lista `accesslog` nem `DEBUG`/`TRACE`, e as quatro contagens dão `0` (a VPS é compartilhada: um
número acima de 0 pode ser de outro projeto; veja as linhas antes de concluir). Se o Limiar aparecer, avise o Orquestrador
sem colar as linhas.

Teste com erro provocado (opcional; **derruba as mesas**, então só sem ninguém jogando):
```bash
cd /srv/limiar/infra && D=$(grep -E '^LIMIAR_DOMAIN=' .env | cut -d= -f2-)
docker compose stop api
curl -s -o /dev/null -w '%{http_code}\n' -X POST "https://$D/hubs/table/negotiate?access_token=MARCA-P524"
docker compose start api
docker logs --since 5m coolify-proxy 2>&1 | grep -c 'MARCA-P524'     # esperado: 0
```

## Montar a produção (M4-T45; quem executa é a M4-T47, com o PO)

> ⛔ **Não comece sem a conferência do Security** (`03` §7.1, "Decisão": MV-1 a MV-7, há no máximo 7 dias). O veto da D-268 vale até lá.

A produção fica na **mesma VPS do staging**, em `/srv/limiar-prod`, com nomes próprios para tudo. O que separa os dois é o `.env`.

**Regra desta pasta: nenhum `docker compose` direto.** Uma variável esquecida no terminal vence o `.env` e levaria o comando para o staging.
Todo comando passa pela conferência, que limpa o terminal, confere o `.env` e só então o roda:
```bash
cd /srv/limiar-prod/infra && ./conferir-ambiente.sh docker compose ps
```
Os roteiros deste arquivo foram escritos para o staging. Na produção, troque `/srv/limiar/` por `/srv/limiar-prod/`, `docker compose …` por
`./conferir-ambiente.sh docker compose …` e os caminhos de log e de backup pelos do `.env`. Os scripts (`pg_dump.sh`, `smoke.sh` e os outros)
já conferem sozinhos. Cada `RECUSADO` diz a linha do `.env` com problema, sem mostrar o valor.

**1. Antes** (só leitura). Nada pode aparecer nos dois primeiros; se a sub-rede já estiver em uso, escolha outra e troque os dois IPs no `.env`:
```bash
docker network inspect $(docker network ls -q) --format '{{.Name}} {{range .IPAM.Config}}{{.Subnet}}{{end}}' | grep '10\.89\.20\.'
docker ps -a --format '{{.Names}}' | grep '^limiar-prod'; ls -d /srv/limiar-prod /var/backups/limiar-prod 2>/dev/null
free -m; df -h /                                             # folga para 1.412 MB da produção, medida também num build (MV-6)
```
**2. DNS:** registro `A` de `api.limiar.mastsoft.tech` para o IP da VPS. **Sem `AAAA`** até repetir a conferência do IPv6 (P-691).

**3. Código e `.env`.** O clone pede a `main` por extenso, porque a branch padrão é a `staging`:
```bash
git clone -b main https://github.com/Samuelz47/Limiar.git /srv/limiar-prod
```
```bash
cd /srv/limiar-prod/infra && install -m 600 .env.producao.example .env
gera() { sed -i "s|^$1=\$|$1=$2|" .env; }                     # só preenche linha vazia: rodar de novo não troca segredo
gera JWT_KEY "$(openssl rand -base64 48 | tr -d '\n')"; gera PLAYER_DIRECTORY_SECRET "$(openssl rand -base64 32)"; gera DEVICE_PEPPER "$(openssl rand -base64 32)"
for v in POSTGRES_PASSWORD LIMIAR_OWNER_PASSWORD LIMIAR_APP_PASSWORD; do gera $v "$(openssl rand -hex 24)"; done
./conferir-ambiente.sh                                       # "ok: ambiente de produção conferido"
```
Guarde `DEVICE_PEPPER` e as três senhas no cofre. **Nunca copie um valor do `.env` do staging.** Só siga com o `ok`.

**4. Rede própria e borda.** ⚠️ Mudar as redes do Traefik o recria e **derruba por instantes todos os projetos da VPS**: faça fora do horário de jogo.
```bash
docker network create --subnet 10.89.20.0/24 --ip-range 10.89.20.128/25 edge-limiar-prod
cp /data/coolify/proxy/docker-compose.yml /root/coolify-proxy.antes.yml
```
No painel do Coolify, na configuração do proxy, acrescente a rede ao lado da `edge-limiar`, sem mexer nela, e reinicie o proxy:
```yaml
services:
  traefik:
    networks:
      edge-limiar-prod:
        ipv4_address: 10.89.20.2      # = PROXY_IP do .env da produção
networks:
  edge-limiar-prod:
    external: true
```
```bash
docker inspect coolify-proxy --format '{{range $n, $r := .NetworkSettings.Networks}}{{$n}} {{$r.IPAddress}}{{"\n"}}{{end}}'   # as duas redes, .2 em cada
/srv/limiar/infra/smoke.sh                                   # o staging voltou
```
Deu errado: volte a configuração do proxy à cópia em `/root` e reinicie-o.

**5. Banco, migração e api.** O volume nasce vazio, e as senhas só valem no primeiro boot dele:
```bash
cd /srv/limiar-prod/infra
./conferir-ambiente.sh docker compose up -d --wait postgres
./conferir-ambiente.sh docker compose run --rm --build migrate
./conferir-ambiente.sh docker compose up -d --wait --build api
./conferir-ambiente.sh docker compose logs api | grep -E "conectou como|AMBIENTE"    # "conectou como 'limiar_app'", sem aviso de ambiente
./postgres/verify-roles.sh
```
**6. Rota.** O arquivo é outro, e os nomes de rota de dentro dele também:
```bash
traefik/gerar-rota.sh > /root/limiar-prod.yaml.novo && test -s /root/limiar-prod.yaml.novo && { diff /data/coolify/proxy/dynamic/limiar.yaml /root/limiar-prod.yaml.novo; echo; }   # só nomes, domínio e IP
```
Se o comando parou sem mostrar o motivo, nada foi gravado. Com a diferença certa na tela:
```bash
test -s /root/limiar-prod.yaml.novo && cp /root/limiar-prod.yaml.novo /data/coolify/proxy/dynamic/limiar-prod.yaml && ./smoke.sh && /srv/limiar/infra/smoke.sh   # os dois com "Tudo ok." (o certificado leva até 1 minuto)
```
**7. Crons** (M4-T48, depois de criar o remoto, os monitores e o bot da produção). O `ALERT_HEARTBEAT_URL` é **obrigatório** aqui:
quando a conferência recusa, os três crons avisam o `/fail` do monitor de cada um, e sem o do alerta um `.env` quebrado calaria o
aviso de fichas. Os monitores e o bot não podem ser os do staging. Rode os três à mão antes; só então:
```bash
install -m 644 -o root -g root cron/limiar-prod /etc/cron.d/limiar-prod
```
Não ponha linha da produção no `crontab -e`: o roteiro do alerta do staging apaga de lá toda linha do `integrity-watch.sh`.

**Tirar a produção do ar** sem tocar no staging (o banco fica no volume). **Nunca use `down -v`**: ele apaga o banco.
```bash
rm /data/coolify/proxy/dynamic/limiar-prod.yaml; rm -f /etc/cron.d/limiar-prod
cd /srv/limiar-prod/infra && ./conferir-ambiente.sh docker compose down
```

## Versão na produção (M4-T46; `03` §7.1, "Como uma versão chega à produção")

O merge na `main` não atualiza nada. Quem põe no ar é o PO, **num terminal**, como root:
```bash
cd /srv/limiar-prod/infra
git fetch -q --no-tags origin +refs/heads/main:refs/remotes/origin/main && git log --oneline HEAD..refs/remotes/origin/main
```
```bash
./deploy-producao.sh <commit de 40 letras da main>
```
O script confere o `.env`, se o commit veio da `staging` e rodou no staging, e o `ci-backend` (consulta pública, sem token). Depois mostra
a versão no ar, a nova, os commits e as migrações. **Compare o commit com o da tela do GitHub** e digite os 7 primeiros caracteres
dele (10 min de prazo; não há opção para pular). Antes disso, o `Ctrl+C` cancela. **Depois de confirmar, o deploy vai até o fim:**
`Ctrl+C`, `Ctrl+\` e `Ctrl+Z` não fazem nada, e vale o mesmo no `deploy.sh` à mão. Não feche a janela. Se ela ficar sem responder ao
`Ctrl+C` depois do deploy, rode `stty isig`. Se o monitor alertar antes da troca, ele pede outra confirmação (`TROCAR`); sem ela,
a api antiga é reiniciada e nada muda. No fim avisa no Telegram. Detalhe: o caminho do `DEPLOY_LOG` do `.env`.

**Correção urgente** (já com merge na `main`): `./deploy-producao.sh --urgente "<motivo>" <commit>`. Dispensa só as duas conferências do
staging, e o CI passa a ser o da `main`. **Logo depois, abra o PR da `main` para a `staging`** (merge commit): até lá a próxima versão é recusada.

**Versão ruim em produção.** O script não aceita commit mais velho, nem com `--urgente`:
1. volte a imagem anterior ("Voltar para a imagem anterior da api", em "A api não abre"; o limite de 1 hora vale para a api **parada** ou para
   uma imagem anterior à trava). Na produção, todo `docker compose` passa por `./conferir-ambiente.sh`;
2. faça um PR de reversão para a `main` e suba com `--urgente`;
3. leve a reversão também para a `staging`. As migrações não voltam: a imagem anterior roda no banco novo.

**O que isto protege.** O terminal, a confirmação e o registro do staging barram engano, não ataque: um programa com a chave SSH do PO também
abre um terminal e digita, e quem tem root escreve no registro. A barreira é o acesso à máquina (chave com toque a cada uso, MV-4).

## Site público: `limiar.mastsoft.tech` (M4-T41)

O site ([`site/README.md`](../site/README.md)) roda num serviço separado da api: projeto `limiar-site` do compose, com rota própria no
Traefik. Subir, parar ou trocar o site não mexe no staging. O serviço só lê, sem root, com limite de 64 MB. **Só vale na VPS do
Coolify.**

| Arquivo | Para quê |
|---|---|
| `site/docker-compose.yml`, `site/Caddyfile` | O servidor de arquivos |
| `site/publicar.sh` | Monta uma versão em `/srv/limiar-site/<versão>`, põe no ar e volta à anterior |
| `traefik/limiar-site.yaml` | A rota: HTTPS e cabeçalhos de segurança |
| `smoke-site.sh` | Confere o site no ar |
| `site/test-site.sh` | Ensaio completo sem a VPS (Traefik e emissor de certificado locais); roda no CI |

### Primeira publicação (PO, na VPS, como `root`)
Faça na ordem e **só passe adiante com a conferência certa**: o servidor é atualizado antes do site, senão a Política promete o que o
servidor ainda não faz (P-574). O passo 2 derruba as mesas: escolha uma hora sem ninguém jogando. **Nunca cole no chat o `.env`, o
`limiar-site.env` nem a página dos Termos.**

**1. Backup**, antes do deploy (o porquê está em "Atualizar com o banco no ar")
```bash
cd /srv/limiar/infra && ./backup/pg_dump.sh; echo "saiu $?"
```
- **Certo:** `cópia remota conferida` e `saiu 0`.
- **Falhou:** pare aqui; nada mudou. Veja "Backup diário".

**2. Atualizar o staging com a `staging`**
```bash
grep -E '^ASPNETCORE_ENVIRONMENT=' .env                  # tem de ser Staging
```
Se não aparecer nada, ou aparecer `Production`, ponha `ASPNETCORE_ENVIRONMENT=Staging` no `.env`: sem isso o `deploy.sh`, o backup e o
monitor recusam.
Depois siga **"Atualizar"**: o `deploy.sh` faz o backup, o drain, a migração, a troca, as conferências e a volta se algo falhar. Se
este for o primeiro deploy com a trava de restauração num banco que já tem contas, leia antes "Primeiro deploy da trava" (abaixo,
em "A api não abre"). Não publique o site se o deploy falhar.

**3. Ligar a lista de contas excluídas** (P-541): seção "Lista de contas excluídas, de hora em hora", com um monitor **só dela**.
- **Certo:** o primeiro envio diz `cópia remota conferida`, `crontab -l | grep export-deletions` mostra **uma** linha e, depois do
  próximo minuto 41, o monitor recebeu o sinal.
- **Falhou:** `tail /var/log/limiar-exclusoes.log`. Não impede o site (a Política ainda marca essa lista
  com ⏳), mas resolva antes do release.

**4. Preencher os dados e publicar**
**Não tire print nem compartilhe a tela a partir daqui:** o editor mostra o documento e o endereço do vendedor, que são dados
pessoais.
```bash
[ -e ~/limiar-site.env ] || install -m 600 /dev/null ~/limiar-site.env
nano ~/limiar-site.env
```
Três linhas, sem aspas, com o seu valor depois do `=` (formato em [`site/marcadores.json`](../site/marcadores.json)):
```
DOCUMENTO_DO_VENDEDOR=
ENDERECO_DO_VENDEDOR=
ID_DO_EDITOR_ADMOB=
```
Para salvar e sair do `nano`: `Ctrl+X`, depois `Y`, depois `Enter`. Confira que o arquivo não ficou vazio:
```bash
stat -c %s ~/limiar-site.env                             # não pode dar 0
```
Entrou na VPS como outro usuário e usa `sudo`? O `~` pode apontar para outra pasta. Crie e edite com `sudo` em
`/root/limiar-site.env` e publique, na primeira linha do bloco abaixo, com o caminho explícito:
`sudo SITE_VALORES=/root/limiar-site.env ./site/publicar.sh`.
```bash
./site/publicar.sh                                       # "No ar: <versão>": o serviço responde, ainda sem endereço público
D=/data/coolify/proxy/dynamic
grep -lF '(`limiar.mastsoft.tech`)' $D/*                 # não pode aparecer nenhum arquivo
cp traefik/limiar-site.yaml $D/limiar-site.yaml          # a partir daqui o site é público
```
- **O `publicar.sh` recusou:** ele diz o motivo sem mostrar o valor. Corrija e rode de novo; nada foi ao ar.
- **`Address already in use`:** outro container pegou o IP `10.89.10.11`. Veja quem é em "IPs fixos na `edge-limiar`".

**5. Conferir** (o certificado leva até 1 minuto)
```bash
./smoke-site.sh && ./smoke.sh                            # os dois com "Tudo ok."
```
Abra também `https://limiar.mastsoft.tech/termos/` no celular, **fora do Wi-Fi**, e leia os seus dados na página.
- **`certificado inválido` depois de alguns minutos:** o emissor precisa chegar na porta 80 pelo nome. Confira `getent ahosts
  limiar.mastsoft.tech` (só os IPs desta VPS) e `docker logs --since 15m coolify-proxy 2>&1 | grep -i acme`. Não reinicie o proxy (derruba
  todos os projetos) nem fique tentando: o Let's Encrypt limita as tentativas.
- **Outra `FALHA` do site:** passo 6. **`FALHA` no `smoke.sh`:** tire a rota do site (passo 6) e rode de novo.

**6. Voltar atrás**
```bash
./site/publicar.sh voltar                                # versão anterior, na hora; `listar` mostra todas
rm /data/coolify/proxy/dynamic/limiar-site.yaml          # tira o site do ar; o staging continua
```
Na primeira publicação ainda não há versão anterior: só o segundo comando serve. Confira com `./smoke-site.sh` (voltou de versão) ou
`./smoke.sh` (tirou do ar). Para pôr o site de volta, repita o `cp` do passo 4.

### Atualizar o site
```bash
cd /srv/limiar/infra && ./site/publicar.sh && ./smoke-site.sh      # deu errado: ./site/publicar.sh voltar
```
- Antes, o código novo entra pelo `deploy.sh` ("Atualizar"), mesmo que só o site tenha mudado: o staging não se atualiza por `git pull`.
  O deploy reinicia a api e fecha as mesas no fim da mão.
- Texto que promete função nova do servidor: atualize o servidor antes.
- Mudou o `traefik/limiar-site.yaml`: repita o `cp` do passo 4. Mudou o `site/Caddyfile`: `docker compose -f site/docker-compose.yml up -d
  --force-recreate`.
- Cada versão guarda documento e endereço do vendedor. Se eles mudarem, publique e apague as antigas (`rm -rf /srv/limiar-site/<versão>`).

## Outro projeto na mesma VPS (borda Caddy)

1. No `/srv/proxy/docker-compose.yml`, acrescente a rede `edge-<projeto>` (em `networks:` e no serviço `caddy`, com
   sub-rede e IP fixos que não colidam: por exemplo `10.89.11.0/24` e `10.89.11.2`) e rode `docker compose up -d`.
   **Isso recria o Caddy**: as conexões WebSocket abertas do Limiar caem por alguns segundos (os clientes reconectam
   e fazem `Resync`). Faça fora do horário de jogo.
2. O compose do projeto entra na rede como `external: true`, com um alias único (como o `limiar-api`), e não publica porta.
3. O site do projeto vai num arquivo em `/srv/proxy/sites/<projeto>.caddy`; depois
   `docker compose -f /srv/proxy/docker-compose.yml exec caddy caddy reload --config /etc/caddy/Caddyfile`.
4. Cada projeto tem o próprio `.env`, os próprios segredos e o próprio banco. Nada de `log` global no proxy (o JWT
   do Limiar vai na query do WebSocket).

Se os arquivos de `infra/proxy/` mudarem no repositório, copie de novo **só** `docker-compose.yml` e `Caddyfile`
para `/srv/proxy` (o `.env` e o `sites/` são da VPS) e rode `docker compose up -d` lá.

## Atualizar

### Código novo no staging: sempre pelo `deploy.sh`
Ele roda sozinho no merge na `staging` (seção seguinte). À mão, como root, num terminal:
```bash
cd /srv/limiar/infra
git fetch -q --no-tags origin +refs/heads/staging:refs/remotes/origin/staging && git log --oneline HEAD..refs/remotes/origin/staging
```
```bash
./deploy.sh <commit de 40 letras da staging>
```
Num terminal, o script confere pela consulta pública do GitHub (sem token) se o `ci-backend` aprovou aqueles arquivos, mostra os
commits, os arquivos e as migrações, e só segue se você digitar os 7 primeiros caracteres do commit, em até 10 minutos. **Sem resposta do GitHub ou com
o CI vermelho, ele recusa.** A pausa `DEPLOY_STAGING` é só do GitHub: não vale para este caminho. **Não atualize o staging com
`git pull`**; a única exceção é "Desfazer a virada", abaixo.
Cada commit que ficou no ar é anotado em `/var/lib/limiar-deploy/no-ar-historico`: é o que o `deploy-producao.sh` lê para saber o que rodou no staging. **Não edite nem apague.**

### Desfazer a virada (M4-T50; só se a virada der errado)
Com o repositório de volta na `main` (`03` §7.1, "Desfazer a virada"), o `deploy.sh` que está na VPS só aceita commit da `staging`.
Então, uma vez, à mão:
```bash
cd /srv/limiar/infra && ./backup/pg_dump.sh; echo "saiu $?"    # tem de sair 0; senão, pare aqui
```
```bash
git fetch origin && git switch main && git pull --ff-only
```
Depois, os passos abaixo, de 1 a 4.

### Trocar o container da api
Trocar o container da api **derruba as mesas em curso e apaga o log e os contadores** do container antigo. Por isso a ordem é:
build, drain, monitor e só então a troca. Vale para as trocas sem código novo (e para o "Desfazer a virada"):

1. **Imagem**, com a api antiga ainda no ar:
   ```bash
   cd /srv/limiar/infra
   docker compose build api
   docker compose run --rm --build migrate   # com o banco; sem mudança de esquema, não faz nada
   ```
2. **Drain** (só de dentro do container da api): sem assento novo, e as mesas fecham no fim da mão. Espere elas fecharem (máx. 5 min; o que
   restar é do crash recovery; `03` §7):
   ```bash
   docker compose exec -T api wget -qO- --post-data= http://127.0.0.1:8080/admin/drain
   ```
3. **Monitor**, para ler o log e os contadores que a troca apaga (o 4404 do encerramento das mesas sai no drain):
   ```bash
   ./monitor/integrity-watch.sh --wait; echo "saiu $?"
   ```
   | Saiu | O que fazer |
   |---|---|
   | `0` | Nada a alertar: siga para o passo 4 |
   | `1` | Há alerta (novo ou pendente) e o log foi lido. Antes de trocar, guarde o log: `docker compose logs api > /root/limiar-api-$(date -u +%Y%m%dT%H%M%SZ).log`, e trate pela `04` A7. Se apareceu `o Telegram não aceitou`, corrija o canal e rode de novo; o pendente fica no host e sobrevive à troca, mas o detalhe (mesa, valores) só está no log que você guardou. Com o log guardado, siga para o passo 4 |
   | `2` | A rodada falhou: **não troque ainda**. Veja a linha `FALHOU`, corrija e rode de novo. Se a falha foi do log, pode haver também um alerta (linha `ALERTA INV-02` pelos contadores, ou o reenvio de um pendente): trate-o como no `1`, mas só troque depois de ler o log. Se a api não voltar a responder, guarde o log (comando acima), procure nele `ALERTA INV-02` e só então troque |
4. **Troca:**
   ```bash
   docker compose up -d api
   ./smoke.sh             # rotas da borda mudaram? Staging: "Staging: borda do Coolify"; Caddy: ./install-site.sh
   ```

Vale para qualquer outra troca do container (senha de papel, `JWT_KEY`, IP fixo, ligar o PostgreSQL): drain e monitor antes.

## Deploy automático do staging (D-240)

Merge na `staging` que mexe no servidor e fica com o `ci-backend` verde → o GitHub Actions (`deploy-staging`) entra na VPS e roda
`deploy.sh`: backup, código, imagens, drain, monitor, migração, conferência e volta à versão anterior se algo falhar. Leva alguns
minutos e fecha as mesas no fim da mão. Merge na `main` não dispara nada. **Produção fica de fora**: o script só aceita `Staging` escrito no
`.env`, e recusa a pasta `limiar-prod`. O site, a
borda, o `.env` e os crons também.

| Quero | Como |
|---|---|
| Disparar à mão | GitHub → Actions → `deploy-staging` → Run workflow (branch `staging`) |
| Pausar | GitHub → Settings → Secrets and variables → Actions → Variables: `DEPLOY_STAGING` diferente de `ligado`. Vale para o botão também. Quem já está na fila ou rodando **não** é garantido pela pausa: cancele no Actions. Cancelar um que já chegou à VPS não o interrompe lá |
| Saber se deu certo | o próprio Actions (falha manda e-mail ao dono). `cat /var/lib/limiar-deploy/no-ar` diz o commit no ar |
| Ver o detalhe | na VPS, como root: `/var/log/limiar-deploy.log`. O log do Actions é **público** e só mostra o andamento |

**O botão só sobe o que o CI aprovou.** Antes de usar a chave, `conferir-ci.sh` compara o topo da `staging` com o último commit em que o
`ci-backend` ficou verde: os arquivos que o CI olha têm de ser iguais. Um topo que só mudou docs ou o app passa. Se o CI ainda roda,
ficou vermelho ou foi pulado (`[skip ci]`), o botão recusa: espere, ou rode de novo o CI que falhou. Com o deploy pausado ele também
recusa. Para subir à mão nessa hora, use o `deploy.sh` num terminal ("Atualizar").

**Fila.** Só um deploy por vez. Os outros esperam (`queue: max`), sem cancelar uns aos outros; o de um commit já velho não faz nada.

**Na VPS**, o script espera até 10 min por um backup que já esteja rodando; sem dump terminado, para antes de mexer em qualquer coisa.
Os logs da api que ele guarda ficam em `/var/lib/limiar-deploy` (`700`, só root) e saem depois de 30 dias, no deploy seguinte.

**Segurança.** A chave do Actions só roda `deploy.sh` com um commit que já esteja na `staging`: não abre terminal, não encaminha porta, não
escolhe outro comando. Ela só existe no ambiente `staging` do GitHub, que só aceita a branch `staging`. Quem faz merge na `staging` passa a mandar no
staging: mantenha a conta do GitHub com segundo fator.

**Ligar (uma vez, depois de um deploy à mão que já tenha a trava de restauração):**
```bash
ssh-keygen -t ed25519 -N '' -C limiar-deploy-actions -f ./limiar_deploy          # na sua máquina, fora do repositório
# na VPS, uma linha a mais em ~deploy/.ssh/authorized_keys (tudo numa linha só):
restrict,command="sudo -n /srv/limiar/infra/deploy.sh \"$SSH_ORIGINAL_COMMAND\"" ssh-ed25519 AAAA… limiar-deploy-actions
```
No GitHub: branch padrão `staging`; ambiente `staging` só para a branch `staging`, com os segredos `VPS_DEPLOY_KEY` (a chave privada), `VPS_HOST` (o IP) e
`VPS_HOST_KEY` (`ssh-ed25519 AAAA…`, a chave **do servidor**, de `/etc/ssh/ssh_host_ed25519_key.pub`); variável `DEPLOY_STAGING` =
`ligado`. Depois apague a chave privada do disco. **Trocar ou revogar:** tire a linha do `authorized_keys`.

**Falhou?** A mensagem diz o que ficou no ar. Com a versão anterior de volta, vale o prazo de 1 hora de "Voltar para a imagem anterior
da api". A trava de restauração fechada nunca é liberada sozinha: siga "A api não abre". O teste do script é `./test-deploy.sh`.

## Imagens base e pacotes (P-756)

As imagens dos dois Dockerfiles (`backend/Dockerfile` e `postgres/migrate/Dockerfile`) são presas por digest, e os pacotes NuGet
pelo `packages.lock.json` de cada projeto. **Correção de segurança deixa de chegar sozinha.** Confira **uma vez por mês**, depois
da 2ª terça (quando saem as correções do .NET), e logo que houver aviso de segurança do .NET, do Alpine ou do PostgreSQL.

- **Digest:** `docker buildx imagetools inspect <imagem:tag>` mostra a linha `Digest:`, a do índice multi-arquitetura (confira que
  há `linux/amd64` na lista). Troque em **todos** os `FROM` da mesma `tag` (o SDK aparece nos dois Dockerfiles), num PR: o job
  `imagens` do `ci-backend` monta as duas imagens, migra dois bancos novos e exige `/health` 200, com staging e produção juntos (`infra/ci-imagens.sh`, que também
  roda à mão numa máquina de desenvolvimento, nunca na VPS). O `postgres` do `docker-compose.yml` segue pela tag e não é tocado
  aqui: trocá-lo recria o banco.
- **Pacotes:** `dotnet list package --vulnerable --include-transitive`, em `backend/`. Para mudar uma versão, edite o `.csproj`,
  rode `dotnet restore` e inclua os `packages.lock.json` alterados no commit. O CI e a imagem usam `--locked-mode` e reprovam
  (`NU1004`) se o lock ficou para trás.
- **Publicar com RID** (`-r linux-x64`, AOT, self-contained) exige `<RuntimeIdentifiers>` no `.csproj` e lock novo. Hoje a imagem
  publica sem RID.

## Decisões de borda
- **Só WebSocket:** a borda deixa passar só `POST /hubs/*/negotiate` e requisições com `Upgrade: websocket`. Long polling
  e Server-Sent Events recebem `403` com `X-Limiar-Edge: transport-blocked`. A api também precisa restringir o transporte
  (`HttpTransportType.WebSockets` no `MapHub`, M2-T5).
- **Sem access log na borda** (Caddy ou Traefik): o JWT vai na query string do WebSocket (`?access_token=`, 03 §3.1).
- **Reload do Caddy** (só na borda Caddy; `install-site.sh`, ou um site de outro projeto) mantém as conexões WebSocket abertas por até
  5 min (`stream_close_delay`). Recriar o container do Caddy (mudar a lista de redes) derruba as conexões.
- **IP real do cliente:** a api aceita `X-Forwarded-For`/`X-Forwarded-Proto` só do IP fixo do proxy
  (`ForwardedHeaders__KnownProxies__0`, `ProxyTrust` no `Program`). O `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, que
  confiava em qualquer remetente, saiu (SEC-T12-06).
- `caddy_data` (volume da borda Caddy) guarda os certificados de todos os domínios: não apague (há limite de emissões no
  Let's Encrypt).
