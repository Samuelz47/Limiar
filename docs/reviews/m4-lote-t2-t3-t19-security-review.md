# Revisão de segurança pós-merge: #83 (M4-T19), #88 (M4-T3) e #89 (M4-T2)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-16
**Base revisada:** `main` em `d785230` (merge do #90; o último merge de código é o #89, `320bfd5`). Os três PRs foram mergeados **sem** a revisão obrigatória do Security (`AGENTS.md` §2.6 e §3; pendência **P-72**). Esta revisão é pós-merge, como a do #46/#47/#49 (`docs/reviews/pos-merge-46-47-49-security-review.md`).

| PR | Task | Merge | Diff lido |
|---|---|---|---|
| #83 | M4-T19, `SubmitAsync(Rebuy)` fechado | `4a39a56` | `git diff da14821 4a39a56` (2 arquivos de produção, +27/−6; 4 de teste) |
| #88 | M4-T3, auth guest | `773bc26` | `git diff 3ee4fed 773bc26` (11 arquivos de produção, `03` §3.7/§5, `infra/`) |
| #89 | M4-T2, ledger PostgreSQL | `320bfd5` | `git diff 773bc26 320bfd5` (17 arquivos de produção, `03` §5) |

**Critérios:** regras de ouro 3, 4, 5, 6 e 11; `04` A1, A4, A5 e A6; `03` §3.7 e §5 (D-050, D-051); `02` §7; condições C1–C4 da M4-T18 (`docs/reviews/m2-t8-security-review.md` §7.4); SEC-T8-07/08.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **1** | SEC-M4L-01 |
| Baixo | **4** | SEC-M4L-02, 03, 04, 05 |
| Info | **3** | SEC-M4L-06, 07, 08 (o 08 **afeta a M4-T5**) |

| PR | Veredito |
|---|---|
| **#83 (M4-T19)** | **Aprovado.** `SubmitAsync` recusa `Rebuy`; a mesa recusa um `Rebuy` cru postado na thread dela; o único chamador de `RebuyAsync` é o `Matchmaker.TopUpAndSubmitAsync`, depois do débito, travado por um teste de IL com autoteste (§3). Resíduo conhecido: P-68 (`SitDown` pelo `SubmitAsync`), Info, cabe na M4-T18 |
| **#88 (M4-T3)** | **Aprovado com condições**, nenhuma para já. Bônus 1× por aparelho, 3 guests/IP/24 h, rotação de refresh, JSON estrito, rate limit e endurecimento do JWT conferidos (§4). Condições **para o release** (M4-T16): a janela de tolerância do reuso de refresh (P-74, decidida aqui como **D-053**) e o hub fechar a conexão quando o JWT vence (SEC-M4L-04, P-85). P-25 **fechada** |
| **#89 (M4-T2)** | **Aprovado com condições.** O ledger está correto (§5): todo movimento de carteira e banca passa por `chip_ledger`/`house_ledger` com chave única, na mesma transação de `wallet_operations` e do escrow; replay sem efeito; chave presa ao conteúdo e à conta; saldo com `CHECK ≥ 0`. Condições: **antes de ligar o PostgreSQL fora dos testes** (staging ou produção, M4-T15), instância única imposta (SEC-M4L-03) e papéis separados no banco (SEC-M4L-05); **antes do release**, o laço do Matchmaker deixar de perder eventos numa exceção do banco (SEC-M4L-01) |

**Sem veto.** Nenhum finding dá fichas, saldo ou informação oculta a um cliente, nem quebra a autoridade do servidor. O único caminho que cria fichas (SEC-M4L-03) exige duas instâncias da api no mesmo banco, o que o deploy atual (1 réplica no compose) não faz. O PO não precisa reverter nada.

**D-051: aprovada com condições (D-052)**, incluindo o append-only por trigger (P-71 fechada) e a chave do cash-out com `stateVersion` (P-70 fechada). Detalhes em §6.

**M4-T18:** a base do #89 **atende à C2** (§7). A C3 continua a cargo da T18, agora também no caminho de exceção do PostgreSQL.

**M4-T5:** nada bloqueia. O SEC-M4L-08 (Info) dá três regras para o crédito do login diário sobre o ledger (chave própria, transação própria fora de `wallet_operations`, cache de saldo).

## 2. Escopo e método

| Área | Arquivos (em `d785230`) |
|---|---|
| Mesa (#83) | `backend/src/Limiar.Server/Tables/TableActor.cs:84-100` (`SubmitAsync`), `:229-237` (`OnCommand`); `Tables/TableActor.Cash.cs:102-116` (`RebuyAsync`); `tests/.../Security/RebuyOnlyThroughMatchmakerTests.cs` |
| Auth (#88) | `Server/Api/AuthEndpoints.cs`, `Server/Auth/GuestAuthService.cs`, `Auth/JwtHardening.cs`, `Auth/GuestAuthOptions.cs`, `Auth/DevTokenIssuer.cs`, `Program.cs:18-22, 36-51, 80-104`; `Persistence/AuthStore.cs`; migração `20261216001352_AuthGuestSignupIp`; `infra/docker-compose.yml`, `infra/.env.example` |
| Ledger (#89) | `Persistence/LedgerService.cs`, `Persistence/LedgerModel.cs`, migração `20261216004237_LedgerOperations`; `Server/Wallet/PgWalletService.cs`, `PgEscrowStore.cs`, `IWalletService.cs`, `InMemoryWalletService.cs`; `Server/Persistence/*` (`EscrowRecoveryService`, `PersistenceWorker`, `HandHistorySink`, extensões); `Matchmaking/Matchmaker.cs:197-210, 360-395, 493-556, 564-690, 726-756` |
| Spec | `docs/03-architecture-and-protocol.md` §3.7 e §5 (D-050, D-051); `docs/04-security-and-qa.md` A4–A6; `docs/02-economy-and-ads.md` §7 |

Método: leitura dos três diffs e do código ao redor (Matchmaker, hub, migração inicial); suítes rodadas com PostgreSQL real (Testcontainers, `postgres:17-alpine`): `Limiar.Persistence.Tests` **61/61**, e o recorte Wallet/Pg/Rebuy/Postgres/Auth/HubHardening do `Limiar.Server.Tests` **140/140** (§8). Para provar os findings, escrevi **testes de verificação** em `backend/tests/Limiar.Server.Tests/Security/LedgerPgSecurityVerificationTests.cs` (5 testes, verdes): cada um documenta o comportamento atual e se inverte quando a correção entrar. **Nenhum código de produção foi alterado.**

## 3. PR #83 (M4-T19) → **aprovado**

| Pergunta | Verificação | Evidência |
|---|---|---|
| O cliente ainda consegue pôr `Rebuy` na mesa sem débito? | **Não.** `SubmitAsync` lança `ArgumentException` para `Rebuy` (`TableActor.cs:91-92`) antes de enfileirar. Um `CommandMessage` com `Rebuy` montado à mão e postado (`Post` é `internal`) é recusado na thread da mesa com `WRONG_PHASE` e `LogCritical` (`:231-237`), sem evento nem mudança de stack | `SubmitAsync_refuses_Rebuy_without_touching_stack_cash_book_or_events`, `Rebuy_posted_as_a_raw_command_is_refused_on_the_table_thread` |
| Quem chama `RebuyAsync`? | Só o `Matchmaker.TopUpAndSubmitAsync`, depois de `Wallet.TopUpAsync` dar `Ok` e não ser replay (`Matchmaker.cs:530-547`). O teste lê o IL de todos os tipos do servidor e atribui lambdas e máquinas de estado `async` ao método de origem; o autoteste prova que o atribuidor não é vazio | `Only_the_Matchmaker_after_the_debit_calls_TableActor_RebuyAsync`, `Self_check_the_scanner_…` |
| O hub constrói `Rebuy`? | Só como intenção para o Matchmaker; não chama os métodos de dinheiro da mesa | `Hubs_never_call_the_table_cash_methods_directly`, `Only_the_table_cash_methods_and_the_hub_intent_build_a_Rebuy` |
| Regressão em testes de segurança? | Nenhuma. O `ProjectionHarness` passou a usar `RebuyAsync` (o harness não tem carteira; a projeção é o que ele testa). O `ArchitectureSecurityTests` só expôs `Operands` como `internal` | diff de teste |

Resíduo: **P-68** (`SitDown` humano ainda passa por `SubmitAsync`; sem caminho pelo cliente). Fica Info, na M4-T18, como já registrado.

## 4. PR #88 (M4-T3) → **aprovado com condições**

### 4.1 Conferência

| Item (`03` §3.7, `04` A4, `02` §7) | Verificação | Evidência |
|---|---|---|
| Cadastro numa transação, bônus 1× por aparelho | `PgAuthStore.CreateGuestAsync` (`AuthStore.cs:84-138`): trava por IP, conta 24 h, trava por aparelho, `signup:{hex(device_hash)}` no `chip_ledger` (o `UNIQUE` é a última barreira), carteira nasce com o saldo do lançamento. Cadastro **sempre** cria conta nova: o `deviceId` não devolve conta existente (sem tomada de conta por `deviceId`) | `AuthStoreTests` (simultâneos do mesmo aparelho: 1 bônus); `DoD_signup_bonus_once_per_device_hash` |
| 3 guests/IP/24 h, IPv6 por /64 | `IpKeys` (`GuestAuthService.cs:95-103`): IPv4 exato, IPv4 mapeado em v6 normalizado, IPv6 pelo /64. O IP vem do `ForwardedHeaders` restrito ao proxy conhecido (SEC-T12-06) | `DoD_at_most_three_guests_per_ip_in_24h`, `Ipv6_guests_count_per_64_prefix`, `Simultaneous_signups_from_one_ip_stop_at_three` |
| Hash com pepper, nada em claro no banco | `PepperedHash` = SHA-256(valor ‖ pepper); pepper ≥ 32 bytes, só do ambiente, partida falha sem ele; refresh = 32 bytes do CSPRNG, só o SHA-256 no banco | `Database_without_a_long_pepper_fails_startup` |
| Rotação e reuso | `RotateRefreshAsync` (`AuthStore.cs:140-206`) com `FOR UPDATE` na linha: rotação revoga o apresentado; reuso de revogado revoga a família; `banned` revoga tudo e dá 403 | `DoD_reusing_a_revoked_refresh_revokes_all_tokens`, `Banned_account_refresh_is_403`, `Simultaneous_refresh_with_the_same_token_ends_with_the_family_revoked` (ver P-74, §4.2) |
| Entrada | JSON estrito (campo extra, faltando, nulo ou tipo errado → 400), corpo ≤ 1 KB (também em `chunked`, pelo `MaxRequestBodySize`), `deviceId`/`appVersion` por regex com `\z`, refresh com exatamente 43 caracteres base64url | `Malformed_guest_body_is_400_and_creates_nothing`, `Oversized_body_is_400`, `Unknown_or_malformed_refresh_is_401` |
| Rate limit 10/min/IP em `/api/auth/*` | `RequireRateLimiting` no grupo; partição pela mesma chave de IP; `UseRateLimiter` depois da autenticação (`Program.cs:85`) | `Auth_routes_are_rate_limited_per_ip` |
| Erros e cache | Corpo de erro genérico; `Cache-Control: no-store` nas respostas com token; o log do reuso leva só `userId` e contagem (nunca token) | `AuthEndpoints.cs:102-106`; `GuestAuthService.cs:65` |
| Account Linking | `501` só com JWT; outro provedor 404 | `Link_is_501_…` |
| Produção sem banco | A partida falha (`AuthEndpoints.cs:79-83`); em Staging/Development sem banco, as rotas não existem | `Production_requires_the_connection_string`, `Without_database_auth_routes_do_not_exist_outside_production` |

### 4.2 Pendências do Security tocadas pelo #88

| Pendência | Verificação | Situação |
|---|---|---|
| **P-25 (SEC-T16-01)** | `JwtHardening.Apply` (`JwtHardening.cs:35-53`): `nbf` e `exp` obrigatórios, `exp − nbf ≤ 30 d`, janela `[nbf − skew, exp + skew]` refeita (o `LifetimeValidator` substitui a padrão). `sub` `tester_` recusado no `OnTokenValidated` sem `Auth:TesterTokens:Enabled`; a flag fora de Staging/Development derruba a partida. Confere o `sub` cru porque `MapInboundClaims = false` (`Program.cs:39`); sem isso o `FindFirst("sub")` viria nulo e o teste do prefixo nunca dispararia. O compose liga a flag por padrão, e a produção (`ASPNETCORE_ENVIRONMENT=Production`) não sobe com ela ligada: falha **fechada** | **Fechada.** `Token_living_more_than_30_days_is_refused_even_with_the_right_key`, `Token_without_nbf_or_exp_is_refused`, `Not_yet_valid_and_expired_tokens_are_still_refused`, `Tester_subject_only_passes_with_the_flag`, `Startup_fails_when_tester_flag_is_on_outside_staging_and_development` |
| **P-05 (SEC-T12-08)** | `/dev/token` só é mapeado com `Development` **e** `DevAuth:Enabled` (`Program.cs:94`); a flag fora de Development derruba a partida (`:19-22`). O #88 não mexeu nisso | **SEC-T12-08 verificado e fechado.** O item do A6 continua aberto: ele confere a configuração do ambiente real no release (M4-T16) |
| **P-26 (SEC-T16-03)** | `infra/smoke.sh:27-36`: com `URL_VIA_STDIN=1`, a URL com o token vai por `curl -K -` (stdin), escapando `\` e `"`; o argv não tem o token. O passo do WebSocket com token usa esse modo (`:65`) | **SEC-T16-03 verificado e fechado.** SEC-T16-06/07 (Info) continuam abertos, sem task |
| **P-74** (reuso estrito × guest sem outra credencial) | Confirmado nos testes do próprio #88: um refresh repetido por falha de rede, ou dois refresh simultâneos com o mesmo token (retomada do app + reconexão do hub), revogam a família. Para uma conta guest, isso é a perda da conta e das fichas, e o novo cadastro no mesmo aparelho não recebe bônus | **Decidida: D-053** (`04` A4): janela de tolerância de 60 s só para o predecessor imediato cujo sucessor ainda não foi usado. Implementação (`03` §3.7/§5 + código) é do BE; continua Médio até lá (§4.3) |
| **P-75** (access JWT vale depois de banimento/revogação) | Os 15 min no REST são aceitos (a checagem de conta em todo pedido custaria uma consulta por pedido). Mas o hub **não** fecha a conexão quando o JWT vence: `MapHub` não liga `CloseOnAuthenticationExpiration` (`HubServiceCollectionExtensions.cs:104`). Uma conta banida (ou com os refresh revogados) mantém o WebSocket aberto e jogando por horas | **Decidida:** aceito para o REST; o hub vira **SEC-M4L-04** (P-85) |

### 4.3 D-053: janela de tolerância do reuso de refresh (P-74)

Regra (texto em `04` A4):

- O refresh apresentado já foi revogado **por rotação** há ≤ 60 s, e o sucessor dele (o refresh emitido naquela rotação) ainda não foi usado nem revogado → é a repetição da mesma rotação (resposta perdida, pedido duplo). O servidor revoga o sucessor e emite um novo par. A família continua com **um** refresh válido.
- Fora disso (mais de 60 s, sucessor já usado, ou token revogado por reuso ou banimento) → revoga todos, como hoje.

Por que é seguro: quem roubou o token e o usa dentro da janela ganha uma sessão, mas o dono legítimo, ao usar o sucessor que foi revogado, dispara a detecção e derruba a família inteira, a do ladrão também. É o mesmo resultado da regra estrita, um uso depois. Sem a janela, a falha de rede comum custa a conta guest, que não tem recuperação.

Implementação (BE, task nova ou junto da próxima de auth): `refresh_tokens` ganha `replaced_by` (id do sucessor) e `revoked_reason` (`rotated`/`reuse`/`banned`), em `03` §5, e a regra entra em `03` §3.7. O app (M4-T4) continua serializando o refresh: a janela é para a rede, não para o app disparar em paralelo.

## 5. PR #89 (M4-T2) → **aprovado com condições**

### 5.1 Regras de ouro 5 e 6 no ledger

| Pergunta | Verificação | Evidência |
|---|---|---|
| Todo movimento de fichas passa pelo ledger com `idempotency_key`? | **Sim.** Buy-in, recompra, estorno, cash-out e crash recovery mudam carteira ou banca só por `MoveAsync` (`LedgerService.cs:420-448`), que grava `chip_ledger` (usuário) ou `house_ledger` (bot) com a chave da operação, na mesma transação de `wallet_operations` e do escrow. O cadastro grava `signup_grant` com `signup:{hex}`. Cash-out de 0 não lança (o `CHECK delta <> 0` proíbe), mas grava a chave. O `PersistHandAsync` mexe só no escrow (fichas que já estão na mesa); o resultado é conferido pela `INV-02-LEDGER` a cada fim de mão | `WalletContractTests` (17 testes, nas duas implementações) |
| Saldo nunca negativo? | `wallets_balance_check` (`balance >= 0`) e `chip_ledger_balance_after_check` (`balance_after >= 0`) na `InitialCreate`; débito de usuário confere o saldo sob `FOR UPDATE` antes de escrever. A banca pode ficar negativa (02 §6) | `SchemaTests`; `Concurrent_buy_ins_never_overdraw_a_wallet`; `LED_01_simultaneous_debits_with_balance_for_one_debit_once` |
| Idempotência da operação inteira (`03` §5 regra 5)? | `pg_advisory_xact_lock(hashtextextended(key))` por chave; tudo checado antes da 1ª escrita (falha não grava); replay devolve o desfecho gravado com `Replayed`, sem lançamento; outro conteúdo ou outra conta → `INVALID_AMOUNT` **sem saldo** (SEC-T8-08 b); conflito com uma chave de outro tipo no `UNIQUE` do lançamento → `InvalidAmount` marcado como replay. As travas consultivas de 1 argumento (ledger) e de 2 (auth) não se sobrepõem no PostgreSQL | `Repeated_top_up_key_is_a_marked_replay_…`, `Top_up_key_is_bound_to_its_content`, `…_to_the_account_that_used_it`, `Same_key_at_the_same_time_applies_once_and_replays_the_rest` |
| O Matchmaker nunca repete o efeito num replay? | Recompra: `if (debit.Replayed) return` sem ir à mesa (`Matchmaker.cs:533-539`). Buy-in humano e de bot: replay recusa o assento (`:373-379`, `:736-741`). **Cash-out: não olha `Replayed`** (`:610-612`), e isso importa no SEC-M4L-02 | leitura |
| Conservação (`INV-02-LEDGER`)? | Uma consulta só por fim de mão (`AuditTableAsync`, `LedgerService.cs:100-113`): os dois lados vêm do mesmo snapshot (uma instrução em READ COMMITTED). Fecha o SEC-T8-08 (d) quanto ao número de consultas; a consulta continua dentro do laço do Matchmaker (SEC-T8-04, agravado: ver SEC-M4L-01) | `INV_02_holds_in_the_database_after_1000_headless_hands` (1.000 mãos, 0 violação) |
| Visibilidade (regra 3)? | `hand_history.summary` leva as cartas fechadas e só vai para o banco pelo `PersistenceWorker`; nada novo vai ao cliente | `HandHistorySink.cs:12-18` |

### 5.2 Crash recovery (regra 6 no reboot; P-79)

`RecoverEscrowAsync` (`LedgerService.cs:270-293`) roda em `IHostedLifecycleService.StartingAsync`, antes do Kestrel; devolve cada escrow pelo `stack` persistido, um por transação, com chave `crash:{tableId}:{seat}:{handNumber}:{dono}`; rodar de novo não credita duas vezes; falha derruba a partida. Correto para **uma** instância, e o `LED_05_crash_with_active_tables_returns_every_escrow_on_boot` prova a conservação nesse caso.

| Caso | Efeito em fichas | Veredito |
|---|---|---|
| Crash entre mãos | Conserva | ok |
| Crash no meio da mão, ninguém saiu | Conserva (a mão é anulada; o escrow é o do fim da mão anterior) | ok |
| Crash no meio da mão em que alguém saiu (forfeit), **P-79** | **Perde** a contribuição de quem saiu: o cash-out dele já creditou `stack − contribuição` e apagou o escrow; a mão anulada devolve aos outros o stack do início. Não cria fichas | **Voto do Security: aceitar na v1.0.** Quem abandonou a mão perderia a contribuição de qualquer forma; o que some é o prêmio que os outros ganhariam numa mão que o crash anulou. Registrar em `04` B (LED-05 com saída na mão anulada: `Σ depois = Σ antes − Σ contribuições de quem saiu`). Decisão final de economia é do GD; P-79 continua aberta com esse voto |
| Recovery numa 2ª instância com a 1ª viva | **Cria fichas** | SEC-M4L-03 |
| Recovery desligado por config | Escrow órfão, usuário preso em `ALREADY_SEATED` | SEC-M4L-07 (A6) |

## 6. D-051 (`03` §5): **aprovada com condições** (D-052)

| Parte da D-051 | Veredito |
|---|---|
| `wallet_operations` (conteúdo, conta e desfecho por chave), estorno + desfecho na mesma transação (regra 5) | **Aprovada.** É o que a C2 pedia; `RevertTopUpAsync` grava `revert:{key}` e o `outcome` da chave original na mesma transação, e só estorna um débito com o mesmo conteúdo, da mesma conta, ainda não estornado (`LedgerService.cs:183-213`) |
| `house_ledger` (banca com lançamento, sem mudança no payout) | **Aprovada.** As fichas dos bots ficam no escrow e só entram/saem da banca no buy-in, recompra e cash-out; atualizar no payout contaria duas vezes |
| Append-only por trigger (**P-71**) | **Aprovada e P-71 fechada.** `chip_ledger`/`house_ledger`: UPDATE, DELETE e TRUNCATE lançam para qualquer papel; `wallet_operations`: só `outcome`, `balance_after` e `updated_at` mudam, DELETE/TRUNCATE lançam (`LedgerModel.cs:161-195`; `Append_only_triggers_exist`). Limite: o **dono** das tabelas pode `ALTER TABLE … DISABLE TRIGGER` (provado em `D_051_append_only_trigger_holds_for_dml_but_the_table_owner_can_disable_it`). O trigger protege contra bug, não contra a credencial da api comprometida. Condição: **SEC-M4L-05** |
| Chave do cash-out com `stateVersion` (**P-70**) | **Aprovada e P-70 fechada.** O `handNumber` repetiria a chave para dois jogadores que sentam e saem do mesmo assento sem mão entre eles. Mas a chave depende do id da mesa, que não é único entre boots: **SEC-M4L-02** |
| Regra 2 (escrow gravado pelo Matchmaker, `hand_history` pela fila) | **Aprovada.** A fila descarta com log (nunca segura a mesa); `ON CONFLICT DO NOTHING`; esvazia no desligamento. Retenção de 30 dias continua na P-80 |
| Regra 4 (crash recovery) | **Aprovada, com a condição da instância única** (SEC-M4L-03) |
| Regra 6 (uma consulta por fim de mão) | **Aprovada** |

Condições da D-052 (antes de o PostgreSQL ser ligado fora dos testes, ou seja, no staging ou na produção, M4-T15): **SEC-M4L-03** (trava de instância única) e **SEC-M4L-05** (papéis do banco). Antes do release: **SEC-M4L-01**.

## 7. Condições C1–C4 da M4-T18 sobre a base do #89

| # | Situação na base | O que fica para a T18 |
|---|---|---|
| C1 | A base comporta: `rebuy:{userId}:{commandId:D}` com `userId` uuid tem 79 caracteres, e `revert:` + isso, 86 (limite 100, `LedgerService.cs:56, 329-334`). Chave acima de 100 lança `ArgumentException` no laço do Matchmaker, então a chave **tem** de vir do `Guid` tipado do hub | Montar a chave do `Guid` (nunca de string livre) e o teste do gateway |
| **C2** | **Atende.** A mesma suíte de contrato (`WalletContractTests`, 17 testes) roda contra `InMemoryWalletService` e `PgWalletService`, com PostgreSQL real: replay marcado, chave presa ao conteúdo e à conta, estorno que grava a recusa, falha que não grava, `GetTableNetAsync`/`AuditTableAsync`. Estorno e reescrita do desfecho na **mesma transação**. `RebuyReplayTests` e `RebuyKeyAbuseSecurityTests` verdes (em memória, como a C2 pede) | Manter as duas suítes verdes. Recomendado (não condição): uma variante Pg do `RebuyKeyAbuseSecurityTests` "estorno falha" |
| C3 | **Não atende ainda** (é DoD da T18). No PostgreSQL o estorno pode **lançar**: o `RunAsync` só repete deadlock/serialização e trata dois `UNIQUE` (`LedgerService.cs:342-375`). Timeout ou conexão caída no `RevertTopUpAsync` deixa a chave com `outcome = NULL` (débito feito), e o `FindTopUpAsync` responde "aplicada" na repetição: é o SEC-T8-07, agora alcançável por erro transitório | Desfecho "estorno pendente" gravado à parte quando o estorno falha (`Fail` **e** exceção) e nunca respondido como `Ok`; teste com exceção. Mesma família do SEC-M4L-01 |
| C4 | — | Revisão do Security no PR da T18 (Hub + Ledger). Conferir também o SEC-D47-01 (saldo fora das respostas de replay) e a P-68 |

## 8. Evidência de execução

| Suíte | Resultado |
|---|---|
| `dotnet build -c Release` (backend inteiro) | 0 erros, 0 avisos tratados como erro |
| `Limiar.Persistence.Tests` (Testcontainers, PostgreSQL 17) | **61/61** |
| `Limiar.Server.Tests`, filtro `Wallet\|Pg\|Rebuy\|Postgres\|Auth\|HubHardening` (inclui `PgWalletTests`, `PgMatchmakerTests`, `PostgresWiringTests`, `AuthEndpointsTests`, `RebuyOnlyThroughMatchmakerTests`) | **140/140** |
| `LedgerPgSecurityVerificationTests` (novos, desta revisão) | **5/5** |
| Suíte completa do backend (`dotnet test -c Release`, com os testes novos) | **948/948**: Contracts 69, Bots 82, Simulator 12, Persistence 61, Engine 200, Server 524 |

Os testes novos (`backend/tests/Limiar.Server.Tests/Security/LedgerPgSecurityVerificationTests.cs`):

| Teste | Prova |
|---|---|
| `SEC_M4L_01_cash_out_exception_leaves_the_player_registered_and_the_escrow_orphaned` | Exceção no cash-out: jogador continua registrado, sem `OnUnseated`, escrow e saldo presos, nenhuma nova tentativa em 120 s, `JoinAsync` → `ALREADY_SEATED`; nenhuma ficha criada |
| `SEC_M4L_02_reused_table_id_turns_a_new_cash_out_into_a_replay_that_keeps_the_escrow` | Mesmo id de mesa depois de um reboot: cash-out vira replay `Ok`, escrow fica, buy-in em outra mesa → `ALREADY_SEATED` |
| `SEC_M4L_03_recovery_from_a_second_instance_lets_the_live_one_create_chips` | Recovery de uma 2ª instância + mesa viva na 1ª: `Σ fichas = concedido + 500` |
| `D_051_append_only_trigger_holds_for_dml_but_the_table_owner_can_disable_it` | UPDATE no `chip_ledger` → `restrict_violation`; com o trigger desligado pelo dono, o UPDATE passa |
| `P_69_ad_transaction_unique_index_rejects_duplicates_and_allows_nulls` | 2ª linha com a mesma transação do AdMob → `23505` com o nome do índice; NULLs não colidem |

## 9. Findings

| ID | Sev. | Local | Achado | Cenário de falha | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-M4L-01 | **Médio** | `Matchmaking/Matchmaker.cs:197-210` (o laço só loga e descarta a mensagem), `:564-590` (`OnTableUpdateAsync` processa os eventos de um `TableUpdate` em sequência), `:609-612` (cash-out), `:649-650` (escrow e auditoria do fim de mão); `Persistence/LedgerService.cs:342-375` (só deadlock/serialização são repetidos) | Com o PostgreSQL, toda chamada de carteira/escrow do laço do Matchmaker pode **lançar** (timeout, conexão caída, pool esgotado, failover). A exceção sai do `OnTableUpdateAsync` e **o resto dos eventos daquele `TableUpdate` é descartado**: o livro da mesa já contou o evento, mas o efeito fora da mesa não aconteceu e ninguém tenta de novo. Em memória isso não acontecia | Cash-out lança → a mesa já tirou o jogador, mas o Matchmaker o mantém registrado (`Unassign` e `OnUnseated` não rodam), o assento fica `Human` para sempre, o escrow fica e o `ux_escrow_user` barra o buy-in em qualquer mesa; `JoinAsync` → `ALREADY_SEATED` até o próximo boot (o crash recovery devolve o escrow). `PersistHandAsync` lança → stacks daquela mão não gravados, auditoria e recompra dos bots puladas, e os eventos seguintes do update perdidos. A `INV-02-LEDGER` passa a acusar a mesa em toda mão. Não cria fichas; o cliente não provoca a falha diretamente (só por carga no banco). Provado em `SEC_M4L_01_…` | (a) Efeito de carteira fora da mesa com repetição limitada e, esgotada, **quarentena** do assento (o jogador sai do registro e recebe `OnUnseated`, o escrow fica marcado para reprocessamento fora do laço, como o SEC-T8-03 pede); (b) um evento que falha não pode derrubar os seguintes do mesmo update; (c) timeouts curtos de comando no data source do laço (o padrão do Npgsql é 30 s, e o laço é global) | **Release** (M4-T16). Cabe na **M4-T20** (escrow órfão, SEC-T8-03) ou na **M4-T18** (C3 é do mesmo tipo). Não bloqueia T5 nem T18 |
| SEC-M4L-02 | Baixo | `Matchmaker.cs:349` (id `t` + 6 bytes, conferido só contra as mesas vivas do processo), `:609` (`cashout:{tableId}:{seat}:{version}`), `:659` (`botrebuy:{tableId}:{seat}:{hand}`), `:734`; `:610-612` (cash-out não olha `Replayed`); `LedgerService.cs:226` | As chaves do ledger dependem do id da mesa, mas o id só é único **dentro do processo**. Com o ledger persistido, uma mesa de outro boot com o mesmo id repete chaves de `wallet_operations`. Os ids são aleatórios de 48 bits: a colisão é rara (≈ 0,2% de chance em 10⁶ mesas criadas ao longo da vida do banco), mas o efeito é silencioso | Cash-out com mesmo assento, versão e valor (0 de quem quebrou é o caso comum) vira replay `Ok` sem efeito: escrow fica, saldo não volta, usuário preso em `ALREADY_SEATED` até o boot. Recompra de bot com chave repetida é pulada (sem efeito em fichas). Não cria fichas. Provado em `SEC_M4L_02_…` | (a) `CreateTable` confere o id contra `wallet_operations`/`table_escrow` (ou usa id com época do boot, dentro dos 16 caracteres: hoje usa 13); (b) o Matchmaker trata `Replayed` no cash-out como falha crítica (nunca deveria acontecer) | Antes de ligar o Pg fora dos testes (M4-T15). Dono: BE |
| SEC-M4L-03 | Baixo | `Persistence/EscrowRecoveryService.cs:22-44`; `LedgerService.cs:265-293`; `03` §5 regra 4 ("só pode rodar com o servidor sem mesas") | O crash recovery supõe **uma** instância da api por banco, mas nada impõe isso | Uma 2ª instância sobe com a 1ª viva (deploy lado a lado, réplica no compose, `docker run` manual) e devolve os escrows das mesas vivas. A 1ª segue jogando com fichas que já voltaram às carteiras; quem senta depois e ganha delas tem o escrow gravado no fim da mão e o cash-out credita **fichas que não existiam** (regra de ouro 6). A `INV-02-LEDGER` acusa, mas só loga. Não é disparável pelo cliente; o deploy atual (1 réplica, recriação para antes de subir) não faz isso. Provado em `SEC_M4L_03_…` | Trava de instância: `pg_advisory_lock` de **sessão** (não de transação) com uma chave fixa, tomada no `StartingAsync` antes do recovery e mantida numa conexão dedicada enquanto o processo vive; sem a trava, a partida falha. Documentar em `03` §5 regra 4 e §7 | **Condição da D-052**: antes de ligar o Pg fora dos testes (M4-T15). Dono: BE |
| SEC-M4L-04 | Baixo | `Hubs/HubServiceCollectionExtensions.cs:104` (`MapHub` sem `CloseOnAuthenticationExpiration`) | A conexão do hub vive além do `exp` do JWT. A P-75 aceitava 15 min de exposição; no hub, a exposição é a vida da conexão | Conta banida (ou com os refresh revogados por reuso, ou seja, possível roubo) continua jogando pelo WebSocket aberto por horas. Com o fechamento no `exp`, o app reconecta com um token novo, que exige refresh, e o banido recebe 403 | `o.CloseOnAuthenticationExpiration = true` no `MapHub`; teste com relógio falso; conferir que o app (M4-T4) renova o token antes do `exp` e reconecta sem perder o assento (já é o caminho do `Resync`) | **Release** (M4-T16). Dono: BE (+ MOB confere a reconexão) |
| SEC-M4L-05 | Baixo | `LedgerModel.cs:161-195`; `infra/docker-compose.yml` e `.env.example` (um usuário de banco só, `DATABASE_CONNECTION_STRING`) | O append-only é por trigger, e a api conecta com o **dono** das tabelas, que também aplica as migrações (`MigrateOnStartup`). O dono pode desligar o trigger | Credencial da api vazada (ou SQL injetado num caminho futuro) reescreve o ledger depois de `ALTER TABLE … DISABLE TRIGGER`. Provado em `D_051_…` | Dois papéis: `limiar_owner` (dono, só migrações, fora da api) e `limiar_app` (sem ser dono: `SELECT/INSERT` nos ledgers, `UPDATE` só nas colunas que o código atualiza, nada de `ALTER`/`TRUNCATE`); `MigrateOnStartup` desligado em produção. Entra no A6 | **Condição da D-052**: na M4-T15 (infra de produção, PostgreSQL). Dono: BE |
| SEC-M4L-06 | Info | `Wallet/PgWalletService.cs:28, 34, 131`, `PgEscrowStore.cs:20` (`Guid.TryParse`) | A carteira Pg aceita qualquer formato de `Guid` (`N`, `D`, `{}`, maiúsculas), mas o registro de assentos, o hub e os caches são chaveados pela **string** do `sub`. Duas strings diferentes da mesma conta veriam o mesmo saldo e escrow, mas seriam "usuários" diferentes no Matchmaker | Nenhum hoje: o auth guest emite sempre `D` minúsculo; o `/dev/token` (que aceita `userId` livre e personificaria uma conta real) só existe em Development | Aceitar só o formato `D` minúsculo (`Guid.TryParseExact(…, "D")` + comparação com a string) ao mapear `userId` para a conta | não |
| SEC-M4L-07 | Info | `Persistence/PersistenceServiceCollectionExtensions.cs:63-76`, `EscrowRecoveryService.cs:24-35`; `LedgerService.cs:444` | (a) `Persistence:RecoverEscrowOnStartup=false` e `Persistence:MigrateOnStartup=true` são configuráveis por ambiente; o primeiro deixa escrow órfão e usuários presos depois de um crash. (b) `MoveAsync` interpola o `reason` no SQL (`'{reason}'::ledger_reason`); hoje os valores são constantes internas | Erro de configuração em produção; refatoração futura que passe `reason` vindo de fora | (a) Item no A6: recovery ligado, migração fora da api (SEC-M4L-05). (b) Passar `reason` como parâmetro tipado | não |
| SEC-M4L-08 | Info · **afeta a M4-T5** | `LedgerService.cs` (não tem crédito genérico), `LedgerModel.cs:135-153` (`wallet_operations` é de mesa: `table_id NOT NULL`, `seat 0..5`), `LedgerService.cs:366-373`; `PgWalletService.cs:170-189` (cache de saldo) | O ledger do #89 só tem operações de mesa. O login diário (e depois anúncio e loja) precisa creditar a carteira fora delas | Uma T5 que reaproveite `wallet_operations` com mesa fictícia, ou que use uma chave com prefixo de mesa, colide no `UNIQUE` do lançamento e vira "replay" sem efeito; um crédito feito fora do `PgWalletService` deixa o cache de saldo (`TryGetCachedBalance`, só exibição) velho | Para a T5: (1) transação própria com `UPDATE wallets … RETURNING` + `INSERT chip_ledger(daily_login, idempotency_key = 'daily:{userId}:{reward_date}')` + `INSERT daily_rewards_log` (o `UNIQUE (user_id, reward_date, kind, slot)` é a barreira real); (2) travar só a linha de `wallets` (`FOR UPDATE`), sem trava consultiva de mesa (a ordem do ledger é chave → escrow → carteira; travar só a carteira não cria ciclo); (3) não usar `wallet_operations`; (4) devolver o saldo da própria transação e, se exibir pelo hub, atualizar o cache | não (orienta o desenho da T5) |

## 10. Pendências do Security: situação depois desta revisão

| Pendência | Situação |
|---|---|
| **P-72** | **Fechada** por esta revisão. Os findings abertos foram para P-83..P-87 |
| **P-25** (SEC-T16-01) | **Fechada** (§4.2) |
| **P-05** | SEC-T12-08 **verificado e fechado**; SEC-T12-06 já fechado (#52). A pendência sai; o item do A6 sobre `DevAuth` continua no release (P-13) |
| **P-26** | SEC-T16-03 **verificado e fechado**; ficam só os Info SEC-T16-06/07 |
| **P-69** | **Fechada.** Índice único = mesma semântica de constraint no PostgreSQL (`P_69_…`). Para a M4-T7: `ON CONFLICT (ad_transaction_id)` funciona; num `catch` de `23505`, o `ConstraintName` é o nome do índice (`daily_rewards_log_ad_transaction_id_key`) |
| **P-70** | **Fechada** (D-051 aprovada) |
| **P-71** | **Fechada** (D-051 aprovada; o limite do trigger vira SEC-M4L-05) |
| **P-74** | **Decidida (D-053)**; falta a implementação (BE) e o texto de `03` §3.7/§5. Continua Médio até lá; bloqueia o release |
| **P-75** | **Decidida**: aceito no REST; o hub vira SEC-M4L-04 (P-85) |
| **P-79** | Voto do Security: **aceitar** na v1.0 e registrar em `04` B (§5.2); decisão final do GD |
| **P-13** (A6) | Item 4 (`CHECK (balance >= 0)` e os UNIQUE de `02` §7) **marcado** por esta revisão: `wallets_balance_check`, `chip_ledger_balance_after_check`, `chip_ledger_idempotency_key_key`, `daily_rewards_log_user_id_reward_date_kind_slot_key`, `daily_rewards_log_slot_check`, `daily_rewards_log_ad_transaction_id_key` (índice único), conferidos pelos `SchemaTests` e pelo `P_69_…` com PostgreSQL real. A6: **4 de 10** |

Pendências novas (`docs/STATUS.md` §3): **P-83** (SEC-M4L-01), **P-84** (SEC-M4L-02 e 03), **P-85** (SEC-M4L-04), **P-86** (SEC-M4L-05), **P-87** (Info SEC-M4L-06..08).

## 11. Tickets propostos

| Ticket | Agente · modelo | Conteúdo | Quando |
|---|---|---|---|
| `fix/pg-instancia-unica-e-id-de-mesa` (ou dentro da M4-T15) | BE · Opus 5.5 · high | SEC-M4L-03 (trava de instância) e SEC-M4L-02 (id de mesa conferido no banco; `Replayed` no cash-out = crítico) | Antes de ligar o Pg no staging |
| M4-T15 | BE | SEC-M4L-05 (papéis do banco, migração fora da api) e SEC-M4L-07 (a) | Na task |
| M4-T20 (ou T18) | BE · Opus 5.5 · high | SEC-M4L-01 (laço do Matchmaker robusto a exceção do banco, quarentena do assento) | Antes do release |
| `fix/refresh-janela-tolerancia` | BE · Sonnet 5.5 · high | D-053: `refresh_tokens.replaced_by`/`revoked_reason`, regra em `03` §3.7/§5, testes (repetição em ≤ 60 s rotaciona; sucessor usado ou > 60 s revoga tudo) | Antes do release; de preferência antes da M4-T4 ir a aparelho |
| `fix/hub-fecha-no-exp` | BE · Sonnet 5.5 · medium | SEC-M4L-04 | Antes do release |

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-16 | D-052 | Revisão pós-merge de #83 (aprovado), #88 (aprovado com condições) e #89 (aprovado com condições); **D-051 aprovada com condições** (SEC-M4L-03 e SEC-M4L-05 antes de ligar o Pg fora dos testes); P-25, P-05 (SEC-T12-08), P-26 (SEC-T16-03), P-69, P-70, P-71 e P-72 fechadas; base do #89 atende à C2; A6 item 4 marcado. Findings: 0 Crítico/Alto, 1 Médio, 4 Baixo, 3 Info. Sem veto | Security & Anti-Cheat |
| 2026-12-16 | D-053 | P-74: janela de tolerância de 60 s no reuso de refresh (só o predecessor imediato, sucessor ainda não usado); texto em `04` A4 | Security & Anti-Cheat |
