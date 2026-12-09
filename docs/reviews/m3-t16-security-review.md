# Revisão de segurança: M3-T16 — token de tester para o staging (`Limiar.MintToken`)

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-09
**Base revisada:** `ecec24c` (ponta da branch integrada `claude/great-sagan-6x5kxp`, com M3-T4, M3-T7 e M3-T16). Diff da T16: `git diff 124660e ecec24c -- backend/ infra/ docs/04-security-and-qa.md`, mais a linha da T16 e a P-24 em `docs/STATUS.md`. Lado do app que consome o token (M3-T4): `mobile/lib/app/flavor.dart` e `mobile/lib/core/net/hub_transport.dart`.

**Critérios:** regras de ouro 3, 4 e 12 do `AGENTS.md` §4 e `04` A1 (identidade só pelo `sub` do JWT), A2.3 (erros sem dado sensível) e A6. Também a SEC-T12-08/P-05 (`/dev/token` só em Development + `DevAuth:Enabled`, #51), a P-20/D-038 e o DoD da M3-T16 no `docs/06`.

## 1. Resumo

| Severidade | Quantidade |
|---|---|
| Crítico | **0** |
| Alto | **0** |
| Médio | **0** |
| Baixo | 3 (SEC-T16-01, SEC-T16-02, SEC-T16-03) |
| Info | 5 (SEC-T16-04..08) |

**Veredito: aprovado, sem veto e sem condição de merge.** A ferramenta não abre nenhuma rota de emissão no servidor, não afrouxa o `JwtBearer` e não toca no `/dev/token`. Em nenhum dos caminhos que testei a chave saiu em stdout, stderr, mensagem de erro ou token. Os três findings Baixos são defesa em profundidade e higiene. Nenhum deles dá a um terceiro um token nem a chave.

**Item novo do `04` A6 (D-040): aprovado**, com um acréscimo meu para que ele possa ser conferido no release (SEC-T16-05, aplicado neste commit): o `Jwt__Key` de produção é gerado à parte, nunca é o do staging, e o build `prod` do app ignora `ACCESS_TOKEN`. O checkbox continua **desmarcado**: ele só fecha no release (M4-T16).

| DoD da T16 | Veredito do Security |
|---|---|
| (1) token passa no `JwtBearer` e o hub aceita; com outra chave é recusado | ✅ `MintTokenTests.cs:29`, `:54`, `:72` (negotiate com header **e** WebSocket com `?access_token=` no `TestServer`, ambiente Staging; vencido → 401) |
| (2) chave só por ambiente ou stdin, nunca ecoada | ✅ testes `:228`–`:299` e as sondas do §4. Resíduos: SEC-T16-06 e SEC-T16-07 (Info) |
| (3) `sub = tester_<nome>`, `exp` explícito, 24 h padrão, máximo 30 dias | ✅ na ferramenta (`:111`–`:209`). A validação do nome tem um furo: aceita `\n` no fim (SEC-T16-02, Baixo). O servidor não impõe o teto (SEC-T16-01, Baixo) |
| (4) nada no repositório carrega token nem chave | ✅ `:334`, mais o meu `git grep` em `ecec24c`: nenhum JWT. A única chave versionada é a de dev (`appsettings.Development.json`), que já existia, só vale em Development e não entra no staging |
| (5) `infra/README.md` explica o uso | ✅ "Token de tester": `--key-stdin` com a chave vinda da VPS por `ssh`, alternativa por variável de ambiente, rotação, "não publicar APK com token". Resíduo: SEC-T16-03 (o `smoke.sh` põe o token no argv do `curl`) |
| (6) item no `04` A6 | ✅ aprovado, com o acréscimo da SEC-T16-05 |
| (7) smoke com token no staging | ⏳ P-24 (PO). Não tem como rodar aqui: o ambiente não alcança a VPS |

## 2. Escopo

| Área | Arquivos (em `ecec24c`) | Observação |
|---|---|---|
| Ferramenta | `backend/tools/Limiar.MintToken/MintTokenCli.cs` (249 linhas), `Program.cs`, `Limiar.MintToken.csproj` | `Exe` com referência a `Limiar.Server`, reusa `DevTokenIssuer` e `JwtOptions` |
| Testes | `backend/tests/Limiar.Server.Tests/MintTokenTests.cs` (463 linhas, 69 casos com os de arquitetura) | |
| Auth do servidor (sem mudança) | `backend/src/Limiar.Server/Program.cs:17-21`, `:28-47`, `:86-95`; `Auth/DevTokenIssuer.cs`; `Auth/JwtOptions.cs`; `Hubs/HubServiceCollectionExtensions.cs:79-94` | `git diff 124660e ecec24c -- backend/src` está **vazio** |
| Imagem | `backend/Dockerfile`, `backend/.dockerignore` | |
| Infra/docs | `infra/README.md` ("Token de tester"), `infra/smoke.sh:56-57`, `infra/limiar.caddy:12`, `infra/proxy/Caddyfile:15`, `infra/docker-compose.yml:20-22`, `docs/04` A6 + changelog, `docs/STATUS.md` | |
| App (M3-T4) | `mobile/lib/app/flavor.dart`, `mobile/lib/core/net/hub_transport.dart`, `hub_client.dart` (busca por log), `test/app/flavor_test.dart`; `signalr_netcore` 1.4.4 (`lib/web_socket_transport.dart:47-75`) | |

Para esta revisão eu rodei sondas com o binário real (`scratchpad`, fora do repositório). **Nenhum código nem teste foi alterado.**

## 3. O que foi verificado

### 3.1 Servidor e autoridade

| Pergunta | Verificação | Evidência |
|---|---|---|
| O servidor ganhou rota de emissão? | **Não.** O diff não toca em `backend/src`. A ferramenta roda na máquina de quem testa | `Server_maps_no_token_issuing_route_outside_development` (`:86`, Staging e Production: nenhuma rota com `token`, `mint` ou `/dev`) e o autoteste `:99` (em Development com a flag, a varredura enxerga o `/dev/token`, então ela não passa por estar vazia) |
| O `/dev/token` foi afrouxado (SEC-T12-08, #51)? | **Não.** `Program.cs:17-21` (a flag fora de Development derruba a partida) e `:86-95` (rota só com `IsDevelopment() && devAuthEnabled`) estão iguais aos do #51 | `git diff` vazio em `src/`; `ArchitectureSecurityTests` verdes |
| O `JwtBearer` mudou? | **Não.** Continua `ValidIssuer`/`ValidAudience`/`IssuerSigningKey`/`ValidAlgorithms = [HS256]`/`ClockSkew 30 s` (`Program.cs:39-46`), e `RequireExpirationTime`/`ValidateLifetime` seguem no padrão (`true`). O token da ferramenta passa pelo **mesmo** validador; não há caminho paralelo | `:29`, `:54`, `:72` |
| O token da ferramenta é igual ao do servidor? | Sim. É o próprio `DevTokenIssuer`: HS256, `sub`, `name`, `jti`, `nbf`, `exp`, `iss`, `aud`. O teste compara os conjuntos de claims e de header com os de um token do emissor do servidor | `:111` |
| Mínimo de chave | A ferramenta usa o mesmo `JwtOptions.MinKeyBytes` (32 bytes UTF-8, `MintTokenCli.cs:142`) que o `SigningKey()` do servidor. Uma chave curta é recusada antes de assinar | `:286`; sonda (31 bytes pelo stdin → exit 1, sem eco) |
| Identidade no hub | O hub usa só o `sub` (`SubClaimUserIdProvider`, 04 A1). `tester_ana` vira o `UserIdentifier`, e o teste confirma o registro no `ConnectionRegistry` | `:29` |
| A ferramenta entra na imagem? | **Não.** O `Dockerfile` copia só `src/` e publica só o `Limiar.Server`. `tools/` não entra no contexto de build | `backend/Dockerfile:4-11` |

### 3.2 Sigilo da chave (DoD 2)

| Pergunta | Verificação | Evidência |
|---|---|---|
| Fontes da chave | Só a variável `Jwt__Key` (`:120`) ou `--key-stdin` (`:107`, `:128`), nunca as duas ao mesmo tempo. `--key-stdin` exige `Console.IsInputRedirected`: aceita pipe **e** `< arquivo`, mas não terminal. `Jwt:Key` (com dois-pontos) e `appsettings*.json` **não** são lidos: a ferramenta não monta `IConfiguration` | `:299`; sondas "stdin /dev/null", "stdin file redirect", "Jwt:Key (colon) env" |
| Chave por argumento | Recusada de três formas: (a) opção com cara de chave (`-k`, `*key*`, `*secret*`, `*password*`, sem diferenciar maiúsculas; `:113`, `:222-228`); (b) `--key-stdin=<valor>` (`:107-110`); (c) qualquer argumento que **contém** a chave efetiva (`:148-151`), o que cobre `--name <chave>` e `--ttl <chave>`. Argumento desconhecido é recusado sem eco do valor | `:270` (12 formatos × 3 fontes de chave); sondas `-K`, `--KEY=`, `-key=`, `/key`, chave posicional |
| A chave aparece em stdout, stderr ou no token? | **Não**, em todos os 28 cenários da sonda e em todos os testes (`AssertKeyNotLeaked` também decodifica header e payload) | §4 |
| Mensagem de exceção da biblioteca | Engolida: só sai `ex.GetType().Name` (`:187-191`). Não há `ILogger` na ferramenta, e o `IdentityModelEventSource` fica sem ouvinte e com `ShowPII = false` | leitura |
| Descarte | `options.Key = ""` no `finally` só solta a referência. A cópia na variável de ambiente e o `string` imutável ficam na memória até o processo terminar, em milissegundos. Isso é aceitável para uma CLI local; não vale a pena zerar à força (`SecureString` está obsoleto e o `DevTokenIssuer` pede `string`) | leitura |
| stdout | Só o JWT (`:197`), para `$(...)`. `sub`, `exp`, `iss` e `aud` vão para stderr | `:241` |
| `bin` da ferramenta com `appsettings*.json` do Server | Inofensivo: a ferramenta não lê configuração. O `appsettings.Development.json` (chave de dev) já é público no repositório e só vale em Development | leitura; sonda (sem `Jwt__Key` → "chave ausente", mesmo com o arquivo ao lado) |

### 3.3 Vida e identidade (DoD 3)

| Pergunta | Verificação | Evidência |
|---|---|---|
| Teto de 30 dias | `30d`, `720h` e `43200m` são aceitos; `31d`, `721h`, `43201m`, `999999d` e `9999999d` (7 dígitos, a regex recusa) são recusados. `0m`/`0h`/`0d`, negativos, frações, unidades desconhecidas e espaço à esquerda também são recusados. A conta `(int)lifetime.TotalMinutes` não estoura (máx. 43.200) | `:146`, `:168`; sondas |
| `exp` explícito | Sempre presente (`DevTokenIssuer` passa `expires`); padrão 24 h | `:111` |
| Nome | `^[a-z][a-z0-9-]{1,23}$`: 2 a 24 bytes ASCII. Nenhuma chave válida (≥ 32 bytes) cabe ali, então não existe "nome que é a chave". **Mas** o `$` do .NET também casa antes de um `\n` final: `--name $'ana\n'` gera `sub = "tester_ana\n"` e `name = "ana\n"` (SEC-T16-02). A mesma coisa acontece no `--ttl $'24h\n'`, mas lá é inofensivo (só o grupo numérico é usado) | sonda "name newline" (payload decodificado: `{"sub":"tester_ana\n","name":"ana\n",…}`) |
| Colisão de identidade | O prefixo `tester_` separa os testers dos outros usuários. O auth guest da M4-T3 gera os ids no servidor, então um cliente não escolhe `tester_…`. Dois tokens com o mesmo `--name` são a **mesma** conta (mesma carteira e mesmo assento): o README já pede um token por tester | leitura |

### 3.4 Lado do app (M3-T4)

| Pergunta | Verificação | Evidência |
|---|---|---|
| `prod` zera o token em compilação? | Sim. `_kDefinedAccessToken = _kFlavorDefine == 'prod' ? '' : String.fromEnvironment('ACCESS_TOKEN')` é `const`: com `FLAVOR=prod`, a string do token nem entra no binário. O `accessTokenFrom` devolve `null` para `Flavor.prod` em tempo de execução também | `flavor_test.dart` verde nas três formas: sem define; `FLAVOR=prod ACCESS_TOKEN=x`; `FLAVOR=Prod ACCESS_TOKEN=x` (este último cai em `dev`, SEC-T16-04) |
| O token vai para log? | **Não.** Nenhum `print`/`debugPrint`/`log` em `lib/core/net/`. O `HubConnectionBuilder` não recebe logger (o `_logger` do `signalr_netcore` é anulável e fica `null`, então todo `_logger?.…` vira no-op, inclusive o `"WebSocket try connecting to '$url'"`). Os `catch` do `HubClient` não gravam nada | `grep` em `mobile/lib`; `signalr_netcore` 1.4.4 `hub_connection_builder.dart:24-36` |
| O token vai na URL? | **Só no Flutter web.** No Android/iOS, o `signalr_netcore` 1.4.4 manda `Authorization: Bearer <jwt>` no upgrade do WebSocket (`web_socket_transport.dart:50-57`), e não `?access_token=`. O servidor aceita os dois: o `JwtBearer` lê o header, e o `OnMessageReceived` só usa a query quando o header falta. Para o mobile isso é **melhor** (o token não aparece em URL), mas o comentário do `hub_transport.dart` diz o contrário (SEC-T16-08). Nas bordas, nem o `limiar.caddy` nem o `Caddyfile` do proxy gravam log de acesso | leitura |

## 4. Sondas contra o binário real (`dotnet Limiar.MintToken.dll`)

Chave nova de 64 caracteres (`openssl rand -base64 48`) por execução; cada caso conferiu o exit code, o tamanho do stdout e a presença da chave em stdout e stderr.

| Entrada | Resultado | Chave vazou? |
|---|---|---|
| `--key <K>`, `-K <K>`, `--KEY=<K>`, `-key=<K>` | exit 2, mensagem "nunca por argumento … rotacione" | não |
| `<K> --name ana` (com `Jwt__Key=<K>`), `/key <K>`, `<K> --help` | exit 2, "argumento N não reconhecido (o valor não é exibido)", **sem** o aviso de rotação (SEC-T16-06) | não |
| `--help <K>` | exit 0, imprime a ajuda e não avisa que a chave foi digitada (SEC-T16-06) | não |
| `--ttl <20 primeiros caracteres de K>` | exit 2, "`--ttl` inválido" | não |
| `--name $'ana\n'` | **exit 0**, `sub = "tester_ana\n"` (SEC-T16-02) | não |
| `--name <24 caracteres de K>` | exit 2 (base64 tem maiúsculas, `+` e `/`) | não |
| `--key-stdin < /dev/null` | exit 1, "menos de 32 bytes" | — |
| `--key-stdin < arquivo` | exit 0 (redirecionamento de arquivo conta como "pipe") | não |
| stdin com espaços no fim, com aspas (`"<K>"`) ou com BOM | exit 0, assinado com **outra** chave → o servidor recusaria com 401, ou seja, falha fechado (SEC-T16-07) | não |
| stdin com linha em branco extra | exit 2, "mais de uma linha" | não |
| `Jwt__Key=` vazio + `--key-stdin` | exit 0 (variável vazia conta como ausente) | não |
| `--ttl 30d` / `43201m` / `9999999d` | 0 / 2 / 2 | não |
| `Jwt__Issuer=$'x\ny'` | exit 0, `iss` com quebra de linha. Só o operador controla isso, e o servidor recusaria o token por `iss` | não |
| chave de 16 × `é` (32 bytes UTF-8) | exit 0: o mínimo é contado em bytes, igual ao do servidor | — |

## 5. Findings

| ID | Sev. | Resumo | Correção proposta | Destino |
|---|---|---|---|---|
| **SEC-T16-01** | Baixo | **O servidor não impõe o teto de 30 dias nem restringe o `tester_` a staging.** O A6 diz "vida ≤ 30 dias", mas só a ferramenta garante isso. Um token assinado à mão (como os do P-10) ou por uma versão antiga da ferramenta, com `exp` de anos, passa no `JwtBearer`. E se a produção algum dia receber o `Jwt__Key` do staging por engano, todo token de tester vale lá. Quem tem a chave pode emitir o que quiser, então isso não abre acesso novo; o que falta é a segunda barreira | No `Program` (`TokenValidationParameters`), um `LifetimeValidator` que exige `nbf` e `exp` e recusa `exp − nbf > 30 d`. No `OnTokenValidated`, recusar `sub` com prefixo `tester_` quando `Auth:TesterTokens:Enabled` for `false`: o padrão é `false`, o staging liga a flag pelo compose, e ela fora de Staging/Development derruba a partida, como a `DevAuth:Enabled`. Testes: token de 31 d → 401; `tester_x` em Production → 401. Os access tokens do guest (15 min, M4-T3) não são afetados | **P-25**, vai com a **M4-T3** (mexe no auth do `Program`) |
| **SEC-T16-02** | Baixo | **A regex do nome aceita `\n` no fim** (`$` do .NET casa antes do `\n` final), então `--name $'ana\n'` gera `sub = "tester_ana\n"` e `name = "ana\n"`. O `name` vai para a projeção dos outros jogadores (`SeatProjection.DisplayName`), e o `sub` vai para os logs do hub (quebra de linha no log). Só o operador escolhe o nome, então não há atacante externo; mesmo assim, é um furo no controle que o DoD (3) declara | Trocar `$` por `\z` nas duas regexes (`MintTokenCli.cs:45` e `:47`) e acrescentar `"ana\n"` e `"24h\n"` aos casos recusados (`:189`, `:168`). Uma linha de código; pode entrar no próprio PR da T16, antes do merge, sem nova revisão | **P-26** (se não entrar no PR da T16) |
| **SEC-T16-03** | Baixo | **O `smoke.sh` põe o token no argv do `curl`** (`infra/smoke.sh:57`, URL com `?access_token=`). Enquanto o `curl` roda (até 10 s), outro usuário da mesma máquina vê o token no `ps` ou no `/proc/<pid>/cmdline`. Na VPS compartilhada (D-033) isso vale para quem tem shell no host. O código é do M2-T13, mas a T16 transforma esse uso no roteiro oficial (DoD 7, P-24) | Passar a URL pelo stdin do `curl`, por config: `curl -K - <<<"url = \"$base/hubs/table?access_token=$ACCESS_TOKEN&pv=1\""` (o `probe` já usa `-D -`, que escreve em stdout e não conflita com `-K -`), ou mandar `-H @-` com `Authorization: Bearer`. Teste manual: `ps -ef` durante o smoke não mostra o token. Junto com o P-17 (mesmo arquivo, `fix/smoke-status-000`) | **P-26** |
| SEC-T16-04 | Info | **`FLAVOR` desconhecido cai em `dev` e mantém o token.** `Flavor.parse` faz `orElse: () => Flavor.dev`, e o `_kDefinedAccessToken` só zera com `'prod'` exato. Um build de release com `FLAVOR=Prod`, `production` ou sem `FLAVOR`, e com `ACCESS_TOKEN` por engano, leva o token no binário. Na prática o build sai sem servidor (`serverUrl` vazio em `dev`, a não ser com `SERVER_URL`), então quebraria no QA antes de vazar | `FLAVOR` fora de `dev`/`staging`/`prod` → erro de build (`assert` em `const`, ou falha no `main`), e o pipeline de release confere `FLAVOR=prod` sem `ACCESS_TOKEN`. Teste: `flutter test --dart-define=FLAVOR=Prod` falha | **P-27**, vai com a **M4-T4** (auth guest no app, que substitui o `ACCESS_TOKEN`) |
| SEC-T16-05 | Info | **O item do A6 não dava para conferir quanto à separação de chaves.** "Só com o `Jwt__Key` do staging" não diz o que se confere no release | **Aplicado neste commit**: o item ganhou "o `Jwt__Key` de produção é gerado à parte (nunca o do staging) e o build `prod` do app ignora `ACCESS_TOKEN` (M3-T4)" | fechado aqui |
| SEC-T16-06 | Info | **Chave como argumento posicional, ou antes/depois do `--help`, não gera o aviso de rotação.** A chave não é ecoada, mas o operador só vê "argumento não reconhecido" e não fica sabendo que ela já foi para o histórico do shell | Tratar todo argumento não reconhecido com ≥ 32 bytes como provável chave (`KeyInArgumentMessage`) e varrer os argumentos antes do `--help` | **P-26** (opcional) |
| SEC-T16-07 | Info | **Chave pelo stdin com espaço no fim, aspas ou BOM** é usada como está e assina com outra chave. O resultado falha fechado (401), mas o operador não sabe por quê. Se o `.env` tiver `JWT_KEY="…"`, o compose tira as aspas e o `grep \| cut` do README não tira | README: "o valor do `JWT_KEY` no `.env` vai sem aspas" (o passo 7 já gera assim). Na ferramenta, avisar no stderr quando a chave começa ou termina com espaço ou aspas, sem ecoá-la | **P-26** (opcional) |
| SEC-T16-08 | Info | **Comentário errado no `hub_transport.dart`**: diz que o token vai em `?access_token=`, mas no Android/iOS o `signalr_netcore` manda `Authorization: Bearer`. A segurança é igual ou melhor; o problema é que o comentário engana quem for diagnosticar 401 no staging (M3-T11) | Corrigir o comentário: "web: `?access_token=`; Android/iOS: header `Authorization`; o servidor aceita os dois (`03` §3.1)" | **P-27** |

**Sugestões do dev conferidas:** "servidor recusar `exp − nbf > 30 d`" virou a SEC-T16-01 (com o `tester_` só em staging) e "`smoke.sh` passa o token como argumento do `curl`" virou a SEC-T16-03. Concordo com as duas e as classifico como Baixo.

## 6. Execução

Em `m3-t16-security-review` (= `ecec24c`), `backend/`:

- `dotnet build -c Release`: **0 erros, 0 avisos**.
- `dotnet test -c Release --filter "FullyQualifiedName~MintToken|FullyQualifiedName~ArchitectureSecurity"`: **69/69 verdes**.
- `dotnet test -c Release` (suíte inteira): Contracts 69, Bots 82, Simulator 12 e Engine 200 verdes. No Server, 431/433 na primeira execução: `DrainTests.After_drain_…` e `EndToEndTests.PROJ_01_02_…(seed: 3)` falharam com os 5 projetos rodando em paralelo na mesma máquina. Isolados (21/21) e na segunda execução do projeto Server sozinho (**433/433**), passaram. Nenhum dos dois toca em código da T16; parece a mesma intermitência sob carga já registrada para o QA em `m2-t12-security-review.md`. Fica anotado para o QA, sem finding de segurança.

Em `mobile/`: `flutter test test/app/flavor_test.dart` **6/6 verdes**, sem define, com `FLAVOR=prod ACCESS_TOKEN=x` e com `FLAVOR=Prod ACCESS_TOKEN=x`. Nesta última, o teste "build prod nunca expõe token" passa **porque é pulado** (`Flavor.current` vira `dev`). É a SEC-T16-04.

`git grep -E "eyJ[A-Za-z0-9_-]{8,}\.eyJ" ecec24c`: nenhum resultado. A busca por `Jwt__Key`/`JWT_KEY`/`"Key"` com valor de 32 caracteres ou mais só acha a chave de dev do `appsettings.Development.json`, que já existia.

## 7. Aprovação do `04` A6 (D-040)

O item "Tokens de tester (`Limiar.MintToken`, M3-T16)" está **aprovado pelo Security**, com o acréscimo da SEC-T16-05. No release (M4-T16), o item é marcado com estas evidências:

1. `MintTokenTests` verde (teto de 30 dias, chave nunca ecoada, repositório sem JWT).
2. O `Jwt__Key` de produção é diferente do de staging. Conferir pelo hash, por exemplo `sha256sum` do valor em cada `.env`, sem expor a chave.
3. O build `prod` do app sem token: `strings` no binário não acha `eyJ`, e a SEC-T16-04 está resolvida.
4. Recomendado: SEC-T16-01 resolvida (o servidor impõe o teto e recusa `tester_` fora do staging). Com ela, os itens 2 e 3 deixam de ser a única barreira.

A aprovação está registrada no changelog do `04`. O checkbox **não** foi marcado.
