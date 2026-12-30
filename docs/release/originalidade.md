# Revisão de originalidade (M4-T17)

Data: 2026-12-15. Escopo: `AGENTS.md` (topo e regra de ouro 12), textos de UI em `mobile/lib/**`, `docs/**`, `README`s, `art/`, `tools/`, assets (`mobile/assets/**`), shader e rascunho da ficha da loja (`ficha-da-loja.md`). Não é parecer jurídico.

## 1. Resultado

- **Nenhum nome, texto, arte ou asset cita programa de TV, série, emissora ou marca de terceiros nos textos do produto.** Varredura com `grep -rIn -i` (código, docs, tools, art, assets, exceto binários) por: poker, blackjack, vinte-e-um, texas, hold'em, cassino/casino, Vegas, jackpot, bingo, roleta, caça-níquel, "dinheiro real", marcas de operadores (bet365, Zynga, PokerStars), emissoras e programas (Netflix, Globo, SBT, "show do"), franquias (Pokémon, Mario, Nintendo, Disney, Marvel, Squid).
- **Achados menores (termos genéricos de jogo, sem marca), todos de baixo risco** (§2). Nenhum exige mudança antes da publicação; alguns merecem cuidado na loja.
- **Licenças** (§3 e §6, atualizadas em 2026-12-24): nenhuma dependência sem licença ou incompatível com app fechado. O registro comercial na Stability AI foi feito em 2026-12-24 (D-194). Abertas: P-548 e P-549 (avisos das bibliotecas nativas).
- **Pendência de nome** (INPI/jogos): ver `busca-de-marca.md`. É o ponto de maior risco.

## 2. Achados da varredura de termos (arquivo:linha)

| # | Onde | Texto | Avaliação | Ação |
|---|---|---|---|---|
| 1 | `mobile/assets/sfx/sources.json:10` e `tools/sfx-pipeline/sfx_manifest.json:27` | prompt do SFX do baralho: "…casino table" | Termo genérico, só em prompt interno (fora do bundle de textos do app). | Nenhuma. Opcional: trocar por "card table" se o manifesto for regerado. |
| 2 | `mobile/assets/sfx/sources.json:52,66,108`; `tools/sfx-pipeline/sfx_manifest.json:54,63,92` | prompts: "ceramic poker chip(s)" | "Poker chip" é o nome genérico do objeto. Só prompt interno. | Nenhuma. |
| 4 | `docs/02-economy-and-ads.md:22` | sala "High Roller" | Expressão comum, sem marca; mas o app usa "Alta" (`mobile/lib/features/lobby/rooms.dart:55`). Divergência de nome entre doc e app, não de originalidade. | Registrar como dívida de doc (o doc 02 vence: o Game Designer decide qual nome vale). |
| 5 | `docs/02-economy-and-ads.md:20` vs `mobile/lib/features/lobby/rooms.dart:40` | "Iniciante" (doc) × "Novato" (app) | Idem. | Idem. |
| 6 | `AGENTS.md:70` | UI menciona `Fold`, `Check/Call`, `Bet/Raise`, `all-in` | Vocabulário genérico de apostas em cartas; nos textos visíveis ao jogador em PT-BR o app usa "Puxar", "Parar", "Mostrar". Confirmar que os rótulos dos botões de aposta visíveis (`mobile/lib/features/table/widgets/action_bar.dart`, `bet_sheet.dart`) também estão em PT-BR original. | Verificar na revisão visual do gate de release. |
| 7 | `docs/01-game-design.md:5` | "regra de referência pública de um jogo de cartas de apostas… Nenhum texto do produto cita a origem da regra." | Correto e coerente com a regra 12. Regras de jogo em si não são protegidas, mas a **origem não pode aparecer** em loja, tutorial ou marketing. | Ficha da loja (`ficha-da-loja.md`) já evita qualquer comparação. |
| 8 | `art/PROMPTS-M3-T13.md:14` | "sem brilho de cassino" | Frase negativa de direção de arte. | Nenhuma. |
| 9 | `mobile/ios/Runner/Info.plist` | `CFBundleDisplayName` = "Limiar" | Nome do produto; sujeito ao resultado de `busca-de-marca.md`. | Se o nome mudar, atualizar. |

Cuidados editoriais para a loja e o marketing (regra 12): **não** usar "poker", "blackjack", "cassino", "aposta valendo dinheiro", "ganhe dinheiro", "jackpot" nem "como no programa X" em título, subtítulo, descrição, capturas de tela ou vídeos.

## 3. Assets: origem e licenças

Atualizado na M4-T32 (D-185, 2026-12-24). O detalhe de origem está em [`LICENSES.md`](../../mobile/assets/LICENSES.md).

| Asset | Origem | Licença e link | Uso comercial / atribuição | Pendência |
|---|---|---|---|---|
| Fontes Pixelify Sans e Silkscreen | Pastas `ofl/` do repositório `google/fonts` | [SIL OFL 1.1](https://openfontlicense.org/open-font-license-official-text/); textos em [`OFL-PixelifySans.txt`](../../mobile/assets/fonts/OFL-PixelifySans.txt) e [`OFL-Silkscreen.txt`](../../mobile/assets/fonts/OFL-Silkscreen.txt) | Sim (não vender a fonte isolada). Aviso de autoria e texto aparecem em Perfil → Licenças | — |
| Sprites gerados por IA (faces e versos da trilha A) | SDXL Base 1.0 + VAE `sdxl-vae-fp16-fix` + LoRA `nerijs/pixel-art-xl`; pós-processamento próprio | [CreativeML Open RAIL++-M](https://huggingface.co/stabilityai/stable-diffusion-xl-base-1.0/blob/main/LICENSE.md) (SDXL), [CreativeML Open RAIL-M](https://huggingface.co/spaces/CompVis/stable-diffusion-license/raw/main/license.txt) (LoRA, [card](https://huggingface.co/nerijs/pixel-art-xl)), [MIT](https://huggingface.co/madebyollin/sdxl-vae-fp16-fix) (VAE) | Sim; sem atribuição no app. As restrições de uso do Anexo A valem para as imagens ([`LICENSES.md`](../../mobile/assets/LICENSES.md)) | — |
| Ícone do app (`app_icon_*`, arte "Portal", D-296) | IA: gerada pelo PO no Codex (OpenAI), não no SDXL; recorte e redução por script | [Termos de Uso da OpenAI](https://openai.com/policies/row-terms-of-use/), em vigor desde 2026-01-01, consultados em 2026-12-29: entre o usuário e a OpenAI, o usuário é dono do resultado, na medida permitida pela lei, e a saída pode não ser única ([`LICENSES.md`](../../mobile/assets/LICENSES.md)) | Os termos não pedem atribuição na cláusula de propriedade | Sujeito ao nome final (`busca-de-marca.md`) |
| Arte da Clareira (cenários, avatares e ícones em `assets/clareira/`, D-299) | Desenhada por código no protótipo do PO, escrito com o Codex (OpenAI); sem modelo de imagem | Obra própria: [`LICENSES.md`](../../mobile/assets/LICENSES.md) | Sim; sem atribuição | — |
| Sprites desenhados por código (versos lisos, recompensas, `wordmark_limiar.png`) | Trilha B: scripts do PO; as luas das recompensas reaproveitam uma lua gerada por IA | Obra própria (sem licença de terceiros; a lua segue a linha dos sprites de IA): [`LICENSES.md`](../../mobile/assets/LICENSES.md) | Sim; sem atribuição | — |
| Pipeline externo de sprites (`cardgame_assets_pipeline`, fora do repositório) | Ferramenta; não é distribuída | Não é asset do app e não tem licença publicada ([`LICENSES.md`](../../mobile/assets/LICENSES.md)) | As saídas são do projeto | O PO confirma que o pipeline não embute código de terceiros nas saídas |
| SFX (15 `.ogg`) | Stable Audio 3 Small-SFX, GPU do PO | [Stability AI Community License](https://stability.ai/community-license-agreement) | Sim, **com registro comercial** e receita anual < US$ 1 milhão; sem NOTICE nem "Powered by Stability AI" (o modelo não é distribuído) | Registro feito pelo PO em 2026-12-24 (D-194), que guarda o print da confirmação |
| Shader `felt_waves.frag` | Código original (5 senos + 1 `atan`), sem referência a terceiros | Obra própria: [arquivo](../../mobile/shaders/felt_waves.frag) | Sim; sem atribuição | — |
| Dependências Flutter e .NET | pub.dev, SDK do Flutter e NuGet | MIT, BSD, Apache-2.0 e PostgreSQL, por pacote: [§6](#6-licenças-das-dependências-m4-t32) | Sim; as do app aparecem em Perfil → Licenças | — |
| SDKs nativos do app (AdMob/UMP, AndroidX, Kotlin, Tink) | Puxados pelos plugins | [Android SDK License](https://developer.android.com/studio/terms), [Apache-2.0](https://www.apache.org/licenses/LICENSE-2.0), [termos do AdMob](https://developers.google.com/admob/terms): [§6.3](#63-bibliotecas-nativas-fora-do-pubspeclock) | Sim | P-548, P-549; consentimento (UMP) em `README.md` |

**Autoria das imagens de IA:** a proteção por direito autoral é incerta no Brasil e nos EUA (pode não haver titularidade exclusiva). Não impede o uso, mas o Limiar pode não conseguir impedir cópia. Ponto para a revisão jurídica do PO.

## 4. Conferência dos nomes dos itens da loja (`docs/02` §4)

Foram lidos os 20 SKUs: Grafite, Néon Noturno, Cobre & Carvão, Aurora Austral, Liso, Losangos, Maré, Constelação, Eclipse, Vitral, Portal, Ouro Fosco, Raposa, Coruja, Gato de Óculos, Autômato, Lobo, Dragão de Papel, Astronauta, Fênix. São nomes comuns do português, sem marca de terceiros nem personagem protegido. "Dragão de Papel" e "Astronauta" são genéricos; nenhuma ação.

## 5. Pendências novas (para o `STATUS.md`, registradas pelo Orquestrador depois)

| # | O quê | Sev. | Dono | Bloqueia |
|---|---|---|---|---|
| 1 | Colidência do nome "Limiar" com INPI 942421230 (cl. 9) e 940006421 (cl. 28) e com o estúdio Limiar Studios (`busca-de-marca.md`) | Alta | PO + agente de PI | publicação |
| 2 | Consulta manual USPTO/EUIPO/WIPO e lojas no dia do envio | Média | PO | publicação |
| 3 | ~~Licença do LoRA `nerijs/pixel-art-xl`~~ resolvida em 2026-12-24: declarada como CreativeML Open RAIL-M (§3) | — | — | — |
| 4 | ~~Tela de "Licenças" no app~~ feita (P-65): Perfil → Licenças; o que falta é o item P-548 | — | — | — |
| 5 | Nomes de sala divergem entre `docs/02` (Iniciante/High Roller) e o app (Novato/Alta) | Baixa | Game Designer | nada |
| P-548 | **A tela de Licenças não mostra os avisos das bibliotecas nativas** (§6.2). Os AARs do AdMob e do UMP trazem `third_party_licenses.txt`, e AndroidX, Kotlin e Tink (Apache-2.0) entram no APK sem aparecer. Proposta: registrar esses textos no `LicenseRegistry` (como as fontes), gerados no build, sem pacote novo; fazer o mesmo no iOS com os avisos das bibliotecas de lá | Média | Mobile | publicação |
| P-549 | **Inventário das bibliotecas nativas incompleto** (§6.3): só as declaradas pelos plugins foram conferidas; as transitivas do Gradle e do iOS dependem de um build com Android SDK e Xcode. Proposta: gerar a lista no 1º build de release (`./gradlew :app:dependencies --configuration releaseRuntimeClasspath` e, no iOS, o `Package.resolved` do Swift Package Manager) e conferir as licenças antes do envio | Baixa | Mobile + PO (Mac) | publicação |

## 6. Licenças das dependências (M4-T32)

### 6.1 Resultado

- **Nenhuma dependência de `pubspec.lock` ou NuGet está sem licença ou tem licença incompatível com app fechado.** São MIT, BSD-2/3-Clause, Apache-2.0 e PostgreSQL; nenhuma exige abrir o código.
- **Os SDKs do Google (AdMob e UMP) são proprietários**, sob os termos do SDK e do AdMob. Permitem app fechado, mas não são software livre (§6.3).
- MIT, BSD e Apache pedem que o aviso de autoria e o texto da licença acompanhem o app distribuído. O servidor .NET não é distribuído (roda só na VPS), então não há tela nem arquivo de avisos a mostrar para ele. Se um dia a imagem Docker ou um binário for entregue a terceiros, os textos precisam ir junto.
- Fora das tabelas: o runtime .NET/ASP.NET Core 10 e a ferramenta `dotnet-ef` 10.0.16, ambos [MIT](https://github.com/dotnet/aspnetcore/blob/main/LICENSE.txt). As imagens de servidor (Postgres, borda) são infraestrutura, não vão no app.

### 6.2 Tela de Licenças do app

Conferida em `mobile/lib/features/profile/licenses_screen.dart` e no `NOTICES.Z` gerado pelo comando da §6.4:

- **Cobre:** as duas fontes OFL (registradas por `registerFontLicenses`, chamado no `main`) e tudo que o Flutter põe no `LicenseRegistry`, ou seja, os pacotes Dart e os componentes do motor (Skia, BoringSSL, FreeType, libjpeg-turbo etc.). A coluna "Na tela do app" mostra isso; "via `flutter`" são pacotes do SDK sem `LICENSE` próprio, cobertos pela entrada `flutter`.
- **Não cobre:** as bibliotecas nativas da §6.3, que o Flutter não lê. Pendência P-548. Nada foi mudado no código nesta task.
- A tela também lista pacotes só de teste. Mostrar a mais não é problema.

### 6.3 Bibliotecas nativas (fora do `pubspec.lock`)

**Android:** a lista completa e resolvida, com as transitivas, a versão e a licença de cada uma, é [`tools/android_release_libs.txt`](../../tools/android_release_libs.txt), conferida pelo CI contra o APK de release (P-677, P-549). Ela vale sobre a tabela abaixo, que é só um resumo das declaradas pelos plugins, sem repetir versões do Android. O `ads-mobile-sdk` **não está nessa lista, porque não vai no build** (P-669): o `google_mobile_ads` só o usa no lugar do `play-services-ads` com `--dart-define=USE_NEXT_GEN_SDK=true`, que o projeto não passa, e sem isso o plugin o exclui. Se um dia for ligado, a biblioteca entra na lista e a licença tem de ser conferida.

**iOS:** o build usa **Swift Package Manager, sem CocoaPods**. As versões são as resolvidas, transitivas inclusive, versionadas no [`Package.resolved`](../../mobile/ios/Runner.xcworkspace/xcshareddata/swiftpm/Package.resolved) e conferidas pelo `ci-ios` (P-549). Licença lida no podspec da mesma versão.

| Biblioteca | Versão (iOS) | Licença | Link | Plugin |
|---|---|---|---|---|
| `com.google.android.gms:play-services-ads` | ver a lista | Android SDK License (proprietária) | https://developer.android.com/studio/terms | `google_mobile_ads` |
| `com.google.android.libraries.ads.mobile.sdk:ads-mobile-sdk` | não vai no build (acima) | Android SDK License (proprietária) | https://developer.android.com/studio/terms | `google_mobile_ads` |
| `com.google.android.ump:user-messaging-platform` | ver a lista | Android SDK License (proprietária) | https://developer.android.com/studio/terms | `google_mobile_ads` |
| `GoogleMobileAds` (iOS) | 13.13.0 | Proprietária ("Copyright Google LLC"), termos do AdMob | https://developers.google.com/admob/terms | `google_mobile_ads` |
| `UserMessagingPlatform` (iOS) | 3.1.0 | Proprietária ("Copyright Google LLC"), termos do AdMob | https://developers.google.com/admob/terms | via o SDK acima |
| `androidx.core:core-ktx` | ver a lista | Apache-2.0 | https://www.apache.org/licenses/LICENSE-2.0 | `audioplayers_android` |
| `androidx.constraintlayout:constraintlayout` | ver a lista | Apache-2.0 | idem | `google_mobile_ads` |
| `androidx.lifecycle:lifecycle-process` | ver a lista | Apache-2.0 | idem | `google_mobile_ads` |
| `androidx.datastore:datastore` e `datastore-preferences` | ver a lista | Apache-2.0 | idem | `shared_preferences_android` |
| `androidx.preference:preference` | ver a lista | Apache-2.0 | idem | `shared_preferences_android` |
| `androidx.annotation:annotation` | ver a lista | Apache-2.0 | idem | `webview_flutter_android` |
| `androidx.webkit:webkit` | ver a lista | Apache-2.0 | idem | `webview_flutter_android` |
| `org.jetbrains.kotlin:kotlin-stdlib-jdk7` | ver a lista | Apache-2.0 | idem | `audioplayers_android` |
| `org.jetbrains.kotlinx:kotlinx-coroutines-core` e `-android` | ver a lista | Apache-2.0 | idem | `audioplayers_android` |
| `com.google.errorprone:error_prone_annotations` | ver a lista | Apache-2.0 | idem | `google_mobile_ads` |
| `com.google.crypto.tink:tink-android` | ver a lista | Apache-2.0 | idem | `flutter_secure_storage` |
| `com.android.billingclient:billing` | ver a lista | Android SDK License (proprietária) | https://developer.android.com/studio/terms | `in_app_purchase_android` |
| `com.google.android.gms:play-services-location` e `play-services-places-placereport` | ver a lista | Android SDK License (proprietária) | idem | via `billing` |
| `com.google.android.datatransport:transport-*` e `com.google.firebase:firebase-encoders*` | ver a lista | Apache-2.0 | https://www.apache.org/licenses/LICENSE-2.0 | via `billing` |

### 6.4 Como gerar de novo

Precisa de `flutter` (usado aqui: 3.50.4 estável), `dotnet` 10 e `python3` no PATH. Salve o script que vem logo abaixo do comando como `/tmp/licencas.py` e rode o comando **da raiz do repositório**, num só shell. O resultado sai em `/tmp/licencas.md`. Se aparecer `CONFERIR` ou `SEM LICENSE`, leia o pacote antes de publicar.

```bash
R=$(mktemp -d)                                     # fora do repositório
git archive HEAD mobile | tar x -C "$R"
(cd "$R/mobile" && flutter pub get --enforce-lockfile && flutter build bundle --target-platform=linux-x64) >&2
dotnet restore backend/Limiar.sln >&2
dotnet list backend/Limiar.sln package --include-transitive --format json > "$R/nuget.json"
dotnet publish backend/src/Limiar.Server/Limiar.Server.csproj -c Release -o "$R/pub" >&2
python3 /tmp/licencas.py "$R/pub/Limiar.Server.deps.json" "$R/nuget.json" "$R/mobile" > /tmp/licencas.md
```

<details>
<summary><code>licencas.py</code></summary>

```python
import glob, gzip, json, os, re, subprocess, sys, urllib.parse
NUGET = os.environ.get("NUGET_PACKAGES", os.path.expanduser("~/.nuget/packages"))
deps_json, nuget_json, app = sys.argv[1], sys.argv[2], sys.argv[3]

def spdx(t):
    s = re.sub(r"\s+", " ", t)
    if "Apache License" in s[:200]: return "Apache-2.0"
    if "Permission is hereby granted, free of charge" in s[:700]: return "MIT"
    if "Redistribution and use in source and binary forms" in s[:700]:
        return "BSD-3-Clause" if "Neither the name" in s else "BSD-2-Clause"
    return "**CONFERIR**"

# Flutter / Dart
cfg = json.load(open(f"{app}/.dart_tool/package_config.json"))
sdk = subprocess.check_output(["flutter", "--version", "--machine"], text=True)
sdk = json.loads(sdk[sdk.index("{"):])
pkgs = json.loads(subprocess.check_output(["dart", "pub", "deps", "--json"], cwd=app, text=True))["packages"]
pkgs = {p["name"]: p for p in pkgs}
seen, todo = set(), list(pkgs["limiar"]["directDependencies"])
while todo:
    n = todo.pop()
    if n in seen or n in ("flutter_test", "test_api"): continue
    seen.add(n); todo += pkgs[n].get("directDependencies", pkgs[n]["dependencies"])
notices = gzip.open(f"{app}/build/flutter_assets/NOTICES.Z").read().decode()
shown = {l for b in notices.split("\n" + "-" * 80 + "\n") for l in b.split("\n\n")[0].split("\n")}
rows = {True: [], False: []}
for p in cfg["packages"]:
    n = p["name"]
    if n == "limiar": continue
    u = p["rootUri"]
    d = urllib.parse.unquote(u[7:]) if u.startswith("file://") else os.path.normpath(f"{app}/.dart_tool/{u}")
    ver, src = pkgs[n]["version"], pkgs[n]["source"]
    f = f"{d}/LICENSE"
    if n == "sky_engine":
        lic, link = "várias, permissivas (componentes do motor)", "https://github.com/flutter/flutter/blob/stable/LICENSE"
    elif src == "sdk":
        root = d.split("/packages/")[0]
        lic, link, ver = spdx(open(f"{root}/LICENSE").read()) + " (SDK)", "https://github.com/flutter/flutter/blob/stable/LICENSE", sdk["frameworkVersion"]
    else:
        lic = spdx(open(f, errors="replace").read()) if os.path.exists(f) else "**SEM LICENSE**"
        link = f"https://pub.dev/packages/{n}/versions/{ver}"
    rows[n in seen].append((n, ver, lic, "sim" if n in shown else ("via `flutter`" if src == "sdk" else "não"), link))

def table(head, rs):
    print(f"\n| {' | '.join(head)} |\n|{'---|' * len(head)}")
    for r in sorted(rs, key=lambda r: r[0].lower()): print(f"| {' | '.join(r)} |")

H = ["Pacote", "Versão", "Licença", "Na tela do app", "Link"]
print(f"#### Flutter/Dart no app ({len(rows[True])})"); table(H, rows[True])
print(f"\n#### Flutter/Dart só de teste ou lint ({len(rows[False])})"); table(H, rows[False])

# .NET
ship = {k.lower() for k, v in json.load(open(deps_json))["libraries"].items() if v["type"] == "package"}
found = {}
for pr in json.load(open(nuget_json))["projects"]:
    for fw in pr.get("frameworks", []):
        for x in fw.get("topLevelPackages", []) + fw.get("transitivePackages", []):
            found.setdefault((x["id"], x["resolvedVersion"]), set()).add(os.path.basename(pr["path"])[7:-7])
net = {0: [], 1: [], 2: []}
for (i, v), prs in found.items():
    ns = open(glob.glob(f"{NUGET}/{i.lower()}/{v.lower()}/*.nuspec")[0], encoding="utf-8-sig").read()
    m = re.search(r'<license type="expression">(.*?)</license>', ns)
    if m: lic = m[1]
    elif i == "xunit.abstractions": lic = "Apache-2.0 (`licenseUrl` do pacote)"
    else: lic = "**CONFERIR**"
    k = 0 if f"{i}/{v}".lower() in ship else 1 if "Persistence" in prs else 2
    net[k].append((i, v, lic, f"https://www.nuget.org/packages/{i}/{v}"))
H = ["Pacote", "Versão", "Licença", "Link"]
for k, t in enumerate([".NET publicados com o servidor", ".NET de build (projeto `Persistence`: `dotnet ef`, analisadores; ou já no runtime do ASP.NET)", ".NET só de teste e ferramentas"]):
    print(f"\n#### {t} ({len(net[k])})"); table(H, net[k])
```

</details>

### 6.5 Relatório (2026-12-24)

Licença lida do `LICENSE` de cada pacote Dart e do campo `license` do `.nuspec` de cada pacote NuGet (`xunit.abstractions` só tem `licenseUrl`; o [texto](https://raw.githubusercontent.com/xunit/xunit/master/license.txt) é Apache-2.0). "No app" é o que as dependências de execução alcançam, sem passar por `flutter_test` e `test_api`; inclui pacotes usados só por build hooks, por cautela.
##### Flutter/Dart no app (96)

Cinco linhas (`in_app_purchase*` e `json_annotation`) entraram em 2026-12-25 com a M4-T40.

| Pacote | Versão | Licença | Na tela do app | Link |
|---|---|---|---|---|
| args | 2.7.0 | BSD-3-Clause | sim | https://pub.dev/packages/args/versions/2.7.0 |
| async | 2.13.1 | BSD-3-Clause | sim | https://pub.dev/packages/async/versions/2.13.1 |
| audioplayers | 6.8.1 | MIT | sim | https://pub.dev/packages/audioplayers/versions/6.8.1 |
| audioplayers_android | 5.3.0 | MIT | sim | https://pub.dev/packages/audioplayers_android/versions/5.3.0 |
| audioplayers_darwin | 6.5.0 | MIT | sim | https://pub.dev/packages/audioplayers_darwin/versions/6.5.0 |
| audioplayers_linux | 4.3.0 | MIT | sim | https://pub.dev/packages/audioplayers_linux/versions/4.3.0 |
| audioplayers_platform_interface | 7.2.0 | MIT | sim | https://pub.dev/packages/audioplayers_platform_interface/versions/7.2.0 |
| audioplayers_web | 5.3.0 | MIT | sim | https://pub.dev/packages/audioplayers_web/versions/5.3.0 |
| audioplayers_windows | 4.4.1 | MIT | sim | https://pub.dev/packages/audioplayers_windows/versions/4.4.1 |
| characters | 1.4.1 | BSD-3-Clause | sim | https://pub.dev/packages/characters/versions/1.4.1 |
| clock | 1.1.3 | Apache-2.0 | sim | https://pub.dev/packages/clock/versions/1.1.3 |
| code_assets | 2.2.0 | BSD-3-Clause | sim | https://pub.dev/packages/code_assets/versions/2.2.0 |
| collection | 1.19.1 | BSD-3-Clause | sim | https://pub.dev/packages/collection/versions/1.19.1 |
| crypto | 3.0.8 | BSD-3-Clause | sim | https://pub.dev/packages/crypto/versions/3.0.8 |
| cupertino_ui | 1.1.8 | BSD-3-Clause | sim | https://pub.dev/packages/cupertino_ui/versions/1.1.8 |
| ffi | 2.2.0 | BSD-3-Clause | sim | https://pub.dev/packages/ffi/versions/2.2.0 |
| ffi_leak_tracker | 0.1.2 | BSD-3-Clause | sim | https://pub.dev/packages/ffi_leak_tracker/versions/0.1.2 |
| file | 7.0.1 | BSD-3-Clause | sim | https://pub.dev/packages/file/versions/7.0.1 |
| fixnum | 1.1.1 | BSD-3-Clause | sim | https://pub.dev/packages/fixnum/versions/1.1.1 |
| flutter | 3.50.4 | BSD-3-Clause (SDK) | sim | https://github.com/flutter/flutter/blob/stable/LICENSE |
| flutter_localizations | 3.50.4 | BSD-3-Clause (SDK) | via `flutter` | https://github.com/flutter/flutter/blob/stable/LICENSE |
| flutter_riverpod | 3.5.0 | MIT | sim | https://pub.dev/packages/flutter_riverpod/versions/3.5.0 |
| flutter_secure_storage | 11.2.0 | BSD-3-Clause | sim | https://pub.dev/packages/flutter_secure_storage/versions/11.2.0 |
| flutter_secure_storage_darwin | 0.4.3 | BSD-3-Clause | sim | https://pub.dev/packages/flutter_secure_storage_darwin/versions/0.4.3 |
| flutter_secure_storage_linux | 3.0.3 | BSD-3-Clause | sim | https://pub.dev/packages/flutter_secure_storage_linux/versions/3.0.3 |
| flutter_secure_storage_platform_interface | 2.1.1 | BSD-3-Clause | sim | https://pub.dev/packages/flutter_secure_storage_platform_interface/versions/2.1.1 |
| flutter_secure_storage_web | 2.1.1 | BSD-3-Clause | sim | https://pub.dev/packages/flutter_secure_storage_web/versions/2.1.1 |
| flutter_secure_storage_windows | 4.2.2 | BSD-3-Clause | sim | https://pub.dev/packages/flutter_secure_storage_windows/versions/4.2.2 |
| flutter_web_plugins | 3.50.4 | BSD-3-Clause (SDK) | via `flutter` | https://github.com/flutter/flutter/blob/stable/LICENSE |
| google_mobile_ads | 9.3.0 | Apache-2.0 | sim | https://pub.dev/packages/google_mobile_ads/versions/9.3.0 |
| hooks | 2.2.0 | BSD-3-Clause | sim | https://pub.dev/packages/hooks/versions/2.2.0 |
| http | 1.6.0 | BSD-3-Clause | sim | https://pub.dev/packages/http/versions/1.6.0 |
| http_parser | 4.1.2 | BSD-3-Clause | sim | https://pub.dev/packages/http_parser/versions/4.1.2 |
| in_app_purchase | 3.3.2 | BSD-3-Clause | sim | https://pub.dev/packages/in_app_purchase/versions/3.3.2 |
| in_app_purchase_android | 0.5.5 | BSD-3-Clause | sim | https://pub.dev/packages/in_app_purchase_android/versions/0.5.5 |
| in_app_purchase_platform_interface | 1.4.1 | BSD-3-Clause | sim | https://pub.dev/packages/in_app_purchase_platform_interface/versions/1.4.1 |
| in_app_purchase_storekit | 0.4.17+1 | BSD-3-Clause | sim | https://pub.dev/packages/in_app_purchase_storekit/versions/0.4.17+1 |
| intl | 0.20.3 | BSD-3-Clause | sim | https://pub.dev/packages/intl/versions/0.20.3 |
| jni | 1.2.1 | BSD-3-Clause | sim | https://pub.dev/packages/jni/versions/1.2.1 |
| jni_flutter | 1.1.0 | BSD-3-Clause | sim | https://pub.dev/packages/jni_flutter/versions/1.1.0 |
| jni_util | 1.0.0 | BSD-3-Clause | sim | https://pub.dev/packages/jni_util/versions/1.0.0 |
| json_annotation | 4.12.0 | BSD-3-Clause | sim | https://pub.dev/packages/json_annotation/versions/4.12.0 |
| listen | 1.0.1 | BSD-3-Clause | sim | https://pub.dev/packages/listen/versions/1.0.1 |
| logging | 1.3.0 | BSD-3-Clause | sim | https://pub.dev/packages/logging/versions/1.3.0 |
| material_color_utilities | 0.13.0 | Apache-2.0 | sim | https://pub.dev/packages/material_color_utilities/versions/0.13.0 |
| material_ui | 1.13.0 | BSD-3-Clause | sim | https://pub.dev/packages/material_ui/versions/1.13.0 |
| message_pack_dart | 2.0.1 | MIT | sim | https://pub.dev/packages/message_pack_dart/versions/2.0.1 |
| meta | 1.19.0 | BSD-3-Clause | sim | https://pub.dev/packages/meta/versions/1.19.0 |
| objective_c | 9.6.4 | BSD-3-Clause | sim | https://pub.dev/packages/objective_c/versions/9.6.4 |
| package_config | 3.0.0 | BSD-3-Clause | sim | https://pub.dev/packages/package_config/versions/3.0.0 |
| path | 1.9.1 | BSD-3-Clause | sim | https://pub.dev/packages/path/versions/1.9.1 |
| path_provider | 2.1.6 | BSD-3-Clause | sim | https://pub.dev/packages/path_provider/versions/2.1.6 |
| path_provider_android | 2.3.1 | BSD-3-Clause | sim | https://pub.dev/packages/path_provider_android/versions/2.3.1 |
| path_provider_foundation | 2.6.0 | BSD-3-Clause | sim | https://pub.dev/packages/path_provider_foundation/versions/2.6.0 |
| path_provider_linux | 2.2.2 | BSD-3-Clause | sim | https://pub.dev/packages/path_provider_linux/versions/2.2.2 |
| path_provider_platform_interface | 2.1.3 | BSD-3-Clause | sim | https://pub.dev/packages/path_provider_platform_interface/versions/2.1.3 |
| path_provider_windows | 2.3.0 | BSD-3-Clause | sim | https://pub.dev/packages/path_provider_windows/versions/2.3.0 |
| platform | 3.2.0 | BSD-3-Clause | sim | https://pub.dev/packages/platform/versions/3.2.0 |
| plugin_platform_interface | 2.1.8 | BSD-3-Clause | sim | https://pub.dev/packages/plugin_platform_interface/versions/2.1.8 |
| pool | 1.5.3 | BSD-3-Clause | sim | https://pub.dev/packages/pool/versions/1.5.3 |
| pub_semver | 2.2.1 | BSD-3-Clause | sim | https://pub.dev/packages/pub_semver/versions/2.2.1 |
| record_use | 1.1.1 | BSD-3-Clause | sim | https://pub.dev/packages/record_use/versions/1.1.1 |
| riverpod | 3.5.0 | MIT | sim | https://pub.dev/packages/riverpod/versions/3.5.0 |
| shared_preferences | 2.5.6 | BSD-3-Clause | sim | https://pub.dev/packages/shared_preferences/versions/2.5.6 |
| shared_preferences_android | 2.5.5 | BSD-3-Clause | sim | https://pub.dev/packages/shared_preferences_android/versions/2.5.5 |
| shared_preferences_foundation | 2.6.2 | BSD-3-Clause | sim | https://pub.dev/packages/shared_preferences_foundation/versions/2.6.2 |
| shared_preferences_linux | 2.4.1 | BSD-3-Clause | sim | https://pub.dev/packages/shared_preferences_linux/versions/2.4.1 |
| shared_preferences_platform_interface | 2.4.2 | BSD-3-Clause | sim | https://pub.dev/packages/shared_preferences_platform_interface/versions/2.4.2 |
| shared_preferences_web | 2.4.3 | BSD-3-Clause | sim | https://pub.dev/packages/shared_preferences_web/versions/2.4.3 |
| shared_preferences_windows | 2.4.1 | BSD-3-Clause | sim | https://pub.dev/packages/shared_preferences_windows/versions/2.4.1 |
| shelf | 1.4.3 | BSD-3-Clause | sim | https://pub.dev/packages/shelf/versions/1.4.3 |
| signalr_netcore | 1.4.4 | MIT | sim | https://pub.dev/packages/signalr_netcore/versions/1.4.4 |
| sky_engine | 0.0.0 | várias, permissivas (componentes do motor) | via `flutter` | https://github.com/flutter/flutter/blob/stable/LICENSE |
| source_span | 1.10.2 | BSD-3-Clause | sim | https://pub.dev/packages/source_span/versions/1.10.2 |
| sse | 4.2.0 | BSD-3-Clause | sim | https://pub.dev/packages/sse/versions/4.2.0 |
| sse_channel | 0.1.1 | MIT | sim | https://pub.dev/packages/sse_channel/versions/0.1.1 |
| stack_trace | 1.12.2 | BSD-3-Clause | sim | https://pub.dev/packages/stack_trace/versions/1.12.2 |
| state_notifier | 1.0.0 | MIT | sim | https://pub.dev/packages/state_notifier/versions/1.0.0 |
| stream_channel | 2.1.4 | BSD-3-Clause | sim | https://pub.dev/packages/stream_channel/versions/2.1.4 |
| string_scanner | 1.4.1 | BSD-3-Clause | sim | https://pub.dev/packages/string_scanner/versions/1.4.1 |
| synchronized | 3.6.1+2 | MIT | sim | https://pub.dev/packages/synchronized/versions/3.6.1+2 |
| term_glyph | 1.2.2 | BSD-3-Clause | sim | https://pub.dev/packages/term_glyph/versions/1.2.2 |
| tuple | 2.0.2 | BSD-2-Clause | sim | https://pub.dev/packages/tuple/versions/2.0.2 |
| typed_data | 1.4.0 | BSD-3-Clause | sim | https://pub.dev/packages/typed_data/versions/1.4.0 |
| uuid | 4.7.0 | MIT | sim | https://pub.dev/packages/uuid/versions/4.7.0 |
| vector_math | 2.4.4 | BSD-3-Clause | sim | https://pub.dev/packages/vector_math/versions/2.4.4 |
| web | 1.1.2 | BSD-3-Clause | sim | https://pub.dev/packages/web/versions/1.1.2 |
| web_socket | 1.0.1 | BSD-3-Clause | sim | https://pub.dev/packages/web_socket/versions/1.0.1 |
| web_socket_channel | 3.0.3 | BSD-3-Clause | sim | https://pub.dev/packages/web_socket_channel/versions/3.0.3 |
| webview_flutter | 4.14.1 | BSD-3-Clause | sim | https://pub.dev/packages/webview_flutter/versions/4.14.1 |
| webview_flutter_android | 4.14.1 | BSD-3-Clause | sim | https://pub.dev/packages/webview_flutter_android/versions/4.14.1 |
| webview_flutter_platform_interface | 2.15.1 | BSD-3-Clause | sim | https://pub.dev/packages/webview_flutter_platform_interface/versions/2.15.1 |
| webview_flutter_wkwebview | 3.27.2 | BSD-3-Clause | sim | https://pub.dev/packages/webview_flutter_wkwebview/versions/3.27.2 |
| win32 | 6.4.0 | BSD-3-Clause | sim | https://pub.dev/packages/win32/versions/6.4.0 |
| xdg_directories | 1.1.0 | BSD-3-Clause | sim | https://pub.dev/packages/xdg_directories/versions/1.1.0 |
| yaml | 3.1.4 | MIT | sim | https://pub.dev/packages/yaml/versions/3.1.4 |

##### Flutter/Dart só de teste ou lint (11)

| Pacote | Versão | Licença | Na tela do app | Link |
|---|---|---|---|---|
| boolean_selector | 2.1.2 | BSD-3-Clause | sim | https://pub.dev/packages/boolean_selector/versions/2.1.2 |
| fake_async | 1.3.3 | Apache-2.0 | sim | https://pub.dev/packages/fake_async/versions/1.3.3 |
| flutter_lints | 5.0.0 | BSD-3-Clause | sim | https://pub.dev/packages/flutter_lints/versions/5.0.0 |
| flutter_test | 3.50.4 | BSD-3-Clause (SDK) | via `flutter` | https://github.com/flutter/flutter/blob/stable/LICENSE |
| leak_tracker | 11.0.2 | BSD-3-Clause | sim | https://pub.dev/packages/leak_tracker/versions/11.0.2 |
| leak_tracker_flutter_testing | 3.0.10 | BSD-3-Clause | sim | https://pub.dev/packages/leak_tracker_flutter_testing/versions/3.0.10 |
| leak_tracker_testing | 3.0.2 | BSD-3-Clause | sim | https://pub.dev/packages/leak_tracker_testing/versions/3.0.2 |
| lints | 5.1.1 | BSD-3-Clause | sim | https://pub.dev/packages/lints/versions/5.1.1 |
| matcher | 0.12.20 | BSD-3-Clause | sim | https://pub.dev/packages/matcher/versions/0.12.20 |
| test_api | 0.7.14 | BSD-3-Clause | sim | https://pub.dev/packages/test_api/versions/0.7.14 |
| vm_service | 15.4.0 | BSD-3-Clause | sim | https://pub.dev/packages/vm_service/versions/15.4.0 |

##### .NET publicados com o servidor (13)

| Pacote | Versão | Licença | Link |
|---|---|---|---|
| Microsoft.AspNetCore.Authentication.JwtBearer | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.Authentication.JwtBearer/10.0.0 |
| Microsoft.EntityFrameworkCore | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.EntityFrameworkCore/10.0.16 |
| Microsoft.EntityFrameworkCore.Abstractions | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.EntityFrameworkCore.Abstractions/10.0.16 |
| Microsoft.EntityFrameworkCore.Relational | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.EntityFrameworkCore.Relational/10.0.16 |
| Microsoft.IdentityModel.Abstractions | 8.0.1 | MIT | https://www.nuget.org/packages/Microsoft.IdentityModel.Abstractions/8.0.1 |
| Microsoft.IdentityModel.JsonWebTokens | 8.0.1 | MIT | https://www.nuget.org/packages/Microsoft.IdentityModel.JsonWebTokens/8.0.1 |
| Microsoft.IdentityModel.Logging | 8.0.1 | MIT | https://www.nuget.org/packages/Microsoft.IdentityModel.Logging/8.0.1 |
| Microsoft.IdentityModel.Protocols | 8.0.1 | MIT | https://www.nuget.org/packages/Microsoft.IdentityModel.Protocols/8.0.1 |
| Microsoft.IdentityModel.Protocols.OpenIdConnect | 8.0.1 | MIT | https://www.nuget.org/packages/Microsoft.IdentityModel.Protocols.OpenIdConnect/8.0.1 |
| Microsoft.IdentityModel.Tokens | 8.0.1 | MIT | https://www.nuget.org/packages/Microsoft.IdentityModel.Tokens/8.0.1 |
| Npgsql | 10.0.4 | PostgreSQL | https://www.nuget.org/packages/Npgsql/10.0.4 |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL | https://www.nuget.org/packages/Npgsql.EntityFrameworkCore.PostgreSQL/10.0.4 |
| System.IdentityModel.Tokens.Jwt | 8.0.1 | MIT | https://www.nuget.org/packages/System.IdentityModel.Tokens.Jwt/8.0.1 |

##### .NET de build (projeto `Persistence`: `dotnet ef`, analisadores; ou já no runtime do ASP.NET) (30)

| Pacote | Versão | Licença | Link |
|---|---|---|---|
| Humanizer.Core | 2.14.1 | MIT | https://www.nuget.org/packages/Humanizer.Core/2.14.1 |
| Microsoft.Build.Framework | 18.0.2 | MIT | https://www.nuget.org/packages/Microsoft.Build.Framework/18.0.2 |
| Microsoft.CodeAnalysis.Analyzers | 3.11.0 | MIT | https://www.nuget.org/packages/Microsoft.CodeAnalysis.Analyzers/3.11.0 |
| Microsoft.CodeAnalysis.Common | 5.0.0 | MIT | https://www.nuget.org/packages/Microsoft.CodeAnalysis.Common/5.0.0 |
| Microsoft.CodeAnalysis.CSharp | 5.0.0 | MIT | https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp/5.0.0 |
| Microsoft.CodeAnalysis.CSharp.Workspaces | 5.0.0 | MIT | https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp.Workspaces/5.0.0 |
| Microsoft.CodeAnalysis.Workspaces.Common | 5.0.0 | MIT | https://www.nuget.org/packages/Microsoft.CodeAnalysis.Workspaces.Common/5.0.0 |
| Microsoft.CodeAnalysis.Workspaces.MSBuild | 5.0.0 | MIT | https://www.nuget.org/packages/Microsoft.CodeAnalysis.Workspaces.MSBuild/5.0.0 |
| Microsoft.EntityFrameworkCore.Analyzers | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.EntityFrameworkCore.Analyzers/10.0.16 |
| Microsoft.EntityFrameworkCore.Design | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.EntityFrameworkCore.Design/10.0.16 |
| Microsoft.Extensions.Caching.Abstractions | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Caching.Abstractions/10.0.16 |
| Microsoft.Extensions.Caching.Memory | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Caching.Memory/10.0.16 |
| Microsoft.Extensions.Configuration.Abstractions | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration.Abstractions/10.0.16 |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection/10.0.16 |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection.Abstractions/10.0.16 |
| Microsoft.Extensions.DependencyModel | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.DependencyModel/10.0.16 |
| Microsoft.Extensions.Logging | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging/10.0.16 |
| Microsoft.Extensions.Logging.Abstractions | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging.Abstractions/10.0.16 |
| Microsoft.Extensions.Options | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Options/10.0.16 |
| Microsoft.Extensions.Primitives | 10.0.16 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Primitives/10.0.16 |
| Microsoft.VisualStudio.SolutionPersistence | 1.0.52 | MIT | https://www.nuget.org/packages/Microsoft.VisualStudio.SolutionPersistence/1.0.52 |
| Mono.TextTemplating | 3.0.0 | MIT | https://www.nuget.org/packages/Mono.TextTemplating/3.0.0 |
| Newtonsoft.Json | 13.0.4 | MIT | https://www.nuget.org/packages/Newtonsoft.Json/13.0.4 |
| System.CodeDom | 6.0.0 | MIT | https://www.nuget.org/packages/System.CodeDom/6.0.0 |
| System.Composition | 9.0.0 | MIT | https://www.nuget.org/packages/System.Composition/9.0.0 |
| System.Composition.AttributedModel | 9.0.0 | MIT | https://www.nuget.org/packages/System.Composition.AttributedModel/9.0.0 |
| System.Composition.Convention | 9.0.0 | MIT | https://www.nuget.org/packages/System.Composition.Convention/9.0.0 |
| System.Composition.Hosting | 9.0.0 | MIT | https://www.nuget.org/packages/System.Composition.Hosting/9.0.0 |
| System.Composition.Runtime | 9.0.0 | MIT | https://www.nuget.org/packages/System.Composition.Runtime/9.0.0 |
| System.Composition.TypedParts | 9.0.0 | MIT | https://www.nuget.org/packages/System.Composition.TypedParts/9.0.0 |

##### .NET só de teste e ferramentas (67)

| Pacote | Versão | Licença | Link |
|---|---|---|---|
| BouncyCastle.Cryptography | 2.7.0 | MIT | https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0 |
| coverlet.collector | 6.0.4 | MIT | https://www.nuget.org/packages/coverlet.collector/6.0.4 |
| Docker.DotNet.Enhanced | 4.3.3 | MIT | https://www.nuget.org/packages/Docker.DotNet.Enhanced/4.3.3 |
| Docker.DotNet.Enhanced.Handler.Abstractions | 4.3.3 | MIT | https://www.nuget.org/packages/Docker.DotNet.Enhanced.Handler.Abstractions/4.3.3 |
| Docker.DotNet.Enhanced.LegacyHttp | 4.3.3 | MIT | https://www.nuget.org/packages/Docker.DotNet.Enhanced.LegacyHttp/4.3.3 |
| Docker.DotNet.Enhanced.NativeHttp | 4.3.3 | MIT | https://www.nuget.org/packages/Docker.DotNet.Enhanced.NativeHttp/4.3.3 |
| Docker.DotNet.Enhanced.NPipe | 4.3.3 | MIT | https://www.nuget.org/packages/Docker.DotNet.Enhanced.NPipe/4.3.3 |
| Docker.DotNet.Enhanced.Unix | 4.3.3 | MIT | https://www.nuget.org/packages/Docker.DotNet.Enhanced.Unix/4.3.3 |
| Docker.DotNet.Enhanced.X509 | 4.3.3 | MIT | https://www.nuget.org/packages/Docker.DotNet.Enhanced.X509/4.3.3 |
| FsCheck | 3.6.0 | BSD-3-Clause | https://www.nuget.org/packages/FsCheck/3.6.0 |
| FsCheck.Xunit | 3.6.0 | BSD-3-Clause | https://www.nuget.org/packages/FsCheck.Xunit/3.6.0 |
| FSharp.Core | 5.0.2 | MIT | https://www.nuget.org/packages/FSharp.Core/5.0.2 |
| Microsoft.AspNetCore.Connections.Abstractions | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.Connections.Abstractions/10.0.15 |
| Microsoft.AspNetCore.Http.Connections.Client | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.Http.Connections.Client/10.0.15 |
| Microsoft.AspNetCore.Http.Connections.Common | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.Http.Connections.Common/10.0.15 |
| Microsoft.AspNetCore.Mvc.Testing | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.Mvc.Testing/10.0.0 |
| Microsoft.AspNetCore.SignalR.Client | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.SignalR.Client/10.0.15 |
| Microsoft.AspNetCore.SignalR.Client.Core | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.SignalR.Client.Core/10.0.15 |
| Microsoft.AspNetCore.SignalR.Common | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.SignalR.Common/10.0.15 |
| Microsoft.AspNetCore.SignalR.Protocols.Json | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.SignalR.Protocols.Json/10.0.15 |
| Microsoft.AspNetCore.TestHost | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.AspNetCore.TestHost/10.0.0 |
| Microsoft.CodeCoverage | 17.14.1 | MIT | https://www.nuget.org/packages/Microsoft.CodeCoverage/17.14.1 |
| Microsoft.Extensions.Configuration | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration/10.0.0 |
| Microsoft.Extensions.Configuration.Binder | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration.Binder/10.0.0 |
| Microsoft.Extensions.Configuration.CommandLine | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration.CommandLine/10.0.0 |
| Microsoft.Extensions.Configuration.EnvironmentVariables | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration.EnvironmentVariables/10.0.0 |
| Microsoft.Extensions.Configuration.FileExtensions | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration.FileExtensions/10.0.0 |
| Microsoft.Extensions.Configuration.Json | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration.Json/10.0.0 |
| Microsoft.Extensions.Configuration.UserSecrets | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Configuration.UserSecrets/10.0.0 |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection/10.0.15 |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.DependencyInjection.Abstractions/10.0.15 |
| Microsoft.Extensions.DependencyModel | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.DependencyModel/10.0.0 |
| Microsoft.Extensions.Diagnostics | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Diagnostics/10.0.0 |
| Microsoft.Extensions.Diagnostics.Abstractions | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Diagnostics.Abstractions/10.0.0 |
| Microsoft.Extensions.Features | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Features/10.0.15 |
| Microsoft.Extensions.FileProviders.Abstractions | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.FileProviders.Abstractions/10.0.0 |
| Microsoft.Extensions.FileProviders.Physical | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.FileProviders.Physical/10.0.0 |
| Microsoft.Extensions.FileSystemGlobbing | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.FileSystemGlobbing/10.0.0 |
| Microsoft.Extensions.Hosting | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Hosting/10.0.0 |
| Microsoft.Extensions.Hosting.Abstractions | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Hosting.Abstractions/10.0.0 |
| Microsoft.Extensions.Logging | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging/10.0.15 |
| Microsoft.Extensions.Logging.Abstractions | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging.Abstractions/10.0.15 |
| Microsoft.Extensions.Logging.Configuration | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging.Configuration/10.0.0 |
| Microsoft.Extensions.Logging.Console | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging.Console/10.0.0 |
| Microsoft.Extensions.Logging.Debug | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging.Debug/10.0.0 |
| Microsoft.Extensions.Logging.EventLog | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging.EventLog/10.0.0 |
| Microsoft.Extensions.Logging.EventSource | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Logging.EventSource/10.0.0 |
| Microsoft.Extensions.Options | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Options/10.0.15 |
| Microsoft.Extensions.Options.ConfigurationExtensions | 10.0.0 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Options.ConfigurationExtensions/10.0.0 |
| Microsoft.Extensions.Primitives | 10.0.15 | MIT | https://www.nuget.org/packages/Microsoft.Extensions.Primitives/10.0.15 |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT | https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/17.14.1 |
| Microsoft.TestPlatform.ObjectModel | 17.14.1 | MIT | https://www.nuget.org/packages/Microsoft.TestPlatform.ObjectModel/17.14.1 |
| Microsoft.TestPlatform.TestHost | 17.14.1 | MIT | https://www.nuget.org/packages/Microsoft.TestPlatform.TestHost/17.14.1 |
| Newtonsoft.Json | 13.0.3 | MIT | https://www.nuget.org/packages/Newtonsoft.Json/13.0.3 |
| SharpZipLib | 1.4.2 | MIT | https://www.nuget.org/packages/SharpZipLib/1.4.2 |
| SSH.NET | 2026.0.0 | MIT | https://www.nuget.org/packages/SSH.NET/2026.0.0 |
| System.Diagnostics.EventLog | 10.0.0 | MIT | https://www.nuget.org/packages/System.Diagnostics.EventLog/10.0.0 |
| Testcontainers | 4.17.0 | MIT | https://www.nuget.org/packages/Testcontainers/4.17.0 |
| Testcontainers.PostgreSql | 4.17.0 | MIT | https://www.nuget.org/packages/Testcontainers.PostgreSql/4.17.0 |
| xunit | 2.9.3 | Apache-2.0 | https://www.nuget.org/packages/xunit/2.9.3 |
| xunit.abstractions | 2.0.3 | Apache-2.0 (`licenseUrl` do pacote) | https://www.nuget.org/packages/xunit.abstractions/2.0.3 |
| xunit.analyzers | 1.18.0 | Apache-2.0 | https://www.nuget.org/packages/xunit.analyzers/1.18.0 |
| xunit.assert | 2.9.3 | Apache-2.0 | https://www.nuget.org/packages/xunit.assert/2.9.3 |
| xunit.core | 2.9.3 | Apache-2.0 | https://www.nuget.org/packages/xunit.core/2.9.3 |
| xunit.extensibility.core | 2.9.3 | Apache-2.0 | https://www.nuget.org/packages/xunit.extensibility.core/2.9.3 |
| xunit.extensibility.execution | 2.9.3 | Apache-2.0 | https://www.nuget.org/packages/xunit.extensibility.execution/2.9.3 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 | https://www.nuget.org/packages/xunit.runner.visualstudio/3.1.4 |
