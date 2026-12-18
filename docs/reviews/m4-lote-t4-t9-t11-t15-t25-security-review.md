# Revisão de segurança pós-merge: #93 (M4-T4), #96 (M4-T15), #97 (M4-T25), #98 (M4-T11) e #99 (M4-T9)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-18
**Base revisada:** `main` em `a8a3d49` (merge do #100; o último merge de código é o #99, `1ac32fb`). Os cinco PRs foram mergeados **sem** a revisão do Security que pediam (`AGENTS.md` §2.6 e §3; pendência **P-111**, lote D-062). Esta revisão é pós-merge, como a do #83/#88/#89 (`docs/reviews/m4-lote-t2-t3-t19-security-review.md`).

| PR | Task | Merge | Diff lido |
|---|---|---|---|
| #93 | M4-T4, fluxo guest-first no app | `6ca4dbe` | `git diff 6ca4dbe^1 6ca4dbe` (`mobile/lib/core/auth/**`, `bootstrap.dart`, `flavor.dart`, `tools/check_release_defines.sh`, 30 arquivos) |
| #96 | M4-T15, infra com PostgreSQL | `819cc63` | `git diff 819cc63^1 819cc63` (`infra/**`, `PersistenceProfileGuard.cs`, `DbRolesTests.cs`, 19 arquivos) |
| #97 | M4-T25, correções do SEC-M4L-01..04 e 07 | `648ca3b` | `git diff 819cc63 648ca3b` (`Matchmaker.cs`, `InstanceLock.cs`, `AuthStore.cs`, `LedgerService.cs`, migração `RefreshReuseWindow`, 27 arquivos) |
| #98 | M4-T11, `/api/rooms`, `/api/me`, `/api/wallet` | `1f80271` | `git diff 1f80271^1 1f80271` (`LobbyEndpoints.cs` e teste) |
| #99 | M4-T9, loja | `1ac32fb` | `git diff 1ac32fb^1 1ac32fb` (`ShopStore.cs`, `ShopEndpoints.cs`, `ShopSeed`, `grants.sql`, 12 arquivos) |

**Critérios:** regras de ouro 1, 3, 5 e 6; `04` A1, A2.1/A2.3, A4, A5 e A6; `03` §3.1, §3.7 e §5 (D-053, D-057); `02` §4 e §7; condições da D-052; P-74, P-75, P-83..P-86, P-89, P-90, P-94, P-95, P-97, P-99 e P-103.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **1** | SEC-M4L2-01 (**veto**, D-065) |
| Médio | **2** | SEC-M4L2-02, 03 |
| Baixo | **1** | SEC-M4L2-04 |
| Info | **6** | SEC-M4L2-05..10 |

| PR | Veredito |
|---|---|
| **#93 (M4-T4)** | **Aprovado.** Tokens no Keychain (`first_unlock_this_device`, sem iCloud) e no Keystore; um refresh em voo; par novo gravado antes do uso; o refresh de uma resposta 2xx nunca é reenviado; nenhum token em log, `toString` ou exceção; build `staging`/`prod` sem `ACCESS_TOKEN` (§3). Lado do cliente da P-74 e da P-75 **conferido**. Só Info (SEC-M4L2-09). Voto do Security na P-89: aceitar |
| **#96 (M4-T15)** | **Aprovado com condições.** Papéis `limiar_owner`/`limiar_app`, `grants.sql` por coluna, `pg_hba` só SCRAM pela rede, migrador fora da api, `PersistenceProfileGuard` e `DbRolesTests` conferidos (§4). **P-86 fechada**; a parte de código do item do A6 foi marcada, e a conferência na VPS virou item próprio, ainda desmarcado. Condição **para a produção**: backup cifrado de forma imposta (SEC-M4L2-04, junto da P-98) |
| **#97 (M4-T25)** | **VETO parcial (D-065).** As correções pedidas estão certas e os testes `SEC_M4L_*` provam a correção: **P-74 (servidor), P-83, P-84 e P-85 fechadas** (§5). Mas a correção do SEC-M4L-01 trouxe uma **regressão Alta** no ledger: um replay de buy-in depois de uma falha transitória senta o jogador **sem débito** (SEC-M4L2-01). O veto bloqueia o **release** (M4-T16) e **ligar o PostgreSQL em produção** até a correção. Não bloqueia o staging com banco (fichas de teste), nem as tasks em curso |
| **#98 (M4-T11)** | **Aprovado com condições.** JWT obrigatório, só dados do próprio `sub`, só leitura (§6). Condição para o release: o `playersOnline` revela quantos oponentes são bots (SEC-M4L2-02, `04` A2.1) |
| **#99 (M4-T9)** | **Aprovado com condições.** A compra é uma transação só, sob `FOR UPDATE` na carteira, com o lançamento `shop_purchase` e a posse juntos; a chave fica presa à conta e ao item; `ALREADY_OWNED` não debita; o saldo nunca fica negativo; o `equip` só aceita item possuído e do tipo certo; os grants da P-99 estão certos (§7). Condição para o release: rate limit de `04` A4 (SEC-M4L2-03, que também falta no `/api/rewards/*` do #91) |

**Veto (D-065).** O SEC-M4L2-01 cria fichas (regra de ouro 6) por um caminho que sai do fio: o `commandId` é escolhido pelo cliente, e a falha transitória acontece sozinha sob carga ou failover, ou pode ser provocada (o pool de 20 conexões é o mesmo da loja, que não tem rate limit). O veto já foi avisado ao Orquestrador antes deste PR. **Condição para retirar:** o ticket `fix/buyin-replay-apos-falha` mergeado, com o `SEC_M4L2_01_*` (memória e PostgreSQL) invertido para "recusado, saldo e Σ fichas iguais" e revisado pelo Security.

## 2. Escopo e método

| Área | Arquivos (em `a8a3d49`) |
|---|---|
| App (#93) | `mobile/lib/core/auth/{token_store,auth_tokens,auth_session,auth_api,rest_client,authed_rest_client,auth_gate}.dart`, `lib/app/{bootstrap,flavor}.dart`, `lib/core/net/hub_transport.dart`, `tools/check_release_defines.sh`, `android/app/src/main/AndroidManifest.xml` (do #95) |
| Infra (#96) | `infra/postgres/{roles.sql,grants.sql,pg_hba.conf,init/10-roles.sh,verify-roles.sh,migrate/*}`, `infra/docker-compose.yml`, `infra/.env.example`, `infra/backup/{pg_dump.sh,restore-test.sh}`, `Server/Persistence/PersistenceProfileGuard.cs`, `tests/.../Persistence/DbRolesTests.cs` |
| Correções (#97) | `Matchmaking/Matchmaker.cs:390-411, 413-460, 562-640, 643-680, 740-890, 893-960`; `Persistence/InstanceLock.cs`; `Persistence/AuthStore.cs:160-262`; `LedgerService.cs:54-80, 143-154, 385-400`; `Hubs/HubServiceCollectionExtensions.cs:100-111`; `Security/LedgerPgSecurityVerificationTests.cs` |
| Lobby (#98) | `Server/Api/LobbyEndpoints.cs`, `Tables/TableRegistry.cs:53-57` |
| Loja (#99) | `Persistence/ShopStore.cs`, `Server/Api/ShopEndpoints.cs`, `Program.cs:78-92`, `infra/postgres/grants.sql:52-57` |

Método: leitura dos cinco diffs e do código em volta; CI dos cinco PRs consultado (`build-test`/`analyze-test` verdes nos cinco; o **GitGuardian do #96 falhou**, SEC-M4L2-10); suíte completa do backend com PostgreSQL real (Testcontainers, §9). Para provar os findings, escrevi **testes de verificação** em `backend/tests/Limiar.Server.Tests/Security/PostMergeLote2SecurityVerificationTests.cs` (4 testes, verdes). Cada um **documenta o defeito** e deve ser invertido pela correção. **Nenhum código de produção foi alterado.** O app não foi alterado, então `flutter analyze`/`flutter test` ficam com o CI do #93 (`analyze-test` verde).

## 3. PR #93 (M4-T4) → **aprovado**

| Item | Verificação | Evidência |
|---|---|---|
| Guarda dos tokens | `SecureTokenStore` (`token_store.dart:42-73`) usa `flutter_secure_storage` 11.2.0: Keychain com `first_unlock_this_device` (sem sincronizar com o iCloud, não migra para outro aparelho) e Keystore no Android. O par é gravado numa chave só (`limiar.auth.tokens`), então nunca fica pela metade; JSON corrompido vira `null` (`auth_tokens.dart:124-131`) | `token_store_test.dart`, `auth_tokens_test.dart` |
| Refresh em voo único | `_singleFlight` (`auth_session.dart:338-340`): o hub reconectando e o REST esperam o mesmo `Future`. O 401 do REST só renova se o token que falhou ainda é o atual (`staleAccess`), e repete o pedido **uma** vez (`authed_rest_client.dart`) | `auth_session_test.dart` (483 linhas), `authed_rest_client_test.dart` |
| Lado do cliente da P-74 | Par novo gravado antes do uso (`_adopt`, `:386-391`); `invalidRefresh` apaga o par e segura a conta nova até o aviso (`:362-383`, `docs/05` §4.5); a falha do Keychain na leitura **não** abre conta nova por cima (`:304-314`). Com a janela de 60 s do servidor (§5.1), o refresh repetido por rede dentro da janela continua a sessão | **P-74 fechada** |
| Lado do cliente da P-75/P-85 | Quando o hub fecha no `exp`, a reconexão pede `accessToken()`, que renova com 60 s de margem. Depende do relógio do aparelho (P-90). A conferência no aparelho fica com o MOB | `hub_transport.dart:56` (`accessTokenFactory`) |
| Token em log | `AuthTokens.toString` só mostra o `userId`; `RestNetworkException`/`AuthException` sem token nem URL; o transporte do SignalR não liga log; o proxy não tem access log, e a URL do WebSocket leva o JWT em `?access_token=` (`infra/limiar.caddy:12`, `infra/proxy/Caddyfile:15`). `grep` de `print`/`debugPrint` em `lib/`: nada no auth | leitura |
| `deviceId` (P-89) | 16 bytes do `Random.secure()` em hex, no armazenamento seguro; o servidor só guarda o SHA-256 com pepper | `token_store.dart:28-35` |
| Release | `FLAVOR` desconhecido não compila; `ACCESS_TOKEN` só é lido no `dev`, em tempo de compilação (`flavor.dart:18-21`); `check_release_defines.sh --self-test` cobre os 15 casos | CI `analyze-test` |

**P-89 (voto do Security: aceitar na v1.0).** Reinstalar no Android gera outro `device_hash` e dá o bônus de novo. O teto continua o mesmo: 3 contas por IP (/64) em 24 h (#88) e o job de multi-conta do A5 (M4-T13). As fichas não têm valor fora do jogo (sem IAP nem saque), então o abuso é inflação ou chip dumping, e o chip dumping já é sinal do A5. Um pacote de ID de aparelho seria dependência nova (regra 11) para pouco ganho. A parte de economia fica com o GD.

**P-90.** Continua aberta (MOB). Acrescento o caso oposto: com o relógio **adiantado** mais de ~15 min, todo `accessToken()` acha o token vencido e renova. É uma tempestade de refresh, que o rate limit de 10/min/IP corta com `429` (SEC-M4L2-09). A mitigação da P-90 (usar o `ServerClock` quando houver amostra) resolve os dois sentidos.

## 4. PR #96 (M4-T15) → **aprovado com condições**

| Item (SEC-M4L-05, `04` A6, D-058) | Verificação | Evidência |
|---|---|---|
| A api não é dona | `roles.sql`: `limiar_app` `NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT`; banco e schema do `limiar_owner`; `PUBLIC` sem `CONNECT`/`USAGE`/`CREATE` | `DbRolesTests` (PostgreSQL real) |
| Privilégio mínimo | `grants.sql` começa com `REVOKE ALL` (também tira os grants por coluna) e concede tabela por tabela: ledgers só `SELECT, INSERT`; `UPDATE` por coluna (`wallets.balance`, `refresh_tokens.revoked_at/revoked_reason/replaced_by`, `user_equipped.*_id`…); tabela nova nasce **sem** acesso, e o `DbRolesTests` falha se surgir tabela sem decisão | `DbRolesTests` (matriz); `verify-roles.sh` |
| Append-only fora do alcance da api | `ALTER TABLE … DISABLE TRIGGER`, `TRUNCATE`, `DELETE`/`UPDATE` no ledger, `SET session_replication_role` e `CREATE` recusados como `limiar_app` | `DbRolesTests`, `verify-roles.sh:31-42` |
| Rede e autenticação | `pg_hba.conf`: pela rede, só `limiar_app`/`limiar_owner`, no banco `limiar`, com `scram-sha-256`; o superusuário só pelo socket do contêiner; nenhuma porta publicada | `infra/postgres/pg_hba.conf`, `docker-compose.yml` |
| Migração fora da api (P-76) | O `migrate` roda o script idempotente do EF + `grants.sql` como `limiar_owner`, numa sessão com `pg_advisory_lock` (dois deploys não se cruzam); a api tem `MigrateOnStartup=false` | `migrate/run.sql`, `migrate.sh` |
| Perfil de produção | `PersistenceProfileGuard` recusa subir com migração na partida, sem crash recovery, ou conectado como superusuário, dono (ou herdeiro de dono) ou com `CREATE` no schema. É **opt-in** (P-97): o compose liga, quem roda fora dele não ganha o guard | `PersistenceProfileGuard.cs:14-70`; P-97 continua aberta |
| Segredos | Senhas só no `.env` (fora do git), exigidas no primeiro boot; a connection string só existe com `LIMIAR_APP_PASSWORD`; nada de senha real no repositório. O GitGuardian acusou um **falso positivo** no commit `973238d` (`${VAR:?msg}`), reescrito no `87c6cae` | SEC-M4L2-10 |
| Backup | `pg_dump -Fc` conferido (`pg_restore --list` com as tabelas do ledger), SHA-256, cópia `--immutable` fora da VPS, restauração testada em máquina limpa (`restore-test.sh` refaz os papéis e confere `carteiras = Σ ledger`). **Mas** cifrar no destino depende de o PO configurar um remoto `crypt` do rclone, e o script não confere isso | SEC-M4L2-04 |

**P-86 fechada.** O item do A6 dos papéis foi dividido: a parte do repositório (papéis, grants, guard, compose) está **marcada** com esta evidência; a conferência no ambiente real (`verify-roles.sh` verde na VPS de produção e `Persistence__EnforceProductionProfile=true` no ambiente de verdade, P-97) virou item próprio, **desmarcado**, a fazer no release (M4-T16).

## 5. PR #97 (M4-T25) → **veto parcial (D-065)**

### 5.1 O que o #97 corrigiu (conferido)

| Pendência | Verificação | Situação |
|---|---|---|
| **P-74 / D-053** (janela do refresh) | `RotateRefreshAsync` (`AuthStore.cs:160-250`): o repetido só vale se o token foi revogado **por rotação** (`revoked_reason = 'rotated'`), há ≤ 60 s pelo relógio do banco, e se o sucessor (`replaced_by`) ainda vale, travado com `FOR UPDATE` e do mesmo usuário. Nesse caso o sucessor sai como `replaced` e o predecessor aponta o novo; a janela continua contada da rotação original. O dono legítimo que usar o sucessor `replaced` cai no reuso e derruba a família inteira. A ordem das travas (predecessor → sucessor; a rotação comum trava só o apresentado) não tem ciclo. A conta banida continua com `403` dentro da janela | **Fechada.** `DoD_repeating_the_rotation_within_60_s_…`, `AuthStoreTests` (janela, sucessor usado, > 60 s, simultâneos) |
| **P-85 / SEC-M4L-04** | `CloseOnAuthenticationExpiration = true` no `MapHub` (`HubServiceCollectionExtensions.cs:104-110`) | **Fechada.** `SEC_M4L_04_hub_connection_closes_when_the_jwt_expires` |
| **P-83 / SEC-M4L-01** | 3 tentativas curtas no laço (50/200 ms) e timeout de 5 s **por operação inteira** no ledger (conexão, trava, instruções e commit: `LedgerService.cs:54-80, 385-400`); cada evento de um `TableUpdate` isolado num `try` (`Matchmaker.cs:643-680`); cash-out ou estorno sem resposta → **quarentena**: o jogador sai do registro e recebe `OnUnseated` na hora, o assento fica bloqueado (`Quarantined`, que não conta como ocupado nem como livre) e o cash-out é repetido fora do laço, com a **mesma** chave e backoff até 30 s; a `INV-02-LEDGER` da mesa fica adiada durante a quarentena | **Fechada.** `SEC_M4L_01_*` (3 testes). A regressão do strip vira **SEC-M4L2-01** (§5.2) |
| **P-84 / SEC-M4L-02** | `CreateTableAsync` (`:390-411`) confere o id contra `table_escrow`, `wallet_operations`, `chip_ledger.ref_id` e `house_ledger.ref_id` (`LedgerService.cs:143-154`) e sorteia outro (até 8); replay no cash-out → log `Critical`, contador `CashOutReplays` e devolução com a chave `…:r`, que só credita apagando o escrow | **Fechada.** `SEC_M4L_02_*` (2 testes) |
| **P-84 / SEC-M4L-03** | `InstanceLock`: `pg_try_advisory_lock` **de sessão**, tomado no `StartingAsync` antes do recovery, numa conexão dedicada, com ping a cada 10 s; perdida e tomada por outra instância → `StopApplication`. Sem a trava, a partida falha em 10 s | **Fechada.** `SEC_M4L_03_*` (2 testes). Resíduo Info: SEC-M4L2-06 |
| **SEC-M4L-07 (b)** | `reason` do `MoveAsync` como parâmetro tipado | Fechado (P-87 continua com o SEC-M4L-06/08) |
| **P-94** | Recompra humana sem resposta da carteira: o débito pode ter sido gravado; a repetição com a mesma chave devolve "aplicada" sem ir à mesa, e as fichas ficam no escrow até o `PersistHandAsync` sobrescrever o stack. **Perde** fichas do jogador; não cria | Concordo: Baixo, na **M4-T18** (C3) |
| **P-95** | (a) `SERVER_DRAINING` para quem estava na fila: aceito (erro genérico, A2.3); (b) `INV-02-LEDGER` adiada na quarentena: aceito, com o resíduo do SEC-M4L2-07; (c) sem recovery não há trava: coberto pelo guard (P-97) | (a) e (c) aceitos; (b) → SEC-M4L2-07 |

### 5.2 A regressão: SEC-M4L2-01

O `WalletAsync` (`Matchmaker.cs:797-801`) trata "replay `Ok` depois de uma tentativa que lançou" como o efeito da própria tentativa (commit cuja resposta se perdeu) e **tira a marca `Replayed`**. Essa suposição só vale se a chave **não existia** no banco antes da 1ª tentativa. Os casos:

| Chamada | Chave | Nova antes da 1ª tentativa? | Strip seguro? |
|---|---|---|---|
| Cash-out | `cashout:{mesa}:{assento}:{versão}` | Sim (id de mesa conferido no banco, SEC-M4L-02) | Sim |
| Buy-in de bot | `botbuyin:{mesa}:{assento}:{playerId novo}` | Sim | Sim |
| Recompra humana | `rebuy:{userId}:{commandId}` | Sim: o `FindTopUpAsync` confere antes (`:574`), e o laço é único | Sim |
| **Buy-in humano** | `buyin:{mesa}:{assento}:{commandId}` (`:422`) | **Não**: o `commandId` vem do cliente e pode repetir o de um buy-in antigo na mesma mesa e no mesmo assento | **Não** |

Cenário (provado em memória e no PostgreSQL real, `SEC_M4L2_01_*`):

1. O cliente A senta na mesa T, assento 1, com o `commandId` K, e sai. O cash-out devolve tudo, e a mesa continua viva porque uma 2ª conta do atacante está sentada nela.
2. Passados os 60 s do cache de idempotência do hub, A pede `JoinMatchmaking` com o mesmo K e o mesmo buy-in, e cai na mesma mesa e no mesmo assento (o primeiro livre). **Sem falha**, o ledger devolve replay e o Matchmaker recusa (guarda do SEC-T8-01). Esse é o controle do teste.
3. **Com uma falha transitória antes do commit** na 1ª tentativa (pool esgotado, timeout de 5 s ao abrir a conexão, failover), a 2ª tentativa, 50 ms depois, devolve o replay da operação **antiga**. A marca some, e A senta com 600 fichas, **sem débito e sem escrow**.
4. Na mesa, as 600 entram nos potes e vão para o stack dos outros. O `PersistHandAsync` grava esses stacks no escrow deles, e o cash-out deles credita fichas que não existiam (regra de ouro 6). A `INV-02-LEDGER` acusa, mas só loga.

A tentativa do ataque não custa nada (sem a falha, é uma recusa inócua), e a falha pode ser forçada: o ledger, a loja, o login diário e o auth dividem o mesmo `NpgsqlDataSource` (`PersistenceServiceCollectionExtensions.cs:53`, pool de 20 no compose), e a loja e as recompensas não têm rate limit (SEC-M4L2-03).

**Correção (ticket `fix/buyin-replay-apos-falha`):** no buy-in, humano e de bot, um replay depois de uma tentativa que lançou é **incerto**. Nunca senta: estorna com a chave `revert:` (que credita só se o escrow daquele assento e daquele dono existir; senão `NOT_SEATED`) e recusa o pedido com erro genérico. Os dois casos ficam seguros: se o commit foi da própria tentativa, o escrow existe e volta à carteira; se o replay é de uma operação antiga, não há escrow e nada acontece. O strip do `WalletAsync` continua só para as chaves geradas pelo servidor e já conferidas (cash-out, bot, recompra com o `FindTopUpAsync`). Também vale: (a) a chave do buy-in passar a levar um nonce do servidor além do `commandId` (o hub já deduplica o `commandId` por 60 s); ou (b) o `wallet_operations` gravar um id da chamada e o replay devolvê-lo, para o Matchmaker comparar.

## 6. PR #98 (M4-T11) → **aprovado com condições**

| Item | Verificação | Evidência |
|---|---|---|
| Autorização | Grupo `/api` com `RequireAuthorization` (`LobbyEndpoints.cs:17`); identidade só do `sub` (`:50-51`); `sub` vazio → `401` genérico | `Requires_authentication` |
| Só os dados do próprio usuário | `/api/me` (id, nome do JWT, `seatedTableId` do próprio assento) e `/api/wallet` (saldo + escrow do próprio `sub`). Nenhum parâmetro de rota ou de query escolhe a conta | `Me_and_wallet_describe_only_the_caller` |
| Só leitura | Nenhuma escrita no ledger; o `inPlay` é o escrow da última mão gravada, não o stack ao vivo (nada que a mesa já não mostre ao dono) | leitura |
| Vazamento | **`playersOnline` conta só humanos** (`:19-24`, `TableRegistry.CountHumans`). `04` A2.1: "é bot" **nunca** sai do servidor | **SEC-M4L2-02** |
| Rate limit | Nenhum. `04` A4 não pede para o lobby; só leitura e barato | Info (no SEC-M4L2-03) |

## 7. PR #99 (M4-T9) → **aprovado com condições**

| Item (`02` §4, `03` §3.7, regra 5, LED-01) | Verificação | Evidência |
|---|---|---|
| Compra atômica pelo ledger | Uma transação: `SELECT balance … FOR UPDATE` (serializa as compras da conta e as cruza com o buy-in, que trava a mesma linha), `UPDATE wallets` + `INSERT chip_ledger(shop_purchase, -price, balance_after)` + `INSERT user_cosmetics` (`ShopStore.cs:71-155`) | `Purchase_debits_once_through_the_ledger_…`, `LED_01_two_simultaneous_purchases_…` |
| Idempotência | Chave `shop:{userId}:{key}` presa à conta (`:28`), conferida **sob** a trava da carteira (`:107-117`): mesmo item → `Purchased` com `Replayed`, sem débito; outro item → `IDEMPOTENCY_CONFLICT`, sem efeito. O `UNIQUE` do ledger é a última barreira. A ordem (replay antes de `ALREADY_OWNED`) faz o retry do cliente receber `200`, não `409` | `…replay_with_the_same_key_does_not_debit_again`, `Same_item_with_two_keys_at_once_buys_it_once` |
| `ALREADY_OWNED` sem débito; saldo ≥ 0 | Confere a posse e `balance < price` antes de escrever; `CHECK (balance >= 0)` no banco; item grátis não lança (o ledger recusa delta 0) | `Already_owned_does_not_debit_…` |
| Preço e posse do servidor | O cliente manda só `sku` (≤ 40) e `idempotencyKey` (uuid); o preço vem de `cosmetics` (`active`) | `ShopEndpoints.cs:48-63` |
| `equip` só do que tem | Item ativo, do mesmo `type` e possuído; a coluna vem de um `switch` fixo (o `$"…{column}…"` não recebe texto do cliente) | `Equip_requires_ownership_and_the_right_type` |
| Grants (P-99) | `cosmetics` só `SELECT` (o seed vem da migração, como dono); `user_cosmetics` só `SELECT, INSERT` (posse nunca sai); `user_equipped` `UPDATE` só nas três colunas de item | `DbRolesTests` (matriz do #99) |
| Conservação (P-103) | A compra é um ralo: tira fichas da carteira sem contrapartida. A `INV-02-LEDGER` é por mesa e não vê a loja (não há falso positivo); a conferência global da economia precisa somar `shop_purchase` (M4-T12) | Concordo: Info, na **M4-T12** |
| Rate limit | **Nenhum** (`04` A4: shop 30/min/usuário) | **SEC-M4L2-03** |

## 8. Pendências do Security: situação depois desta revisão

| Pendência | Situação |
|---|---|
| **P-111** | **Fechada** por esta revisão. Findings abertos → P-115..P-119 |
| **P-74** | **Fechada**: servidor (#97, D-053) e cliente (#93) conferidos (§3, §5.1) |
| **P-83** | **Fechada** (§5.1). A regressão do strip é outra pendência: **P-115** |
| **P-84** | **Fechada** (SEC-M4L-02 e 03, §5.1). Resíduo Info: SEC-M4L2-06 (P-119) |
| **P-85** | **Fechada** do lado do servidor; a conferência da reconexão no aparelho fica com o MOB (P-90 e playtest) |
| **P-86** | **Fechada**; A6 dividido (§4) |
| **P-89** | Voto do Security: **aceitar** (§3). Continua aberta até o GD |
| **P-90** | Continua aberta (MOB), com o caso do relógio adiantado (SEC-M4L2-09) |
| **P-94** | Concordo: Baixo, na M4-T18 |
| **P-95** | (a) e (c) aceitos; (b) com o resíduo SEC-M4L2-07 (P-119) |
| **P-97** | Continua aberta: vira o item novo do A6 "papéis na VPS" |
| **P-99** | Parte da loja conferida; restam T7, T13 e P-80 |
| **P-103** | Concordo: Info, na M4-T12 |
| **P-13** (A6) | Item dos papéis **marcado** (parte do repositório); itens novos, desmarcados: papéis na VPS de produção e findings que bloqueiam o release (SEC-M4L2-01..03). A6: **5 de 13** |

Pendências novas (`docs/STATUS.md` §3): **P-115** (SEC-M4L2-01, veto), **P-116** (SEC-M4L2-02), **P-117** (SEC-M4L2-03), **P-118** (SEC-M4L2-04), **P-119** (Info SEC-M4L2-05..10).

## 9. Evidência de execução

| Suíte | Resultado |
|---|---|
| `dotnet build -c Release` (backend inteiro) | 0 erros, 0 avisos |
| Suíte completa do backend (`dotnet test -c Release`, Testcontainers com `postgres:17-alpine`, com os testes novos) | **1.037/1.037**: Contracts 69, Bots 82, Simulator 12, Persistence 77, Engine 200, Server 597 (3ª rodada do Server). Nas duas rodadas anteriores falhou **um teste por vez, cada vez um diferente**, e os dois passam isolados (3× e 2×): `DrainTests.After_drain_no_new_seat_and_everyone_gets_ServerNotice_DRAINING` e `CashFlowHubTests.INV_02_holds_across_many_hands_with_joins_leaves_and_rebuys(seed: 6)`. Nenhum toca os arquivos desta revisão. Ficam na **P-82** (instáveis); como o 2º é de conservação, a QA reproduz com a seed 6 sob carga |
| `PostMergeLote2*VerificationTests` (novos, desta revisão) | **4/4** |
| CI dos PRs revisados | `build-test` verde em #96..#99; `analyze-test` (Flutter) verde no #93; GitGuardian vermelho no #96 (falso positivo, SEC-M4L2-10) |

Os testes novos:

| Teste | Prova |
|---|---|
| `SEC_M4L2_01_buy_in_key_replay_after_a_transient_failure_seats_without_debit` | Em memória: controle (mesma chave sem falha → recusado), ataque (uma exceção antes do ledger → sentado com 600 na mesa, saldo intacto, sem escrow) |
| `SEC_M4L2_01_pg_buy_in_key_replay_after_a_transient_failure_seats_without_debit` | O mesmo com o `LedgerService` no PostgreSQL real: `Σ fichas` do banco igual ao concedido, e 600 a mais na mesa |
| `SEC_M4L2_02_rooms_online_count_tells_a_seated_player_how_many_opponents_are_bots` | Pela api real: 1 humano numa mesa completada com bots lê `playersOnline = 1` e vê ≥ 4 assentos ocupados |
| `SEC_M4L2_03_shop_and_rewards_routes_have_no_rate_limit` | Pela api real com PostgreSQL: 40 `GET /api/shop/catalog` seguidos → 40 `200`; nenhum dos 5 endpoints de loja, equipar e recompensas tem `EnableRateLimitingAttribute` |

## 10. Findings

| ID | Sev. | Local | Achado | Cenário de falha | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-M4L2-01 | **Alto** | `Matchmaking/Matchmaker.cs:797-801` (`WalletAsync` tira `Replayed` depois de uma tentativa que lançou), `:422` (chave do buy-in com o `commandId` do cliente), `:437` (a guarda do replay deixa de ver a marca) | Regressão do #97: o strip supõe chave nova, e a do buy-in humano não é | Replay de um `commandId` antigo, na mesma mesa e no mesmo assento, com uma falha transitória antes do commit → sentado sem débito e sem escrow; as fichas vão para os outros pelos potes e saem pelo cash-out deles. **Cria fichas** (regra de ouro 6). Provado em memória e no PostgreSQL | §5.2: replay depois de exceção no buy-in = incerto → estorno `revert:` + recusa, nunca senta. Teste `SEC_M4L2_01_*` invertido (duas variantes) | **VETO (D-065)**: release (M4-T16) e PostgreSQL em produção. Dono: BE · Opus 5.5 · high |
| SEC-M4L2-02 | **Médio** | `Api/LobbyEndpoints.cs:19-24`; `Tables/TableRegistry.cs:55` | `playersOnline` = humanos sentados. `04` A2.1: "é bot" nunca sai do servidor | Jogador sozinho no tier lê `1` e vê 4–6 assentos ocupados: todos os oponentes são bots. Com mais gente, `GET /api/rooms` antes e depois de um oponente sair diz se ele era humano. Saber quem é bot permite explorar a política conhecida (limiares de fold, blefe) | Contar **assentos ocupados** (humanos + bots) do tier, como o jogador vê na mesa; `04` A2.3 ganha a linha (feito nesta revisão). Teste `SEC_M4L2_02_*` invertido para `playersOnline` = ocupados | **Release** (M4-T16); de preferência antes de o app consumir `/api/rooms` (P-110). Dono: BE · Sonnet 5.5 · low |
| SEC-M4L2-03 | **Médio** | `Api/ShopEndpoints.cs:41-77`, `Api/RewardsEndpoints.cs:39` (do #91); `Program.cs:87` (só `/api/auth/*` usa `RequireRateLimiting`) | `04` A4: rewards e shop 30/min/usuário. Nenhum dos dois tem | Um usuário faz centenas de pedidos por segundo; o `GET /api/shop/catalog` **escreve** a cada chamada (`GrantDefaultsAsync`); o pool de 20 é o mesmo do ledger → timeouts no laço do Matchmaker (quarentena, e é o gatilho do SEC-M4L2-01) | Política `user` (partição pelo `sub`, janela fixa de 30/min) em `/api/shop/*`, `/api/cosmetics/*` e `/api/rewards/*`; `429 RATE_LIMITED` no corpo de erro de `03` §3.7. Teste `SEC_M4L2_03_*` invertido | **Release** (M4-T16). Dono: BE · Sonnet 5.5 · low |
| SEC-M4L2-04 | Baixo | `infra/backup/pg_dump.sh:57-73`; `infra/README.md` ("Backup diário") | A cópia fora da VPS só é cifrada se o PO configurar um remoto `crypt` do rclone; o script não confere | O dump leva `users.signup_ip_hash`/`signup_net_hash`/`device_hash` (dado pessoal pseudonimizado, P-78), hashes de refresh, todo o ledger e o `hand_history` com as cartas. Num bucket sem cifra, vaza com a credencial do provedor | `pg_dump.sh` recusa enviar se `rclone config show "${remote%%:*}"` não for `type = crypt` (ou cifrar com `age` antes de enviar); o `restore-test.sh` decifra. Entra na P-98 | **Produção** (junto da P-98). Dono: BE + PO |
| SEC-M4L2-05 | Info | `Api/ShopEndpoints.cs:41-46`, `ShopStore.cs:56, 186-187` | (a) o catálogo escreve num `GET`; com um JWT válido de conta sem linha em `users` (tester de staging com `sub` uuid), o `FOREIGN KEY` dá `500`; (b) o `equip` sem linha em `user_equipped` devolve `204` sem efeito; (c) a compra não atualiza o cache de saldo do `PgWalletService` (regra 4 do SEC-M4L-08) | Erro `500` em vez de `401`; saldo exibido pelo hub velho até a próxima leitura | (a) `GrantDefaults` só no cadastro e na compra, ou `ON CONFLICT`/`EXISTS` com `401`; (b) conferir as linhas afetadas; (c) invalidar o cache depois da compra | não |
| SEC-M4L2-06 | Info | `Persistence/InstanceLock.cs:102-150` | Entre a queda da conexão da trava e o monitor notar (até 10 s), a instância continua aceitando buy-in. Se outra subir exatamente nessa janela, roda o recovery com mesas vivas aqui | Mesma criação de fichas do SEC-M4L-03, mas exige a queda da conexão **e** um deploy simultâneo | Ao perder a conexão da trava, o Matchmaker entra em modo "draining" (recusa buy-in e recompra) até retomar | não |
| SEC-M4L2-07 | Info | `Matchmaker.cs:864-880, 951-958` | A quarentena que termina com um código diferente de `NOT_SEATED` não sai do `slot.Quarantine` nem do contador: a `INV-02-LEDGER` daquela mesa fica desligada até a mesa acabar (P-95 b) | Uma divergência real do ledger naquela mesa passa sem alarme | Métrica/alerta para `QuarantinedSeats > 0` por mais de N minutos; auditar a mesa sem o assento em quarentena | não |
| SEC-M4L2-08 | Info | `Api/LobbyEndpoints.cs` | `/api/rooms`, `/api/me` e `/api/wallet` sem rate limit (o A4 não pede) | Leitura barata; `/api/wallet` faz 2 consultas no Pg | Entrar na mesma política do SEC-M4L2-03 se o perfil de carga pedir | não |
| SEC-M4L2-09 | Info | `mobile/tools/check_release_defines.sh`; `mobile/android/app/src/main/AndroidManifest.xml` (do #95); `auth_session.dart:333-335` | (a) o release não exige `SERVER_URL` com `https://` (o iOS ATS e o Android 9+ já bloqueiam `http`); (b) `android:allowBackup` no padrão (`true`) com `flutter_secure_storage`: o backup restaura o arquivo cifrado sem a chave do Keystore, e o app lê `null` (conta nova); (c) relógio adiantado → refresh a cada chamada (P-90) | (a) build mal configurado mandaria tokens em claro onde a plataforma permitir; (b) e (c) disponibilidade, sem vazamento | (a) `check_release_defines.sh` exige `SERVER_URL=https://…`; (b) `allowBackup="false"` ou `dataExtractionRules` sem o `FlutterSecureStorage`; (c) P-90 | não |
| SEC-M4L2-10 | Info | GitGuardian no #96 (incidente 42410257, commit `973238d`, `init/10-roles.sh:5-6`, `migrate/migrate.sh:4`) | Falso positivo: `: "${LIMIAR_OWNER_PASSWORD:?…}"` lido como senha. O `87c6cae` reescreveu a validação; nenhuma senha real entrou no git | O check fica vermelho no histórico do PR; o incidente aberto no painel esconde um verdadeiro no futuro | O PO marca o incidente como falso positivo no painel do GitGuardian | não |

## 11. Tickets propostos

| Ticket | Agente · modelo | Conteúdo | Quando |
|---|---|---|---|
| `fix/buyin-replay-apos-falha` | BE · Opus 5.5 · high | SEC-M4L2-01 (§5.2), com `SEC_M4L2_01_*` invertidos (memória e Pg) e um teste de "commit com a resposta perdida" (o escrow volta pelo `revert:`). Revisão do Security no PR | **Antes do release e do Pg em produção (veto)** |
| `fix/rate-limit-rest-e-online` | BE · Sonnet 5.5 · low | SEC-M4L2-03 (política por usuário em shop, cosmetics e rewards) e SEC-M4L2-02 (`playersOnline` = assentos ocupados), com os testes invertidos | Antes do release; pode ir junto do anterior se o Orquestrador preferir uma task só de BE |
| M4-T16 (release) | ORQ + PO | Itens novos do A6 (papéis na VPS; findings que bloqueiam o release); SEC-M4L2-04 com a P-98 | No release |
| M4-T23 / MOB | MOB · Sonnet 5.5 · low | SEC-M4L2-09 (a) e (b) | Antes da loja (Android) |

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-18 | D-064 | Revisão pós-merge de #93 (aprovado), #96 (aprovado com condições), #97 (veto parcial), #98 e #99 (aprovados com condições); P-74, P-83, P-84, P-85, P-86 e P-111 fechadas; voto na P-89; A6 com o item dos papéis marcado e dois itens novos; `04` A2.3 com a contagem de online. Findings: 0 Crítico, 1 Alto, 2 Médio, 1 Baixo, 6 Info | Security & Anti-Cheat |
| 2026-12-18 | D-065 | **Veto** do SEC-M4L2-01 (replay de buy-in depois de falha transitória senta sem débito): bloqueia o release (M4-T16) e o PostgreSQL em produção até `fix/buyin-replay-apos-falha` entrar com os testes invertidos e a revisão do Security. Não bloqueia o staging nem as tasks em curso | Security & Anti-Cheat |
