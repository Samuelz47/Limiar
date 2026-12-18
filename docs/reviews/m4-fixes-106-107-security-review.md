# Revisão de segurança pós-merge: #107 (`fix/buyin-replay-apos-falha`) e #106 (`fix/rate-limit-rest-e-online`)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-18
**Base revisada:** `main` em `8a27e82` (merge do #109; o último merge de código é o #108, `761b7f3`, que não toca nos arquivos revisados). Os dois PRs corrigem findings da revisão P-111 (`docs/reviews/m4-lote-t4-t9-t11-t15-t25-security-review.md`) e foram mergeados antes desta revisão. Pendência **P-133**, lote D-071.

| PR | Corrige | Merge | Diff lido |
|---|---|---|---|
| #107 | SEC-M4L2-01 (**veto D-065**, P-115), D-068 | `b14a347` | `git diff 5a0c336 b14a347` (`Matchmaker.cs`, `PostMergeLote2SecurityVerificationTests.cs`, `03` §3.4 e §5 regra 7) |
| #106 | SEC-M4L2-02 (P-116), SEC-M4L2-03 (P-117), P-114 (a), D-070 | `5a0c336` | `git diff 5a0c336^1 5a0c336` (`LobbyEndpoints.cs`, `RewardsEndpoints.cs`, `ShopEndpoints.cs`, `Program.cs`, `TableRegistry.cs`, testes, `03` §3.7) |

**Critérios:** regras de ouro 1, 5 e 6; `04` A2.1, A2.3, A4 e A6; `03` §3.4, §3.7 e §5 (regras 3, 5 e 7); a correção pedida em §5.2 e §11 da revisão P-111; a P-124.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **0** | — |
| Baixo | **1** | SEC-FX-02 (anterior ao #107, não é regressão) |
| Info | **4** | SEC-FX-01, 03, 04, 05 |

| PR | Veredito |
|---|---|
| **#107** | **Aprovado.** O buy-in, humano e de bot, nunca senta com replay incerto; o estorno `revert:` só credita apagando um escrow que existe; os usos que sobraram do strip são seguros um a um; os `SEC_M4L2_01_*` invertidos e os 3 testes novos provam a correção em memória e no PostgreSQL (§2). **O veto D-065 está retirado (D-073).** P-115 fechada |
| **#106** | **Aprovado.** `playersOnline` = assentos ocupados fecha o vazamento de A2.1/A2.3; a política `user-api` é por `sub`, roda depois da autenticação e cobre os 5 endpoints de loja, cosméticos e recompensas com `429 RATE_LIMITED` (§3). P-116, P-117 e P-114 (a) fechadas |

**P-124 (D-074): tirar o parâmetro.** A chave do buy-in passa a levar sempre um nonce do servidor; o `commandId` do cliente não entra mais na chave do ledger (§4). Ticket: P-136, depois do merge da M4-T18 (mesmo arquivo).

## 2. PR #107 → **aprovado** (veto D-065 retirado)

### 2.1 O caminho do buy-in

| Item pedido (§5.2 da revisão P-111) | Verificação | Evidência |
|---|---|---|
| O buy-in não passa mais pelo strip | Humano e bot chamam `BuyInWalletAsync` (`Matchmaker.cs:836-847`), que usa o mesmo laço de tentativas (`AttemptAsync`) mas **não** tira a marca `Replayed`. Nenhuma outra chamada de `BuyInAsync` existe no servidor (`grep`) | leitura |
| Replay depois de uma tentativa que lançou = incerto | `threw && Replayed` → `Uncertain`, contador `UncertainBuyIns` e log `Warning` com a chave, a mesa e o assento | `:838-846` |
| Incerto nunca senta | Humano (`:448-454`): estorno e `return Rejected(SERVER_DRAINING)` **antes** da guarda do replay e do `SitDown`. Bot (`:1073-1079`): estorno e `return false`, sem `SeatBotAsync` nem `Registry.SetSeat`. Nos dois, o assento sai de `Reserved`/`Bot` para `null` (estorno respondeu) ou `Quarantined` (estorno sem resposta) | `SEC_M4L2_01_*` (5 testes) |
| Replay sem falha continua recusado | A guarda do SEC-T8-01 (`:455-461`, bot `:1081-1086`) fica igual. O controle do teste confirma: mesma chave, sem falha → `Rejected`, `UncertainBuyIns = 0` | `SEC_M4L2_01_buy_in_key_replay_…` (controle) |
| Recusa genérica | `SERVER_DRAINING` não diz que houve falha nem replay (A2.3). `03` §3.4 passa a dizer que o código também é a recusa genérica do assento por falha da carteira | `03` §3.4 |

### 2.2 O estorno `revert:` só credita com escrow

O estorno é um `CashOutAsync(tableId, seat, buyIn, "revert:" + chave)`. No PostgreSQL (`LedgerService.cs:263-283`), o cash-out trava o escrow do assento (`LockEscrowAsync`), devolve `NOT_SEATED` **sem gravar nada** se ele não existe, recusa valor acima do stack, e só então credita ao **dono gravado no escrow**, apagando o escrow na mesma transação. Em memória (`InMemoryWalletService.cs:155-172`), a mesma regra.

| Caso do incerto | Escrow no assento | Efeito do estorno |
|---|---|---|
| A tentativa que lançou **gravou** (resposta perdida) | Existe, do jogador, com o valor do buy-in | Credita o valor de volta e apaga o escrow: o débito desta vez é desfeito |
| O replay é de uma operação **antiga** com a mesma chave | Não existe: o assento estava livre (por isso foi reservado), e a chave antiga impede qualquer commit agora | `NOT_SEATED`, nada gravado com a chave `revert:` |
| A chave é de **outra conta** (o ledger devolve `INVALID_AMOUNT` marcado como replay) | Não existe, pelo mesmo motivo | `NOT_SEATED`, nada muda (SEC-FX-01) |
| O estorno também fica sem resposta | Pode existir | Quarentena: assento bloqueado, cash-out `revert:` repetido fora do laço até pagar ou `NOT_SEATED` |

Por que o escrow do assento só pode ser o desta tentativa: o Matchmaker só reserva assento com `slot.Seats[seat] == null`, e o assento cujo escrow ainda existe fica `Quarantined` (não é livre). Entre o débito e o estorno a mesa nunca sentou o jogador, então o `PersistHandAsync` não toca aquele escrow (só atualiza assentos que a mesa lista). Se o servidor cair no meio, o crash recovery devolve o escrow (regra 4).

O valor do estorno é o do pedido (`r.BuyIn`), que é exatamente o do escrow criado pela tentativa. Num estorno de uma operação antiga, o valor nem chega a ser usado (`NOT_SEATED` antes).

### 2.3 Os usos que sobraram do strip (`WalletAsync`), um a um

O strip só é seguro se a chave **não existia** no banco antes da 1ª tentativa. Conferi cada chamada que ainda passa pelo `WalletAsync` (`:823-827`):

| Chamada | Chave | Nova antes da 1ª tentativa? | O resultado decide o quê | Seguro? |
|---|---|---|---|---|
| Cash-out (`:765`) | `cashout:{mesa}:{assento}:{versão}` | Sim: id de mesa conferido no banco na criação (SEC-M4L-02), versão única na mesa; replay **sem** falha continua crítico e vai para a devolução `:r` | Log e quarentena | **Sim** |
| Recompra (`:623`) | `rebuy:{userId}:{commandId}` ou `Guid` novo | Sim: com chave, o `FindTopUpAsync` (`:592`) devolve o desfecho gravado **antes** de qualquer tentativa; sem chave, `Guid` novo. O laço do Matchmaker é único e a trava de instância (SEC-M4L-03) impede outra api gravando a mesma chave entre a consulta e a tentativa. Pelo hub, a chave é sempre `Guid` (o `TableGateway` não repassa o `commandId`) | Se a mesa recebe o `Rebuy` | **Sim** (`SEC_FX_rebuy_with_an_old_key_never_reaches_the_retry_loop` e `SEC_FX_lost_rebuy_commit_is_applied_exactly_once`) |
| Estorno da recompra (`:644`) | `revert:rebuy:…` (o `RevertTopUpAsync` deriva a chave) | Só chega aqui depois de um débito **não** replay desta chamada; o `RevertTopUpAsync` só desfaz um débito gravado com o mesmo conteúdo e ainda não estornado | Só log | **Sim** |
| `RefundAsync` (`:793-806`): estorno de buy-in e devolução `:r` | `revert:buyin:…`, `revert:botbuyin:…`, `cashout:…:r` | Derivadas de uma chave da carteira. O resultado não move fichas: o crédito só sai apagando um escrow que existe; o replay só decide log e liberação do assento | Log e liberação do assento | **Sim** |
| Quarentena (`RunQuarantineAsync`) | A mesma do cash-out ou do estorno | Chama a carteira direto (sem strip); `Ok` (inclusive replay) = pago, `NOT_SEATED` = sem escrow | Liberação do assento | **Sim** (ver o resíduo SEC-FX-02, que não é do strip) |

### 2.4 Os testes

| Teste | Prova |
|---|---|
| `SEC_M4L2_01_buy_in_key_replay_after_a_transient_failure_is_refused_and_does_not_seat` (memória) | Invertido. Controle (sem falha → recusado) e ataque (falha antes do commit → incerto → recusado, saldo, escrow, mesa e registro intactos, Σ fichas igual, nada em quarentena); depois, o mesmo assento aceita uma chave nova com débito |
| `SEC_M4L2_01_pg_buy_in_key_replay_…` (PostgreSQL) | Invertido. O mesmo no `LedgerService` real, e nenhuma linha gravada com a chave `revert:` (o estorno deu `NOT_SEATED`) |
| `SEC_M4L2_01_lost_buy_in_commit_is_reverted_and_the_player_does_not_sit` (memória, novo) | O commit com a resposta perdida volta pelo estorno: saldo de volta, só o escrow do outro jogador, log `SEC-M4L2-01` |
| `SEC_M4L2_01_pg_lost_buy_in_commit_…` (PostgreSQL, novo) | O mesmo no banco: uma linha `revert:buyin:…:L` em `wallet_operations`, Σ fichas igual |
| `SEC_M4L2_01_lost_bot_buy_in_commit_…` (memória, novo) | O bot com o commit perdido não senta, a banca recebe de volta, todo assento ocupado tem escrow e Σ escrow = Σ stacks |

Os testes cobrem os dois lados do incerto (operação antiga e commit desta vez), humano e bot, memória e banco. Faltavam o estorno também sem resposta e o replay de uma chave de outra conta; acrescentei os dois (§6).

### 2.5 As emendas de `03`

- **§5 regra 7:** descreve o buy-in incerto como implementado (estorno `revert:`, recusa `SERVER_DRAINING`, quarentena se o estorno não responder, contador `UncertainBuyIns`) e restringe o "replay depois de falha = sucesso" a cash-out, recompra e estornos derivados. Confere com o código. Observação: a recompra não usa chave "gerada pelo servidor" quando o `Matchmaker` recebe uma chave, mas a frase seguinte ("conferidas como novas antes da 1ª tentativa") cobre o `FindTopUpAsync`. Sem ajuste.
- **§3.4:** `SERVER_DRAINING` também é a recusa genérica do assento por falha da carteira. Aceito pelo A2.3 (erro genérico). O app mostra "O servidor está em manutenção. Tente de novo em instantes." (`mobile/lib/features/lobby/lobby_controller.dart:44-45`), que serve para os dois casos: o jogador tenta de novo e o novo pedido leva outra chave.

## 3. PR #106 → **aprovado**

### 3.1 `playersOnline` (SEC-M4L2-02, `04` A2.1/A2.3)

| Item | Verificação | Evidência |
|---|---|---|
| A contagem não separa bots | `LobbyEndpoints.cs:24` usa `TableRegistry.CountSeated` (`:56`), que soma `Humans + Bots` das mesas do tier. Nenhum outro campo de `/api/rooms`, `/api/me` ou `/api/wallet` diz quantos bots há (`grep CountHumans/CountBots`: só o registro e as métricas internas) | `SEC_M4L2_02_rooms_online_count_includes_bots_and_does_not_reveal_them` (invertido) |
| A diferença no tempo também não revela | O registro só muda o assento em `SetSeat` (humano ou bot sentou) e `ClearSeat` (`SeatFreed`); o `Unassign` da saída de um humano mexe só no índice por usuário, não no assento. Então humano e bot que saem descontam no mesmo evento (`SeatFreed`), e a contagem acompanha o que o jogador já vê na mesa. Reserva (buy-in em curso) e quarentena não contam, e a mesa também os mostra vazios | `TableRegistry.cs:74-96` |
| `04` A2.3 | A linha da D-064 já exige a contagem de assentos ocupados | sem mudança |

**SEC-M4L2-02 fechado.**

### 3.2 Rate limit `user-api` (SEC-M4L2-03, `04` A4)

| Item | Verificação | Evidência |
|---|---|---|
| Cobertura | `RequireRateLimiting("user-api")` em `GET /api/shop/catalog`, `POST /api/shop/purchase`, `POST /api/cosmetics/equip` e no grupo `/api/rewards` (`status`, `daily-login/claim`): os 5 endpoints que existem nessas rotas | `SEC_M4L2_03_…` (invertido) confere o atributo nos 5 |
| Partição pelo `sub` | `ShopEndpoints.cs:27-34`: janela fixa de 30/min por `sub`. O `sub` é lido cru porque `MapInboundClaims = false` (`Program.cs:39`); sem isso, todos cairiam na partição `""` e o limite viraria global | `SEC_FX_user_api_limit_is_per_user_…` (novo): o balde de um usuário esgotado não afeta outro |
| Depois da autenticação | `UseAuthentication` → `UseAuthorization` → `UseRateLimiter` (`Program.cs:86-88`). Pedido sem JWT leva `401` na autorização e não chega ao limitador: não há balde de anônimos para alguém esgotar e derrubar os outros | idem: 35 pedidos sem JWT → 35 × `401`, nenhum `429` |
| Resposta | `429` com `{"error":{"code":"RATE_LIMITED",…}}` de `03` §3.7. O código e o corpo vêm do `OnRejected` configurado no `AddGuestAuth` (SEC-FX-04) | idem |
| Balde | Um balde só por usuário para as três rotas (30/min no total), mais estrito que uma leitura "por rota" do A4. Folga para o app: a tela da loja e a de recompensas fazem 1–3 pedidos cada | Info, SEC-FX-05 |
| `/api/ads/session` | Continua na própria política `ads-user` (30/min por `sub`, balde separado), do #103 | leitura |

**SEC-M4L2-03 e P-114 (a) fechados.** `04` A4 foi ajustado para dizer o que está implementado (balde único por `sub` em rewards, shop e cosméticos; depois da autenticação).

### 3.3 O que ficou sem limite

| Rota | Situação | Aceito? |
|---|---|---|
| `GET /api/rooms`, `/api/me`, `/api/wallet` | Sem limite (A4 não pede). Só leitura; o `/api/wallet` faz 2 leituras no banco. Já era o SEC-M4L2-08 (Info, P-119) | Sim, para a v1.0. Entra na mesma política se o teste de carga pedir |
| `GET /api/ads/admob/ssv` | Anônimo por desenho (callback do Google). A assinatura é conferida antes do banco, e a busca de chaves do Google é no máximo 1×/min (`AdMobKeyCache.MinRefreshInterval`). A4 já diz "SSV sem limite" | Sim |
| `/api/auth/*` | Política por IP, 10/min (#88) | — |
| `/admin/*` | Só rede interna (`AdminEndpoints.IsInternal`), item próprio do A6 | — |
| `/health` | Constante, sem banco | Sim |
| Hub | 10 comandos/s por conexão (`03` §3) | — |

Teto prático por IP: 3 contas guest em 24 h (#88) × 30/min. Com o #107, a falha transitória da carteira deixa de ser um caminho para criar fichas, então o pool compartilhado volta a ser só uma questão de disponibilidade (B4, teste de carga da M4-T14).

## 4. P-124: decisão (D-074)

**Pergunta:** o `TableGateway.JoinMatchmakingAsync` deve repassar o `commandId` do cliente ao `JoinRequest.IdempotencyKey`, ou o parâmetro sai?

**Decisão do Security: tirar o parâmetro.** A chave do buy-in fica `buyin:{mesa}:{assento}:{nonce}`, com o nonce sempre gerado pelo servidor.

| Critério | Repassar o `commandId` | Tirar o parâmetro |
|---|---|---|
| Benefício | Repetir o `JoinMatchmaking` depois dos 60 s do cache do hub devolveria a recusa gravada. Mas isso já acontece sem a chave: quem está sentado recebe `ALREADY_SEATED` do registro, e o `ux_escrow_user` impede dois escrows da mesma conta. Ganho: nenhum | — |
| Risco | Chave do ledger escolhida pelo cliente: foi a causa raiz do SEC-M4L2-01. Com o #107 o incerto está seguro, mas qualquer mudança futura no laço volta a depender dessa suposição | A chave é sempre nova: o replay depois de falha passa a ser **sempre** o commit da própria tentativa, e o estorno do #107 é sempre a ação certa (o caminho incerto fica como defesa em profundidade) |
| Superfície | Chave com até ~100 caracteres vinda do fio (o `CheckKey` do ledger lança acima disso, e isso viraria quarentena) | Nenhuma |

O ticket (**P-136**, BE · Sonnet 5.5 · low): tirar `IdempotencyKey` do `JoinRequest`; para os testes que precisam repetir a chave (`SEC_M4L2_01_*`, `RebuyReplayTests.…j-1`, `SEC_FX_*`), uma costura de teste no `MatchmakerServices`, como a `TableIdFactory` (ex.: `BuyInNonceFactory`). Os `SEC_M4L2_01_*` continuam provando o caminho incerto por essa costura. Entra **depois do merge da M4-T18**, que mexe no mesmo `Matchmaker.cs`. Não bloqueia o release: pelo fio o caminho já não existe (o hub não repassa a chave), e o #107 cobre o caso.

A recompra fica como está: a chave `rebuy:{userId}:{key}` é protegida pelo `FindTopUpAsync` antes do laço (§2.3) e pelos testes do SEC-T8-01, e o hub também não repassa o `commandId`. Repassar o `commandId` a qualquer um dos dois exige nova revisão do Security.

## 5. Pendências: situação depois desta revisão

| Pendência | Situação |
|---|---|
| **P-115** (SEC-M4L2-01, veto D-065) | **Fechada.** #107 aprovado; **veto retirado (D-073)**. O release (M4-T16) e o PostgreSQL em produção deixam de estar bloqueados por ela |
| **P-116** (SEC-M4L2-02) | **Fechada** (#106) |
| **P-117** (SEC-M4L2-03) | **Fechada** (#106) |
| **P-114** | (a) **fechada** (#106). (b) continua aberta, com a P-80 (retenção de `ad_sessions`) |
| **P-124** | **Fechada** pela D-074 (tirar o parâmetro). A execução vira a **P-136** |
| **P-133** | **Fechada** por esta revisão |
| **P-119** | Continua aberta. O SEC-M4L2-08 (lobby sem rate limit) segue Info (§3.3) |
| **P-13** (A6) | Item "findings que bloqueiam o release (SEC-M4L2-01..03)" **marcado**. A6: **6 de 13** |

Pendências novas (`docs/STATUS.md` §3): **P-136** (D-074, tirar `JoinRequest.IdempotencyKey`), **P-137** (SEC-FX-02), **P-138** (Info SEC-FX-01, 03, 04, 05). P-139 e P-140 sem uso. Decisões: **D-073** (veto retirado) e **D-074** (P-124).

## 6. Evidência de execução

| Suíte | Resultado |
|---|---|
| `dotnet build -c Release` (backend inteiro) | 0 erros, 0 avisos |
| Suíte completa do backend (`dotnet test -c Release`, Testcontainers com PostgreSQL real, com os testes novos) | **1.100/1.100** na 1ª rodada: Contracts 69, Bots 82, Simulator 12, Persistence 86, Engine 200, Server 651. Nenhum instável da P-82 apareceu |
| `PostMergeLote2*` (invertidos pelos #106/#107) + `PostMergeFixes106*` (novos) | **12/12** |

Testes novos, em `backend/tests/Limiar.Server.Tests/Security/PostMergeFixes106107SecurityVerificationTests.cs` (nenhum código de produção foi alterado):

| Teste | Prova |
|---|---|
| `SEC_FX_uncertain_buy_in_whose_revert_also_fails_is_quarantined_and_paid_back_out_of_the_loop` | Commit do buy-in perdido **e** estorno sem resposta nas 3 tentativas do laço: o jogador não senta, o assento fica em quarentena com o escrow (outro jogador senta noutro assento da mesma mesa), a 1ª repetição fora do laço paga com a mesma chave `revert:`; Σ fichas igual antes, durante e depois |
| `SEC_FX_uncertain_replay_of_another_accounts_key_moves_nothing` | O replay de uma chave de outra conta (`INVALID_AMOUNT` marcado) depois de uma falha também é incerto; o estorno não acha escrow e nada muda nas duas contas (SEC-FX-01) |
| `SEC_FX_rebuy_with_an_old_key_never_reaches_the_retry_loop` | Recompra com chave antiga: o `FindTopUpAsync` responde antes do laço; a carteira não é chamada de novo (a falha injetada nunca dispara), a mesa recebe uma recompra só |
| `SEC_FX_lost_rebuy_commit_is_applied_exactly_once` | Recompra com chave nova, commit perdido: o strip trata o replay como sucesso e a mesa aplica uma vez; débito único, stack e escrow 500 |
| `SEC_FX_user_api_limit_is_per_user_shared_across_routes_and_after_authentication` | PostgreSQL real: 35 pedidos sem JWT → `401`, nenhum `429`; um usuário gasta 30 em catálogo, status e equipar, e o 31º (resgate) leva `429 RATE_LIMITED`; outro usuário continua com `200` |


## 7. Findings

| ID | Sev. | Local | Achado | Cenário | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-FX-01 | Info | `Matchmaker.cs:838-840` | O incerto pega **qualquer** replay depois de uma tentativa que lançou, inclusive o não `Ok` (chave de outra conta, recusa gravada) | A recusa muda de `INVALID_AMOUNT` para `SERVER_DRAINING` e o `UncertainBuyIns` sobe sem ter havido débito; o estorno dá `NOT_SEATED` e nada muda (provado) | Nenhuma: é o lado conservador. Ao ligar o alerta do contador (M4-T20), lembrar que ele inclui esses casos | não |
| SEC-FX-02 | Baixo | `LedgerService.cs:263-283` (o estorno `revert:` trava só a própria chave); `Matchmaker.cs:441-447`, `:802-805` (estorno esgotado → quarentena) | **Anterior ao #107** (desenho do SEC-M4L-01, #97). Quando as 3 tentativas do buy-in esgotam com um commit ainda em voo (COMMIT enviado, conexão perdida, disco travado > ~15 s), o estorno da quarentena trava `revert:{chave}`, não a chave do buy-in, e lê o escrow antes de o commit aparecer: `NOT_SEATED`, assento liberado. O commit aparece depois | Escrow órfão do próprio jogador: as fichas dele ficam presas até o crash recovery do próximo boot; ele e quem cair naquele assento recebem `ALREADY_SEATED`. A `INV-02-LEDGER` da mesa acusa. **Não cria fichas.** O caminho incerto do #107 não tem essa janela (o replay só volta com o commit visível) | No ledger, o cash-out com prefixo `revert:` também toma o `pg_advisory_xact_lock` da chave original (espera o commit em voo). Alternativa: o Matchmaker trata `ALREADY_SEATED` num assento que ele acha livre como quarentena | não. Dono: BE (ledger · Opus 5.5 · high) |
| SEC-FX-03 | Info | `MatchmakingModels.cs:14`; `Matchmaker.cs:432` | P-124: o `JoinRequest.IdempotencyKey` deixa a chave do ledger aberta ao cliente se um dia o hub repassar o `commandId` | Hoje sem caminho pelo fio | D-074: tirar o parâmetro (P-136, §4) | não |
| SEC-FX-04 | Info | `AuthEndpoints.cs:63-67`; `ShopEndpoints.cs:27-34`; `AdsEndpoints.cs:67` | O `429` e o corpo `RATE_LIMITED` das políticas `user-api` e `ads-user` vêm do `RejectionStatusCode`/`OnRejected` configurados dentro do `AddGuestAuth`. Hoje ele é sempre chamado (`Program.cs:51`) e configura o limitador antes de olhar o banco | Se o registro do auth mudar, as duas políticas passam a recusar com `503` sem corpo (padrão do ASP.NET), o que o app leria como servidor fora | Configurar a rejeição num lugar só (ex.: `AddUserRateLimit`). O teste novo trava o `429 RATE_LIMITED` | não |
| SEC-FX-05 | Info | `ShopEndpoints.cs:27`; `03` §3.4 | (a) Balde único de 30/min por usuário para loja, cosméticos e recompensas; (b) `SERVER_DRAINING` agora também é a recusa de assento por falha da carteira | (a) Um cliente com laço de repetição na loja pode esgotar o balde das recompensas por 1 min (disponibilidade do próprio usuário); (b) o app diz "servidor em manutenção" também quando foi uma falha da carteira | (a) Aceito; revisar com os números do teste de carga. (b) Aceito: o texto do app ("tente de novo em instantes") serve aos dois casos e não revela nada | não |

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-18 | D-073 | Revisão pós-merge de #107 (aprovado) e #106 (aprovado) (P-133). **Veto D-065 retirado**: o SEC-M4L2-01 está corrigido. P-114 (a), P-115, P-116, P-117, P-124 e P-133 fechadas; A6 com o item dos findings que bloqueavam o release marcado; `04` A4 descreve o balde por `sub`. Findings: 0 Crítico/Alto/Médio, 1 Baixo (anterior ao #107), 4 Info | Security & Anti-Cheat |
| 2026-12-18 | D-074 | P-124: o `commandId` do cliente não entra na chave do buy-in; `JoinRequest.IdempotencyKey` sai (costura de teste no lugar), na P-136, depois da M4-T18 | Security & Anti-Cheat |
