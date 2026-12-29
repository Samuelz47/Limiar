# Teste fechado no Google Play: roteiro do PO

Do zero até os testadores com o app no celular. Regras do Play conferidas em **2026-12-29** nas páginas do Google citadas; os nomes dos menus estão como na ajuda em inglês e **não foram conferidos no seu console**.

## 0. A regra que manda no calendário

Conta pessoal criada depois de 2023-11-13 só publica depois de um teste fechado com **pelo menos 12 testadores inscritos por 14 dias seguidos** ([Google](https://support.google.com/googleplay/android-developer/answer/14151465)). Os 12 precisam estar inscritos no dia em que você pedir o acesso à produção, e desde 14 dias antes.

- **Convide de 16 a 20 pessoas com Android.** Quem sai da inscrição pode derrubar a contagem.
- Peça que **usem o jogo**: a mesma página diz que o Google pode exigir mais teste por pouco engajamento dos testadores.
- Guarde o que eles disserem: o pedido de produção pergunta sobre o retorno recebido.
- A análise do pedido de produção costuma levar até 7 dias. **Não confirmei** quanto leva a análise da primeira versão do teste fechado.

## 1. Antes de montar o app

**Pendência de decisão:** o build oficial usa o servidor de produção (`https://api.limiar.mastsoft.tech`), que ainda não existe (M4-T47 a M4-T49). O comando do item 4 é o de produção. Um teste apontando para o staging **ainda não é possível pelo roteiro**: o guarda recusa, e falta essa decisão.

| O que separar | Onde | Entra no build como |
|---|---|---|
| App criado no Play Console, pacote `tech.mastsoft.limiar` ([passos](https://support.google.com/googleplay/android-developer/answer/9859152)) | Play Console | — |
| Id do projeto do Play Games e client id OAuth **Web** ([passos](https://developer.android.com/games/pgs/console/setup)) | Play Console, Play Games Services | `-PplayGamesAppId`, `-PplayGamesServerClientId` |
| Id do **app** e dos blocos Rewarded (Android e iOS) | AdMob | `-PadmobAppId`, `ADMOB_REWARDED_ANDROID`, `ADMOB_REWARDED_IOS` |
| "ID Apple" do app (o guarda exige também no Android) | App Store Connect | `APP_STORE_ID` |

No Play Console, o teste fechado só abre depois da configuração do app no painel (política de privacidade, classificação, público-alvo, segurança dos dados, ficha): use [`formulario-de-dados.md`](formulario-de-dados.md) e [`ficha-da-loja.md`](ficha-da-loja.md). No país, escolha o Brasil.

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

## 4. Montar o AAB

Saia de um commit da `main` atualizada (`03` §7.1), que já precisa ter esta mudança (P-905, levada da `staging` pelo PR de versão), e use o **JDK 21**:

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
  --dart-define=FLAVOR=prod
  --dart-define=SERVER_URL=https://api.limiar.mastsoft.tech
  --dart-define=ADMOB_REWARDED_ANDROID=<bloco Android>
  --dart-define=ADMOB_REWARDED_IOS=<bloco iOS>
  --dart-define=APP_STORE_ID=<ID Apple>
  -PadmobAppId=<id do app Android no AdMob>
  -PplayGamesAppId=<id do projeto do Play Games>
  -PplayGamesServerClientId=<client id Web>.apps.googleusercontent.com)

../tools/check_release_defines.sh "${ARGS[@]}" && flutter build appbundle "${ARGS[@]}"
```

Depois do build, **os dois** precisam terminar em `ok` (o segundo compara com o certificado da sua chave; ele pede a senha):

```bash
AAB=build/app/outputs/bundle/release/app-release.aab
../tools/check_ads_formats.sh --binary "$AAB" --release
SHA1=$("$JAVA_HOME/bin/keytool" -J-Duser.language=en -list -v -alias upload \
  -keystore ~/limiar-chaves/limiar-upload.jks | sed -n 's/^[[:space:]]*SHA1: //p')
python3 ../tools/check_apk.py signature "$AAB" --sha1 "$SHA1"
```

Na linha do `SHA1=`, o `keytool` pede a senha: digite e dê Enter. Não use `--obfuscate`, `./gradlew` direto nem `-PlimiarReleaseComChaveDeDebug` (só do CI).

## 5. Enviar ao teste fechado

([Google](https://support.google.com/googleplay/android-developer/answer/9845334))

1. *Test and release → Testing → Closed testing*: abra a faixa fechada (*Manage track*).
2. Aba **Testers**: crie a lista de e-mails (os das **contas Google dos celulares**) ou use um Grupo do Google, e informe um e-mail para o retorno.
3. Crie a versão (*Create new release*) e envie o `app-release.aab`. Aceite o *Play App Signing* com a chave gerada pelo Google, que é o padrão. Revise e publique a versão para a faixa.
4. Copie o **link de inscrição** e mande aos testadores. Ele só aparece com o app publicado na faixa e pode demorar algumas horas. Cada pessoa precisa **abrir o link, aceitar** e instalar pela Play Store. Quem não aceitar não conta.
5. Quando pelo menos 12 tiverem aceitado, anote a data: dali a 14 dias seguidos, o *Dashboard* libera *Apply for production*.

Atualização é o mesmo caminho com `N` maior; os testadores recebem sozinhos.

## 6. Os SHA-1 do Play Games e do login do Google

São **dois certificados**, e os dois precisam ser cadastrados ([Google](https://support.google.com/googleplay/android-developer/answer/9842756)). Só aparecem depois do primeiro envio.

| Certificado | Vale para | Onde pegar |
|---|---|---|
| **Assinatura do app** (a chave do Google) | O app instalado pela Play, ou seja, os testadores | Play Console, *Protected with Play → Play Store protection → Manage Play app signing*, seção *App signing key*: copie o SHA-1 |
| **Chave de upload** (a sua) | Um APK seu instalado por fora da Play | A mesma página, seção *Upload key certificate* |

Para cada SHA-1, crie uma credencial **Android** do pacote `tech.mastsoft.limiar` ([passos](https://developer.android.com/games/pgs/console/setup#create-credential)). **Sem a do certificado de assinatura do app, o login falha para quem instalou pela Play.** Não precisa montar o app de novo: o build só usa o id do projeto e o client id Web.

Enquanto a configuração do Play Games não for publicada, cadastre também os testadores **dentro do Play Games Services** (*Testers*), ou o login deles falha. O resto do login (chaves no servidor) está em `docs/03` §3.8.10.
