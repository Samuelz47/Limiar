# Revisão de segurança: #141 (`/api/me.equipped`, SEC-M4L2-05) e #142 (consentimento no Perfil, `AuthException` no app), pós-merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-21 · **Lote:** D-103 · **Decisão:** D-107
**Base revisada:** `main` em `495e393`. O #141 entrou em `c64e7ef` e o #142 em `495e393`, os dois sem a revisão do Security que pediam (`AGENTS.md` §2.6: rota autenticada e Ads). Esta é a revisão obrigatória, feita depois do merge, autorizada pelo PO.

| PR | Entrega | O que foi lido |
|---|---|---|
| #141 | `equipped` no `GET /api/me` (P-211), SEC-M4L2-05 (a) e (b), `infra/README.md` do monitor (P-219) | o diff inteiro (`cde0780..c64e7ef`, 6 arquivos). Também: `ShopStore.PurchaseAsync` completo, `AuthStore` (cadastro), `PgWalletService`, `infra/postgres/grants.sql`, `Program.cs` (ordem dos middlewares), pool no `docker-compose.yml`, `lobby_flow.dart` (quem chama o `/api/me`) |
| #142 | `privacyOptionsRequired()` atualiza o UMP (P-216), `AuthException` na loja e nas Recompensas (P-214), textos do `05` §4.6 e de `formulario-de-dados.md` | o diff inteiro (`c64e7ef..495e393`, 11 arquivos). Também: `AuthedRestClient`, `AuthSession`, `AuthGate`, `ShopApi`, `RewardsApi`, `RewardedService`, `ProfileScreen`, o código Dart, Android e iOS do UMP no `google_mobile_ads` 9.3.0 e a documentação do Google sobre o UMP |

**Critérios:** regras de ouro 1, 3, 5 e 10; `03` §3.7; `04` A1, A2, A4 e A6; `05` §4.6; SEC-M4L2-05 e 08, SEC-R131-01, SEC-R132-01..04.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto / Médio | **0** | — |
| Baixo | **2** | SEC-R142-02, SEC-R142-03 |
| Info | **5** | SEC-R141-01, SEC-R141-02, SEC-R141-03, SEC-R142-01, SEC-R142-04 |

| PR | Veredito |
|---|---|
| **#141** | **Aprovado.** SEC-M4L2-05 (a) e (b) resolvidos, com teste. Nenhum dado de outra conta sai, o papel `limiar_app` basta, e nada mudou no débito da compra |
| **#142** | **Aprovado com condições de release.** SEC-R131-01 e SEC-R132-02 resolvidos. Nenhum caminho do Perfil mostra o formulário de consentimento por conta própria nem pede anúncio, e nenhum erro de sessão debita ou credita. Condições, no item do consentimento do A6: a Política de Privacidade e o formulário das lojas têm de cobrir o contato com o Google a partir do Perfil (SEC-R142-03), e a prova em aparelho da P-215 ganha esse caso. SEC-R142-02 é recomendada antes do release |

**Veto:** nenhum.

**`AGENTS.md` §7.6:** as duas tasks foram feitas no Sonnet 5.6 · `medium`. **Nenhum finding Médio ou maior**, então não conta como ocorrência para devolver a linha ao Opus. O SEC-R141-01 é anterior ao #141 (vem do #99).

## 2. #141: `/api/me.equipped` e SEC-M4L2-05

### 2.1 Os pontos pedidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| SEC-M4L2-05 (a): `500` no catálogo sem linha em `users` | **Resolvido.** `AccountExistsAsync` roda antes do `GrantDefaults` no catálogo e no equipar → `401`. O catálogo ainda grava num `GET`; é a outra saída que o finding aceitava, e é idempotente | testes do PR; mutação B1 derruba 2 deles |
| SEC-M4L2-05 (b): `204` sem efeito | **Resolvido.** Linhas afetadas ≠ 1 → rollback e `503 EQUIP_UNAVAILABLE` | testes do PR no store; pela API, teste novo; mutação B2 |
| SEC-M4L2-05 (c): cache de saldo do `PgWalletService` | **Continua aberto**, de propósito (P-119) | leitura |
| `/api/me` lê o banco e não tem rate limit | **O risco não muda de classe.** Ver SEC-R141-03 | leitura |
| `200` com `{}` no `/api/me` e `401` na loja | **Aceitável.** O `/api/me` só devolve o que o JWT já diz (`sub`, `name`) e o assento; não afirma que a conta existe. Hoje isso só ocorre com token de tester: a api não apaga conta (`DELETE FROM users` é negado ao `limiar_app`). **Rever quando existir a exclusão de conta** (P-64) | `DbRolesTests`; teste do PR |
| Compra sem linha em `users` | **Não dá `500`.** O 1º passo é o `SELECT … FOR UPDATE` em `wallets`; sem linha, `NoAccount` → `401` antes de qualquer `INSERT` | teste do PR e teste novo com o `limiar_app` |
| A compra ainda pode dar `500`? | **Sim, por outro caminho:** `sku` malformado (SEC-R141-01). Sem efeito em fichas | teste novo |
| Transação e corrida no `equip` | **OK.** O 2º `INSERT … ON CONFLICT DO NOTHING` espera o 1º, e o `UPDATE` seguinte já vê a linha (`READ COMMITTED`). Cada tipo grava só a sua coluna | teste novo: 10 rodadas com 4 `equip`, 2 catálogos, 2 leituras e 1 compra juntos |
| Permissões do `limiar_app` | **OK, nenhum `GRANT` novo.** Os testes do PR usam o superusuário do container e não provariam isso | teste novo com os papéis e o `grants.sql` reais |
| Vazamento de dado de outra conta | **Nenhum.** A consulta é presa ao `sub`; parâmetro de outra conta é ignorado; o corpo só tem os 4 campos do `03` §3.7 | teste novo |

`infra/README.md` (P-219): descreve o que a P-204 já faz; não muda código nem expõe segredo.

### 2.2 Findings

#### SEC-R141-01 — Info — `sku` malformado vira `500` na compra e no equipar
- **Onde:** `Api/ShopEndpoints.cs:63-68` e `:80-85` (só conferem o tamanho); `ShopStore.cs:108` (`ThrowIfNullOrWhiteSpace`). **Anterior ao #141** (#99).
- **Cenário:** jogador autenticado manda `sku: " "` na compra (`ArgumentException`), ou um `sku` com `U+0000` na compra ou no equipar (o PostgreSQL recusa com `22021`).
- **Impacto:** `500` e ruído no log, limitado a 30/min por conta. Nada é debitado nem gravado.
- **Correção (P-246, BE):** aceitar só `[a-z0-9_]{1,40}` nas duas rotas, senão `400 INVALID_REQUEST`. Inverter `SEC_R141_01_*`.

#### SEC-R141-02 — Info — Catálogo sem item padrão não deixa rastro no log
- **Onde:** `ShopStore.cs:36-51` (`GrantDefaultsAsync`), `:224`; `AuthStore.cs:150`; `ShopEndpoints.cs` (sem `ILogger`).
- **Cenário:** um item padrão some ou muda de `sku` no catálogo. O cadastro passa sem criar `user_equipped`, o `/api/me` mostra os padrões, e todo equipar dessas contas dá `503`.
- **Impacto:** é erro de configuração do servidor, e só o jogador o vê.
- **Correção (P-247, BE):** `LogError` no ramo `Unavailable`, sem dado do jogador.

#### SEC-R141-03 — Info — `/api/me` agora depende do banco e segue sem limite
- **Onde:** `Api/LobbyEndpoints.cs:28-43`; pool de 20 conexões em `infra/docker-compose.yml:42`, dividido com o ledger.
- **Avaliação:** é uma consulta por chave primária. O `/api/wallet`, também sem limite, já fazia duas por pedido, então uma conta já podia disputar o pool com o ledger antes do #141. O que muda é a disponibilidade: com o banco fora, o `/api/me` passa de `200` a `500`. O app tolera (`lobby_flow.dart` mantém o que está na tela).
- **Correção (junto da P-119, SEC-M4L2-08):** uma política própria por `sub` para as três rotas do lobby (por exemplo, 60/min). Não usar a `user-api`: o app faz 3 chamadas a cada volta ao lobby e gastaria o limite da loja.

## 3. #142: consentimento e `AuthException`

### 3.1 Os testes provam a correção?

Dez mutações no código do #142, cada uma rodada contra os testes que já estavam na `main` e contra os desta revisão:

| # | Mutação | Testes da `main` | Testes novos |
|---|---|---|---|
| M1 | `AuthException` na compra descarta a chave | pega | pega |
| M2 | `busySku` preso na compra | pega | pega |
| M3 | `busySku` preso no equipar | pega | pega |
| M4 | `load()` da loja não sai do `loading` | pega | não cobre |
| M5 | resgate fica em `claiming` | pega | pega |
| M6 | `AuthException` escapa da confirmação do vídeo | pega | pega |
| **M7** | **não espera a atualização do UMP antes de ler o requisito** | **não pega** | **pega** |
| M8 | falha na atualização devolve `false` em vez do valor guardado | pega | pega |
| M9 | o Perfil roda o `gather()` (com formulário) | pega | pega |
| M10 | sem atualização antes de ler | pega | pega |

- **`SEC_R131_01_*`: sim.** Cobrem a compra, o equipar e a 1ª abertura com refresh sem rede, a sessão perdida, a chave repetida e um débito só.
- **`SEC_R132_02_*`: só em parte** (SEC-R142-04). O teste invertido lê o texto do fonte, e o SDK falso do `consent_gateway_test.dart` responde na mesma hora. Por isso a M7, que é o próprio defeito da SEC-R132-02 de volta, passava verde. O código da `main` está certo; faltava o teste.

### 3.2 O que o Perfil faz

- **Só pergunta.** Ao abrir: `requestConsentInfoUpdate` e a leitura do requisito. Nenhum formulário, nenhuma chamada ao canal de anúncios (`initialize`, `load`, `show`) e nada ao nosso servidor. O formulário de opções só abre no toque em `Privacidade dos anúncios`.
- **Falha e timeout mantêm o valor guardado**, exigido ou não. Conferido com o código Dart real do plugin sobre um canal simulado, com erro e com 20 s sem resposta.
- **É o que o Google pede, e menos.** A documentação do UMP manda atualizar **a cada abertura do app** e só então ler o requisito. O Limiar atualiza só no Perfil e no vídeo, o que expõe menos o jogador.

### 3.3 Compra, resgate e vídeo com `AuthException`

- **Compra:** para os 7 valores de `AuthFailure`, `busySku` volta a `null`, nada chega ao servidor e a chave fica guardada. O pior caso também passa: compra gravada com a resposta perdida, depois refresh sem rede, depois nova tentativa → a mesma chave, **um débito**.
- **Conta trocada com a chave guardada:** sem risco. O servidor prende a chave à conta (`shop:{userId}:{chave}`).
- **Resgate:** o botão volta; `lastClaim`, saldo e `claimedToday` não mudam.
- **Vídeo:** o saldo e `usedToday` não mudam. O aviso é "As fichas entram quando o servidor confirmar", que não afirma crédito.

### 3.4 Findings

#### SEC-R142-02 — Baixo — O Perfil fala com o Google mesmo quando não há anúncio, e a cada abertura
- **Onde:** `core/ads/rewarded_service.dart:136` (sem a guarda que o `watch()` tem em `:163`); `features/profile/profile_screen.dart:199` e `:218`.
- **Cenário:** (1) num build de prod sem bloco real, o vídeo para em `noAdUnit` **antes** do consentimento e não fala com o Google; o Perfil fala. (2) Cada abertura do Perfil faz uma atualização nova, inclusive no Brasil, onde o formulário por padrão não é exigido.
- **Impacto:** privacidade. O endereço IP e o que o UMP manda vão a um terceiro sem necessidade, e isso é difícil de justificar pela minimização da LGPD. Nenhuma ficha envolvida.
- **Correção (P-249, MOB):** `privacyOptionsRequired()` devolve `false` sem chamar o UMP quando não há bloco; e uma atualização bem-sucedida por sessão do app basta (reler o requisito depois do formulário não exige outra). Inverter `SEC_R142_02_*`.

#### SEC-R142-03 — Baixo — Os textos de privacidade cobrem o Perfil só em parte
- **Onde:** `docs/release/formulario-de-dados.md` §3 (linha "Dados opcionais ou obrigatórios?"), §1 (tabela de dados) e §6; `docs/release/README.md` itens 7 e 11.
- **Já está certo:** o `05` §4.6 e o §1 do formulário dizem que abrir o Perfil fala com o Google, e que `obtained` só significa que o jogador respondeu (SEC-R132-01 e 03 resolvidos).
- **Falta:**
  1. O §3 ainda diz que o restante dos dados do SDK "é parte do funcionamento do vídeo". Com o Perfil, deixou de ser só do vídeo.
  2. A tabela do §1 vem da página do SDK de **anúncios**. Essa página não fala do UMP, e uma busca rápida não achou página do Google que liste o que o UMP coleta. O formulário deve dizer que esse ponto não está confirmado.
  3. O item 11 do `README.md` repete "pedido personalizado só com consentimento", que a D-104 corrigiu nos outros textos.
- **O que a Política (P-64) precisa dizer:** que o Google é contatado ao **abrir o Perfil** e ao tocar num vídeo, antes de qualquer resposta de consentimento; para quê (saber se a lei da região exige o aviso e o botão); quais dados vão (no mínimo o IP; o resto conforme a P-215); a base legal desse contato, que é do advogado e não é o consentimento; e como rever a escolha.
- **O que a P-215 precisa cobrir a mais:** (d) capturar o tráfego de uma abertura que vai direto ao Perfil, sem vídeo: destino e dados; (e) abrir o Perfil e tocar num vídeo em seguida, com a 1ª atualização ainda em voo: as duas chamadas ao UMP convivem? Não é possível saber sem aparelho; se a 2ª falhar, o vídeo diz "responda ao aviso de privacidade" sem mostrar aviso.
- **Correção (P-250):** MOB nos textos; PO e advogado na Política. **Condição de release** pelo item do consentimento do A6.

#### SEC-R142-01 — Info — O resgate só se recupera de `AuthException`
- **Onde:** `features/rewards/rewards_controller.dart:166-185` (`claim()`) e `:147` (`load()` não faz nada em `claiming`).
- **Cenário:** um erro que não é `AuthException` nem falha de rede tratada, como `PlatformException` do Keychain/Keystore ou erro de TLS fora do handshake. `buy()`, `equip()` e `watchVideo()` têm `finally`; o `claim()` não.
- **Impacto:** a tela de Recompensas fica presa até reabrir o app. Raro, e o resgate é único por dia no servidor, então não credita duas vezes. O `load()` da loja e o das Recompensas têm a mesma lacuna na 1ª abertura (ficam em `loading`).
- **Correção (P-248, MOB):** `finally`/`on Object` nos três. Inverter `SEC_R142_01_*`.

#### SEC-R142-04 — Info — Faltava teste para a espera da atualização do UMP — **resolvido nesta revisão**
- Ver a M7 em §3.1. O teste novo `espera a atualização terminar antes de ler o requisito` cobre.

**Observação, sem pendência** (lida no código, não testada): depois de sessão perdida e conta nova, o `LobbyFlow` continua montado e mostra o nome, o saldo e o equipado da conta anterior até a próxima volta ao lobby. É só exibição no mesmo aparelho; o servidor usa a conta nova.

## 4. Spec (`04`)

- **A6, item do consentimento:** continua **desmarcado**. A P-214 (texto) e a P-216 (código) passam a constar como feitas e conferidas, e a parte (d) ganha a condição da SEC-R142-03. O botão em si (P-208, #135) segue sem revisão do Security (P-229).
- **A4:** sem mudança; o lobby continua sem limite na v1.0.
- **Changelog:** D-107.

## 5. Testes desta revisão

| Arquivo | Testes | O que cobrem |
|---|---|---|
| `backend/tests/Limiar.Server.Tests/Security/Review141SecurityTests.cs` | 5 | `SEC_R141_01_*` (**documenta**); `503` pela API sem efeito; `/api/me` só da conta do `sub`; corrida no `equip`; caminhos do #141 com o `limiar_app` |
| `mobile/test/security/security_review_141_142_test.dart` | 20 | `SEC_R142_01_*` e `SEC_R142_02_*` (**documentam**); UMP assíncrono, com erro e com timeout; os 7 `AuthFailure` na compra, no equipar, no resgate e no vídeo; resposta perdida + refresh sem rede = um débito |

Nenhum código de produção foi alterado.

## 6. Evidência

Executado neste ambiente, com .NET SDK 10.0.405, PostgreSQL 17 (Testcontainers) e Flutter 3.50.3:

- `dotnet build -c Release`: 0 avisos, 0 erros.
- `dotnet test -c Release`, por projeto, tudo verde: Engine 200, Server 751 (746 da `main` + 5), Persistence 87, Contracts 69, Bots 82, Simulator 12.
- `flutter analyze --fatal-infos --fatal-warnings`: `No issues found!`; `flutter test`: `+960: All tests passed!` (940 da `main` + 20).
- `check_ads_formats.sh --self-test` e `--source`, `check_release_defines.sh --self-test`: ok. `infra/monitor/test-integrity-watch.sh`: todos passaram.
- **Mutações do backend**, contra os testes da `main`: B1 (sem conferir a conta no `equip`), B2 (ignorar as linhas afetadas) e B3 (`JOIN` no lugar de `LEFT JOIN`) são pegas.
- **Mutações do app** (§3.1): rodadas em cópias do `mobile/`. Um teste de mesa falha na cópia até sem mutação, por não achar as fixtures do `backend/`; foi descontado. A M7 foi repetida com a árvore completa: 171 testes verdes, isto é, não pega.
- **Documentação do Google** lida em 2026-12-21: "Set up UMP SDK" e "Google Play data disclosure" (AdMob, Android).

**Não executado:**
- UMP nativo, formulário, ATT e captura de tráfego em aparelho (P-207, P-215): não há Android SDK, Xcode nem aparelho aqui.
- Carga no `/api/me` (SEC-R141-03): a avaliação é por leitura do código, sem medição.

## 7. Pendências

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-246 | SEC-R141-01: `400` para `sku` fora de `[a-z0-9_]{1,40}` | Info | BE | — |
| P-247 | SEC-R141-02: `LogError` quando o equipar dá `503` por catálogo sem item padrão | Info | BE | — |
| P-248 | SEC-R142-01: `claim()` e os dois `load()` se recuperam de qualquer erro | Info | MOB | — |
| P-249 | SEC-R142-02: Perfil não chama o UMP sem bloco de anúncio, e uma vez por sessão | Baixo | MOB | — (recomendada antes do release) |
| P-250 | SEC-R142-03: textos do formulário e do `README.md` de release; o que a Política precisa dizer | Baixo | MOB (texto) + PO/advogado (P-64) | release (A6, consentimento) |
| P-119 | SEC-M4L2-05 (a) e (b) **conferidos**; restam (c) e a SEC-M4L2-08, agora com a SEC-R141-03 | Info | BE | — |
| P-215 | ganha os casos (d) e (e) da SEC-R142-03 | Baixo | PO (aparelho) + MOB | gate M4 |
| P-211, P-214, P-216 | **conferidas pelo Security** | — | — | — |

P-251 a P-255 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-21 | D-107 | Revisão pós-merge do #141 (aprovado) e do #142 (aprovado com condições de release), sem veto; SEC-R141-01..03 e SEC-R142-01..04; P-246..P-250; `04` A6 (item do consentimento); testes `Review141SecurityTests` e `security_review_141_142_test.dart` | Security & Anti-Cheat |
