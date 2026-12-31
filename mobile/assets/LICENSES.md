# Licenças e origem dos assets

## Sprites gerados por IA (D-019, 2026-12-05)

| Arquivos | Origem |
|---|---|
| `sprites/faces/face_<v>.png`, `face_<v>_mini.png` | Montados em código a partir de 1 moldura e 1 lua gerados por IA; fase da lua, halo do 7, anel do −1 e numerais (fonte bitmap 7×11 própria) desenhados em código |

- Modelo: Stable Diffusion XL Base 1.0 (Stability AI, licença CreativeML Open RAIL++-M) + VAE `madebyollin/sdxl-vae-fp16-fix`.
- LoRA: `nerijs/pixel-art-xl` (Hugging Face; o [card](https://huggingface.co/nerijs/pixel-art-xl) declara CreativeML Open RAIL-M). VAE: o [card](https://huggingface.co/madebyollin/sdxl-vae-fp16-fix) declara MIT. Texto e exigências das duas RAIL em "Licenças dos modelos de imagem", abaixo.
- Prompts originais, sem nome de artista, marca ou personagem existente.
- Pós-processamento (recorte, realce, redução, quantização para a paleta de `docs/05` §2.1, alpha 0/255, contorno `ink900`) feito pelo pipeline externo `cardgame_assets_pipeline` (`scripts/limiar_sprites.py`, `scripts/compose_faces.py`, `scripts/card_numerals.py`).

## Licenças dos modelos de imagem (M4-T32, D-185; consultadas em 2026-12-24)

Os pesos dos modelos rodam só na GPU do PO. O app leva **apenas as imagens geradas** (o "Output"), já pós-processadas. Os trechos abaixo são cópia literal, em inglês, das cláusulas que valem para esse uso; o texto completo está no link.

### CreativeML Open RAIL-M (LoRA `nerijs/pixel-art-xl`)

Texto oficial: https://huggingface.co/spaces/CompVis/stable-diffusion-license/raw/main/license.txt

> 4. Distribution and Redistribution. You may host for Third Party remote access purposes (e.g. software-as-a-service), reproduce and distribute copies of the Model or Derivatives of the Model thereof in any medium, with or without modifications, provided that You meet the following conditions:
> Use-based restrictions as referenced in paragraph 5 MUST be included as an enforceable provision by You in any type of legal agreement (e.g. a license) governing the use and/or distribution of the Model or Derivatives of the Model, and You shall give notice to subsequent users You Distribute to, that the Model or Derivatives of the Model are subject to paragraph 5. This provision does not apply to the use of Complementary Material.
> You must give any Third Party recipients of the Model or Derivatives of the Model a copy of this License;
> You must cause any modified files to carry prominent notices stating that You changed the files;
> You must retain all copyright, patent, trademark, and attribution notices excluding those notices that do not pertain to any part of the Model, Derivatives of the Model.
> You may add Your own copyright statement to Your modifications and may provide additional or different license terms and conditions - respecting paragraph 4.a. - for use, reproduction, or Distribution of Your modifications, or for any such Derivatives of the Model as a whole, provided Your use, reproduction, and Distribution of the Model otherwise complies with the conditions stated in this License.
>
> 5. Use-based restrictions. The restrictions set forth in Attachment A are considered Use-based restrictions. Therefore You cannot use the Model and the Derivatives of the Model for the specified restricted uses. You may use the Model subject to this License, including only for lawful purposes and in accordance with the License. Use may include creating any content with, finetuning, updating, running, training, evaluating and/or reparametrizing the Model. You shall require all of Your users who use the Model or a Derivative of the Model to comply with the terms of this paragraph (paragraph 5).
>
> 6. The Output You Generate. Except as set forth herein, Licensor claims no rights in the Output You generate using the Model. You are accountable for the Output you generate and its subsequent uses. No use of the output can contravene any provision as stated in the License.
>
> 7. Updates and Runtime Restrictions. To the maximum extent permitted by law, Licensor reserves the right to restrict (remotely or otherwise) usage of the Model in violation of this License, update the Model through electronic means, or modify the Output of the Model based on updates. You shall undertake reasonable efforts to use the latest version of the Model.

Anexo A:

> Use Restrictions
> You agree not to use the Model or Derivatives of the Model:
> - In any way that violates any applicable national, federal, state, local or international law or regulation;
> - For the purpose of exploiting, harming or attempting to exploit or harm minors in any way;
> - To generate or disseminate verifiably false information and/or content with the purpose of harming others;
> - To generate or disseminate personal identifiable information that can be used to harm an individual;
> - To defame, disparage or otherwise harass others;
> - For fully automated decision making that adversely impacts an individual’s legal rights or otherwise creates or modifies a binding, enforceable obligation;
> - For any use intended to or which has the effect of discriminating against or harming individuals or groups based on online or offline social behavior or known or predicted personal or personality characteristics;
> - To exploit any of the vulnerabilities of a specific group of persons based on their age, social, physical or mental characteristics, in order to materially distort the behavior of a person pertaining to that group in a manner that causes or is likely to cause that person or another person physical or psychological harm;
> - For any use intended to or which has the effect of discriminating against individuals or groups based on legally protected characteristics or categories;
> - To provide medical advice and medical results interpretation;
> - To generate or disseminate information for the purpose to be used for administration of justice, law enforcement, immigration or asylum processes, such as predicting an individual will commit fraud/crime commitment (e.g. by text profiling, drawing causal relationships between assertions made in documents, indiscriminate and arbitrarily-targeted use).

### CreativeML Open RAIL++-M (Stable Diffusion XL Base 1.0)

Texto oficial: https://huggingface.co/stabilityai/stable-diffusion-xl-base-1.0/blob/main/LICENSE.md

> The Output You Generate. Except as set forth herein, Licensor claims no rights in the Output You generate using the Model. You are accountable for the Output you generate and its subsequent uses. No use of the output can contravene any provision as stated in the License.
>
> Use-based restrictions. The restrictions set forth in Attachment A are considered Use-based restrictions. Therefore You cannot use the Model and the Derivatives of the Model for the specified restricted uses. You may use the Model subject to this License, including only for lawful purposes and in accordance with the License. Use may include creating any content with, finetuning, updating, running, training, evaluating and/or reparametrizing the Model. You shall require all of Your users who use the Model or a Derivative of the Model to comply with the terms of this paragraph (paragraph 5).
>
> Distribution and Redistribution. You may host for Third Party remote access purposes (e.g. software-as-a-service), reproduce and distribute copies of the Model or Derivatives of the Model thereof in any medium, with or without modifications, provided that You meet the following conditions: Use-based restrictions as referenced in paragraph 5 MUST be included as an enforceable provision by You in any type of legal agreement (e.g. a license) governing the use and/or distribution of the Model or Derivatives of the Model, and You shall give notice to subsequent users You Distribute to, that the Model or Derivatives of the Model are subject to paragraph 5. This provision does not apply to the use of Complementary Material. You must give any Third Party recipients of the Model or Derivatives of the Model a copy of this License; You must cause any modified files to carry prominent notices stating that You changed the files; You must retain all copyright, patent, trademark, and attribution notices excluding those notices that do not pertain to any part of the Model, Derivatives of the Model. You may add Your own copyright statement to Your modifications and may provide additional or different license terms and conditions - respecting paragraph 4.a. - for use, reproduction, or Distribution of Your modifications, or for any such Derivatives of the Model as a whole, provided Your use, reproduction, and Distribution of the Model otherwise complies with the conditions stated in this License.

Anexo A:

> Use Restrictions
> You agree not to use the Model or Derivatives of the Model:
> In any way that violates any applicable national, federal, state, local or international law or regulation;
> For the purpose of exploiting, harming or attempting to exploit or harm minors in any way;
> To generate or disseminate verifiably false information and/or content with the purpose of harming others;
> To generate or disseminate personal identifiable information that can be used to harm an individual;
> To defame, disparage or otherwise harass others;
> For fully automated decision making that adversely impacts an individual’s legal rights or otherwise creates or modifies a binding, enforceable obligation;
> For any use intended to or which has the effect of discriminating against or harming individuals or groups based on online or offline social behavior or known or predicted personal or personality characteristics;
> To exploit any of the vulnerabilities of a specific group of persons based on their age, social, physical or mental characteristics, in order to materially distort the behavior of a person pertaining to that group in a manner that causes or is likely to cause that person or another person physical or psychological harm;
> For any use intended to or which has the effect of discriminating against individuals or groups based on legally protected characteristics or categories;
> To provide medical advice and medical results interpretation;
> To generate or disseminate information for the purpose to be used for administration of justice, law enforcement, immigration or asylum processes, such as predicting an individual will commit fraud/crime commitment (e.g. by text profiling, drawing causal relationships between assertions made in documents, indiscriminate and arbitrarily-targeted use).

### O que isso exige de um app comercial e fechado

| Exigência | RAIL-M (LoRA) | RAIL++-M (SDXL) | Vale para o Limiar? |
|---|---|---|---|
| Uso comercial das imagens | Permitido; o licenciante não reivindica direitos sobre o Output | Idem | Sim, sem pagamento e sem registro |
| Abrir o código do app | Não exige | Não exige | Não |
| Atribuição ou texto da licença no app | Só ao distribuir o modelo ou um derivado | Idem | Não: nenhum peso vai no app |
| Restrições de uso do Anexo A | Valem para o uso do modelo **e do que ele gerou** | Idem | **Sim:** as imagens não podem ser usadas em nada da lista |
| Repassar as restrições em contrato, entregar cópia da licença, avisar arquivos modificados | Só ao distribuir o modelo ou um derivado (inclui oferecê-lo como serviço) | Idem | Não. Passa a valer se o LoRA ou o SDXL forem redistribuídos ou hospedados para terceiros |
| Esforço razoável para usar a versão mais recente do modelo | Sim (§7) | Não tem essa cláusula | Ao gerar imagem nova com o LoRA, conferir se há versão nova |
| Marcas do licenciante | A licença não dá direito de usá-las | Idem | Não citar Stability AI nem o autor do LoRA em loja ou marketing como se endossassem o jogo |

As imagens também não devem servir de dado de treino para outro modelo que imite o SDXL ou o LoRA: a definição de "Derivatives of the Model" alcança esse caso, e aí as condições de distribuição passam a valer. Isto não é parecer jurídico.

## Sprites entregues pelo PO (M3-T13, PR #67)

| Arquivos | Origem |
|---|---|
| `sprites/backs/back_diamonds*`, `back_waves*`, `back_eclipse*`, `back_portal*` | Trilha B: desenhados por código neste repositório (`tools/gen_card_backs.py`) |
| `sprites/backs/back_plain*`, `brand/wordmark_limiar.png` | Trilha B: desenhados por código (script Pillow do pipeline externo de assets) |
| `sprites/rewards/*` (8) | Trilha B: desenhados por código (`scripts/m4t6_rewards.py` do pipeline externo); as luas reaproveitam a lua gerada por IA das faces, com a fase feita em código |
| `sprites/brand/app_icon_32.png`, `art/app_icon_*.png` | Arte "Portal", gerada pelo PO no Codex (OpenAI), fora do SDXL (ver "Ícone do app", abaixo). **Exceção aprovada pelo PO**: imagem comum, sem pixelar nem quantizar (64×64 por Lanczos); fora das checagens de paleta/alpha |

- Dados de geração disponíveis e pós-processamento por arquivo: `sprites/sources.json` (fora do bundle do app). Validação: `tools/check_sprites.py` (CI).
- Paleta: `palette.gpl` (24 tokens de `docs/05` §2.1 + 6 cinzas de rampa).

## Ícone do app (M4-T56, D-296; termos consultados em 2026-12-29)

A arte "Portal" foi gerada pelo PO no Codex (OpenAI) e entregue pronta (1024×1024, sem alfa). `art/app_icon_master.png` e `art/app_icon_1024.png` são o arquivo entregue, sem alteração; o primeiro plano do Android é só recorte e redução dele (`tools/cut_app_icon_foreground.py`), e os demais tamanhos são redução (`tools/gen_app_icons.py`). O prompt não foi registrado no repositório.

Termos de Uso da OpenAI, "Effective: January 1, 2026": https://openai.com/policies/row-terms-of-use/ . Cópia literal:

> **Ownership of content.** As between you and OpenAI, and to the extent permitted by applicable law, you (a) retain your ownership rights in Input and (b) own the Output. We hereby assign to you all our right, title, and interest, if any, in and to Output.
>
> **Similarity of content.** Due to the nature of our Services and artificial intelligence generally, output may not be unique and other users may receive similar output from our Services. Our assignment above does not extend to other users' output or any Third Party Output.

Esses são os termos para pessoas físicas fora do Espaço Econômico Europeu; o tipo de conta usada pelo PO não foi conferido. A cessão vale entre o usuário e a OpenAI: não garante exclusividade nem proteção por direito autoral.

## Clareira (D-299, 2026-12-30)

| Arquivos | Origem |
|---|---|
| `clareira/{forest,shop,lake,classic,lunar,sequoia,horizon,jade,spring}.png` | Cenários desenhados por código (canvas, pixel a pixel) no protótipo aprovado pelo PO e exportados em PNG |
| `clareira/avatar_*.png` (6) e `clareira/{ajuda,ajustes,bau,fechar,ficha,loja,seta}.png` | Vetores SVG escritos em código no mesmo protótipo e exportados em 64×64 px |
| `clareira/amigos.png` | Vetor SVG do mesmo tipo (`docs/assets/s1-social/amigos.svg`), aprovado pelo PO no lote S1, exportado em 64×64 px sem mudar o desenho (S1-T8, D-319) |

O código do protótipo foi escrito pelo PO com o Codex (OpenAI; termos em "Ícone do app", acima). Nenhum modelo de imagem, imagem de terceiros ou fonte nova.

## Artes selecionadas para a loja

As imagens abaixo foram geradas com OpenAI Image Generation a partir de referências do Limiar. Os recortes foram reduzidos com Lanczos e quantizados para as 24 cores do jogo. As variantes e descrições ficam em `sprites/sources.json`. A ferramenta não forneceu sementes.

| Arquivos | Dimensões |
|---|---|
| `sprites/backs/back_{matte_gold,stained_glass,constellation}.png` e respectivos `_mini.png` | 112×160 e 56×80 |

## Efeitos sonoros e trilha (D-305, 2026-12-30)

| Arquivos | Origem |
|---|---|
| `sfx/*.ogg` (17) | Gerados com o OpenAI Sound a partir de descrições originais, sem gravação de terceiros como referência; aprovados pelo PO. Substituem os 15 SFX da M3-T14 (Stable Audio 3), que não vão mais no app |
| `music/luz_na_mata.m4a` ("Luz na mata", 60 s em loop) | Idem |

- Edição local: cortes, filtros, níveis, sobreposição, ambiência e emenda do loop. SFX em OGG Vorbis mono, 44,1 kHz; trilha em AAC estéreo, 48 kHz.
- Termos: os Termos de Uso da OpenAI citados em "Ícone do app", acima ("Ownership of content" e "Similarity of content"): a OpenAI cede ao usuário os direitos que tiver sobre o Output, e o mesmo ou parecido pode ser gerado para outras pessoas. **Não há promessa de exclusividade** nem de proteção por direito autoral. O tipo de conta usada pelo PO e eventuais termos próprios do Sound não foram conferidos.
- Origem por arquivo (gatilho, duração, tamanho, SHA-256): `sfx/sources.json` e `music/sources.json`, fora do bundle. As descrições usadas não foram registradas no repositório.

## Fontes (M3-T2)

| Arquivos | Origem |
|---|---|
| `fonts/PixelifySans-Variable.ttf` | Pixelify Sans (The Pixelify Sans Project Authors, https://github.com/eifetx/Pixelify-Sans) |
| `fonts/Silkscreen-Regular.ttf`, `fonts/Silkscreen-Bold.ttf` | Silkscreen (The Silkscreen Project Authors, https://github.com/googlefonts/silkscreen) |

- Licença: SIL Open Font License 1.1 (textos em `fonts/OFL-PixelifySans.txt` e `fonts/OFL-Silkscreen.txt`). Uso comercial e redistribuição no app permitidos; não vender a fonte isolada.
- Baixadas do repositório `google/fonts` (pastas `ofl/pixelifysans` e `ofl/silkscreen`) em 2026-12-09. Nada gerado por IA.


## Bibliotecas nativas (P-548; consultadas em 2026-12-24)

O Flutter registra sozinho as licenças dos pacotes Dart. As das bibliotecas nativas entram por `lib/app/licenses.dart`, só na plataforma em que vão no binário (Perfil > Licenças). Os textos ficam em `lib/app/native_licenses.g.dart`, gerado por `tool/gen_native_licenses.py` (URLs, versões e SHA-256 no próprio script).

| Na tela | Biblioteca (versão conferida) | Licença | Fonte do texto |
|---|---|---|---|
| AdMob e UMP (Android) | `play-services-ads` 25.5.0 e `play-services-ads-api` 25.5.0, `user-messaging-platform` 4.0.0 | Android SDK License (POM de cada um) | https://developer.android.com/studio/terms (versão de 2026-04-28) e o `third_party_licenses.{json,txt}` de dentro dos AARs (também de `play-services-basement`, `-tasks`, `-appset`, `-ads-identifier`, `-measurement-sdk-api` e `hsdp`) |
| Google Play Games (Android) | `play-services-games-v2` 22.1.0 e `play-services-base` 18.9.0 (M4-T34, D-209; consultadas em 2026-12-25) | Android SDK License (POM de cada um) | os mesmos termos e o `third_party_licenses.{json,txt}` de dentro dos AARs. O Game Center (GameKit) é do sistema, sem aviso próprio |
| Play Age Signals (Android) | `age-signals` 0.0.6, em beta (M4-T43, D-213; consultada em 2026-12-25), que traz o `core-common` 2.0.4 | Android SDK License (POM); o `core-common`, Play Core SDK Terms of Service (POM), que deixam distribuir o código dentro do app | os mesmos termos e o `third_party_licenses.{json,txt}` de dentro dos AARs (o do `core-common` traz os termos do Play Core). O Declared Age Range (iOS) é do sistema, sem aviso próprio |
| Cobrança do Google Play (Android) | `billing` 9.1.0, `play-services-location` 19.0.0 e `play-services-places-placereport` 17.0.0 (M4-T40, D-215; consultadas em 2026-12-25) | Android SDK License (POM de cada um) | os mesmos termos e o `third_party_licenses.{json,txt}` de dentro dos AARs |
| DataTransport (Android) | `transport-api`, `transport-backend-cct` e `transport-runtime` 5.0.0, `firebase-encoders` (+ `-json`, `-proto`) e `javax.inject` 1, que o `billing` traz | Apache 2.0 (POMs) | https://www.apache.org/licenses/LICENSE-2.0.txt; os avisos dos AARs do DataTransport entram na entrada da cobrança. A cobrança do iOS (StoreKit) é do sistema, sem aviso próprio |
| Firebase Cloud Messaging (Android) | `firebase-messaging` 26.0.3 (S1-T13, D-314; consultada em 2026-12-31) e o que ela traz: `firebase-common` 23.0.0, `firebase-components` 20.0.0, `firebase-installations` 20.0.0 e outras do inventário. Sem Analytics | Apache 2.0 (POMs); `firebase-iid-interop`, `firebase-measurement-connector`, `play-services-cloud-messaging` e `play-services-stats`, Android SDK License (POMs) | https://www.apache.org/licenses/LICENSE-2.0.txt, os termos do Android SDK e o `third_party_licenses.{json,txt}` de dentro dos AARs |
| Leitor de QR (Android) | `zxing-android-embedded` 4.3.0 e ZXing `core` 3.5.4 (S1-T17; consultadas em 2026-12-31). Decodificação local, sem envio de dados. No iOS, AVFoundation é do sistema, sem aviso próprio | Apache 2.0 | [JourneyApps](https://github.com/journeyapps/zxing-android-embedded/blob/v4.3.0/COPYING) e [ZXing Core](https://github.com/zxing/zxing/blob/zxing-3.5.4/LICENSE) |
| AndroidX | todas as `androidx.*` do inventário (a lista de grupos aparece na tela) | Apache 2.0; o `datastore-preferences-external-protobuf` é BSD-3 (Protocol Buffers) | https://www.apache.org/licenses/LICENSE-2.0.txt; o aviso do Protocol Buffers vem dos AARs do Google |
| Kotlin (Android) | `kotlin-stdlib`, `kotlinx-coroutines` e `kotlinx-serialization` (POMs) | Apache 2.0 | idem |
| Tink (Android) | `tink-android` 1.23.0 (POM), do `flutter_secure_storage` | Apache 2.0; leva dentro o Protocol Buffers (BSD) | idem; o aviso do Protocol Buffers vem dos AARs do Google |
| Error Prone (Android) | `error_prone_annotations` 2.50.0 (POM) | Apache 2.0 | idem |
| Guava, Gson e outras (Android) | `guava`, `failureaccess`, `listenablefuture`, `gson`, `jsr305`, `j2objc-annotations`, `jspecify`, `okio`, `relinker` e `org.jetbrains:annotations` | Apache 2.0 (POMs) | idem |
| Checker Framework (Android) | `checker-qual` 3.12.0 | MIT (POM) | `META-INF/LICENSE.txt` de dentro do jar |
| AdMob (iOS) | `GoogleMobileAds` 13.13.0, por Swift Package Manager | Copyright Google (podspec); avisos no `LICENSE` do pacote | `LICENSE` dentro do pacote que o Google publica para o CocoaPods (mesma versão; o zip do SPM não traz arquivo de licença) |
| UMP (iOS) | `UserMessagingPlatform` 3.1.0 (pacote `GoogleUserMessagingPlatform`), por Swift Package Manager | Copyright Google (podspec) | o pacote não traz arquivo de licença |

**Inventário do release Android (P-549, D-221; conferido em 2026-12-26):** `tools/android_release_libs.txt` lista as 155 dependências externas que o release resolve, transitivas inclusive, e as 4 bibliotecas nativas do APK (`libapp.so`, `libflutter.so`, `libdartjni.so` e `libdatastore_shared_counter.so`), cada uma com a licença declarada no POM e a entrada da tela que a mostra. O `ci-mobile` compara a lista com o build (`tools/check_apk.py libs`) e um teste confere que cada linha está na tela. O motor do Flutter e os pacotes Dart entram sozinhos pelo `LicenseRegistry`. A lista é a do Gradle (antes do R8), então pode citar código que o R8 tira do APK.

**Inventário do iOS (P-549):** o build usa Swift Package Manager, sem CocoaPods. Os pacotes externos resolvidos, transitivos inclusive, estão em `mobile/ios/Runner.xcworkspace/xcshareddata/swiftpm/Package.resolved`, e o `ci-ios` falha se as versões mudarem (`tools/check_ios_libs.sh`). Os frameworks da Apple (GameKit, StoreKit, Declared Age Range) são do sistema.

O SDK `ads-mobile-sdk` ("next gen") não vai no build padrão e não está listado.

## Prints do próprio app (M4-T52, D-291)

`tutorial/*.png` são capturas da tela de mesa do próprio Limiar, geradas pelo teste `test/features/tutorial/tutorial_prints_test.dart` a partir dos sprites e das fontes já listados aqui, com apelidos fictícios, recorte e moldura feitos em código. Nenhuma arte nova. Decisão do PO (regra de ouro 13), só para prints do app.
