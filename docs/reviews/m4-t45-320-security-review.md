# Revisão do Security: dois ambientes sem colidir (#320, M4-T45)

**Agente:** Security & Anti-Cheat · **Data:** 2026-12-28 · **Decisão:** D-274 · **Commit revisado:** `fb330ed`

| O quê | Resultado |
|---|---|
| #320 | **Aprovado com condições.** 0 Crítico, 0 Alto, 2 Médio, 4 Baixo, 3 Info |
| Mudança de código antes do merge | **Nenhuma.** As condições antes do merge são de operação (abaixo) |
| Montar a produção (M4-T47) | O veto da D-268 continua. SEC-R320-01 a 05 entram nas condições dela |

Os dois Médios só causam dano quando a produção existir na VPS. Hoje ela não existe, e a M4-T47 já depende da conferência do Security. Por isso eles não seguram este merge.

## Antes do merge

1. **Ninguém está mexendo na VPS na hora do merge.** A M4-T41 pode ficar para depois, desde que a sessão dela confirme que está parada **antes do passo 4** do roteiro "Site público", sem comando rodando. Ela só retoma quando o deploy terminar com `no ar: <commit>`. Se o deploy falhar, o site não é publicado até o staging ser conferido (o motivo está em "Por que não precisa esperar a M4-T41").
2. **A linha do ambiente está no `.env` do staging:** `ASPNETCORE_ENVIRONMENT=Staging`. Conferida em 2026-12-28 pelo Orquestrador, só com leitura; esta revisão não acessou a VPS. Se alguém mudar o `.env` antes do merge, conferir de novo:
   ```bash
   grep -E '^ASPNETCORE_ENVIRONMENT=' /srv/limiar/infra/.env
   ```
3. **CI verde no commit que entra.** Está verde em `fb330ed`; commit novo pede CI novo e a leitura do que mudou.

## Por que não precisa esperar a M4-T41

A primeira versão desta revisão pedia a M4-T41 terminada. A condição mudou no mesmo dia, depois da leitura do roteiro do site com o código do #320:

| Ponto | Com o #320 no staging |
|---|---|
| Passos 4 a 6 do roteiro | O texto não muda |
| `publicar.sh`, `smoke-site.sh`, compose e rota do site | O #320 não altera nenhum deles, e nenhum chama a conferência |
| `COMPOSE_PROFILES` e o resto do `infra/.env` | Não chegam ao site: ele é outro projeto (`limiar-site`), na pasta `infra/site`, com valores em `~/limiar-site.env` |
| Rede e IP do site | `edge-limiar` e `10.89.10.11`, os mesmos |
| `limiar.yaml` já instalado na borda | O deploy não mexe nele, e a rota gerada é idêntica: não precisa reinstalar |
| `install-site.sh` | Não faz parte deste roteiro. É da borda Caddy, e não se usa no staging |
| `smoke.sh` (passo 5) e lista de exclusões (passo 3) | Passam a exigir a linha do ambiente, que está lá |

O ensaio completo do site (`site/test-site.sh`) está verde no CI do #320. O PR não muda o servidor nem traz migração.

O risco que sobra é de **simultaneidade**: o deploy troca o código da pasta e reinicia a api. No meio dos passos 4 e 5, uma versão do site poderia sair de código misturado, ou o `smoke.sh` falhar sem defeito real. A condição 1 cobre isso.

## Se a linha faltar e o merge acontecer

O script antigo aceita o ambiente vazio, então o deploy começa e para no meio, sem estragar nada:

| Parte | O que acontece |
|---|---|
| Deploy | Faz o backup com o script antigo, traz o código novo e para em `FALHOU: falta a linha…; a api antiga segue no ar`. Os seguintes são recusados logo no início |
| Api e banco | Continuam no ar, sem mudança |
| `pg_dump.sh` | Sai 2 a cada dia. **Sem backup novo** |
| `export-deletions.sh` | Sai 2 a cada hora. Quem excluir a conta fica fora da cópia externa |
| `integrity-watch.sh` | Sai 2 a cada minuto. **Sem alerta de fichas no Telegram**, nem o que estava pendente |
| Aviso ao PO | Nenhum `/fail` é enviado (SEC-R320-03). Só o silêncio nos monitores externos denuncia, se estiverem configurados |
| `release-restore-hold.sh`, `smoke.sh`, `verify-roles.sh`, `gerar-rota.sh` | Recusam, com a mensagem da linha que falta |

**Conserto:** acrescentar a linha e rodar o deploy de novo. Os crons voltam sozinhos na rodada seguinte.

## Achados

| ID | Sev. | Achado e cenário | Correção | Quando | Pendência |
|---|---|---|---|---|---|
| SEC-R320-01 | **Médio** | **A conferência só protege um sentido.** (a) Um `.env` do staging com `Staging` escrito e nomes da produção passa: com `COMPOSE_PROJECT_NAME=limiar-prod`, o resultado é o projeto e o volume `limiar-prod_pgdata`, e o `deploy.sh` não recusa. O próximo deploy do staging pararia a api da produção e migraria o banco dela com código que o PO não aprovou. (b) No staging, `BACKUP_DIR`, `BACKUP_RCLONE_REMOTE` e `ALERT_STATE_DIR` do terminal continuam valendo sobre o `.env`. Num terminal onde a produção foi carregada, o `pg_dump.sh` do staging gravaria o dump dele no destino da produção, com o mesmo formato de nome: ele passaria por "o backup mais novo" | (a) No staging, recusar projeto, imagens, rede, alias, IPs, pastas e remoto iguais aos da produção: os do modelo e, se o clone existir, os do `.env` dela. O `deploy.sh` usa a mesma conferência. (b) No staging, descartar também do terminal as variáveis que os scripts leem (`BACKUP_*`, `ALERT_*`), menos `BACKUP_LOCK_WAIT`. Um teste para cada caso | Antes da M4-T47 | P-830 |
| SEC-R320-02 | **Médio** | **Segredos e monitores iguais aos do staging passam.** O `03` §7.1 os proíbe, mas a conferência não olha. `Issuer` e `Audience` do token são os mesmos nos dois ambientes: com a mesma `JWT_KEY`, um token emitido no staging vale na produção. Com o mesmo `BACKUP_PING_URL`, o sucesso do staging esconde o backup parado da produção | Se o `.env` do staging estiver ao lado, recusar valor igual em `JWT_KEY`, `PLAYER_DIRECTORY_SECRET`, `DEVICE_PEPPER`, nas três senhas, nos três endereços de monitor, no bot e nas chaves das lojas. Mostrar só o nome | Antes da M4-T47 | P-831 |
| SEC-R320-03 | Baixo | **A recusa é calada.** Ela acontece antes de o `pg_dump.sh` e o `export-deletions.sh` lerem o endereço do monitor, então não há `/fail`. No monitor de fichas, uma linha errada que nada tem a ver com ele (por exemplo, `BACKUP_DIR`) também cala o alerta | Os scripts de cron avisam o `/fail` do próprio monitor quando a conferência recusa. Na produção, o monitor de silêncio do alerta (`ALERT_HEARTBEAT_URL`) é obrigatório para instalar os crons | Antes de instalar os crons (M4-T48) | P-832 |
| SEC-R320-04 | Baixo | **O monitor segue sem a conferência se o arquivo dela faltar.** O `integrity-watch.sh` não usa `set -e`: o erro aparece e a rodada continua com os padrões do staging. Os outros scripts param | `. ./conferir-ambiente.sh \|\| exit 2`, como já faz o `deploy.sh`, com teste | Antes da M4-T47 | P-832 |
| SEC-R320-05 | Baixo | **Roteiros que escapam da conferência.** (a) "Mudou o `traefik/limiar.yaml`": se o `gerar-rota.sh` recusar, o arquivo novo sai vazio e a linha do `cp` o grava assim mesmo, o que tira o staging do ar. O passo 6 da produção tem a mesma falha. (b) O `release-restore-hold.sh` manda rodar `docker compose up -d api` e um `UPDATE` no banco sem o `./conferir-ambiente.sh`, justo numa emergência | (a) `gerar-rota.sh > novo && test -s novo` antes de qualquer `cp`, numa sequência só. (b) As mensagens dos scripts mostram o comando com `./conferir-ambiente.sh` | Antes da M4-T47 | P-833 |
| SEC-R320-06 | Baixo | **Segredo na saída com o rastreio do bash ligado.** `bash -x ./conferir-ambiente.sh`, ou um script chamado com `SHELLOPTS=xtrace`, escreve o resultado do compose com os segredos. Em uso normal não sai nenhum. O `integrity-watch.sh` já se protege disso | `set +x` no começo de `conferir_ambiente`, com teste | Junto com a P-832 | P-832 |
| SEC-R320-07 | Info | Valores equivalentes escapam da comparação de texto: `docker.io/library/limiar-api:local` é a imagem do staging, e um `BACKUP_DIR` que é link para **dentro** da pasta do staging passa (link para a própria pasta é recusado). Exige erro incomum | Recusar imagem com registro ou `library/`; comparar o caminho resolvido (`readlink -f`) | Junto com a P-830 | P-830 |
| SEC-R320-08 | Info | O nome do remoto é comparado, mas dois nomes no `rclone.conf` podem apontar para o mesmo bucket. O script não tem como garantir isso sem ler a configuração do rclone | Conferir na M4-T48, com o bucket à vista. Já está no DoD dela | M4-T48 | — |
| SEC-R320-09 | Info | O `ci-imagens.sh` lê as imagens do Traefik e do Pebble de `infra/site/test-site.sh`, que não está na lista de caminhos do `ci-backend`. Mudar só esse arquivo não roda o teste dos dois ambientes. O `03` §7.1 também ainda diz que as pastas do deploy "só valem por variável de ambiente" | Pôr o arquivo nas duas listas; acertar a frase na M4-T46, que é quem lerá `DEPLOY_STATE_DIR` e `DEPLOY_LOG` do `.env` | M4-T46 | P-834 |

## O que foi pedido para olhar

**Produção → staging: fechado.** Falta de linha, valor do staging, aspas, linha repetida, `export`, arquivo de override, pasta com outro nome e variável do terminal são recusados ou não mudam o resultado. O `.env` da produção copiado para `/srv/limiar`, sem mudar a linha do ambiente, também é recusado. O sentido contrário é a SEC-R320-01.

**Cobertura dos scripts.** Todos os que mexem no banco, no backup ou na borda da api passam pela conferência, e os três crons também. Ficam de fora, com razão:

| Script | Por quê |
|---|---|
| `backup/restore-test.sh` | Usa um container próprio e descartável. Não toca em projeto nem em banco |
| `backup/restore-hold.sh` | Só é incluído por scripts que já conferiram |
| `site/publicar.sh`, `smoke-site.sh` | O site é um só. O `publicar.sh` ainda herda `COMPOSE_*` do terminal: rever quando ele passar a rodar na pasta da produção (M4-T47) |
| `conferir-ci.sh` | Roda no Actions |

**Compatibilidade: certa.** Com um `.env` de staging sem variável nova, a saída do compose (com e sem todos os perfis) e a rota são idênticas às da `staging`. Aspas e CR na linha do ambiente são aceitos. Espaço no fim ou comentário na linha são recusados, mas o script antigo também os recusava: se o deploy automático está funcionando, a linha está certa ou não existe.

**`deploy.sh`: certo.** Recusa antes de tocar em estado, log ou trava. A imagem guardada e a volta usam o nome do `.env`. A limpeza filtra pelo projeto, e o CI provou que ela não apaga imagem da produção.

**Rota e borda: certas.** Nenhum nome repetido entre os dois arquivos. Os valores passam por um formato fechado antes de entrar no YAML. Com um ambiente derrubado, o domínio dele não é atendido pelo outro.

**`install-site.sh`: certo.** Recusa a produção, porque o `limiar.caddy` leva ao staging.

**Cron novo: certo.** Arquivo próprio, caminhos e logs próprios, horários afastados dos do staging. A instalação só vem na M4-T48.

**`ci-backend.yml`: certo.** Token só de leitura, nenhum segredo do GitHub, actions presas por SHA. O job `ambientes` entra no `ci-backend-ok`, e as duas listas de caminhos estão iguais. Nenhum segredo de teste no log do job `imagens`.

## Prova e leitura

| Provado nesta revisão | Só lido, ou pelo CI |
|---|---|
| `test-conferir-ambiente.sh`: 81 de 81 | `ci-imagens.sh` (staging e produção juntos, `smoke.sh` nos dois, limpeza): log do CI em `fb330ed`. Não montei imagem aqui |
| `test-deploy.sh`: tudo verde. `test-pg-dump.sh` com o `test-deletions.sh`: tudo verde | O primeiro deploy com a linha faltando, de ponta a ponta: lido, mais o teste da 2ª fase |
| `test-integrity-watch.sh`: 1 falha, o T23, que lê `/proc` e não existe no macOS. Verde no CI | O estrago da SEC-R320-01 em containers: provei a configuração aceita, não o deploy |
| Compose e rota do staging, antes e depois: iguais | `shellcheck`: não rodou (o Docker daqui recusou criar o container) |
| SEC-R320-01 a 04, 06 e 07, e o arquivo vazio da 05 | O `.env` real e o resto da VPS: esta revisão não a acessou |

Os testes rodaram num macOS com bash 5 e ferramentas GNU, mais dois substitutos temporários (`sed -i` e `script -c`), fora do repositório.

Nada foi corrigido, mergeado nem comentado no #320.
