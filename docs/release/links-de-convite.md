# Links de convite que abrem direto no app (App Links e Universal Links)

Roteiro curto do que precisa ser preenchido fora do repositório para que links `https://limiar.mastsoft.tech/amigo#CODIGO` e `https://limiar.mastsoft.tech/sala#CODIGO` (com ou sem barra antes do `#`) abram direto no Limiar no Android e no iPhone.

Enquanto os valores abaixo não forem preenchidos:
- o site continua publicando e passando nas verificações normalmente, **sem** publicar `/.well-known/assetlinks.json` nem `/.well-known/apple-app-site-association`;
- o build e a assinatura do Android e do iPhone continuam funcionando sem ajuste extra;
- colar o link, digitar o código e ler o QR dentro do app continuam funcionando.

> Nunca coloque impressões digitais, Team ID ou o arquivo `.env` do site no repositório (ele é público).

---

## 1. Android (App Links)

O manifesto (`mobile/android/app/src/main/AndroidManifest.xml`) declara `autoVerify="true"` numa Activity de passagem (`InviteLinkActivity`, fora dos recentes e sem Flutter) só para `/amigo`, `/amigo/`, `/sala` e `/sala/` em `https://limiar.mastsoft.tech`.

Para o Android verificar o domínio:

1. No **Google Play Console**, abra o app Limiar e vá em **Configuração > Assinatura do app**.
2. Copie a impressão digital **SHA-256** do **Certificado da chave de assinatura do app** (formato `AA:BB:CC:...`, 32 pares hexadecimais maiúsculos separados por `:`).
   - Se quiser testar também um build local assinado com outra chave (como a chave de upload), separe mais de uma impressão por vírgula, sem espaços.
3. Na VPS, adicione a linha ao arquivo `~/limiar-site.env` (`chmod 600`):
   ```env
   ANDROID_APP_LINKS_SHA256=AA:BB:...
   ```
4. Com o código novo já aplicado na VPS pelo `deploy.sh` (seção **"Atualizar"** de `infra/README.md` — o staging não é atualizado por `git pull`), recrie o container do site na primeira vez (para carregar o `Caddyfile` novo) e republique:
   ```bash
   cd /srv/limiar/infra/site
   docker compose up -d --force-recreate
   ./publicar.sh
   ```
5. Conferência no ar (só Android):
   ```bash
   EXPECT_ANDROID_APP_LINKS=1 /srv/limiar/infra/smoke-site.sh
   ```
   Esperado em `/.well-known/assetlinks.json`: HTTP `200`, `Content-Type: application/json`, sem redirecionamento, com `tech.mastsoft.limiar` e a(s) impressão(ões).
6. Em um aparelho Android com o app instalado:
   ```bash
   adb shell pm verify-app-links --re-verify tech.mastsoft.limiar
   adb shell pm get-app-links tech.mastsoft.limiar
   ```
   Esperado: `limiar.mastsoft.tech: verified`.

---

## 2. iOS (Universal Links)

O app iOS já trata Universal Links em `SceneDelegate.swift`, `AppDelegate.swift` e `InviteLinkChannel.swift`, mas a permissão `com.apple.developer.associated-domains` **não** foi ativada em `mobile/ios/Runner/Runner.entitlements` para não quebrar a assinatura antes de ligar a capability na conta da Apple.

Para ativar no iPhone:

1. No **Apple Developer Portal** (`developer.apple.com`):
   - Anote o **Team ID** (10 caracteres maiúsculos e dígitos, em **Membership details**).
   - Em **Certificates, Identifiers & Profiles > Identifiers**, abra `tech.mastsoft.limiar`, marque **Associated Domains** e salve.
   - Se usar perfis manuais, gere os perfis de provisionamento de novo.
2. Na VPS, adicione o Team ID ao `~/limiar-site.env` (`chmod 600`):
   ```env
   APPLE_TEAM_ID=ABCDE12345
   ```
3. Se ainda não recriou o container do site depois da atualização do `Caddyfile`, recrie agora (ele entrega `application/json` no arquivo sem extensão `.json`), republique e confira (só Apple, ou os dois juntos com as duas variáveis):
   ```bash
   cd /srv/limiar/infra/site
   docker compose up -d --force-recreate
   ./publicar.sh
   EXPECT_APPLE_UNIVERSAL_LINKS=1 /srv/limiar/infra/smoke-site.sh
   ```
   Esperado em `/.well-known/apple-app-site-association`: HTTP `200`, `Content-Type: application/json`, sem redirecionamento, com `<TEAM_ID>.tech.mastsoft.limiar` e apenas `/amigo`, `/amigo/`, `/sala` e `/sala/`.
4. No projeto iOS (`mobile/ios/Runner/Runner.entitlements`), adicione a entrada abaixo dentro do `<dict>` (ou adicione a capability **Associated Domains** no Xcode):
   ```xml
   	<key>com.apple.developer.associated-domains</key>
   	<array>
   		<string>applinks:limiar.mastsoft.tech</string>
   	</array>
   ```
5. Gere uma nova versão assinada do app iOS e teste em um iPhone real (o CDN da Apple pode levar alguns minutos ou horas para buscar o arquivo após a primeira publicação; toque num link enviado no Notas ou Mensagens, não digitado direto na barra do Safari).
