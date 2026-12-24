# infra — staging e produção na VPS (M2-T13, proxy compartilhado D-033, PostgreSQL M4-T15)

A borda é um **proxy compartilhado da VPS** (`proxy/`): um Caddy só, que publica 80/443 e serve todos os projetos
da máquina. O Limiar sobe a `api` (`Limiar.Server`) e, com o perfil `db`, o `postgres` (seção "PostgreSQL", docs/03 §7).

```
Internet ──► proxy (Caddy, /srv/proxy, 80/443)
               ├─ rede edge-limiar ──► limiar-api:8080   (este compose, /srv/limiar/infra)
               └─ rede edge-<outro> ──► <outro projeto>   (cada projeto na sua rede)
```

Cada projeto fica numa rede própria com o proxy: a api do Limiar não enxerga os containers dos outros projetos, nem
eles a enxergam. Por isso `/admin/*` (drain) continua alcançável só por dentro, e a api aceita `X-Forwarded-For` só
do IP fixo do proxy na `edge-limiar` (`10.89.10.2`, SEC-T12-06).

| Arquivo | Para quê |
|---|---|
| `proxy/docker-compose.yml` | O Caddy compartilhado, as redes `edge-<projeto>` (sub-rede e IP do proxy fixos) e o volume dos certificados |
| `proxy/Caddyfile` | Opções globais (e-mail ACME, admin só no localhost do container, h1/h2) e `import` dos sites |
| `proxy/.env.example` | `ACME_EMAIL` |
| `monitor/integrity-watch.sh` | Alerta de produção da reação à INV-02 (`04` A7): log 4401/4402/4404 e contadores de `/admin/integrity`, pelo cron do host; teste em `monitor/test-integrity-watch.sh` |
| `docker-compose.yml` | A api do Limiar e, nos perfis `db` e `migrate`, o `postgres` e o passo de migração: limites de memória (03 §7), healthcheck, rotação de logs, redes `internal` e `edge-limiar` |
| `postgres/` | `roles.sql` (papéis `limiar_owner`/`limiar_app`), `grants.sql` (o que a api pode), `pg_hba.conf`, `init/` (cria os papéis no 1º boot), `migrate/` (imagem do passo de migração), `verify-roles.sh` |
| `backup/` | `pg_dump.sh` (backup diário, cópia fora da VPS só para remoto `crypt` do `rclone`), `restore-test.sh` (restaura em um postgres descartável e confere) e `test-pg-dump.sh` |
| `limiar.caddy` | O site do Limiar: TLS, hub **só WebSocket**, `/admin/*` fechado na borda. É modelo: `__LIMIAR_DOMAIN__` |
| `install-site.sh` | Gera o site com o `LIMIAR_DOMAIN`, instala em `/srv/proxy/sites/`, valida e recarrega o Caddy |
| `.env.example` | Variáveis do Limiar (`LIMIAR_DOMAIN`, `JWT_KEY`, `PLAYER_DIRECTORY_SECRET`, senhas do banco, backup). O `.env` nunca vai para o git |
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
5. **Código:** `git clone https://github.com/Samuelz47/Limiar.git /srv/limiar`
6. **Proxy compartilhado** (uma vez por VPS):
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
   ./install-site.sh      # o Caddy emite o certificado no primeiro acesso, o que leva alguns segundos
   ```
8. **Verificar:** `./smoke.sh`. Com um token válido, `ACCESS_TOKEN=<jwt> ./smoke.sh` exige `101 Switching Protocols`
   em `wss://staging.<dominio>/hubs/table` (o token vem do `Limiar.MintToken`, seção seguinte).

## PostgreSQL (M4-T15, P-76, P-86, P-88, D-058)

O `postgres` (17-alpine) é um serviço do compose no perfil **`db`**: sem `COMPOSE_PROFILES=db` no `.env` ele não sobe, e
a api sobe sem banco como hoje (sem `/api/auth/*`, carteira em memória). Só na rede `internal` (nenhuma porta publicada),
limite de 512 MB (03 §7; perfil de 1 GB: `PG_MEM_LIMIT=300m` e `PG_SHARED_BUFFERS=64MB`), volume `pgdata`, logs rotacionados.

| Papel | Quem usa | O que pode |
|---|---|---|
| `postgres` (superusuário) | `docker compose exec` (backup, manutenção) | Só pelo socket do container; o `pg_hba.conf` não o deixa entrar pela rede |
| `limiar_owner` | **só o passo `migrate`** | Dono do banco e das tabelas: cria e altera o esquema |
| `limiar_app` | **a api** | Não é dono de nada. Sem `ALTER`/`DROP`/`TRUNCATE`/`CREATE`/`TRIGGER`; sem `UPDATE`/`DELETE` nos ledgers; `UPDATE` só nas colunas de `postgres/grants.sql`. Por isso não desliga o trigger append-only (`ALTER TABLE … DISABLE TRIGGER` exige ser dono; SEC-M4L-05) |

A api ainda confere sozinha: com `Persistence__EnforceProductionProfile=true` (o compose liga), ela **recusa subir** se
a migração estiver ligada na partida, se o crash recovery estiver desligado ou se a conta conectada for superusuária,
dona das tabelas ou puder criar objetos.

### Subir o PostgreSQL (staging ou produção)

> ⚠️ **Staging da VPS: ligue o PostgreSQL só depois do merge da M4-T25** (P-84: trava de instância única; condição da
> D-052). Sem ela, uma 2ª instância da api com a 1ª viva **cria fichas** no crash recovery. Até lá o staging segue sem
> `COMPOSE_PROFILES=db`. Fora da VPS (sua máquina, CI), pode subir quando quiser.
>
> Ligar o banco também muda o staging: a carteira passa a ser a do PostgreSQL, e os tokens de tester (`sub` `tester_…`,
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
   Em **produção** acrescente `ASPNETCORE_ENVIRONMENT=Production` e `TESTER_TOKENS_ENABLED=false`. Guarde o `DEVICE_PEPPER`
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
   A api **nunca** migra (`Persistence__MigrateOnStartup=false` e o perfil de produção). Esquema novo = `git pull`, este
   passo e só depois `docker compose up -d --build api`.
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
É o roteiro da seção "Atualizar", com a migração no passo 1, depois do `git pull`:
```bash
docker compose run --rm --build migrate          # só é preciso se o esquema mudou; sem mudança, não faz nada
```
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

#### Criar o remoto crypt (PO, uma vez)
O `rclone.conf` usado é o do usuário do cron (aqui, `root`; `rclone config file` mostra o caminho). Os nomes abaixo são exemplos (o do `crypt` só com
letras, números, `_` e `-`).

1. **Antes de tudo, gere e guarde no cofre, FORA da VPS, duas frases longas e diferentes: a senha e o sal** (gerador do
   gerenciador de senhas, 32 caracteres ou mais). **Sem as duas o backup não se recupera**: nem o provedor, nem o projeto
   conseguem abrir o arquivo. Se a VPS morrer e elas só estiverem no `rclone.conf` dela, os backups estão perdidos.
2. `apt-get install -y rclone` (ou https://rclone.org/install/) e `rclone config`. Digite tudo no assistente, para nada
   ficar no histórico do shell:
   - `n` (novo), nome `limiar-nuvem`, o tipo do provedor (S3, B2, R2, Drive…) e as credenciais dele;
   - `n` de novo, nome `limiar-crypt`, tipo `crypt`; `remote` = `limiar-nuvem:<bucket>/limiar`; nomes de arquivo
     `standard` (cifrados); **senha** e **sal** (`password` e `password2`) = os do passo 1, na opção de digitar;
   - **não** ligue `no_data_encryption` (opções avançadas): o script recusa.
3. `chmod 600 "$(rclone config file | tail -1)"`. As senhas ficam no arquivo só ofuscadas (reversíveis): quem lê o
   `rclone.conf` abre os backups. Não o copie para o bucket nem para o git.
4. Configure e rode a primeira vez à mão:
   ```bash
   echo 'BACKUP_RCLONE_REMOTE=limiar-crypt:dumps' >> /srv/limiar/infra/.env     # o monitor é opcional: BACKUP_PING_URL=<url do healthchecks.io>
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

### Restaurar (roteiro, e teste em máquina limpa)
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
3) `docker compose run --rm migrate` (aplica o que faltar e reaplica os grants); 4) `docker compose up -d api`: o crash recovery
devolve às carteiras o escrow das mesas que estavam abertas no backup (`crash_refund`). Ajuste feito depois do backup se perde:
o RPO é de até 24 h.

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
`Warning` e não paga) e (2) lê `GET /admin/integrity` por dentro do container (só rede interna; `03` §7) e vê se algum contador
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
Se o webhook não responde `2xx` (um `3xx` também não conta: use a URL final), o alerta fica **pendente** e vai de novo a cada minuto até o canal aceitar, sem
heartbeat e com exit 1 enquanto isso (2 se o log não foi lido); os alertas novos somam no mesmo registro, então o canal que volta recebe **uma** mensagem.
O alerta vai para `ALERT_LOG` (`/var/log/limiar-integrity.alerts`), para o syslog (`logger`, prioridade `user.crit`) e, se
`ALERT_WEBHOOK_URL` estiver no `.env`, para um POST de texto puro nessa URL. O texto que sai da VPS só leva EventId, contagens e
contadores; mesa, chave e valores ficam no log local (`docker compose logs api | grep 'ALERTA INV-02'`).
```bash
# 1) uma vez, no host (o .env é o de infra/; a URL é segredo, não commite):
echo 'ALERT_WEBHOOK_URL=<URL do canal escolhido pelo PO>' >> /srv/limiar/infra/.env     # P-190: canal = decisão do PO
echo 'ALERT_HEARTBEAT_URL=<url do healthchecks.io>'     >> /srv/limiar/infra/.env     # opcional: o silêncio do cron vira alerta lá
( crontab -l 2>/dev/null; echo '* * * * * /srv/limiar/infra/monitor/integrity-watch.sh >> /var/log/limiar-integrity.log 2>&1' ) | crontab -
# 2) teste sem a VPS (compose e curl falsos; sem Docker):
./monitor/test-integrity-watch.sh
```
Sem `ALERT_WEBHOOK_URL` o alerta fica só no log local e no syslog: **ninguém é acordado**. O canal (e-mail, Telegram, ntfy, Slack…)
é decisão do PO (P-190); qualquer um que receba um POST de texto serve (o `Title` vai no cabeçalho, como o ntfy lê).

**Estado entre rodadas** (`ALERT_STATE_DIR`, padrão `/var/lib/limiar-monitor`):
- `last_run`: de quando o log é lido na próxima rodada. Avança quando o log e os contadores foram lidos, ou quando o que o
  log mostrou já virou alerta. Não avança se a leitura do log falhou.
- `pending`: o alerta que o webhook ainda não aceitou (contagem por `EventId`, quanto cada contador subiu; sem mesa, chave
  nem URL; tamanho fixo). Entregue, vira `pending.sent` (só o último). Ilegível, o aviso sai dizendo isso. Sem
  `ALERT_WEBHOOK_URL` não se cria pendente, mas o que já existe **fica** (a rodada sai 1, ou 2 sem o log, sem heartbeat) até o canal voltar:
  dá para tirar a URL ruim e pôr a certa depois. **Não apague `pending` à mão** sem antes anotar o que está nele.
- Os contadores "sempre 0" (`ledgerViolations`, `cashOutRefusals`, `suspendedTables`, `cashOutReplays` e
  `conservationViolations`) e o `longHeldSeats` (assento há mais de 5 min em quarentena ou retido, SEC-M4L2-07) são guardados e comparados **um a um** (arquivo `counters`, uma linha `contador=valor`): qualquer
  um que sobe alerta, mesmo que outro tenha caído. A base só avança quando `/admin/integrity` responde.
- A hora do boot da api (`bootedAtMs`, arquivo `boot`) detecta o reinício: se mudou desde a rodada anterior, a base dos
  contadores volta a 0. Numa api sem o campo, um contador que caiu faz o mesmo.
- `quarantinedSeats` ou `retainedSeats` > 0 por **5 rodadas seguidas** (arquivo `observe`) viram uma linha de `AVISO` no log
  do cron (`/var/log/limiar-integrity.log`), repetida quando a contagem chega a um múltiplo de 60 rodadas. Não vai ao webhook,
  ao `ALERT_LOG` nem ao syslog e não muda o exit: é carteira ou escrow instável (`04` A7.4); confira o log da api.
- O estado no formato antigo (um número só, a soma dos contadores) é convertido na 1ª rodada: a leitura atual vira a base,
  sem alerta pelos contadores nessa rodada (o alerta pelo log continua valendo).

**Roteiro para ver o alerta disparar no staging (PO, uma vez, depois de ligar o cron; DoD da M4-T27).** A violação precisa ser
injetada, e a api não tem rota para isso (de propósito). Duas formas, nenhuma toca o dinheiro:
1. **Fim a fim do canal** (cron + leitura do log + canal; não passa pelo motor): escreva uma linha no stdout da api, que é o que o
   `docker logs` lê: `docker compose exec -T api sh -c 'echo "crit: Test[4402]" > /proc/1/fd/1'`. Em até 1 min a mensagem chega no
   canal, em `/var/log/limiar-integrity.alerts` e em `journalctl -t limiar-integrity`.
2. **Com a violação de verdade**: só em staging com `COMPOSE_PROFILES=db`, por um teste de integração fora do repositório; não há
   caminho de produção que a provoque (fechados pela M4-T19). O `AdminIntegrityTests` do CI já prova a rota e o contador depois da
   violação injetada (INV02-R1).
Depois do teste, confirme que a rodada seguinte volta ao silêncio (exit 0) e **apague a linha de teste do log** se o canal for público.
`./smoke.sh` confere que `/admin/integrity` dá `404` com `X-Limiar-Edge: admin-blocked` pela borda.

## Reaplicar o `ip_range` da `edge-limiar` (P-16, uma vez; só o PO, na VPS)

O `proxy/docker-compose.yml` agora fixa `ip_range: 10.89.10.128/25` na `edge-limiar`: IPs dinâmicos só de `.128` a `.255`,
então a api nunca ganha o `.2` do Caddy. VPS que já subiu sem isso precisa reaplicar. Mudar o `ipam` de uma rede
**existente** faz o Compose recriar a rede, e o Docker não remove rede com container conectado: por isso a sequência
abaixo derruba api e Caddy antes. **Fora do horário de jogo**: as mesas em curso e os WebSockets caem por alguns minutos.

```bash
cd /srv/limiar && git pull --ff-only
cp infra/proxy/docker-compose.yml /srv/proxy/docker-compose.yml     # só este arquivo; .env e sites/ são da VPS
cd /srv/limiar/infra && docker compose stop api                     # solta a api da edge-limiar
cd /srv/proxy && docker compose down                                # remove o Caddy e a rede (volumes ficam)
docker compose up -d                                                # recria a rede com o ip_range e o Caddy em .2
cd /srv/limiar/infra && docker compose up -d --force-recreate api   # recria a api já na rede nova, com IP dinâmico (>= .128)
```

Conferir:
```bash
docker network inspect edge-limiar --format '{{json .IPAM.Config}}'   # Subnet 10.89.10.0/24 e IPRange 10.89.10.128/25
docker network inspect edge-limiar --format '{{range .Containers}}{{.Name}} {{.IPv4Address}}{{"\n"}}{{end}}'
# Caddy em 10.89.10.2/24; a api em 10.89.10.128 ou acima
./smoke.sh                                                            # em /srv/limiar/infra; tudo ok
```
`docker compose down` no proxy **não** apaga o volume `caddy_data` (sem `-v`): os certificados ficam. Não use `-v`.

## Token de tester (M3-T16)

O staging não tem `/dev/token` (só existe em Development com `DevAuth:Enabled`, SEC-T12-08) e, enquanto o `postgres` não estiver ligado (seção "PostgreSQL"), não tem o auth guest (M4-T3).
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
projetos da máquina. Perfil de 1 GB: `API_HEAP_LIMIT=0x1C200000` e `API_MEM_LIMIT=600m`.

## Outro projeto na mesma VPS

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

Trocar o container da api **derruba as mesas em curso e apaga o log e os contadores** do container antigo. Por isso a ordem é:
build, drain, monitor e só então a troca.

1. **Código e imagem**, com a api antiga ainda no ar:
   ```bash
   cd /srv/limiar/infra && git pull --ff-only
   docker compose build api   # com o banco, a migração vem aqui ("Atualizar com o banco no ar")
   ```
2. **Drain** (só pela rede interna): sem assento novo, e as mesas fecham no fim da mão. Espere elas fecharem (máx. 5 min; o que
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
   | `1` | Há alerta (novo ou pendente) e o log foi lido. Antes de trocar, guarde o log: `docker compose logs api > /root/limiar-api-$(date -u +%Y%m%dT%H%M%SZ).log`, e trate pela `04` A7. Se apareceu `o webhook recusou`, corrija o canal e rode de novo; o pendente fica no host e sobrevive à troca, mas o detalhe (mesa, valores) só está no log que você guardou. Com o log guardado, siga para o passo 4 |
   | `2` | A rodada falhou: **não troque ainda**. Veja a linha `FALHOU`, corrija e rode de novo. Se a falha foi do log, pode haver também um alerta (linha `ALERTA INV-02` pelos contadores, ou o reenvio de um pendente): trate-o como no `1`, mas só troque depois de ler o log. Se a api não voltar a responder, guarde o log (comando acima), procure nele `ALERTA INV-02` e só então troque |
4. **Troca:**
   ```bash
   docker compose up -d api
   ./install-site.sh      # só se o limiar.caddy mudou; recarrega o Caddy sem derrubar conexões
   ```

Vale para qualquer outra troca do container (senha de papel, `JWT_KEY`, `ip_range`, ligar o PostgreSQL): drain e monitor antes.

## Decisões de borda
- **Só WebSocket:** a borda deixa passar só `POST /hubs/*/negotiate` e requisições com `Upgrade: websocket`. Long polling
  e Server-Sent Events recebem `403` com `X-Limiar-Edge: transport-blocked`. A api também precisa restringir o transporte
  (`HttpTransportType.WebSockets` no `MapHub`, M2-T5).
- **Sem access log no Caddy:** o JWT vai na query string do WebSocket (`?access_token=`, 03 §3.1).
- **Reload do Caddy** (`install-site.sh`, ou um site de outro projeto) mantém as conexões WebSocket abertas por até
  5 min (`stream_close_delay`). Recriar o container do Caddy (mudar a lista de redes) derruba as conexões.
- **IP real do cliente:** a api aceita `X-Forwarded-For`/`X-Forwarded-Proto` só do IP fixo do proxy
  (`ForwardedHeaders__KnownProxies__0`, `ProxyTrust` no `Program`). O `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, que
  confiava em qualquer remetente, saiu (SEC-T12-06).
- `caddy_data` (volume do proxy) guarda os certificados de todos os domínios: não apague (há limite de emissões no
  Let's Encrypt).
