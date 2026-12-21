# Revisão de segurança: #131 (M4-T10, Loja e Perfil) e #132 (M4-T28, consentimento dos anúncios), pós-merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · high · **Data:** 2026-12-20 · **Lote:** D-098 · **Pendência:** P-205 (+ P-196 e P-170 no A6, P-202 no A7.3) · **Decisão:** D-099
**Base revisada:** `main` em `5d0249c` (merge do #133). O #131 entrou em `efb9f8a` e o #132 em `4ee3231`; nenhum arquivo de produção dos dois mudou depois. O #132 toca Ads e pedia a revisão do Security (`AGENTS.md` §2.6 e §3); o #131 liga o vídeo recompensado ao app e manda compras ao ledger pela loja. Os dois foram mergeados sem ela (reconciliação D-098). Esta é a revisão obrigatória, feita depois do merge.

| PR | Entrega | O que foi lido |
|---|---|---|
| #131 | M4-T10: Loja (`features/shop/*`), Perfil (`features/profile/*`), lobby com saldo, salas e atalhos (`features/lobby/*`), tema pelo `TableThemeScope`, fiação em `app/bootstrap.dart`, `limiar_app.dart`, `main.dart` | o diff inteiro (`git diff b5a6977 efb9f8a`, 28 arquivos). Também o que ele usa sem mudar: `core/auth/authed_rest_client.dart`, `auth_session.dart` (exceções do `accessToken`), `core/net/hub_client.dart` (`newCommandId`), `core/ads/rewarded_factory.dart`, `features/rewards/*`, `Api/ShopEndpoints.cs` e `Limiar.Persistence/ShopStore.cs` (`PurchaseAsync`: chave por usuário, replay, `ALREADY_OWNED`) |
| #132 | M4-T28: `core/ads/consent.dart` e `consent_gateway.dart` (UMP), `RewardedService` com consentimento antes da sessão, `AdRequest(nonPersonalizedAds:)`, `ad_units.dart` (prod recusa o bloco de teste), `check_ads_formats.sh`, `Info.plist` (ATT, `SKAdNetworkItems`), `AndroidManifest.xml` (`AD_ID`), `build.gradle.kts`, `Release.xcconfig`, `docs/release/formulario-de-dados.md`, `05` §4.6 | o diff inteiro (`git diff efb9f8a 4ee3231`, 27 arquivos). Também: `tools/check_release_defines.sh`, `.github/workflows/ci-mobile.yml`, a referência da API do UMP (`ConsentInformation.ConsentStatus`) |

**Critérios:** regras de ouro 1, 5, 10 e 12; `02` §3.3–3.4; `03` §3.7; `04` A4, A5 e A6; `05` §4.2 e §4.6; P-113, P-170, P-195, P-196, P-198, P-206..P-209.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **0** | — |
| Baixo | **3** | SEC-R131-01, SEC-R132-01, SEC-R132-02 |
| Info | **4** | SEC-R131-02, SEC-R132-03, SEC-R132-04, SEC-R128-04 |

| Item | Veredito |
|---|---|
| **#131 (M4-T10)** | **Aprovado.** O cliente não calcula saldo nem posse: manda só `sku` + chave de idempotência e mostra o número que o servidor devolve. A chave sai do CSPRNG, repete na falha de rede e o servidor a prende ao usuário. O achado (SEC-R131-01) é de robustez sob refresh sem rede e não mexe em fichas |
| **#132 (M4-T28)** | **Aprovado com condições de release.** O consentimento roda antes da sessão e de qualquer `initialize`/`load`; sem `canRequestAds` não há pedido; prod recusa o bloco de teste. Condições (A6, itens novos): a P-196 do lado do CI/release (M4-T30, M4-T16) e o consentimento provado em aparelho, com o texto do "personalizado" corrigido (SEC-R132-01) e o botão `Privacidade dos anúncios` (P-208, com SEC-R132-02) |
| **Autoridade (regra de ouro 1)** | **OK.** Preço, posse, saldo, equipado e salas vêm do servidor; nenhum `+`/`−` com saldo ou preço no app (teste novo) |
| **Ledger (regra de ouro 5)** | **OK.** Compra idempotente no servidor (`shop:{user}:{chave}`), replay devolve o desfecho gravado; nenhum caminho do app debita duas vezes (§2.2) |
| **Token e refresh** | **OK para a conta; falta tratar a falha** (SEC-R131-01): a exceção do refresh escapa da loja |
| **Consentimento (UMP/ATT)** | **OK no código; a promessa do texto é maior que o código** (SEC-R132-01): `obtained` não quer dizer "aceitou personalização" |
| **IDs de teste em prod** | **OK no app** (P-196 lado do app, `SEC_R121_02_*` invertidos e conferidos); **falta o lado do CI/release** (M4-T30, P-209 a/b) |
| **Escopo só Rewarded** | **OK.** Lista fechada de símbolos do UMP aprovada (§3.4); a guarda do script ainda não roda no CI (P-195 → M4-T30) |

**Veto:** nenhum. Nenhum caminho cria fichas, debita duas vezes, mostra saldo que o servidor não mandou, pede anúncio antes do consentimento ou sai em prod com bloco de teste.

## 2. #131: Loja, Perfil e lobby

### 2.1 Autoridade (regra de ouro 1)

| O que aparece na tela | De onde vem | Conferido |
|---|---|---|
| Saldo (lobby, loja, perfil) | `WalletStore`: último `balance` de `GET /api/wallet` ou da resposta `200` da compra. `set()` só guarda; nada soma nem subtrai | ✅ teste novo: servidor que devolve um saldo que **não** é `antes − preço` → o app mostra o do servidor |
| Preço, raridade, posse | `GET /api/shop/catalog` (`parseCatalog` com tipos estritos; fora do contrato → erro) | ✅ |
| "É seu" depois da compra | `_markOwned` só depois de `200` ou `409 ALREADY_OWNED` do servidor | ✅ cache da resposta, não decisão |
| Equipado | `didEquip` só depois do `204`; `403 NOT_OWNED` recarrega o catálogo do servidor | ✅ |
| Verso que os outros veem na mesa | `cardBackSku` do snapshot (servidor), não o `EquippedStore` | ✅ (`shop_two_clients_test.dart`) |
| Tema da mesa | só do jogador local (cores do shader), `TableThemeScope`; sku desconhecido cai no grafite | ✅ não vaza nada a ninguém |
| Salas | `GET /api/rooms`; o app não bloqueia sala por saldo (o servidor responde `INSUFFICIENT_BALANCE`/`INVALID_BUYIN`); a lista local é só reserva sem rede | ✅ |

O app **não** decide se o jogador "pode" comprar: o botão `COMPRAR` envia a intenção e o servidor responde `402`. Busca estática nova: nenhuma linha de `features/shop`, `features/profile` ou `features/lobby` faz conta com `balance`, `price` ou `inPlay` (`security_review_131_132_test.dart`; conferido por mutação: `_wallet.set(saldo − preço)` derruba 2 testes).

### 2.2 Idempotência da compra

- **A chave** (`newCommandId`): UUID v4 de 16 bytes do `Random.secure()`. O servidor só aceita UUID (`Guid.TryParse`) e grava `shop:{userId}:{chave}` no `chip_ledger` (`PurchaseKey`), então uma chave não colide com a de outra conta nem é "reservada" por outra pessoa.
- **Falha de rede** (`RestNetworkException`): a chave fica guardada por `sku` e a nova tentativa a repete. O servidor acha a chave e devolve `Purchased` com o saldo atual (`Replayed`), sem 2º débito. Coberto pelo teste do #131 e por um controle desta revisão.
- **Resposta do servidor (`402`, `409`, `4xx`/`5xx`)**: a chave é descartada. Se uma compra tivesse sido aplicada e a resposta fosse um erro (não acontece no `PurchaseAsync`: o commit é o último passo), a nova chave cairia em `409 ALREADY_OWNED`, porque a posse é única no servidor. Nenhum caminho debita duas vezes.
- **Chave nova com o app reaberto**: idem, `ALREADY_OWNED`; o saldo é relido no `load()` da loja.
- **Toque duplo**: `busySku` barra o 2º pedido (teste do #131).

### 2.3 Token e refresh

O `AuthedRestClient` (M4-T4) põe o `Bearer`, renova **uma** vez num `401` e repete **uma** vez. Para a compra, a repetição é segura (mesma chave). O que o #131 não trata: `AuthSession.accessToken()` lança `AuthException` (refresh sem rede, `server`, conta perdida, banida ou `guestLimit`), e a loja só pega `RestNetworkException`. Ver SEC-R131-01.

Nada de token em log: não há `print`/`debugPrint`/`log` em `features/shop`, `features/profile`, `features/lobby` nem em `core/ads`. Com `ACCESS_TOKEN` fixo (dev), o app não monta REST, loja nem vídeo (`rest == null`); o build `prod` ignora `ACCESS_TOKEN` (M3-T4).

### 2.4 O vídeo ficou alcançável

O #131 liga `createRewardedService` no `bootstrap.dart` e a tela de Recompensas no lobby. Até aqui nenhum build chegava ao vídeo (P-121 na revisão do #121); agora **todo build com conta guest chega**. Por isso as condições de release dos anúncios (P-113, P-196, consentimento) deixam de ser teóricas: valem para o primeiro build de loja. Teste novo: só a fábrica monta o `RewardedService` (com o UMP e o `rewardedAdUnitId` por flavor), e o `bootstrap` não injeta gateway nem consentimento.

## 3. #132: consentimento, IDs e escopo

### 3.1 Ordem e falha fechada

`RewardedService.watch()`: conta → ID do bloco → **`gather()` do UMP** → `POST /api/ads/session` → `MobileAds.initialize` (preguiçoso, no gateway) → `RewardedAd.load` → SSV → `show`. Conferido no código e nos testes do #132 (`consent_test.dart`: "ordem: consentimento → sessão no servidor → load").

| Caso | O que acontece | Conferido |
|---|---|---|
| `canRequestAds` falso | nenhum pedido ao servidor nem ao SDK de anúncios (`consentRequired`) | ✅ |
| o gateway do UMP lança | `AdConsentState.denied` (sem anúncio) | ✅ |
| `requestConsentInfoUpdate` sem rede ou sem resposta em 20 s | vale o `canRequestAds` guardado pelo SDK (recomendação do Google); 1ª vez sem rede = falso = sem anúncio | ✅ |
| erro de plataforma ao ler o estado | `denied` | ✅ |
| `consent_gateway.dart` | não inicializa nem carrega anúncio (teste do #132) | ✅ |
| região forçada de teste (`ADMOB_UMP_DEBUG_GEOGRAPHY`) | ignorada em prod (`umpDebugConfig`) | ✅ |
| `tagForUnderAgeOfConsent: false` | coerente com o app 18+ (`termos.md`) | ✅ |

### 3.2 Pedido não personalizado

`AdRequest(nonPersonalizedAds: !personalized)` é o **único** `AdRequest` do app, e `personalized` só é `true` com `canRequestAds` **e** `ConsentStatus.obtained` (teste novo trava os dois pontos). Para `notRequired` (Brasil, P-206), `required` e `unknown`, o pedido sai com `npa`. Isso está certo e é conservador.

O que **não** está certo é o significado de `obtained`: a referência do UMP diz "User consent obtained. **Personalized vs non-personalized undefined**". É "o jogador respondeu ao formulário", inclusive recusando. Ver SEC-R132-01.

### 3.3 IDs de teste em prod (P-196, SEC-R121-02)

| Barreira | Estado | Conferido |
|---|---|---|
| `rewardedAdUnitId` em prod devolve `null` para **qualquer** bloco do publisher `3940256099942544` (formato exato `ca-app-pub-\d{16}/\d{10}`) | ✅ feito (#132) | `SEC_R121_02_prod_recusa_*` invertido e verde |
| Android: `assembleRelease`/`bundleRelease`/`package*Release` com o ID de app de teste **falha** no Gradle | ✅ no código; não rodou num build real (P-209 c) | leitura + teste estático |
| iOS: `Release.xcconfig` tem o de teste e depois `#include? "AdMob.xcconfig"` (fora do git) | ✅ no código; **sem o arquivo, o release sai com o de teste em silêncio** | só o `--binary --release` pega (abaixo) |
| `check_release_defines.sh` exige `ADMOB_REWARDED_ANDROID`/`_IOS` e recusa o publisher de teste | ❌ falta (M4-T30, P-209 b) | — |
| o release roda `check_ads_formats.sh --binary <build> --release` | ❌ falta (M4-T30 no CI, M4-T16 no 1º build) | — |
| servidor com `Ads__AdMob__AdUnitIds__0`/`__1` reais | ❌ falta (P-113, PO) | — |

O `--binary --release` procura só o **ID de app** de teste no manifesto/`Info.plist`, não o bloco no snapshot Dart: o snapshot de prod carrega as constantes de teste (são do código de dev/staging), então essa busca daria falso positivo. A barreira do bloco é a do `rewardedAdUnitId`, que está certa.

### 3.4 Escopo só Rewarded

- `check_ads_formats.sh` (#132) ganhou os nomes da SEC-R121-01 no `FORBIDDEN` (`--source` e `--binary`), o canal de plataforma e o autoteste. Rodado nesta revisão: `--self-test` e `--source` ok (§7). **Ainda não roda no CI** (P-195 → M4-T30).
- **Lista fechada do UMP aprovada** (o cabeçalho de `security_review_121_test.dart` pedia isto): `ConsentInformation`, `ConsentRequestParameters`, `ConsentDebugSettings`, `ConsentForm`, `ConsentStatus`, `FormError`, `DebugGeography`, `PrivacyOptionsRequirementStatus`. Todos são do fluxo de consentimento; nenhum abre formato de anúncio, e o mesmo teste barra símbolo de anúncio no `consent_gateway.dart`.
- Observação para quem escrever teste de guarda: o `--source` varre `test/` e só isenta `ad_formats_test.dart` e `security_review_121_test.dart`. Um teste novo que cite um nome proibido derruba o script; o desta revisão não cita.

### 3.5 Permissões e privacidade nativas

| Item | Avaliação |
|---|---|
| `AD_ID` declarado e mantido (P-198) | ✅ coerente com o pedido personalizado; remover continua decisão do PO com o SEC |
| `NSUserTrackingUsageDescription` (PT-BR) e 50 `SKAdNetworkIdentifier` | ✅ o app não chama o ATT; sem a mensagem do IDFA no AdMob, o prompt não aparece e o SDK não recebe o IDFA (falha fechada do próprio iOS) |
| `formulario-de-dados.md` | ✅ bom ponto de partida; duas frases precisam de ajuste (SEC-R132-01 e SEC-R132-04) |

## 4. Findings

### SEC-R131-01 — Baixo — Uma `AuthException` da sessão escapa da loja e a deixa presa
- **Onde:** `ShopApi.purchase`/`equip`/`catalog` (só pegam `RestNetworkException`) e `ShopController.buy`/`equip`/`load`. O `AuthedRestClient` deixa subir as exceções do `AuthSession.accessToken()` ("sobem como são").
- **Cenário:** o access token vence (15 min) e o refresh fica sem rede (o app volta do fundo sem sinal), ou a sessão foi perdida/bloqueada. O jogador toca `COMPRAR`: a `AuthException(network)` sobe de `buy()`, que a tela chama com `unawaited` (erro sem dono). `busySku` nunca volta a `null`: **todo** toque de comprar ou equipar é ignorado em silêncio até o app ser reaberto (o `ShopController` vive o tempo do `LobbyFlow`). Na primeira abertura da loja nas mesmas condições, `load()` fica em `loading` para sempre, sem "tentar de novo".
- **Efeito:** experiência. Nenhuma ficha em jogo: o pedido não chegou ao servidor, e a chave da compra fica guardada (a próxima tentativa, se houvesse, seria a mesma compra).
- **Prova:** `SEC_R131_01_compra_com_refresh_sem_rede_deixa_a_loja_presa` e `SEC_R131_01_primeira_abertura_sem_refresh_fica_em_loading`; controle com `RestNetworkException`, que se recupera.
- **Correção (P-214, MOB):** tratar `AuthException` em `ShopApi` (ou no controller) como falha de rede (`network`/`server`/`rateLimited`: aviso de rede, chave mantida) ou de sessão (`invalidRefresh`/`accountBanned`/`guestLimit`: o `AuthGate` já mostra o aviso; a loja só libera o `busySku`), sempre com `busySku = null`. Inverter as asserções marcadas. Conferir o mesmo padrão em `RewardsApi` (fora do #131).

### SEC-R131-02 — Info — O `ShopController` decide "posse" localmente depois da resposta
- `_markOwned` vira o item em "seu" com a resposta `200`/`409 ALREADY_OWNED`, sem reler o catálogo. É cache da resposta do servidor, não cálculo, e o `403 NOT_OWNED` do equipar recarrega a posse. Fica registrado, sem pendência.

### SEC-R132-01 — Baixo — `ConsentStatus.obtained` não quer dizer "aceitou anúncio personalizado"
- **Onde:** `AdConsentState.personalized` (`canRequestAds && status == obtained`), `05` §4.6 (tabela "Regra do pedido": `obtained` → "pedido personalizado"; "personalizado só com consentimento dado") e `docs/release/formulario-de-dados.md` §1 ("Pedido personalizado só com consentimento dado").
- **Cenário:** um jogador na EEA abre o formulário do UMP e **recusa** (ou aceita só parte das finalidades). O status volta `obtained` ("Personalized vs non-personalized undefined", referência do UMP). O app manda `AdRequest()` **sem** `npa`.
- **Efeito:** o que decide a personalização nesse caso é o TC string (IAB TCF v2) que o UMP grava no aparelho e que o SDK do Google lê em todo pedido: com a recusa, o Google serve anúncio não personalizado ou limitado. Então o comportamento provavelmente está certo, mas **a garantia não é a do app**, e o texto que vai para a Política de Privacidade e para as lojas promete o que o código não faz sozinho.
- **Correção (P-214, MOB, texto; P-215, prova):**
  1. `05` §4.6 e `formulario-de-dados.md`: "com `obtained`, o pedido sai sem `npa` e a personalização segue a escolha gravada pelo UMP (TCF), que o SDK lê; nos demais estados, `npa`". Renomear `personalized` para algo como `npaOff` é opcional.
  2. Provar em aparelho (P-215): região EEA forçada, **recusar tudo** no formulário, e conferir no log do SDK/proxy que o pedido sai não personalizado (TC string sem as finalidades de anúncio personalizado).
  3. Alternativa mais rígida, se a prova falhar: ler `IABTCF_PurposeConsents` antes do pedido (pede pacote novo ou canal nativo; decisão `D-xxx`).

### SEC-R132-02 — Baixo — `privacyOptionsRequired()` não atualiza o consentimento na sessão
- **Onde:** `UmpConsentGateway.privacyOptionsRequired()` lê `getPrivacyOptionsRequirementStatus()` direto. O `requestConsentInfoUpdate` só roda dentro do `gather()`, isto é, no toque num vídeo.
- **Cenário:** jogador na EEA, app recém-aberto, vai direto ao Perfil (o botão da P-208, que a M4-T30 está fazendo). O Google só garante o requisito depois de `requestConsentInfoUpdate` na sessão; antes, o SDK pode devolver `unknown` (→ `false`) e o botão `Privacidade dos anúncios` não aparece até o jogador tocar num vídeo. A exigência do UMP é um ponto de entrada **permanente**.
- **Prova:** `SEC_R132_02_opcoes_de_privacidade_sem_atualizar_o_consentimento` (documenta, pela fonte; o comportamento do SDK só se prova em aparelho, P-215).
- **Correção (P-216, MOB, M4-T30 se couber):** o `privacyOptionsRequired()` (ou o Perfil, antes de perguntar) chama a atualização **sem** mostrar o formulário de consentimento; erro na atualização mantém o valor guardado. Inverter a asserção marcada.

### SEC-R132-03 — Info — O spec diz que o resultado do consentimento fica guardado; o código refaz o fluxo a cada vídeo
- `05` §4.6: "O resultado fica guardado enquanto `canRequestAds` for verdadeiro". O `watch()` chama `gather()` em todo toque (uma ida ao Google por vídeo, e o formulário só aparece se o Google exigir). É mais conservador que o spec; só o texto diverge. Entra no ajuste de texto da P-214.

### SEC-R132-04 — Info — "Quem nunca toca num vídeo não fala com o Google" não está provado no nível nativo
- **Onde:** `formulario-de-dados.md` §1 e `05` §4.6. No Dart é verdade (o `MobileAds.initialize` é preguiçoso e vem depois do UMP). Mas o SDK nativo é carregado com o app (no Android, por um `ContentProvider` de inicialização; no iOS, pelo framework), e o que ele faz antes do `initialize` depende da versão.
- **Correção (P-215, prova):** abrir o app sem tocar em vídeo e capturar o tráfego (proxy) e o log do SDK. Se houver chamada ao Google, avaliar as flags de atraso de inicialização do SDK (Android `meta-data` e iOS `Info.plist`) ou corrigir o texto. Não muda o veredito.

### SEC-R128-04 — Info — Encerramento da mesa suspensa sem leitura do ledger não pagina
- Achado ao escrever a linha do 4404 (P-202). Em `AuditClosedAsync`, se a leitura do ledger da mesa não responder (`WalletUnavailableException`), sai só um `LogCritical` **sem** EventId 4404, e o `integrity-watch.sh` (que procura `[4401]`, `[4402]`, `[4404]`) não acorda ninguém. A mesa já paginou na suspensão (4402), então há alguém olhando; mas a promessa "nenhuma ficha some sem alerta" não vale nessa janela.
- **Proposta (P-217, BE + SEC):** emitir o 4404 da mesa com o motivo "ledger não conferido no encerramento" (sem valor) ou tentar de novo fora do laço. Mudança de spec (A7.3) e de código: o SEC escreve a linha quando o Orquestrador puser numa task (a M4-T29 pode absorver, mesmo arquivo).

## 5. Spec (`04`)

- **A6, dois itens novos, desmarcados:** (1) build de prod sem ID de teste do AdMob e escopo só Rewarded no binário (P-196, P-113, P-195); (2) consentimento dos anúncios (P-170, P-206..P-208, P-214..P-216). O texto de cada um diz qual task ou pendência o fecha.
- **A7.3, linha do 4404 (P-202, SEC-R128-02):** o encerramento da mesa suspensa confere **sempre** o ledger e alerta `ledger final − Σ 4404 já dados na mesa`. A soma conta só os 4404 medidos no ledger da mesa (o da mesa no gatilho 2, `ledger − escrow`, e o de devolução pelo escrow recusada, cujo escrow fica para o crash recovery); o 4404 de assento sem escrow (fichas da mesa sem lastro, nunca debitadas) não entra, porque não mexeu no ledger. A abertura da A7 foi ajustada para o mesmo texto. **O código é da M4-T29**, que só o escreve depois desta linha na `main` (regra de ouro 9).
- **Changelog:** D-099.

## 6. Testes desta revisão

`mobile/test/security/security_review_131_132_test.dart`, 9 testes, todos verdes:

| Teste | O que prova |
|---|---|
| `SEC_R131_01_compra_com_refresh_sem_rede_deixa_a_loja_presa` | **documenta**: `busySku` preso, toques seguintes ignorados, nada no servidor (inverter na P-214) |
| `SEC_R131_01_primeira_abertura_sem_refresh_fica_em_loading` | **documenta**: `load()` lança e fica em `loading` (inverter na P-214) |
| controle `RestNetworkException` | a loja se recupera; a repetição usa a mesma chave; 1 débito |
| saldo do servidor | o app mostra o saldo devolvido mesmo que não seja `antes − preço` |
| corpo da compra | só `sku` e `idempotencyKey`; a chave é UUID v4; chaves diferentes por compra |
| sem conta com saldo/preço | busca estática em `features/shop`, `profile` e `lobby` (mutação conferida) |
| só a fábrica monta o `RewardedService` | o UMP e o ID por flavor não são pulados; o `bootstrap` não injeta gateway |
| `AdRequest` único | `nonPersonalizedAds: !personalized`, e `personalized` vem do consentimento |
| `SEC_R132_02_opcoes_de_privacidade_sem_atualizar_o_consentimento` | **documenta** (inverter na P-216) |

Nenhum código de produção foi alterado.

## 7. Evidência

Flutter 3.50.3 stable (a mesma das revisões anteriores), baixado neste ambiente para a revisão:

- `flutter analyze --fatal-infos --fatal-warnings`: `No issues found!`
- `flutter test` (a suíte inteira do app): `+925: All tests passed!` (916 da `main` + os 9 novos).
- Mutação: com `_wallet.set((_wallet.balance ?? 0) - item.price)` no lugar do saldo do servidor, 2 testes desta revisão falham (o do saldo e a busca estática).
- `tools/check_ads_formats.sh --self-test`: `self-test ok`; `--source`: `ok: só Rewarded no código` (com o teste novo em `test/`).
- `tools/check_release_defines.sh --self-test`: `self-test ok` (ainda sem os IDs do AdMob: M4-T30).
- Não rodou (sem Android SDK nem Xcode neste ambiente, como na P-173/P-207): build de release, `--binary`, Gradle e `#include?` reais, UMP e ATT em aparelho.

## 8. Pendências

| # | O quê | Dono | Onde |
|---|---|---|---|
| P-214 | SEC-R131-01 (exceção de auth na loja) + texto de SEC-R132-01 e SEC-R132-03 no `05` §4.6 e no `formulario-de-dados.md` | MOB | sem task (propor ao PO) |
| P-215 | provas em aparelho desta revisão: recusa no UMP → pedido não personalizado (SEC-R132-01); requisito das opções de privacidade numa abertura sem vídeo (SEC-R132-02); tráfego ao Google sem tocar em vídeo (SEC-R132-04) | PO (aparelho) + MOB | junto da P-207, gate M4 |
| P-216 | SEC-R132-02: atualizar o consentimento antes de ler o requisito das opções de privacidade | MOB | **M4-T30** se couber (mesmo botão da P-208); senão task nova |
| P-217 | SEC-R128-04: encerramento sem leitura do ledger sai sem 4404 | BE + SEC (`04` A7.3) | proposta: M4-T29 |
| P-205 | esta revisão | SEC | resolvida neste PR |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-20 | D-099 | Revisão pós-merge do #131 e do #132 (P-205): #131 aprovado, #132 aprovado com condições de release; SEC-R131-01..02, SEC-R132-01..04, SEC-R128-04; P-214..P-217; `04` A6 (itens da P-196 e do consentimento) e A7.3 (4404 de encerramento, P-202); testes `security_review_131_132_test.dart` | Security & Anti-Cheat |
