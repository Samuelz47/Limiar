# Revisão de segurança: #150 (guardas de release de Ads) e #151 (monitor da INV-02), pós-merge, e decisão da P-276

**Agente:** Security & Anti-Cheat · **Modelo:** Opus 5.6 · high · **Data:** 2026-12-22 · **Decisão:** D-117
**Base revisada:** `main` em `db85571`. O #150 entrou em `f0e7641` e o #151 em `d841c42`, os dois sem a revisão do Security que pediam (`AGENTS.md` §2.6: Ads e alerta do ledger). Esta é a revisão obrigatória, feita depois do merge, autorizada pelo PO (P-286). Nenhum script dos dois PRs mudou depois deles. Durante a revisão entraram o #155 (P-256, crash recovery) e o #156 (P-272 a P-274, consentimento e avisos); a branch foi posta sobre eles, revistos à parte em `m4-155-156-security-review.md`.

| PR | Entrega | O que foi lido |
|---|---|---|
| #150 | P-258: `check_release_defines.sh` e `check_ads_formats.sh` falham quando não conseguem ver | os dois scripts inteiros e o diff (4 arquivos). Também: `build.gradle.kts`, `consent_gateway.dart`, `admob_gateway.dart`, o código do `flutter_tools` 3.50.4 que lê os defines e o Dart do `google_mobile_ads` 9.3.0 |
| #151 | P-257: alerta pendente reenviado, aviso com a api fora, monitor no roteiro de deploy | `integrity-watch.sh` inteiro, o teste dele, o diff do `03` e do `infra/README.md`. Também: `AdminEndpoints.cs`, `docker-compose.yml` e o `Dockerfile` da api |

**Critérios:** regras de ouro 5, 6, 10 e 11; `03` §7; `04` A6 e A7; SEC-R135-01 e 02, SEC-R137-02 e 03.

## 1. Resumo

| Severidade | Quantidade | IDs |
|---|---|---|
| Crítico / Alto | **0** | — |
| Médio | **1** | SEC-R150-01 (a P-276, confirmada) |
| Baixo | **4** | SEC-R150-02, SEC-R150-03, SEC-R151-01, SEC-R151-02 |
| Info | **3** | SEC-R150-04, SEC-R151-03, SEC-R151-04 |

| PR | Veredito |
|---|---|
| **#150** | **Aprovado com condições de release.** SEC-R135-01 e 02 resolvidos: não achei forma de define do `flutter build` que passe sem ser lida, e o build ofuscado é recusado. A condição é a P-276: a guarda do binário reprova o app certo, então a evidência (d) do A6 só sai depois do ajuste especificado em §4 |
| **#151** | **Aprovado.** SEC-R137-02 e 03 resolvidos: o alerta recusado volta até a entrega, e a violação sai com a api fora do ar. Restam dois casos próximos que o PR não cobre: api que aceita a conexão e não responde, e webhook que redireciona. Recomendo corrigi-los (P-288) antes da evidência da P-190 |

**Veto:** nenhum. A P-286 fica resolvida e a P-276, decidida.

**Fora do escopo, mas bloqueia o release:** o app **não compila para Android com o Flutter estável de hoje** (§5, P-287).

**`AGENTS.md` §7.6:** os dois PRs foram feitos no Sonnet 5.6 · medium. **Nenhum conta como ocorrência.** O único Médio vem da lista de proibidos do #132 (M4-T28, anterior), e foi a própria sessão do #150 que o achou e avisou.

## 2. #150: guardas de release

### 2.1 Os pontos conferidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Alguma forma de define do `flutter build` ainda passa sem ser lida? | **Não achei.** `-D`, `--dart-defines`, `--DartDefines`, `.env`, UTF-16, `-P` com `dart-defines` em qualquer posição e `--extra-front-end-options` são recusados | leitura do `flutter_tools` 3.50.4; execução; mutações |
| O JSON é lido como o Flutter lê? | **Sim, ou recusado.** Chave repetida, escapada ou com `=`, valor que não é texto e arquivo com vírgula no nome são recusados | leitura; teste novo |
| `gradle.properties` ou variável de ambiente troca o define? | **Não, no Android.** O PR trata isso como condição de uso, mas o `flutter build` passa `-Pdart-defines` na linha de comando, que vence os dois | medido com o Gradle |
| O que o guarda não vê de fato | **Build fora do `flutter build`**: `./gradlew` direto (sem defines, o app sai em `dev`) e o Archive do Xcode (usa os defines do último comando `flutter`) | leitura |
| Recusa imprime token ou ID? | **Não** | teste novo, com as 10 formas recusadas |
| Build ofuscado ou máquina sem `strings`/`python3` | **Recusados** | snapshot do app com `--obfuscate`; autoteste |
| `--split-debug-info` sem ofuscar | **Os nomes continuam lá**: não atrapalha a guarda | snapshot do app |
| ID de app de teste no APK e no AAB | **OK.** O `--release` leu o manifesto dos dois pacotes reais | build real |
| Trava do Gradle (A6, letra (e)) | **Recusou** o `assembleRelease` sem `-PadmobAppId` | build real, na cópia adaptada (§5) |
| A guarda do binário aprova o app certo? | **Não** (SEC-R150-01) | build real |
| Dá para usar outro formato sem ela ver? | **Sim, por três caminhos** (SEC-R150-02 a 04) | execução; build real |

### 2.2 Findings

#### SEC-R150-01 — Médio — A guarda do binário reprova o app que só usa Rewarded (P-276)
- **Onde:** `tools/check_ads_formats.sh:26-27` (a lista) e `:106` (a busca no snapshot). A lista é do #132; o #150 não a mudou.
- **Confirmado num `flutter build apk` de verdade:** as mesmas 10 classes da P-276, nos três processadores, e também no AAB.
- **Impacto:** nenhum anúncio indevido passa por isto; a guarda erra para o lado seguro. Mas o release fica sem a evidência (d), e a saída mais fácil sob pressão é ignorar o vermelho, justo o que mostraria um intersticial de verdade. **Médio confirmado**, porque bloqueia um item do A6.
- **Correção:** §4 (P-276, MOB). Inverter `SEC_R150_01_*`.

#### SEC-R150-02 — Baixo — Anúncio pedido em Kotlin ou Swift passa nas duas buscas
- **Onde:** `check_ads_formats.sh:58` só procura 4 nomes na config nativa (`AdActivity`, `BannerAdView`, `GADBannerView`, `GADInterstitial`).
- **Cenário:** `InterstitialAd.load(…)` ou `AdView` no `MainActivity.kt`, ou `BannerView` num `.swift` (o SDK do iOS tirou o prefixo `GAD`). O `--binary` não olha o código nativo de propósito, porque o plugin leva todas as classes.
- **Impacto:** a promessa "só Rewarded" tem um buraco no lado nativo. Hoje o app não tem código assim; conferido, e um teste novo já vigia isso no CI.
- **Correção:** §4.3, item 4. Inverter `SEC_R150_02_*`.

#### SEC-R150-03 — Baixo — Formato pedido pelo canal do plugin não deixa nome de classe
- **Cenário:** dentro de um dos dois gateways, `instanceManager.channel.invokeMethod('loadInterstitialAd', …)`. O `--source` só procura o nome do canal, que o plugin já tem. Compilei um APK assim: a saída do `--binary` é **igual à do app limpo**.
- **Impacto:** com as 10 classes liberadas e nada no lugar, este APK sairia com `ok`. É preciso fechar junto com a P-276.
- **Correção:** §4: a busca passa a incluir os nomes dos métodos do canal. Inverter `SEC_R150_03_*`.

#### SEC-R150-04 — Info — Um nome proibido pode sumir da busca por causa do vizinho
- **Onde:** `check_ads_formats.sh:106` e `:111` (`grep -x`, linha inteira).
- **Cenário:** no snapshot os textos ficam colados, separados só pelo tamanho do próximo. Se o próximo texto é longo, esse byte pode ser legível, e o `strings` o junta ao nome. Medido no x64: `AppOpenAdLoadCallback` virou `AppOpenAdLoadCallbackR`, e a guarda não o viu.
- **Impacto:** na medição, sempre sobrou outra marca do mesmo formato, então nada escapou. Mas o resultado depende do texto vizinho, que muda a cada build. O mesmo acaso pode reprovar um app certo, no `RewardedAd`.
- **Correção:** §4.3, itens 1 e 2. Inverter `SEC_R150_04_*`.

## 3. #151: monitor da INV-02

### 3.1 Os pontos conferidos

| Ponto | Conclusão | Como foi conferido |
|---|---|---|
| Alerta recusado volta até a entrega, sem heartbeat | **OK** para `4xx`, `5xx`, canal fora e queda no meio do envio. **Não** para `3xx` (SEC-R151-02) | teste novo com o `curl` real; mutações |
| Violação no log sai com a api fora do ar | **OK** se a conexão falha. **Não** se a api aceita e não responde (SEC-R151-01) | teste novo; `wget` da imagem de produção |
| Algum estado avança sem o alerta guardado? | **Só com o disco cheio** (SEC-R151-03) | disco cheio de verdade; teste novo |
| A nota "contadores não lidos" acompanha o alerta pendente | **OK**; faltava teste | teste novo |
| A mesma violação pode sair duas vezes? | **Sim, e tudo bem.** Pelo log com a api fora e, quando ela volta, pelo contador | leitura |
| Pendente hostil ou corrompido | **Nada executa e nada do lixo sai da VPS** | teste do PR; leitura |
| URL ou host do webhook no log, no estado ou no `argv` | **Nenhum**, mesmo com o `curl` real falhando | teste novo |
| Roteiro de deploy | **A ordem está certa**, e o código 2 manda não trocar | leitura |
| `--wait` | **Espera a trava e roda**; se não consegue em 2 min, sai 2 | teste do PR; mutação |

### 3.2 Findings

#### SEC-R151-01 — Baixo — Api pendurada segura o alerta que a rodada já leu
- **Onde:** `infra/monitor/integrity-watch.sh:105` (leitura dos contadores sem prazo), antes do envio. A leitura já não tinha prazo; o #151 cobriu só a conexão recusada.
- **Cenário:** a violação sai no log e a api trava: aceita a conexão e não responde. O `wget` do Alpine (BusyBox), o mesmo da imagem, espera **15 min** (medido). Até lá o `4402` já lido não sai, e as rodadas seguintes saem 0 com "outra rodada em andamento".
- **Impacto:** alerta atrasado em cerca de 15 min, não perdido. A mesa já está suspensa pela A7. O heartbeat também para, então quem tiver `ALERT_HEARTBEAT_URL` percebe antes.
- **Correção (P-288, BE/infra):** prazo de até 10 s na leitura dos contadores, no host (`timeout 10`) e no `wget` (`-T 8`), e um prazo também no `docker compose logs`. Estourou, vale o caminho que já existe para a api fora do ar. Conferi que o `timeout 10` resolve e mantém o teste do script verde. Inverter `SEC_R151_01_*`.

#### SEC-R151-02 — Baixo — Webhook que redireciona conta como entregue
- **Onde:** `integrity-watch.sh:258`. O `curl -f` só falha a partir de `400` e não segue redirecionamento.
- **Cenário:** URL com `http://` que o serviço manda para `https://`, ou canal que mudou de endereço. O `curl` sai 0, o alerta sai da fila e o heartbeat volta. **Ninguém recebeu nada.**
- **Impacto:** alerta perdido no canal; fica só no log local. O teste em staging da P-190 mostraria uma URL errada desde o início, mas não uma que mude depois.
- **Correção (P-288):** só `2xx` é entrega. Com `-L --max-redirs 0` o `3xx` vira erro (conferido). Inverter `SEC_R151_02_*`.

#### SEC-R151-03 — Info — Com o disco cheio, o pendente é gravado vazio e o estado avança
- **Onde:** `integrity-watch.sh:213-220`: o bloco termina em `true`, então o erro de escrita não aparece. O `03` §7 diz que nesse caso o estado não avança.
- **Impacto:** o aviso ainda sai, como "alerta pendente ilegível", mas sem dizer qual era. O detalhe continua no log da api.
- **Mesma família, anterior ao #151:** com a pasta de estado só para leitura, toda rodada sai 0 com "outra rodada em andamento" e nada é conferido. Só o heartbeat mostra.
- **Correção (P-289, BE/infra):** conferir a escrita (reler o arquivo antes do `mv`) e sair 2 quando a trava não pode ser aberta. Inverter `SEC_R151_03_*`.

#### SEC-R151-04 — Info — Uma rodada sem `ALERT_WEBHOOK_URL` descarta o pendente
- **Cenário:** com um alerta pendente, o operador apaga a URL ruim do `.env` e põe a certa minutos depois. A rodada do meio registra no log local e tira o alerta da fila.
- **Impacto:** o canal novo não recebe o alerta. Quem está mexendo vê o aviso, e o conteúdo fica em `pending.sent` e no `ALERT_LOG`.
- **Correção (P-289):** sem webhook, registrar uma vez e **manter** o pendente. Inverter `SEC_R151_04_*`.

**Observação, sem pendência:** o passo 2 do deploy manda esperar as mesas fecharem, mas nenhuma rota diz quantas restam. Na prática, espere os 5 min inteiros antes do passo 3.

## 4. Decisão da P-276 (D-117)

### 4.1 A decisão
A busca no **binário** deixa de procurar as 10 classes que o plugin sempre leva e passa a procurar o que só existe quando um formato proibido é usado: **os métodos do canal que o carregam** e as classes que somem do snapshot quando ninguém as usa. A busca no **código** (`--source`) continua proibindo tudo o que proíbe hoje, inclusive as 10.

### 4.2 A evidência
**Por que as 10 ficam:** o plugin trata os eventos de todos os formatos num lugar só (`ad_instance_manager.dart`) e pergunta "é um `AdWithView`?", "é um `FluidAdManagerBannerAd`?". O compilador guarda esses nomes mesmo que ninguém crie o anúncio.

**Medição:** compilei o app e 16 variantes dele, cada uma usando uma coisa a mais, para arm64, arm32, x64 e a versão iOS do código Dart.

| O que a variante usa | Métodos do canal achados | Outras classes achadas |
|---|---|---|
| **App atual (só Rewarded)** | **nenhum** | **nenhuma** |
| Banner, com ou sem `AdWidget` | `loadBannerAd` | `BannerAd`, `BannerAdListener` |
| Banner do Ad Manager, com ou sem `AdWidget` | `loadAdManagerBannerAd` | `BannerAdListener` |
| Banner fluido | `loadFluidAd` | `AdWidget`, `BannerAdListener` |
| Intersticial | `loadInterstitialAd` | `InterstitialAd`, `InterstitialAdLoadCallback` |
| Intersticial do Ad Manager | `loadAdManagerInterstitialAd` | `AdManagerInterstitialAd`, `InterstitialAdLoadCallback` |
| Rewarded interstitial | `loadRewardedInterstitialAd` | `RewardedInterstitialAd`, `InterstitialAdLoadCallback` |
| App open | `loadAppOpenAd` | `AppOpenAd` |
| Nativo, por fábrica ou modelo | `loadNativeAd` | `NativeAd`, `NativeAdListener` |
| Preloader de intersticial, app open ou Rewarded | `MobileAds#startPreloading`, `MobileAds#pollAd` | `InterstitialAd`, `AppOpenAd` |
| Intersticial pelo canal, sem classe | `loadInterstitialAd` | nenhuma |
| Só o cálculo de tamanho de banner (não pede anúncio) | nenhum | nenhuma |

- As 10 classes aparecem **nas 17**: não distinguem nada, então liberá-las não perde detecção.
- Protótipo da regra: **aprovou** o app e **recusou as 15 variantes que pedem anúncio, nas 4 compilações** (60 de 60).
- Nos builds reais: aprovou o APK e o AAB do app; recusou o APK com intersticial e o APK que usa só o canal. **A guarda de hoje reprova os quatro**, sem distinguir o último do app limpo.
- O nome do método tem de chegar igual ao lado nativo, por isso resiste até ao `--obfuscate`.

### 4.3 Especificação do ajuste (`tools/check_ads_formats.sh`, MOB)

**Listas:**

| Nome | Conteúdo |
|---|---|
| `FORBIDDEN` | **não muda**; passa a valer só no `--source` |
| `CHANNEL_LOADS` (nova) | `loadBannerAd`, `loadAdManagerBannerAd`, `loadFluidAd`, `loadNativeAd`, `loadInterstitialAd`, `loadAdManagerInterstitialAd`, `loadRewardedInterstitialAd`, `loadAppOpenAd`, `MobileAds#startPreloading`, `MobileAds#pollAd` |
| `BIN_ANYWHERE` (nova) | `CHANNEL_LOADS` mais `AdManagerInterstitialAd`, `AppOpenAd`, `AdWidget`, `InterstitialAdPreloader`, `InterstitialAdLoadCallback`, `BannerAdListener`, `NativeAdListener` |
| `BIN_LINE` (nova) | `BannerAd`, `InterstitialAd`, `RewardedInterstitialAd`, `NativeAd` |

As 26 classes de hoje ficam assim: 10 liberadas; 4 em `BIN_LINE`; 7 em `BIN_ANYWHERE`; as outras 5 (`AppOpenAdPreloader`, `AppOpenAdLoadCallback`, `RewardedInterstitialAdLoadCallback`, `FluidAdWidget`, `AdManagerBannerAdListener`) contêm um nome de `BIN_ANYWHERE` e são achadas por ele.

**Comportamento:**
1. **`--binary`, busca:** em cada snapshot, é erro (código 1, com os nomes achados) qualquer texto que **contenha** um nome de `BIN_ANYWHERE`, ou que seja `^(BIN_LINE).{0,2}$`. Os até 2 caracteres a mais são o byte do vizinho (SEC-R150-04). Os 4 de `BIN_LINE` não podem ser buscados como trecho: fazem parte de nomes que o plugin sempre leva.
2. **`--binary`, controle positivo:** cada snapshot tem de ter **os dois**: `^RewardedAd.{0,2}$` (prova que os nomes de classe estão visíveis) e um texto que contenha `loadRewardedAd` (prova que os métodos do canal estão). Faltou um, erro com a mensagem de hoje.
3. **`--source`, Dart:** em `lib/**/*.dart`, **sem exceção para os gateways**, é erro `package:google_mobile_ads/src/`, a palavra `instanceManager` ou qualquer nome de `CHANNEL_LOADS`. `test/` fica fora desta regra.
4. **`--source`, nativo:** em `android/app/src` e `ios/Runner`, é erro `com.google.android.gms.ads` (menos a linha com `com.google.android.gms.ads.APPLICATION_ID`) e `GoogleMobileAds`. Pular os arquivos `GeneratedPluginRegistrant.*`, que o Flutter gera, e os binários (`grep -I`). A regra das 4 palavras de hoje continua.
5. **Nada mais muda:** `--release`, códigos de saída, argumentos e o CI ficam como estão. `RewardedAdPreloader` continua recusado, porque leva junto o código de intersticial e app open; usá-lo pede decisão nova.

**Casos do `--self-test`** (os casos atuais ficam; nos pacotes falsos que hoje têm só `RewardedAd`, acrescentar uma linha `loadRewardedAd`):

| Caso | Esperado |
|---|---|
| snapshot com `RewardedAd`, `loadRewardedAd` e as 10 classes liberadas | ok |
| idem mais **cada** nome de `CHANNEL_LOADS`, um por vez | erro |
| idem mais **cada** uma das 16 classes que continuam proibidas, uma por vez | erro |
| idem mais `AppOpenAdLoadCallbackR`, e mais `InterstitialAdR` (nome colado no vizinho) | erro nos dois |
| idem mais `NativeAdOptions` e `onRewardedInterstitialAdUserEarnedReward` (sempre no app) | ok |
| `RewardedAdR` no lugar de `RewardedAd` | ok |
| `RewardedAd` sem `loadRewardedAd`; `loadRewardedAd` sem `RewardedAd` (ofuscado) | erro nos dois |
| `--source`: gateway que importa `…/src/ad_instance_manager.dart`; `instanceManager`; `'loadInterstitialAd'` | erro nos três |
| `--source`: Kotlin com `import com.google.android.gms.ads.AdView`; Swift com `import GoogleMobileAds` | erro nos dois |
| `--source`: manifesto com `com.google.android.gms.ads.APPLICATION_ID`; `GeneratedPluginRegistrant.java` com `GoogleMobileAdsPlugin` | ok |

**Junto, na mesma task:** inverter `SEC_R150_01_*` a `SEC_R150_04_*`; acrescentar `loadRewardedAd` ao pacote de controle de `SEC_R135_02_*`; atualizar o cabeçalho do script; e, no item 15 de `docs/release/README.md`, tirar o aviso da P-276 e trocar a condição sobre `gradle.properties` por "só `flutter build`, nunca `./gradlew` nem o Archive do Xcode".

**Quando o `google_mobile_ads` subir de versão:** repetir a medição de §4.2, porque os nomes são os da 9.3.0.

### 4.4 O que a regra não pega
Código escrito para esconder o nome, por exemplo montar `loadInterstitialAd` em pedaços na execução. Isso é sabotagem, não engano: quem barra é a revisão de PR.

## 5. O app não compila para Android com o Flutter estável (P-287)

Achado ao tentar o build real. O CI usa o canal estável sem versão fixa, mas só roda `analyze` e `test`, então não vê.

- **Flutter 3.50.4** (o estável de hoje) recusa o projeto: Gradle 8.14, mínimo 9.3.1. Pulando essa checagem, falha em seguida no AGP 8.11.1.
- **Numa cópia** com as versões do modelo do Flutter 3.50.4 (Gradle 9.5.0, AGP 9.3.1, Kotlin 2.4.20) `kotlinOptions` trocado por `kotlin { compilerOptions }` e as opções `android.newDsl=false` e `android.builtInKotlin=false` do modelo, APK e AAB compilaram.
- **Impacto:** o 1º build de release (M4-T16) não sai como o repositório está. Não é falha de segurança; é **Médio** porque bloqueia o release e, com ele, as evidências (d) e (e) do A6.
- **Correção (P-287, MOB):** atualizar o projeto Android e compilar um APK no CI, para o próximo caso aparecer no PR.

## 6. Os testes dos PRs provam as correções?

42 mutações em cópias da árvore, contra os testes que já estavam na `main`.

| Alvo | Mutações | Pegas | As que escaparam |
|---|---|---|---|
| `check_release_defines.sh` | 15 | 12 | arquivo com vírgula que existe; recusa do `-D` que imprime o valor; `SERVER_URL` opcional (**equivalente**: o script falha logo depois) |
| `check_ads_formats.sh` | 12 | 7 | lista sem `AppOpenAd`; as outras 4 são **equivalentes** (outra conferência recusa o mesmo pacote) |
| `integrity-watch.sh` | 15 | 13 | erro do `curl` de volta no log; a nota "contadores não lidos" perdida no pendente |

**Sim, nas correções em si.** Das 5 brechas de teste, 4 estão cobertas pelos testes novos, e a da lista sem `AppOpenAd` entra no `--self-test` da P-276. O código da `main` está certo nas cinco.

## 7. Spec (`04`)

- **A6, build de produção:** segue **desmarcado**. A letra (b) e o controle positivo da (d) constam como conferidos; entram a decisão da P-276 e a P-287. O texto proposto no #150 foi corrigido: a condição sobre `gradle.properties` e variável de ambiente deu lugar à de usar só o `flutter build`.
- **A6, reação à INV-02:** segue **desmarcado** (falta a P-190). P-257 conferida; a P-288 é recomendada antes da evidência.
- **A7.4:** limites do monitor reescritos a partir do texto do #151, com os casos desta revisão.
- **Changelog:** D-117.

## 8. Testes desta revisão

| Arquivo | Testes | O que cobrem |
|---|---|---|
| `backend/tests/Limiar.Server.Tests/Security/Review151SecurityTests.cs` | 6 | `SEC_R151_01` a `04` (**documentam**); nota "contadores não lidos" no pendente; URL e host fora do log e do estado, com o `curl` real |
| `mobile/test/security/security_review_150_test.dart` | 9 | `SEC_R150_01` a `04` (**documentam**); código nativo e Dart do app sem pedido de anúncio por fora; arquivo com vírgula; recusas sem segredo |

Os 4 `SEC_R150_*` falham contra o protótipo de §4, e o `SEC_R151_01_*` e o `02_*` contra as correções sugeridas: servem para confirmar os `fix/`. Nenhum código de produção foi alterado.

## 9. Evidência

Executado neste ambiente, com .NET SDK 10.0.405, PostgreSQL 17 (Testcontainers), Flutter 3.50.4 e Android SDK 36:

- `dotnet build -c Release`: 0 avisos, 0 erros.
- `dotnet test -c Release`, tudo verde, já sobre o #155 e o #156: Server 783 (777 da `main` + 6), Engine 200, Persistence 87, Bots 86, Contracts 69, Simulator 14.
- `flutter analyze --fatal-infos --fatal-warnings`: `No issues found!`; `flutter test`: `+1001: All tests passed!` (992 da `main` + 9).
- `check_release_defines.sh --self-test`, `check_ads_formats.sh --self-test` e `--source`, `test-integrity-watch.sh`: ok.
- **Builds reais** na cópia de §5, com IDs fictícios: APK, AAB, APK com intersticial e APK só com o canal. Permissões do APK: as do SDK já documentadas (P-198), mais `WAKE_LOCK` e `FOREGROUND_SERVICE`, que não estão em `docs/release` e entram na conferência do manifesto da P-207.

**Não provado aqui:**
- **iOS:** nenhum IPA. A medição usou o código Dart compilado para iOS, mas num arquivo de Android; falta rodar a guarda num `App.framework/App` real.
- **Build do repositório como está:** não compila (P-287). As evidências (d) e (e) do A6 têm de sair do build oficial.
- **macOS:** o `bash` 3.2 e o `strings` de lá. Rodar os dois `--self-test` na máquina do build.
- **VPS:** `docker compose` real, webhook de verdade e o roteiro de deploy (P-190).

## 10. O que falta para a M4-T16, do lado do Security

A P-286 sai da lista. Restam:

| O quê | Quem | Item do A6 |
|---|---|---|
| **P-276** (ajuste especificado em §4) e **P-287** (projeto Android que compila) | MOB | build de produção |
| 1º build oficial, com a saída do `--binary`, dos `--self-test` e da trava do Gradle anexada (P-209 c) | MOB + PO | build de produção |
| IDs reais do AdMob, no app e no servidor (P-113) | PO | build de produção |
| Prova em aparelho (P-207, P-215), LGPD e mensagens do AdMob (P-206), Política (P-64, P-250) e textos da P-274 | PO + MOB | consentimento |
| Alerta disparado no staging (P-190), de preferência depois da P-288 | PO | reação à INV-02 |
| `smoke.sh` e `verify-roles.sh` no ambiente real; amostra dos logs; `DevAuth` e chave de produção | PO + SEC | TLS, `/admin`, papéis, logs, tokens |
| Conferir a evidência do SSV (LED-02, LED-03, assinatura e nonce) e marcar | SEC, na própria M4-T16 | SSV |

## 11. Pendências

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| P-276 | **decidida** (D-117): ajustar `check_ads_formats.sh` como em §4.3; cobre SEC-R150-01 a 04 | Médio | MOB | release (A6, build, letra (d)) |
| P-287 | O projeto Android não compila com o Flutter estável 3.50.4; atualizar Gradle, AGP e Kotlin e compilar um APK no CI | Médio | MOB (projeto) + BE (CI) | release (1º build, M4-T16) |
| P-288 | SEC-R151-01 e 02: prazo nas leituras do monitor; só `2xx` conta como entrega | Baixo | BE/infra | — (recomendada antes da P-190) |
| P-289 | SEC-R151-03 e 04: escrita do pendente conferida, trava que não abre sai 2, pendente mantido sem webhook; ajustar a frase do `03` §7 se o comportamento ficar outro | Info | BE/infra | — |
| P-286 | **resolvida neste PR** | — | — | — |
| P-257, P-258 | **conferidas pelo Security** | — | — | — |

A P-290 e a P-291 não foram usadas.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-22 | D-117 | Revisão pós-merge do #150 (aprovado com condições de release) e do #151 (aprovado), sem veto; decisão da P-276 com especificação do ajuste; SEC-R150-01..04 e SEC-R151-01..04; P-287..P-289; `04` A6 e A7.4; testes `Review151SecurityTests` e `security_review_150_test` | Security & Anti-Cheat |
