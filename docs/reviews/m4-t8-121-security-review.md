# Revisão de segurança: #121 (M4-T8, AdMob Rewarded), pós-merge

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.5 · medium · **Data:** 2026-12-20 · **Lote:** D-089 · **Pendência:** P-184 · **Decisão:** D-092
**Base revisada:** `main` em `b4d7ea6` (merge do #125). O #121 entrou na `main` em `a812192`, e o código de anúncios não mudou depois disso. O PR foi mergeado **sem** a revisão do Security, por decisão do Orquestrador (D-089): quem credita é só o servidor, e o SSV já tinha sido revisado na M4-T7. Esta é a revisão obrigatória de `AGENTS.md` §2.6 e §3 (PR que toca Ads), feita depois do merge.

| PR | Entrega | O que foi lido |
|---|---|---|
| #121 | M4-T8: `core/ads/*`, slots de vídeo de `features/rewards/*`, config nativa, `google_mobile_ads` 9.3.0, `tools/check_ads_formats.sh`, `05` §4.6 (D-085) | o diff inteiro (`git diff cd356d1 a812192`, 26 arquivos). Também o que o diff chama sem mudar: `Api/AdsEndpoints.cs`, `Ads/SsvVerifier.cs`, `Ads/AdsLog.cs`, `Persistence/AdsStore.cs` (`PgAdsStore`), `Auth/GuestAuthService.cs` (origem do `userId`), `core/auth/auth_session.dart`/`auth_tokens.dart`, `tools/check_release_defines.sh`, `.github/workflows/ci-mobile.yml`, `infra/limiar.caddy`, `infra/proxy/Caddyfile`, `appsettings.json` e as classes exportadas pelo `google_mobile_ads` 9.3.0 (pub cache) |

**Critérios:** regras de ouro 1, 5 e 10; `02` §3.3–3.4; `04` A4 e A5; DoD da M4-T8 (`06`); P-113, P-170 e P-172.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico | **0** | — |
| Alto | **0** | — |
| Médio | **0** | — |
| Baixo | **2** | SEC-R121-01, SEC-R121-02 |
| Info | **4** | SEC-R121-03, 04, 05, 06 |

| Item | Veredito |
|---|---|
| **#121 (M4-T8)** | **Aprovado com condições.** As condições valem para o **release**, não para a `main`: a tela de Recompensas ainda nem está ligada ao app (P-121), então hoje nenhum build alcança o vídeo. A condição C1 (SEC-R121-02, **P-196**) entra no A6 e na M4-T16 ao lado da P-113. A C2 (SEC-R121-01, **P-195**) é de ferramenta: o teste novo já fecha a brecha no CI |
| **Autoridade (regra de ouro 1)** | **OK.** O cliente não credita, não decide a recompensa e não soma saldo (§2) |
| **SSV** | **OK.** O `userId` e o `nonce` vêm do servidor e ficam presos um ao outro no crédito. O `nonce` é de uso único, e nada sensível vai para log (§3) |
| **IDs de anúncio** | **OK em dev/staging; falta fechar o caminho de prod** (SEC-R121-02) |
| **Escopo só Rewarded** | **OK no código de hoje; a guarda tinha brechas** (SEC-R121-01, fechada no CI por teste desta revisão) |
| **Permissões nativas** | **Mínimas.** O app só declara `INTERNET`. O que o SDK mescla no build vai para a M4-T28 (SEC-R121-05) |

**Veto:** nenhum. Nenhum caminho pelo cliente cria fichas, credita duas vezes, credita outra conta ou mostra saldo que o servidor não mandou.

## 2. Autoridade do servidor (regra de ouro 1, MOB-06)

- **O cliente não credita.** `RewardedService.watch()` devolve só o que aconteceu com o anúncio (`Completed`, `Abandoned`, `Refused`…). Não conhece saldo, valor nem slot. O `onUserEarnedReward` do SDK só liga `earned = true` no gateway (`admob_gateway.dart:74`), e o controller trata `RewardedCompleted` como gatilho para **consultar** o servidor (`rewards_controller.dart:233`).
- **O saldo vem só do servidor.** `RewardsController.balance` é `_status?.balance`. No vídeo, `_status` só muda para o `fresh` de `GET /api/rewards/status` (`_confirmVideo`). O aviso `+<amount>` usa o `ads.amount` do servidor, e nada é somado no cliente. Isso já é coberto pelos testes do #121 (`rewards_video_test.dart`: "onUserEarnedReward não muda o saldo", "o saldo mostrado nunca é somado no cliente").
- **O polling não gera crédito duplicado.** A consulta é só `GET` de status, que não escreve nada. O crédito único é garantido no servidor, que não depende do cliente: `UNIQUE (ad_transaction_id)`, `UNIQUE (idempotency_key = 'ad:{transaction_id}')`, `ad_sessions.used_at` com `FOR UPDATE` e `UNIQUE (user_id, reward_date, kind, slot)` com `CHECK (slot BETWEEN 1 AND 3)` (`AdsStore.cs`). Dois toques seguidos abrem uma sessão só (`_video != idle` no controller e `_running` no serviço). Mesmo que o cliente abrisse duas sessões, o servidor devolve o mesmo nonce aberto (`CreateSessionAsync`), e a segunda chamada do Google com ele volta `NonceUsed`.
- **A recompensa é decidida no servidor.** O valor é o `economy.json` (`Limits(economy).RewardAmount`), e o `reward_amount` do callback é ignorado. O slot é o menor livre do dia UTC no momento do crédito, e o `slot` da sessão é só prévia.

## 3. SSV (`02` §3.4, `04` A4)

### 3.1 `userId` e `customData = nonce`

| Campo | De onde vem no app | O que o servidor confere |
|---|---|---|
| `userId` | `AuthSession.userId` = `AuthTokens.userId`, que vem da resposta do `POST /api/auth/*` do servidor (`GuestAuthService.Tokens`: `userId.ToString()`, o mesmo `id` que vira o `sub` do JWT) | `Guid.TryParse(cb.UserId)` e, no crédito, `ad_sessions.user_id == claim.UserId`, senão `UserMismatch` (`AdsStore.cs`, passo 3) |
| `customData` | o `nonce` do `POST /api/ads/session` (JWT; `sub` → `user`) | formato `^n_[A-Za-z0-9_-]{1,30}$`; existe, é do mesmo usuário, não foi usado e não venceu (30 min) |

O `userId` é **preso ao nonce no servidor**, então o cliente não tem o que forjar. Se um cliente adulterado mandar outro `userId` ao SDK, o callback chega com `user_id` diferente do dono do nonce e volta `UserMismatch`, sem crédito. Um nonce também não credita outra conta: só a dona dele recebe. Os dois campos saem **assinados pelo Google** (ECDSA P-256, verificado antes de qualquer acesso ao banco), e o cliente não fala com o `GET /api/ads/admob/ssv`.

### 3.2 O nonce não é reaproveitável

- Ele é gerado no servidor com 16 bytes de CSPRNG (`PgAdsStore.NewNonce`).
- O crédito faz `SELECT … FOR UPDATE` na sessão e grava `used_at` na **mesma transação** do ledger. Com `used_at` preenchido, a resposta é `NonceUsed`.
- Um replay do mesmo `transaction_id` cai no `Duplicate` (checagem e `UNIQUE`). Um `transaction_id` novo com nonce já usado cai no `NonceUsed`.
- A reabertura de sessão reaproveita um nonce **ainda não usado** do mesmo usuário (meia-vida). Isso não cria crédito extra, mas pode fazer o jogador perder um (SEC-R121-03, Info).

### 3.3 Nada sensível em log ou URL

- **App:** `AdSessionOpen.toString()` omite o nonce, e há teste para isso. Não há `print`/`debugPrint`/`log` em `core/ads/` nem em `features/rewards/`. O nonce só vai ao SDK por `ServerSideVerificationOptions`.
- **Servidor:** `AdsLog` nunca grava a query nem a assinatura. Grava só o prefixo de 6 caracteres do nonce (`n_` + 4) e o `user_id`/`transaction_id` recortados em 64. A categoria `Microsoft.AspNetCore` está em `Warning`, então a URL de cada pedido não vai para o log.
- **Proxy:** não há access log no Caddy (`infra/proxy/Caddyfile`, `infra/limiar.caddy`).
- **URL:** o callback do Google é `GET` com `user_id` e `custom_data` na query, por desenho do AdMob. O nonce na URL não basta para creditar sem a assinatura do Google, e a assinatura só sai de um anúncio exibido para aquele `user_id`. Mais detalhes em SEC-R121-06.

## 4. IDs de anúncio (P-113, P-172)

| Build | Bloco Rewarded | ID do app | Situação |
|---|---|---|---|
| dev, staging | sempre o de teste do Google, mesmo que um `--dart-define` traga outro (`rewardedAdUnitId`, testado) | Android: teste (padrão do Gradle). iOS: teste (`Debug.xcconfig`) | ✅ |
| prod sem `--dart-define` | `null` → "Vídeos indisponíveis nesta versão", sem cair no de teste (falha fechada, testado) | Android: **teste** (padrão do Gradle sem `-PadmobAppId`). iOS: **teste** (`Release.xcconfig`) | ⚠️ SEC-R121-02 |
| prod com o bloco de **teste** no `--dart-define` | **aceito**: o formato `ca-app-pub-\d{16}/\d{10}` basta (`SEC_R121_02_prod_aceita_o_bloco_de_teste_do_google`) | — | ⚠️ SEC-R121-02 |

O `tools/check_release_defines.sh` não exige `ADMOB_REWARDED_ANDROID`/`_IOS` no release nem recusa o publisher de teste `3940256099942544`. Conferido: `check_release_defines.sh --release --dart-define=FLAVOR=prod --dart-define=ADMOB_REWARDED_ANDROID=ca-app-pub-3940256099942544/5224354917` passa. O `check_ads_formats.sh --binary --release`, que recusa o ID de app de teste, existe, mas não está ligado em lugar nenhum (P-172).

**Quanto isso pesa.** A barreira de verdade fica no servidor: com `Ads__AdMob__AdUnitIds` preenchido com os blocos reais (P-113), o callback de um bloco de teste volta `AD_UNIT` e não credita. O pior caso de um build de prod com ID de teste é **ficar sem receita e sem crédito** (o jogador assiste e o aviso fica em "pendente"). Isso não gera fichas. Com a lista **vazia**, que é o estado de hoje, o servidor de produção creditaria anúncio de teste. É a P-113, já condição de release. As duas pendências fecham juntas no A6.

## 5. Escopo fechado (regra de ouro 10)

**O código de hoje está limpo.** O único arquivo que importa `google_mobile_ads` é `core/ads/admob_gateway.dart`, e ele só usa `MobileAds.initialize`, `RewardedAd.load`/`show`, `AdRequest`, `FullScreenContentCallback`, `ServerSideVerificationOptions` e `RewardItem`. `tools/check_ads_formats.sh --self-test` e `--source` passam. A config nativa não declara activity ou view de banner/intersticial.

**A guarda tinha brechas** (SEC-R121-01). O `google_mobile_ads` 9.3.0 exporta caminhos para formatos proibidos cujos nomes não estão na lista do script nem do `ad_formats_test.dart`:

| Caminho | Por que escapa |
|---|---|
| `InterstitialAdPreloader.start(...)` / `pollAd(...)` | o tipo de retorno não precisa ser escrito (`final ad = await …pollAd(id); ad?.show()`), e `\bInterstitialAd\b` não casa com `InterstitialAdPreloader` |
| `AppOpenAdPreloader` | idem para o app open |
| `FluidAdManagerBannerAd` + `FluidAdWidget` | banner fluido, e `\bAdManagerBannerAd\b`/`\bAdWidget\b` não casam dentro do nome |
| `MethodChannel('plugins.flutter.io/google_mobile_ads')` | `loadBannerAd`/`loadInterstitialAd` direto no canal, sem classe nenhuma |

**Mitigação que já existia:** o teste que só deixa o gateway importar o SDK. Um banner precisaria de uma mudança visível no arquivo de anúncios, e esse arquivo passa pelo Security. Além disso, `tools/check_ads_formats.sh` **não roda no CI**: o `ci-mobile.yml` só chama o `check_release_defines.sh --self-test`. A guarda que roda é só o `ad_formats_test.dart`.

**O que esta revisão acrescenta** (`mobile/test/core/ads/security_review_121_test.dart`, roda no `flutter test` do CI):
- uma lista extra de nomes proibidos (preloaders, fluid, listeners e opções de banner/nativo);
- uma regra: ninguém usa o canal de plataforma do plugin;
- uma **lista fechada** dos símbolos do SDK que o gateway pode citar, de modo que um símbolo novo derruba o teste e pede revisão.

Conferido por mutação: com `InterstitialAdPreloader` e `BannerAdListener` acrescentados ao gateway, 2 testes falham.

**O que não é verificável** (P-172, mantida): "nenhuma classe de banner no binário". As classes do plugin e do SDK nativo vêm no pacote, e o app não as alcança. A busca no snapshot Dart some com `--obfuscate`. A garantia é a do código-fonte (teste no CI) mais a varredura do `libapp.so` de um build sem ofuscação.

## 6. Permissões nativas

| Plataforma | O que o #121 acrescentou | Avaliação |
|---|---|---|
| Android | só o `meta-data` `com.google.android.gms.ads.APPLICATION_ID`. Nenhum `uses-permission` novo: o manifesto do app continua só com `INTERNET`, e o manifesto do plugin também só declara `INTERNET` | ✅ mínimo. O SDK nativo (`play-services-ads`) **mescla no build**, pela documentação do Google, `ACCESS_NETWORK_STATE`, `com.google.android.gms.permission.AD_ID` e as `ACCESS_ADSERVICES_*` (Privacy Sandbox). O app não as declara e o cliente não as usa. Elas aparecem no formulário de dados da loja (SEC-R121-05 → M4-T28). Conferir no manifesto mesclado do primeiro build (`bundletool dump manifest`) |
| iOS | só `GADApplicationIdentifier` (`$(ADMOB_APP_ID)`) | ✅ nenhuma `NS*UsageDescription`. O ATT e o `SKAdNetworkItems` são decisão da M4-T28 (P-170) |

Testes novos: o manifesto principal só declara `INTERNET`, e o `Info.plist` não tem `NS*UsageDescription`. Uma permissão nova passa a pedir revisão.

## 7. Findings

### SEC-R121-01 — Baixo — A guarda de escopo não conhece preloaders, fluid nem o canal do plugin
- **Onde:** `tools/check_ads_formats.sh` (`FORBIDDEN`) e `mobile/test/core/ads/ad_formats_test.dart`. O script não roda no CI.
- **Risco:** um intersticial, um app open ou um banner fluido passaria pelas duas guardas (§5). A mitigação é o teste do import único, que obriga a mexer no gateway.
- **Feito nesta revisão:** a lista extra, o canal e a lista fechada no CI (`security_review_121_test.dart`).
- **Falta (P-195, MOB):**
  1. acrescentar os nomes ao `FORBIDDEN` do script e ao `--binary`, mais o nome do canal no `--source`;
  2. no `ci-mobile.yml`, rodar `tools/check_ads_formats.sh --self-test` e `--source`, com o gatilho de `paths` em `tools/check_ads_formats.sh`, `mobile/lib/core/ads/**`, `mobile/android/**` e `mobile/ios/Runner/**`.

  Cabe na M4-T28, que mexe nos mesmos arquivos, ou na P-172.

### SEC-R121-02 — Baixo (condição de release) — Um build de prod pode sair com ID de teste
- **Onde:** `ad_units.dart` (`rewardedAdUnitId` aceita o publisher de teste em prod), `ios/Flutter/Release.xcconfig` (ID de app de teste fixo, sem override fora do git), `android/app/build.gradle.kts` (cai no de teste sem `-PadmobAppId`) e `tools/check_release_defines.sh` (não confere os IDs do AdMob).
- **Risco:** um release sem receita e com crédito preso em "pendente" (§4). Com `AdUnitIds` vazio no servidor (P-113), o anúncio de teste em prod **credita**. Não cria fichas fora dos limites do dia (3 × 300, o mesmo que um anúncio real).
- **Correção (P-196):**
  1. `rewardedAdUnitId` em prod devolve `null` para o publisher `3940256099942544`;
  2. o `check_release_defines.sh` exige `ADMOB_REWARDED_ANDROID`/`_IOS` no release e recusa o publisher de teste;
  3. iOS: `#include? "AdMob.xcconfig"` (fora do git, como o `Signing.xcconfig`) no `Release.xcconfig`, ou o ID de app por build setting do CI;
  4. o release roda `check_ads_formats.sh --binary <build> --release` (P-172);
  5. inverter `SEC_R121_02_*`.

  O item do A6 ("binário de release sem ID de teste do AdMob, e `Ads__AdMob__AdUnitIds` com os 2 blocos reais") fica para o Security escrever no `04` **depois** do `fix/` da P-162 e da M4-T27, que são donas do `04` neste lote.

### SEC-R121-03 — Info — A reabertura reaproveita o nonce e pode custar um crédito
- **Onde:** `PgAdsStore.CreateSessionAsync` devolve a sessão aberta com pelo menos metade da vida. O intervalo entre vídeos conta a partir do último **crédito**.
- **Cenário:** o callback do vídeo A atrasa mais de 10 s e o app mostra "pendente". O jogador toca de novo antes de o callback chegar e recebe o **mesmo** nonce. Ele vê o vídeo B. Dos dois callbacks com o mesmo nonce, um credita e o outro volta `NonceUsed`. O jogador viu dois anúncios e ganhou uma recompensa.
- **Efeito:** a favor do servidor, porque nunca cria crédito. É experiência e economia, não segurança.
- **Opções (P-197, GD + BE):** marcar a sessão como "entregue ao anúncio" e recusar a reabertura dela com um código próprio; ou o app esperar a confirmação antes de liberar o próximo toque (hoje ele libera depois de 10 s).

### SEC-R121-04 — Info — "Vídeo confirmado" vale para qualquer subida de `usedToday`
- `_confirmVideo` confirma quando `ads.usedToday > baseline`. Um crédito de outro aparelho da mesma conta nesse intervalo aparece como "este vídeo". O número mostrado é do servidor, então não há fichas falsas. Fica só registrado, sem pendência.

### SEC-R121-05 — Info — O que o SDK leva e compartilha (entrada para a M4-T28)
- O manifesto mesclado ganha as permissões do SDK (§6), e o `user_id` do SSV (`users.id`, um UUID interno sem nome) vai para o Google em todo anúncio.
- As duas coisas entram no formulário de dados das lojas (Data safety / App Privacy) e no texto de privacidade da M4-T28 (P-170). Se a M4-T28 escolher anúncio **não personalizado**, a remoção do `AD_ID` (`tools:node="remove"`) passa pelo Security, porque muda o que o SDK coleta.
- Fica registrado como **P-198**.

### SEC-R121-06 — Info — O nonce viaja na URL do callback
- O `GET /api/ads/admob/ssv?...&custom_data=n_…&user_id=…` é o formato do Google. Hoje nada grava essa URL: não há access log no proxy, o ASP.NET está em `Warning` e o `AdsLog` grava só o prefixo.
- Um nonce vazado não credita sem a assinatura do Google, e a assinatura de um terceiro credita a **dona** do nonce, nunca quem o vazou. Ligar access log no `limiar.caddy` já é proibido pelo JWT na URL do WebSocket, e o comentário de lá cobre os dois casos.
- Não gera pendência.

## 8. Testes desta revisão

`mobile/test/core/ads/security_review_121_test.dart`, 8 testes, todos verdes:

| Teste | O que prova |
|---|---|
| SEC-R121-01 (3) | nenhum preloader, fluid ou listener de banner/nativo em `lib/`; nenhum uso do canal do plugin; o gateway só cita os 8 símbolos do Rewarded |
| `SEC_R121_02_prod_aceita_o_bloco_de_teste_do_google` | **documenta**: inverter na P-196 |
| `SEC_R121_02_release_xcconfig_sai_com_o_id_de_app_de_teste` | **documenta**: inverter na P-196 |
| prod sem `--dart-define` | falha fechada (`null`, nunca o de teste) |
| permissões (2) | o manifesto só com `INTERNET`; o `Info.plist` sem `NS*UsageDescription` |

`flutter analyze`: sem issues. `flutter test`: 839 testes verdes (§9). Esta revisão não mexe no backend: o SSV e o `PgAdsStore` já têm testes da M4-T7, e nenhum finding pede teste novo lá.

## 9. Evidência

- `flutter analyze` (Flutter 3.50.3 stable): `No issues found!`
- `flutter test`: `+839: All tests passed!` (a suíte inteira do app, com os 8 testes novos).
- `tools/check_ads_formats.sh --self-test`: `self-test ok`. `--source`: `ok: só Rewarded no código`.
- `tools/check_release_defines.sh --release --dart-define=FLAVOR=prod --dart-define=ADMOB_REWARDED_ANDROID=<bloco de teste>`: passa (SEC-R121-02).

## 10. Para a M4-T28 (mesmos arquivos de anúncio, vem depois)

1. **P-195:** a lista do `check_ads_formats.sh` e o script no CI.
2. **P-196:** `rewardedAdUnitId` recusa o publisher de teste em prod; inverter `SEC_R121_02_prod_*`.
3. **P-198:** o manifesto mesclado, o Data safety, o `user_id` enviado ao Google e uma eventual remoção do `AD_ID` revisada pelo Security.
4. Se o consentimento (UMP) entrar: o `ConsentInformation`/`ConsentForm` passam a ser símbolos permitidos no gateway (ou num arquivo novo de consentimento), e isso pede atualizar a lista fechada do `security_review_121_test.dart` **com revisão do Security**.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-20 | D-092 | Revisão pós-merge do #121 (P-184): aprovado com condições de release (P-196 com a P-113 no A6); SEC-R121-01..06; P-195..P-198; testes `security_review_121_test.dart` | Security & Anti-Cheat |
