# Teste fechado no Google Play: roteiro do PO

Do zero até os testadores com o app no celular. Regras do Play conferidas em **2026-12-29** nas páginas do Google citadas; os nomes dos menus estão como na ajuda em inglês e **não foram conferidos no seu console**.

## 0. A regra que manda no calendário

Conta pessoal criada depois de 2023-11-13 só publica depois de um teste fechado com **pelo menos 12 testadores inscritos por 14 dias seguidos** ([Google](https://support.google.com/googleplay/android-developer/answer/14151465)). Os 12 precisam estar inscritos no dia em que você pedir o acesso à produção, e desde 14 dias antes.

- **Convide de 16 a 20 pessoas com Android.** Quem sai da inscrição pode derrubar a contagem.
- Peça que **usem o jogo**: a mesma página diz que o Google pode exigir mais teste por pouco engajamento dos testadores.
- Guarde o que eles disserem: o pedido de produção pergunta sobre o retorno recebido.
- A análise do pedido de produção costuma levar até 7 dias. **Não confirmei** quanto leva a análise da primeira versão do teste fechado.

## 1. Antes de montar o app

**Decidido (D-289):** o teste fechado sai apontando para o **staging** (`https://staging.limiar.mastsoft.tech`) e, quando a produção existir, passa para ela numa atualização **da mesma faixa**. Assim os 14 dias começam já.

| O que separar | Onde | Entra no build de staging como |
|---|---|---|
| App criado no Play Console, pacote `tech.mastsoft.limiar` ([passos](https://support.google.com/googleplay/android-developer/answer/9859152)) | Play Console | — |
| Id do projeto do Play Games e client id OAuth **Web** ([passos](https://developer.android.com/games/pgs/console/setup)) | Play Console, Play Games Services | `-PplayGamesAppId`, `-PplayGamesServerClientId` |
| Id do **app** Android (`ca-app-pub-…~…`, com `~`) | AdMob | `-PadmobAppId` |
| Chave de upload e `key.properties` (itens 2 e 3) | o seu Mac | o Gradle lê sozinho |

Os blocos de anúncio (`ADMOB_REWARDED_*`) e o "ID Apple" (`APP_STORE_ID`) **não** são precisos agora; só no build de produção (item 8).

No Play Console, o teste fechado só abre depois da configuração do app no painel (política de privacidade, classificação, público-alvo, segurança dos dados, ficha): use [`formulario-de-dados.md`](formulario-de-dados.md) e [`ficha-da-loja.md`](ficha-da-loja.md). No país, escolha o Brasil. **Não cadastre os produtos de fichas nesta fase** (nem perfil de compra no staging): sem eles ninguém paga nada, e o staging não é lugar de dinheiro de verdade.

**Antes de convidar, no servidor de staging** (VPS):

- No `infra/.env`, as três variáveis do login do Google, **todas ou nenhuma** (pela metade, o servidor não sobe): `GOOGLE_GAMES_APPLICATION_ID` (o mesmo de `-PplayGamesAppId`), `GOOGLE_WEB_CLIENT_ID` (o mesmo de `-PplayGamesServerClientId`) e `GOOGLE_WEB_CLIENT_SECRET` (segredo: só no `.env`). Depois, `docker compose up -d api` na pasta `infra/`; isso reinicia o servidor, então faça sem ninguém jogando. O `DEVICE_PEPPER` que já está lá **não muda**.
- Deixe as variáveis `GOOGLE_PURCHASES_*` vazias. Na tela de compra aparece que ela está indisponível.
- Confira que o backup, a limpeza diária e a lista de exclusões estão rodando: agora há dados de pessoas de fora ([`infra/README.md`](../../infra/README.md)).

**Disco:** deixe pelo menos 10 GB livres no Mac (estimativa). O primeiro build baixa as dependências do Gradle e o NDK do Android, que somam alguns gigas.

## 2. A chave de upload (uma vez só)

Com o *Play App Signing*, o Google guarda a chave que assina o que o jogador instala; a sua é só a de **upload**, que prova que o envio é seu ([Google](https://support.google.com/googleplay/android-developer/answer/9842756)).

```bash
mkdir -p ~/limiar-chaves && chmod 700 ~/limiar-chaves
keytool -genkeypair -v -keystore ~/limiar-chaves/limiar-upload.jks \
  -alias upload -keyalg RSA -keysize 2048 -validity 10000
```

Ele pede a senha e um nome (pode ser `Mast Studio`; não ponha CPF nem endereço). Use uma senha longa **só com letras e números**, porque `\` muda de sentido no arquivo do item 3. Os 10000 dias passam dos 25 anos que o [Google recomenda](https://developer.android.com/studio/publish/app-signing). Se `keytool` não for encontrado, use `"$JAVA_HOME/bin/keytool"` (item 4).

**Guarde já no cofre de senhas:** o arquivo `limiar-upload.jks` como anexo, a senha e o apelido `upload`. Nunca no repositório, que é público, nem por mensagem. Se perder ou vazar, o Play Console tem [pedido de nova chave de upload](https://support.google.com/googleplay/android-developer/answer/9842756): não se perde o app, mas espera-se o Google.

## 3. O `key.properties`

Crie `mobile/android/key.properties` num editor de texto (não por `echo`, para a senha não ficar no histórico do terminal):

```properties
storeFile=/Users/SEU_USUARIO/limiar-chaves/limiar-upload.jks
storePassword=SENHA
keyAlias=upload
keyPassword=SENHA
```

O caminho é completo (`~` não funciona; `echo $HOME` mostra o começo dele). As duas senhas são a mesma. Depois:

```bash
chmod 600 mobile/android/key.properties
git check-ignore -v mobile/android/key.properties   # tem de responder com a regra do .gitignore
```

Sem esse arquivo, o build de release **para** com `Build de release sem a chave de upload`. Ele nunca assina com a chave de debug no lugar.

## 4. Montar o AAB de staging (o caminho atual)

Saia da branch **`staging`** atualizada (`git checkout staging && git pull --ff-only`), **na mesma versão que está no servidor de staging**, e use o **JDK 21**:

```bash
export JAVA_HOME=$(/usr/libexec/java_home -v 21)
flutter doctor -v      # em "Java binary at" tem de ser o 21
```

Se o `flutter doctor` mostrar outro Java (o Flutter pode preferir o do Android Studio), rode `flutter config --jdk-dir="$JAVA_HOME"`.

**`versionCode`:** cada envio ao Play precisa de um número **maior** que todos os anteriores, inclusive os recusados e os de outras faixas ([Google](https://developer.android.com/studio/publish/versioning)). Anote o último. Aqui ele é o `N`; `0.1.0` é o nome que aparece.

No mesmo terminal, da raiz do repositório, trocando o que está entre `<>`:

```bash
tools/check_release_defines.sh --self-test && tools/check_ads_formats.sh --self-test \
  && python3 tools/check_apk.py --self-test

cd mobile
N=1
ARGS=(--release --build-name=0.1.0 --build-number=$N
  --dart-define=APP_VERSION=0.1.0+$N
  --dart-define=FLAVOR=staging
  -PadmobAppId=<id do app Android no AdMob>
  -PplayGamesAppId=<id do projeto do Play Games>
  -PplayGamesServerClientId=<client id Web>.apps.googleusercontent.com)

../tools/check_release_defines.sh --teste-fechado "${ARGS[@]}" && flutter build appbundle "${ARGS[@]}"
```

O `--teste-fechado` só aceita essa lista (mais `SERVER_URL` do staging, `SELLER_NAME` e `APP_STORE_ID`, que não fazem falta). Token de testador, idade falsa, anúncio de experimento e outros defines de teste são recusados. **Sem a opção, o staging continua recusado.**

Depois do build, **os dois** precisam terminar em `ok` (o segundo compara com o certificado da sua chave; ele pede a senha):

```bash
AAB=build/app/outputs/bundle/release/app-release.aab
../tools/check_ads_formats.sh --binary "$AAB" --release
SHA1=$("$JAVA_HOME/bin/keytool" -J-Duser.language=en -list -v -alias upload \
  -keystore ~/limiar-chaves/limiar-upload.jks | sed -n 's/^[[:space:]]*SHA1: //p')
python3 ../tools/check_apk.py signature "$AAB" --sha1 "$SHA1"
```

Na linha do `SHA1=`, o `keytool` pede a senha: digite e dê Enter. Não use `--obfuscate`, `./gradlew` direto nem `-PlimiarReleaseComChaveDeDebug` (só do CI).

O `--release` do guarda de anúncios vale também para este AAB: ele confere os formatos de anúncio e recusa o **id de app** de teste no manifesto, e o seu build leva o id de app real. Ele **não** olha os blocos de anúncio nem diz para qual servidor o AAB aponta: quem garante isso é o guarda do item anterior.

**Abra o app antes de enviar.** O AAB com `N=1` fechava sozinho na abertura em qualquer Android, e nenhum guarda viu: o defeito só existe no build de release. Instale o próprio AAB num aparelho ou emulador (com o [`bundletool`](https://developer.android.com/tools/bundletool), `build-apks` e `install-apks`) e confira que ele passa da tela de abertura.

## 5. Enviar ao teste fechado

([Google](https://support.google.com/googleplay/android-developer/answer/9845334))

1. *Test and release → Testing → Closed testing*: abra a faixa fechada (*Manage track*).
2. Aba **Testers**: crie a lista de e-mails (os das **contas Google dos celulares**) ou use um Grupo do Google, e informe um e-mail para o retorno. Os e-mails ficam só no console, nunca no repositório.
3. Crie a versão (*Create new release*) e envie o `app-release.aab`. Aceite o *Play App Signing* com a chave gerada pelo Google, que é o padrão. Revise e publique a versão para a faixa. **Nunca promova este AAB para a produção** (*Promote release*): ele aponta para o staging.
4. Copie o **link de inscrição** e mande aos testadores, com o texto do item 7. Ele só aparece com o app publicado na faixa e pode demorar algumas horas. Cada pessoa precisa **abrir o link, aceitar** e instalar pela Play Store. Quem não aceitar não conta.
5. Quando pelo menos 12 tiverem aceitado, anote a data: dali a 14 dias seguidos, o *Dashboard* libera *Apply for production*.

Atualização é o mesmo caminho com `N` maior; os testadores recebem sozinhos. Se o app mostrar `ATUALIZAR` porque o servidor de staging avançou, mande um AAB novo.

## 6. Os SHA-1 do Play Games e do login do Google

São **quatro certificados** ([Google](https://support.google.com/googleplay/android-developer/answer/9842756), conferido em 2026-12-29). O app novo entra sozinho na assinatura **híbrida pós-quântica**, com **três** chaves guardadas pelo Google, e o Google manda cadastrar as três; a quarta é a sua, de upload. Aparecem assim que o AAB sobe ao console, sem esperar a revisão.

| Certificado | Vale para | Onde pegar |
|---|---|---|
| **Assinatura do app, clássica anterior** | O app instalado pela Play em aparelho **abaixo do Android 17**: quase todos os testadores de hoje | Play Console, *Protected with Play → Play Store protection → Manage Play app signing*, seção *App signing key*: copie o SHA-1 de **cada** chave |
| **Assinatura do app, clássica nova** e **pós-quântica** (ML-DSA-65) | O app instalado pela Play no **Android 17 em diante** | A mesma seção |
| **Chave de upload** (a sua) | Um APK seu instalado por fora da Play | A mesma página, seção *Upload key certificate* |

Para cada SHA-1, crie uma credencial **Android** do pacote `tech.mastsoft.limiar` ([passos](https://developer.android.com/games/pgs/console/setup#create-credential)). O mesmo pacote pode ter várias credenciais, uma por SHA-1. **Sem as dos certificados de assinatura do app, o login falha para quem instalou pela Play.** Não precisa montar o app de novo: o build só usa o id do projeto e o client id Web.

Enquanto a configuração do Play Games não for publicada, cadastre também os testadores **dentro do Play Games Services** (*Testers*), ou o login deles falha. O resto do login (chaves no servidor) está em `docs/03` §3.8.10.

## 7. O convite

O que os testadores perdem quando o app passar para o servidor de produção: **fichas, itens, avatar escolhido e histórico**. A conta recomeça do zero, inclusive a salva no Google Play Games. Na primeira abertura depois da troca deve aparecer a tela `Sessão encerrada`; é esperado, basta tocar em `CONTINUAR`.

Texto para copiar (troque o que está entre `<>`):

> Oi! Estou testando o **Limiar**, um jogo de cartas meu, antes de lançar. Preciso de gente com Android.
> 1. Abra este link com a conta Google do celular e aceite: <link de inscrição>
> 2. Instale pela Play Store e **deixe instalado, sem sair do teste, por pelo menos 14 dias**.
> 3. Jogue de vez em quando e me conte o que achou: <onde responder>.
>
> É só para maiores de 18. É versão de teste: pode cair ou reiniciar, os anúncios são de teste e **o vídeo provavelmente não vai dar fichas**. Não há nada para comprar. **No lançamento o progresso zera** (fichas, itens e conta); o app vai mostrar "Sessão encerrada", e é só tocar em continuar. Obrigado!

O servidor limita as contas novas por rede (3 em 24 horas): quem estiver no mesmo Wi-Fi e vir `Muitas contas novas` pode usar os dados do celular.

## 8. Depois: passar para a produção, na mesma faixa

Só quando o servidor de produção estiver no ar e conferido (M4-T47 a M4-T49). O AAB novo vai para a **mesma faixa fechada**, com `N` **maior** que todos os anteriores; a inscrição dos testadores é na faixa e não precisa ser refeita (não testei a troca no console). Avise antes que o progresso vai zerar. Depois da troca, apague as contas de teste do staging.

Saia da **`main`** atualizada (`03` §7.1), repita os `--self-test` e as conferências do item 4, e monte com:

```bash
N=<maior que o último>
ARGS=(--release --build-name=0.1.0 --build-number=$N
  --dart-define=APP_VERSION=0.1.0+$N
  --dart-define=FLAVOR=prod
  --dart-define=SERVER_URL=https://api.limiar.mastsoft.tech
  --dart-define=ADMOB_REWARDED_ANDROID=<bloco Android>
  --dart-define=ADMOB_REWARDED_IOS=<bloco iOS>
  --dart-define=APP_STORE_ID=6854238569
  -PadmobAppId=<id do app Android no AdMob>
  -PplayGamesAppId=<id do projeto do Play Games>
  -PplayGamesServerClientId=<client id Web>.apps.googleusercontent.com)

../tools/check_release_defines.sh "${ARGS[@]}" && flutter build appbundle "${ARGS[@]}"
```

(Sem `--teste-fechado`.) Para isso você também vai precisar dos dois blocos Rewarded no AdMob. O "ID Apple" (App Store Connect) já está no comando: o guarda o exige mesmo no Android e recusa outro número. O servidor de produção precisa das mesmas três variáveis do Google.

## 9. O que ainda não dá para provar

- O login do Google só se prova num app **instalado pela Play**, depois de cadastrar os SHA-1 (item 6) e da liberação do teste.
- O vídeo de teste creditar fichas no staging (P-173): os blocos de teste do Google não são da sua conta, então a confirmação não deve chegar ao nosso servidor.
- Compra de fichas (P-621): fica para depois.
- A passagem do staging para a produção, inclusive a tela `Sessão encerrada`: ela vem da leitura do código, e só a troca de verdade prova.
