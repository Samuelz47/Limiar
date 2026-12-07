# Revisão de segurança pós-merge: #46 (`fix/hub-log-e-tamanho`), #47 (D-032) e #49 (só o SEC-T12-06)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-07
**Base revisada:** `main` em `52fed84`. Os três PRs foram mergeados pelo PO **sem** a revisão obrigatória do Security (`AGENTS.md` §2.6 e §3). Esta revisão é pós-merge, como a do #40 (`docs/reviews/fix-hub-hardening-security-review.md`).

| PR | Merge | Diff lido | Pendência |
|---|---|---|---|
| #46 `fix/hub-log-e-tamanho` | `1761b2c` | `git diff 1761b2c^1 1761b2c` (commit `cf057d5`; 6 arquivos de backend, +259/−18, dos quais 4 de produção, +92/−3) | P-14 (SEC-H40-01, SEC-H40-02) |
| #47 `docs/dod-m4-t18-condicoes` | `fb8f7a5` | `git diff fb8f7a5^1 fb8f7a5 -- docs/` (`06`: M4-T2, M4-T18, M4-T20 e changelog D-032) | P-15 (condições C1–C4) |
| #49 `chore/proxy-compartilhado` | `52fed84` | `git diff 52fed84^1 52fed84 -- infra/ docs/03-architecture-and-protocol.md` e o `ProxyTrust` do `Program` (não mudou no #49) | P-05 (só o SEC-T12-06) |

**Critérios:** regras de ouro 3, 5 e 11; `04` A1, A2.3 (erros genéricos), A4 (rate limit) e A6 ("logs de produção amostrados", "`/admin/*` só na rede interna"); `03` §3.1 e §7; `docs/reviews/m2-t8-security-review.md` §7.4–7.5 (C1–C4, SEC-T8-07, SEC-T8-08); `docs/reviews/m2-t12-security-review.md` (SEC-T12-06).

## 1. Resumo

| Severidade | Quantidade |
|---|---|
| Crítico | **0** |
| Alto | **0** |
| Médio | **0** |
| Baixo | **0** |
| Info | 5 (SEC-H46-01..03, SEC-D47-01, SEC-I49-01) |

| Item | Veredito |
|---|---|
| **#46 / SEC-H40-01** (SignalR grava 1 Error com pilha por comando inválido) | **Fechado** (§3.1). Com o `appsettings.json` real, comando inválido não gera nenhuma linha em Warning+. Erro real continua logado (4107), sem payload do cliente. O teste não é vazio: sem a linha `Critical` ele falha |
| **#46 / SEC-H40-02** (4 KB não aplicado; efetivo 32 KB) | **Fechado** (§3.2). 4 KB no `HubOptions` global, que vale para o único hub e para o único transporte (WebSocket), também no `Program` real. Os 2 `Skip` saíram, e os testes falham se a correção for revertida |
| **#46 / SEC-H40-03** (mensagem que falha no binding não conta no rate limit) | **Continua aberto** (Info), com a P-03, como previsto |
| **#46**, regressões contra A1, A2.3, A4 e regra 3 | **Nenhuma** (§3.3). Resíduos Info: SEC-H46-01..03 |
| **#47 / P-15** (C1–C4 no DoD da M4-T18) | **Aprovado** (§4). C1, C2, C3 e C4 estão no DoD da M4-T18 com o mesmo conteúdo de `m2-t8-security-review.md` §7.4. SEC-T8-07 (b) está na M4-T20, e SEC-T8-08 (a) e (d) estão na M4-T2. Só o SEC-T8-08 (b) não entrou em nenhum DoD. Não é condição e não bloqueia: eu confiro na revisão C4 (SEC-D47-01) |
| **#49 / SEC-T12-06** (`ASPNETCORE_FORWARDEDHEADERS_ENABLED` confiava em qualquer remetente) | **Fechado** (§5). De fora da rede `edge-limiar` não dá para forjar `X-Forwarded-For`, e a porta 8080 da api não é publicada. Resíduo de disponibilidade, sem impacto em confiança: SEC-I49-01 (Info) |

**Sem veto.** Nenhum finding dá fichas, saldo ou informação oculta a um cliente, nem quebra autoridade do servidor. Os três PRs ficam aprovados pós-merge. O PO não precisa reverter nada.

## 2. Escopo

| Área | Arquivos (em `52fed84`) | Observação |
|---|---|---|
| Filtro de exceções | `backend/src/Limiar.Server/Hubs/HubExceptionLogFilter.cs:21-75` (novo) | `when` que grava e devolve `false` (não engole a exceção) |
| Log | `Hubs/HubLog.cs:62-69` (4107 `UnexpectedHubMethodError`, 4108 `UnexpectedHubLifetimeError`, Error) | |
| Registro | `Hubs/HubServiceCollectionExtensions.cs:60-77` (`AddSignalR` global; `AddOptions<HubOptions>()` com o tamanho; `AddFilter<HubExceptionLogFilter>` no global) e `:104` (`MapHub` só WebSocket) | |
| Config | `backend/src/Limiar.Server/appsettings.json:2` (`…DefaultHubDispatcher: Critical`) | Não há `appsettings.Staging.json` nem `Logging__*` no compose |
| Testes do #46 | `backend/tests/Limiar.Server.Tests/Security/HubHardeningVerificationTests.cs:113` (`SEC_H40_01_invalid_command_…`, agora com o `Program` real em Production), `:138`, `:166`, `:191`, `:208`, `:226`, `:489` (`ProductionLoggingApp`); `Hubs/HubTestHost.cs` | |
| Spec do #47 | `docs/06-backlog-and-milestones.md`, linhas M4-T2, M4-T18, M4-T20 e changelog D-032 | Comparado com `docs/reviews/m2-t8-security-review.md` §7.4–7.5 |
| Borda do #49 | `infra/docker-compose.yml` (api: `expose`, redes, `ForwardedHeaders__KnownProxies__0`), `infra/proxy/docker-compose.yml` (portas, `ipv4_address`, `ipam`), `infra/limiar.caddy` (`/admin/*`), `backend/src/Limiar.Server/Program.cs:45`, `:71-72`, `:121-144` (`ProxyTrust`), `Api/AdminEndpoints.cs:19-20`, `:33-42` | O resto da infra (Caddyfile global, `install-site.sh`, README) **não** foi revisado |

Para esta revisão eu rodei sondas temporárias (§6) e as apaguei antes do commit. **Nenhum código nem teste foi alterado.**

## 3. PR #46 (`fix/hub-log-e-tamanho`)

### 3.1 SEC-H40-01 → **fechado**

| Pergunta | Verificação | Evidência |
|---|---|---|
| Comando inválido ainda gera linha em Warning+ em produção? | **Não.** `appsettings.json:2` põe `Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher` em `Critical`. A regra mais específica vence o `Microsoft.AspNetCore: Warning`. O dispatcher só grava em Error o `FailedInvokingHubMethod`; o resto dele é Debug/Trace. Silenciar a categoria só tira essa linha | `SEC_H40_01_invalid_command_writes_no_line_at_Warning_or_above` (`:113`) usa o `Program` e o `appsettings.json` reais (`WebApplicationFactory<Program>`, ambiente Production) e um provedor de captura sem regra própria. Cobre `commandId` vazio, payload nulo, `tableId` em branco, `Resync` e `SyncClock` nulos. **Mutação:** sem a linha `Critical`, o teste falha com os 5 `FailedInvokingHubMethod` em Error. Então ele mede o filtro de produção, e não um host de teste |
| O filtro engole erro que deveria ser logado? | **Não.** Os três `catch` são `catch (Exception ex) when (… && Log(...))` com `Log` devolvendo `false` (`HubExceptionLogFilter.cs:33`, `:45`, `:58`). O log sai durante a busca do handler, e a exceção **nunca** é capturada: segue para o dispatcher, que responde com o erro genérico, e para o `HubConnectionHandler`, nos ganchos de ciclo de vida. A `HubException` (recusa esperada) passa sem 4107. O hub já grava 4105/4106 em Debug | `:138` (gateway quebrado → **1** 4107 em Error na categoria `Limiar.Server.Hubs.HubExceptionLogFilter`, cliente recebe mensagem sem "gateway quebrado"; `PlaceBet` nulo não gera 4107); `:166` (`InvalidOperationException`/`TimeoutException` relançadas, `HubException` no `OnConnectedAsync` sem log). Sonda com o `Program` real: exceção inesperada num método → só o 4107 em Warning+ e o cliente recebe `An unexpected error occurred invoking 'SyncClock' on the server.` (A2.3) |
| O filtro loga dados do cliente? | **Não, pelo template.** O 4107 tem `{Method}` e `{ExceptionType}`. O `HubMethodName` só existe para método **resolvido**: método inexistente não chega ao filtro (SEC-H40-03). Então ele vem de um conjunto fixo de 9 nomes, e os argumentos da invocação não são lidos. A exceção vai inteira (mensagem + pilha) como `Exception` do log. Hoje nenhuma mensagem de exceção que chega ao hub carrega texto do cliente (SEC-H46-02) | `:138` (`Assert.DoesNotContain(marker, …)`); leitura de `TableGateway.cs:41-115` e de `TableActor.cs:80-92`, `:166` |
| Os ganchos de ciclo de vida ficam cobertos? | Sim, mas o 4108 é **redundante**: o `HubConnectionHandler` já grava `ErrorDispatchingHubEvent` em Error, numa categoria que **não** foi silenciada. O comentário do filtro e o do teste dizem o contrário (SEC-H46-01). Nenhum caminho do cliente faz o `OnConnectedAsync` lançar com um JWT válido | Sonda com o `Program` real: exceção no `OnConnectedAsync` → 2 linhas Error (4108 e `Microsoft.AspNetCore.SignalR.HubConnectionHandler` 1/`ErrorDispatchingHubEvent`) |
| Token nos logs (SEC-H40-04) | O teste `:113` também afirma que nenhuma linha capturada com a configuração de produção contém `access_token`. O PR não mexeu em `Microsoft.AspNetCore` nem em `Hosting.Diagnostics`, como a revisão do #40 pedia | `:113`, última asserção. O item de A6 continua para a amostragem real (M4-T16) |

### 3.2 SEC-H40-02 → **fechado**

| Pergunta | Verificação | Evidência |
|---|---|---|
| O 4 KB vale de fato? | Sim. `AddOptions<HubOptions>().Configure<IOptions<LimiarHubOptions>>(…)` (`HubServiceCollectionExtensions.cs:73-74`) põe o tamanho no `HubOptions` **global**. É esse que o `HubConnectionHandler<TableHub>` usa quando o `HubOptions<TableHub>` não tem `UserHasSetValues` (o caso aqui: nada configura o `HubOptions<TableHub>`) | `:191` (8 KB → conexão fechada, nada chega ao hub); `:208` (3.500 caracteres ≈ 3,6 KB de frame → aceito, 4101 gravado); `:226` (global = valor da seção `Hub`; `HubOptions<TableHub>.MaximumReceiveMessageSize` nulo; padrão 4096). **Mutação:** com o `Configure` de volta em `HubOptions<TableHub>`, `:191` e `:226` falham |
| Vale para todos os hubs? | Há **um** hub (`MapHub<TableHub>`, `HubServiceCollectionExtensions.cs:104`). Como o valor está no global, um hub futuro herda os 4 KB. Se alguém criar um `AddHubOptions<T>` depois, o SignalR copia o global para ele | `grep MapHub` em `backend/src` |
| Vale para todos os transportes? | Só existe WebSocket (`MapHub(…, o => o.Transports = HttpTransportType.WebSockets)`, `:104`; a borda também bloqueia long polling/SSE). O limite é aplicado pelo `HubConnectionHandler` ao montar a mensagem do protocolo, depois do transporte. Então valeria para qualquer transporte | Sonda com o `Program` real (Production): `LeaveTable` de 8 KB → conexão fechada em < 0,4 s, **nenhuma** linha de log em Information+ |
| Os testes reais cobrem? | Sim, com o `HubTestHost` (que usa o mesmo `AddLimiarHub`) e com a sonda no `Program` real. Uma lacuna pequena: o teste `:226` tem "filter" no nome, mas não confere o filtro na lista do `HubOptions` global (SEC-H46-03). A presença do filtro é provada pelo comportamento (`:138`) | — |

**Efeito colateral aceitável:** a mensagem acima de 4 KB fecha a conexão sem nenhum log em Information+. Um laço de "mensagem grande → reconecta" não deixa rastro além do `ConnectionRegistry` (1 Information por substituição, já anotado na revisão do #40). Isso entra no SEC-H40-03/P-03 (contagem por conexão e por usuário/IP), sem finding novo.

### 3.3 Regressões do #46: nenhuma

| Critério | Verificação |
|---|---|
| A2.3 (erros genéricos) | `EnableDetailedErrors = false` (`:65`) não mudou. O filtro não troca a exceção nem a mensagem. Nos testes e na sonda, o cliente só recebe as mensagens genéricas do SignalR |
| A4 (rate limit) | O `Guard()` continua no método do hub, e o filtro roda em volta dele sem consumir nem devolver token. O teste de payload nulo nos 9 métodos (revisão do #40) continua verde |
| Regra 3 (visibilidade) | Nenhum DTO, campo ou evento novo. O filtro não envia nada ao cliente |
| Autoridade/identidade | O filtro não lê `UserIdentifier` nem argumentos. O 4107/4108 não leva `userId` (o 4105 em Debug continua levando, como antes) |
| Ordem dos filtros | Só há um `IHubFilter` em produção. Num futuro filtro registrado depois, as exceções dele também passam pelo `HubExceptionLogFilter`, que é o mais externo |

## 4. PR #47 (D-032) → **aprovado**

Conferido o DoD em `docs/06-backlog-and-milestones.md` (linha M4-T18) contra `docs/reviews/m2-t8-security-review.md` §7.4, item por item:

| Condição (§7.4) | Texto no DoD da M4-T18 | Veredito |
|---|---|---|
| **C1**: chave montada no servidor a partir do `commandId` tipado `Guid` (`rebuy:{userId}:{commandId:D}`), nunca string livre, nunca nula para recompra de cliente; teste do gateway com o `commandId` chegando ao `RebuyAsync` | Igual, com o mesmo formato `{commandId:D}` e o teste do gateway | ✅ |
| **C2**: `RebuyReplayTests`, `RebuyKeyAbuseSecurityTests` e os testes de carteira do #41 (replay marcado, chave presa ao conteúdo, estorno que grava a recusa, falha que não grava, `GetTableNetAsync`) verdes, os de carteira também contra o `PgWalletService`, com estorno e reescrita do desfecho da chave na mesma transação | Igual, com os 5 casos listados, "**também contra o `PgWalletService`** (mesma suíte de contrato nas duas implementações, entregue pela M4-T2)" e "estorno e reescrita do desfecho da chave na mesma transação". A M4-T2 ganhou o lado da entrega: a suíte roda contra `InMemory` e `Pg`, e a idempotência vem do `UNIQUE` do ledger | ✅ |
| **C3** (SEC-T8-07): com o estorno falhando (`Fail` **e** exceção), o replay não responde "aplicada" nem debita de novo; teste na M4-T18, reação na M4-T20 | Igual, com o desfecho "estorno pendente" devolvido como recusa (correção (a) do SEC-T8-07). A M4-T20 ganhou a reação (reprocessar fora do loop ou quarentena; correção (b)) e aponta para a C3 | ✅ |
| **C4**: revisão do Security no PR da M4-T18 (Hub + Ledger) | Igual | ✅ |

| Item de §7.5 | Onde ficou | Veredito |
|---|---|---|
| SEC-T8-07 (a) desfecho "estorno pendente" | M4-T18, C3 | ✅ |
| SEC-T8-07 (b) reprocessar o estorno ou quarentena | M4-T20 | ✅ |
| SEC-T8-07 (c) transação no Pg | M4-T18, C2 ("estorno e reescrita do desfecho da chave na mesma transação") | ✅ |
| SEC-T8-08 (a) chave presa à conta | C1 (M4-T18) e M4-T2 ("com a chave presa à conta") | ✅ |
| SEC-T8-08 (b) saldo fora das respostas de replay | **em nenhum DoD** | SEC-D47-01 (Info): não é condição nem bloqueia. Eu confiro na revisão C4 |
| SEC-T8-08 (c) chave de estadia anterior | aceito em §7.5, nada a fazer | ✅ |
| SEC-T8-08 (d) `INV-02-LEDGER` sem I/O repetido no loop | M4-T2 ("uma consulta só por fim de mão, com índice em `chip_ledger(ref_id)`, ou roda fora do loop do Matchmaker") | ✅ |

**Outros pontos conferidos:**
- A M4-T18 continua dependendo da T2, e a M4-T16 continua dependendo da T18 e da T20.
- A nova coluna "Arquivos" da M4-T18 (`Server/Wallet/*WalletService.cs`) se sobrepõe à da M4-T2 (`Server/Wallet/Pg*.cs`). Isso não gera conflito de lote, porque a T18 depende da T2 (`AGENTS.md` §7.4, passo 2).
- O changelog D-032 do `06` está correto.
- O Security não precisa editar o `06`.

**Veredito: aprovado.** A P-15 sai da tabela na próxima reconciliação do Orquestrador. O veto da M4-T18 continua **retirado**. A C4 é a revisão que eu faço quando o PR da M4-T18 abrir.

## 5. PR #49: SEC-T12-06 → **fechado**

| Pergunta | Verificação | Evidência |
|---|---|---|
| O `ASPNETCORE_FORWARDEDHEADERS_ENABLED` saiu? | Sim. Não aparece no compose, no `Dockerfile` nem no `.env.example`. O `.env` do Limiar só entra na api pelas variáveis listadas em `environment:`, então pôr a variável no `.env` não liga o middleware de novo | `grep -rn FORWARDEDHEADERS` (só restam comentários e docs) |
| A api confia só no IP do proxy? | Sim. `ForwardedHeaders__KnownProxies__0: ${PROXY_IP:-10.89.10.2}` (`infra/docker-compose.yml`). O `:-` também cobre `PROXY_IP=` vazio. O `ProxyTrust.Configure` (`Program.cs:121-136`) limpa `KnownProxies`, `KnownIPNetworks` e o `KnownNetworks` obsoleto, que traz 127.0.0.0/8 por padrão, e usa `ForwardLimit = 1`. Sem proxy configurado o middleware nem entra (`:71-72`) | `EndToEndTests.Forwarded_for_is_only_trusted_from_the_known_proxy` e `Without_configured_proxies_no_forwarded_header_is_trusted_not_even_loopback` (verdes). Sonda com o `ProxyTrust` real e `KnownProxies:0 = 10.89.10.2`, tabela abaixo |
| Dá para forjar `X-Forwarded-For` de fora da rede do proxy? | **Não.** Para o cabeçalho valer, a conexão TCP precisa vir de `10.89.10.2`. Esse IP só existe na `edge-limiar` (sub-rede própria, 10.89.10.0/24), e nela só estão o Caddy (IP fixo) e a api. Outros projetos têm a própria `edge-<projeto>`, e o Docker isola as redes bridge entre si. O host e um container em `network_mode: host` chegam pelo gateway `10.89.10.1`, que não é confiável. **Pelo Caddy:** o Caddy 2.10, sem `trusted_proxies`, troca o `X-Forwarded-For` do cliente pelo IP real. E mesmo que acrescentasse, o `ForwardLimit = 1` pega só o valor mais à direita, que é o do Caddy | Sonda (tabela abaixo) |
| A porta da api fica exposta? | **Não.** A api só tem `expose: "8080"` (sem `ports:`). O único container que publica porta é o Caddy (80/443). A API de admin do Caddy fica em `localhost:2019` **dentro** do container | `infra/docker-compose.yml`, `infra/proxy/docker-compose.yml`, `infra/proxy/Caddyfile` |
| Consequência para o `/admin/*` (A6) | São duas barreiras. (1) O Caddy responde 404 a `/admin/*` (`limiar.caddy`). (2) Atrás do Caddy, o `RemoteIpAddress` vira o IP **público** do cliente (XFF do proxy), e o `AdminEndpoints.IsInternal` recusa. Um XFF forjado com `127.0.0.1` não passa por nenhuma das duas | Sonda: `10.89.10.2` + XFF `127.0.0.1, 203.0.113.7` → `203.0.113.7`, `IsInternal = false` |

Sonda (temporária, apagada): `ForwardedHeadersMiddleware` real com as opções montadas pelo `ProxyTrust` do `Program`.

| Conexão vem de | `X-Forwarded-For` enviado | `RemoteIpAddress` visto pela api | `IsInternal` |
|---|---|---|---|
| `10.89.10.2` (Caddy) | `203.0.113.7` | `203.0.113.7` | não |
| `::ffff:10.89.10.2` (Kestrel em dual-stack) | `203.0.113.7` | `203.0.113.7` | não |
| `10.89.10.2` (Caddy) | `127.0.0.1, 203.0.113.7` | `203.0.113.7` | não |
| `10.89.10.1` (gateway do host) | `127.0.0.1` | `10.89.10.1` (cabeçalho ignorado) | sim, mas é o próprio host |
| `10.89.10.3` (outro na rede) | `127.0.0.1` | `10.89.10.3` (ignorado) | sim, mas só a api está na rede |
| `203.0.113.9` (externo direto, se a porta estivesse aberta) | `127.0.0.1` | `203.0.113.9` (ignorado) | não |

**Resíduo (SEC-I49-01, Info, disponibilidade):** a `edge-limiar` declara só `subnet` no `ipam`, sem `ip_range`. Então o IP fixo do Caddy (`.2`) fica **dentro** do intervalo que o Docker usa para IPs dinâmicos. Se o endpoint da api for criado quando o do Caddy não existe, o Docker pode dar o `.2` para a api. Isso acontece, por exemplo, quando o Caddy é recriado para acrescentar a rede de um projeto novo (o próprio compose do proxy manda fazer isso) e a api reinicia nessa janela, ou quando a ordem de subida depois de um reboot é desfavorável. Nesse caso o Caddy não sobe ("Address already in use"), e **todos** os sites da VPS caem. Não há ganho de confiança: a api nunca recebe tráfego de si mesma, então o resultado falha fechado. A documentação do Docker recomenda deixar os IPs fixos fora do `ip_range`. **Não reproduzido aqui** (o ambiente não tem daemon Docker).

## 6. Execução dos testes

Na branch `docs/revisao-security-46-47` (= `main` `52fed84` + este documento + `docs/STATUS.md`), em `backend/`:

- `dotnet build -c Release`: **0 erros, 0 avisos**.
- `dotnet test -c Release`: **todos verdes, nenhum ignorado** (730 testes).

| Projeto | Passaram | Ignorados |
|---|---|---|
| Contracts | 69 | 0 |
| Bots | 82 | 0 |
| Simulator | 12 | 0 |
| Engine | 200 | 0 |
| Server | **367** | **0**. Os 2 `Skip` com ticket P-14 da revisão do #40 saíram no #46 e estão verdes |

**Sondas e mutações** (arquivo temporário `Security/TmpPosMergeProbeTests.cs` e edições locais revertidas com `git checkout`; nada disso foi commitado):

| Sonda | Resultado |
|---|---|
| `appsettings.json` sem a linha `DefaultHubDispatcher: Critical` | `SEC_H40_01_invalid_command_writes_no_line_at_Warning_or_above` **falha** (5 `FailedInvokingHubMethod` em Error) |
| `Configure` do tamanho de volta em `HubOptions<TableHub>` | `SEC_H40_02_message_above_4_KB_closes_the_connection` (timeout) e `SEC_H40_02_limit_and_filter_live_in_the_global_hub_options` **falham** |
| `Program` real (Production) + filtro de teste que lança `InvalidOperationException` em `SyncClock` | Warning+: só o 4107 (`HubExceptionLogFilter`). Cliente: `An unexpected error occurred invoking 'SyncClock' on the server.` |
| `Program` real + filtro de teste que lança no `OnConnectedAsync` | Warning+: 4108 **e** `HubConnectionHandler` `ErrorDispatchingHubEvent` (SEC-H46-01) |
| `Program` real + `LeaveTable` de 8 KB | Conexão fechada em < 0,4 s; nenhuma linha em Information+ |
| `ProxyTrust` + `ForwardedHeadersMiddleware` | Tabela de §5 |

## 7. Findings

| ID | Sev. | Local | Achado | Cenário de abuso | Correção sugerida | Bloqueia? |
|---|---|---|---|---|---|---|
| SEC-H46-01 | Info | `Hubs/HubExceptionLogFilter.cs:16` ("pelo mesmo motivo"), `:37-59`; `Security/HubHardeningVerificationTests.cs:160-162` (resumo do teste) | O 4108 é redundante. Exceção em `OnConnectedAsync`/`OnDisconnectedAsync` **não** passa pela categoria silenciada: o `HubConnectionHandler` já grava `ErrorDispatchingHubEvent` em Error, numa categoria que continua em Warning. Resultado: 2 linhas Error por exceção de ciclo de vida, e não 1. O comentário do filtro e o do teste afirmam o contrário | Nenhum. Com um JWT válido, nenhum caminho do cliente faz os ganchos lançarem. O `TableHub.OnConnectedAsync` só lança se o `sub` faltar, e o `[Authorize]` exige token emitido pelo servidor | Corrigir os dois comentários. O 4108 pode ficar (dá uma categoria `Limiar.*` para alerta) ou sair. **Não** silenciar `HubConnectionHandler`. Fazer quando alguém mexer no arquivo (P-03) | não |
| SEC-H46-02 | Info | `HubExceptionLogFilter.cs:64-74` (4107/4108 levam a `Exception` inteira) | O template não leva dado do cliente, mas a mensagem e a pilha da exceção vão para o log, sem amostragem. Hoje nenhuma exceção não-`HubException` que chega ao hub carrega texto do cliente, e nenhuma é disparável pelo cliente em volume: o `TableGateway` trata `ObjectDisposedException`; o texto interpolado de `TableActor.cs:89-91` é inalcançável pelo hub; o `Resync` numa mesa que está fechando pode dar `ObjectDisposedException` com o `tableId` do servidor (`TableActor.cs:166`), só na janela do fechamento | Um bug futuro que torne uma exceção comum disparável pelo cliente recria o volume do SEC-H40-01, agora na categoria `Limiar.*`. Isso é visível e alertável, o que é o comportamento desejado. Uma exceção montada com texto do cliente levaria esse texto ao log | Regra de revisão: exceção que pode subir de um método do hub não monta mensagem com valor do cliente. Na amostragem de logs do A6 (M4-T16), conferir 4107/4108 junto com "nenhum token" | não |
| SEC-H46-03 | Info | `Security/HubHardeningVerificationTests.cs:226` | O nome do teste `…_limit_and_filter_live_in_the_global_hub_options` fala do filtro, mas o teste só confere o tamanho. A presença do `HubExceptionLogFilter` no `HubOptions.HubFilters` global só é provada pelo comportamento (`:138`, que usa o mesmo `AddLimiarHub`) | — | Acrescentar `Assert.Contains(global.HubFilters, …)` quando alguém mexer no arquivo | não |
| SEC-D47-01 | Info | `docs/06` (M4-T2, M4-T18) | O SEC-T8-08 (b) ("manter o saldo fora das respostas de replay") não entrou em nenhum DoD. Não é uma das condições C1–C4 | Nenhum hoje: o Matchmaker não repassa o `WalletResult.Balance` de um replay | Sem mudança de spec. Eu confiro na revisão C4 da M4-T18 que nenhuma resposta de replay (ack do hub, `/api/me` no mesmo fluxo) carrega o saldo gravado da 1ª operação | não |
| SEC-I49-01 | Info (disponibilidade) | `infra/proxy/docker-compose.yml` (`networks.edge-limiar.ipam.config`: só `subnet`) | O IP fixo do Caddy (`10.89.10.2`) fica dentro do intervalo dinâmico da `edge-limiar` (§5). Se a api ganhar o `.2`, o Caddy não sobe e a borda de todos os projetos cai | Operacional, sem atacante: Caddy recriado para pôr a rede de um projeto novo enquanto a api reinicia, ou ordem de subida depois de reboot. A confiança no XFF continua falhando fechada | Acrescentar `ip_range: 10.89.10.128/25` (IPs dinâmicos só na metade de cima) na `edge-limiar` e no modelo de rede dos próximos projetos. É 1 linha: fazer antes do deploy do staging (P-10), num `chore/`, ou na M4-T15 | não |

## 8. Tickets propostos

| Ticket | Agente · modelo | Conteúdo | Prioridade |
|---|---|---|---|
| `chore/proxy-ip-range` (ou dentro da M4-T15) | BE · Sonnet 5.5 · low | SEC-I49-01: `ip_range` na `edge-limiar` e nota no comentário do `infra/proxy/docker-compose.yml` para os próximos projetos | Antes do deploy do staging (P-10), por ser barato. Se não der, M4-T15 |
| (junto da P-03) | BE | SEC-H46-01 e SEC-H46-03 (comentários e 1 asserção), no mesmo PR que mexer no hub para o SEC-H40-03 | M4 |
| (A6, M4-T16) | SEC | SEC-H46-02: amostrar 4107/4108 junto com "nenhum token" | Release |
| (C4, M4-T18) | SEC | SEC-D47-01: conferir o saldo fora das respostas de replay | No PR da M4-T18 |

## Changelog

| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-07 | SEC-P14/P15/T12-06 | Revisão pós-merge do #46 (SEC-H40-01 e SEC-H40-02 fechados; SEC-H40-03 continua com a P-03), aprovação do #47 (C1–C4 no DoD da M4-T18; P-15 aprovada) e verificação do SEC-T12-06 no #49 (fechado). Resíduos Info SEC-H46-01..03, SEC-D47-01 e SEC-I49-01. Sem veto | Security & Anti-Cheat |
