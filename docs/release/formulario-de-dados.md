# Formulário de dados das lojas (rascunho): Data safety (Google Play) e App Privacy (App Store)

**Para o PO preencher o Google Play Console e o App Store Connect.** Quem responde pelas respostas é o desenvolvedor (Samuel Gomes, Mast Studio), inclusive pelo que o kit do Google coleta. Este arquivo reúne o que o app e o servidor fazem (conferido na `main` em 2026-12-24; conta e Play Games, em 2026-12-25) e propõe cada resposta. **Envie os formulários com o app que está no build** (a loja compara). Fontes e riscos: `README.md`.

Kits de terceiros no app que tratam dado de jogador: o **`google_mobile_ads`** (AdMob, com o UMP) e, no Android, o **`play-services-games-v2`** 22.1.0 (Google Play Games, M4-T34), o **`billing`** 9.1.0 (cobrança do Google Play, M4-T40, que traz o **DataTransport**) e o **`age-signals`** 0.0.6 (idade, M4-T43: a resposta da loja fica no aparelho, e o Google [diz](https://developer.android.com/google/play/age-signals/overview) que o kit não coleta dado). No iOS, o Game Center (GameKit) e o Declared Age Range são do sistema. `flutter_riverpod`, `signalr_netcore`, `audioplayers` e `flutter_secure_storage` não enviam dado a terceiros. Não há kit de análise nem de relatório de falhas próprio; o DataTransport que vem no `billing` é o envio de diagnóstico do próprio Google. No iOS, a cobrança é a do sistema (StoreKit). **Kit novo atualiza esta linha e as tabelas no PR que o adicionar.**

**Lote S1 (Amigos, sala privada e notificações — DESLIGADO e sem data):** só atualize os formulários das lojas com os itens marcados "Lote S1" abaixo **quando o build enviado incluir ou ligar esses recursos** (a loja compara com o build). Quando o push entrar no build Android (S1-T13), entra também a biblioteca nativa **`firebase-messaging`** (Firebase Cloud Messaging, sem Firebase Analytics; `03` §3.11.3); no iOS, o push usa APNs direto do sistema, sem Firebase.

**O kit de cobrança liga para todo jogador do Android, não só para quem compra:** ao chegar ao lobby com a conta pronta, o app pergunta à Play Store por compras não entregues. O DataTransport pode enviar diagnóstico e uso ao Google. **O conteúdo enviado não foi verificado** (nem medido em aparelho, nem achada página do Google que o liste na busca de 2026-12-26): as respostas abaixo declaram a mais, por precaução.

## 1. O SDK de anúncios: `google_mobile_ads` 9.3.0 (Google Mobile Ads SDK + User Messaging Platform)

| Item | Valor |
|---|---|
| Quem é | Google (AdMob); o plugin Flutter `google_mobile_ads` 9.3.0 (Apache-2.0) embrulha o SDK nativo de cada sistema |
| Formato usado | **Só Rewarded** (vídeo recompensado, `02` §3.3). Nenhum banner, intersticial, app open ou nativo |
| Quando fala com o Google | Em três momentos: (1) quando o jogador toca num slot de vídeo (tela de Recompensas): o consentimento (UMP) e o anúncio; (2) quando abre o **Perfil**: só a atualização das informações de consentimento do UMP, sem formulário e sem pedido de anúncio (para saber se o botão `Privacidade dos anúncios` é exigido), não repetida, no mesmo processo do app, enquanto a última que deu certo tiver menos de 24 h (o horário fica só na memória: fechar e reabrir o app contata de novo; a atualização feita num vídeo também conta; se falhar, a abertura seguinte tenta de novo; vídeo e Perfil ao mesmo tempo fazem uma só); (3) quando toca em `Privacidade dos anúncios` no Perfil (o botão só existe onde o UMP exige): abre o **formulário de opções de privacidade do Google**, sem pedido de anúncio. Os contatos (1) e (2) acontecem **antes de qualquer resposta de consentimento**. Num build sem bloco de anúncio não há nenhum dos três. Quem não faz nenhum deles não fala com o Google pelo código do app (o comportamento nativo do SDK na abertura ainda não foi provado, P-215) |
| O que o app manda de seu | O `user_id` do SSV = `users.id` da conta (um UUID interno, **sem nome, e-mail ou telefone**) e o `custom_data` = o nonce da sessão (`02` §3.4). O Google devolve os dois no callback assinado para o servidor |
| Consentimento | UMP (`05` §4.6). Depois de o jogador **responder** ao formulário (`obtained`, mesmo que recuse), o app não marca `nonPersonalizedAds`, e a personalização segue a escolha gravada pelo UMP (TC string do IAB TCF), que o SDK lê. Sem resposta, ou onde o formulário não é exigido, `nonPersonalizedAds` |

### Dados que o SDK coleta e compartilha, segundo o Google (conferir de novo no dia do envio)

Fontes: Google, "Google Play data disclosure" (AdMob Android, SDK 25.6.0 na leitura de 2026-12-20) e "App store data disclosure" (AdMob iOS). O Google avisa que o responsável pelas respostas é o desenvolvedor.

**O que o UMP coleta não está confirmado.** A tabela abaixo vem das páginas do SDK de **anúncios**. A "Google Play data disclosure" (https://developers.google.com/admob/android/privacy/play-data-disclosure, relida em 2026-12-21) não menciona o UMP, e não foi achada página do Google que liste o que ele coleta. A página do UMP (https://developers.google.com/admob/flutter/privacy) descreve como pedir a atualização, não os dados enviados. Não dá para dizer que o contato feito pelo Perfil leva só o endereço IP, nem que leva o resto da tabela: medir em aparelho (P-215) antes de enviar os formulários.

| Dado | O que é | Finalidade (segundo o Google) |
|---|---|---|
| **Endereço IP** | Pode servir para estimar a localização geral do aparelho | Publicidade, análise, prevenção de fraude |
| **Interações com o produto** | Abrir o app, toques e exibição de vídeo | idem |
| **Diagnóstico** | Falhas (crash logs), tempo de abertura, taxa de travamento, consumo de energia | idem |
| **Identificadores de dispositivo e de conta** | Android: **ID de publicidade (Ad ID)** e **app set ID**; iOS: IDFA (**só** se o jogador permitir o ATT) e dados de publicidade | idem |

Tudo criptografado em trânsito (TLS). A coleta do Ad ID no Android é opcional e o jogador pode zerá-lo ou apagá-lo nas configurações do sistema.

## 2. Dados que o próprio Limiar coleta (servidor `Limiar.Server`)

| Dado | Detalhe | Para quê | Ligado à pessoa? | Compartilhado? |
|---|---|---|---|---|
| ID da conta | `users.id` (UUID gerado no servidor; conta guest, sem login) | Funcionamento do jogo | Sim, à conta | Só o `user_id` do SSV vai ao Google (§1) |
| Identificador do aparelho (hash) | O app cria um id **aleatório** (não é o ID de hardware) e guarda no Keychain/Keystore; o servidor guarda só o **SHA-256 com sal** (`device_hash`, `02` §7) | Anti-abuso (bônus único por aparelho, contas repetidas) | Sim, à conta | Não |
| Endereço IP | Usado no pedido; o servidor guarda no banco **hashes** do IP (limite de contas por rede, colusão). O **log de erro do proxy** pode gravar o IP (mascarado; inteiro em alguns erros, como um envio interrompido), com o programa usado, a rota e o horário (até 3 arquivos de 10 MB, rotação por tamanho, sem prazo em dias; no staging a borda é outro servidor web, sem registro de acesso) | Anti-abuso e segurança | Sim, à conta | Não |
| Nome de exibição | Gerado pelo servidor (o jogador não digita nome real) | Funcionamento do jogo | Sim | Visível a outros jogadores da mesa |
| Avatar e cosméticos escolhidos | Escolha dentro do app | Funcionamento do jogo | Sim | Visível a outros jogadores da mesa |
| Saldo de fichas, ledger, histórico de mãos | Fichas **virtuais** sem valor (`02`) | Funcionamento do jogo e prevenção de fraude | Sim | Não |
| Datas da conta, recompensas resgatadas e sessões de anúncio | Criação e último acesso; bônus e vídeos com data e valor; sessão do vídeo e o identificador da confirmação do Google | Funcionamento e prevenção de fraude | Sim | Não |
| Sinais de abuso | Contas envolvidas, tipo de sinal e referências às mãos (`04` A5) | Prevenção de fraude | Sim | Não |
| Registros técnicos (logs) e backups | Logs com o ID da conta; backup diário do banco, cifrado na cópia remota; cópia semanal automática do servidor inteiro feita pela hospedagem | Segurança e recuperação | Sim | Só com a hospedagem e com o Google Cloud, que recebe apenas a cópia cifrada |
| Compras de fichas | Conta, pacote, fichas, preço, moeda, país, loja, número e comprovante da transação, situação, datas, reembolso e fichas a devolver; ao tocar em comprar, mesmo que o jogador desista, o pedido de compra (conta, pacote, loja, hora e o código embaralhado do aparelho); em compra da App Store recusada e em dúvida, a primeira conta cujo app a enviou, a hora e se outra também enviou (a ligação com a conta é apagada na exclusão; a hora e a marca ficam); o cartão fica com a loja | Entregar e devolver fichas, atender o jogador, prevenção de fraude, obrigações legais | Sim | Não (a loja já os tem; não vendemos nem repassamos) |
| Faixa de idade informada pela loja | Lida **no aparelho** a cada abertura (M4-T43) e mantida só na memória. O servidor recebe apenas "compra liberada ou não", ao abrir uma compra (M4-T40); nem a faixa, nem a resposta da loja, nem data de nascimento | Cumprir a lei (menores) | Só "liberada ou não" | Não |
| Vínculo com o perfil de jogos | Só um código embaralhado (HMAC) do identificador do jogador do Play Games ou do Game Center; sem nome, foto, e-mail ou token | Recuperar a conta | Sim | O Google/a Apple confirmam o perfil; não vendemos nem repassamos |
| Localização precisa, contatos, fotos, microfone, câmera, saúde, mensagens, **dados de cartão** | **Não coleta** | — | — | — |

### Dados novos do lote S1 (Amigos, sala privada e notificações — só declarar quando o recurso entrar no build / ligar)

| Dado | Detalhe | Para quê | Ligado à pessoa? | Compartilhado? |
|---|---|---|---|---|
| Nick e aceite das regras | `users.nickname` (opcional, 3–16 chars), `previous_nickname` (7 dias após troca), `nickname_next_change_at`, `rules_accepted_at` (`03` §3.10.2) | Funcionamento do app (identificação em Amigos e na sala privada; não vai à mesa pública) | Sim | Visível a amigos e a participantes da mesma sala privada (inclusive não amigos em sala por link); vai no texto do convite por notificação via Apple/Google, salvo se o destinatário esconder o nick (`03` §3.11.3) |
| Relações sociais e preferências de convite | Código de amizade (`friend_codes`), amizades (`friendships`), pedidos (`friend_requests`, 30 dias), bloqueios (`user_blocks`), histórico de relação encerrada e de quem esteve na mesma sala (30 dias), limites de convite e silêncio geral/por amigo (`03` §3.10 e §3.11.2) | Funcionamento do app e prevenção de assédio/abuso | Sim | Não com terceiros (entre amigos vigentes, apenas nick, avatar e presença `online` na leitura da lista) |
| Denúncias e decisões de moderação | `social_reports` (denunciante, denunciado, motivo, nick da hora e anterior; até 180 dias, ou antes, junto com a decisão; na exclusão, denúncia feita perde autoria e denúncia contra perde nick mas mantém id aleatório até o fim do prazo) e decisões de moderação (enquanto a punição durar e, no mínimo, 40 dias) | Prevenção de fraude/assédio, segurança e moderação | Sim | Não |
| Token de notificação do aparelho | `push_devices`: token APNs (iOS) ou FCM (Android), plataforma, ambiente e último uso; até 5 por conta; apagado na saída, troca de conta, exclusão, erro de token inválido ou 60 dias sem uso (`03` §3.11.3 e §3.11.4) | Funcionamento do app (entregar convites de amigos quando ativado; sem propaganda) | Sim | Enviado à Apple (APNs) ou ao Google (FCM) apenas para entregar a notificação |

Retenção: os prazos propostos estão na Política de Privacidade §10 (limpeza diária no servidor, M4-T33; o ⏳ da Política marca o que falta). Exclusão de conta: no app (imediata) e pelo site (em até 30 dias), M4-T33 e M4-T34; o que fica está na Política §11.

## 3. Google Play, seção "Segurança dos dados"

Respostas propostas.

| Pergunta do Play | Resposta proposta | Origem |
|---|---|---|
| O app coleta ou compartilha algum dado? | **Sim** | §1, §2 |
| Os dados são criptografados em trânsito? | **Sim** (HTTPS na borda do servidor, `03` §3.7 e §7; TLS no SDK) | `03`; Google |
| O app permite criar conta? | **Sim** (conta convidada criada sozinha; pode ser salva no perfil do Google Play Games) | `03` §3.7; M4-T33 |
| Há como excluir a conta no app e numa página da internet? | **Sim**: botão no app e `https://limiar.mastsoft.tech/excluir-conta`. Só marque "sim" com a página no ar (M4-T41) | [regra do Play](https://support.google.com/googleplay/android-developer/answer/13327111) |
| Os usuários podem pedir a exclusão dos dados? | **Sim** (app, página e e-mail) | Política §11 |
| **Localização aproximada** | Coletada (IP → localização geral, pelo SDK); **compartilhada** com o Google; finalidade: publicidade, análise, prevenção de fraude | §1 |
| **Informações pessoais: IDs de usuário** | Coletado (`users.id`, `device_hash`); compartilhado: **o `user_id` do SSV com o Google**; finalidade: funcionamento do app, prevenção de fraude | §1, §2 |
| **Dispositivo ou outros IDs** | Coletado e compartilhado (Ad ID e app set ID, pelo SDK); finalidade: publicidade, análise, prevenção de fraude | §1 |
| **Atividade no app: interações no app** | Coletada e compartilhada (SDK: toques, abertura, vídeo); finalidade: publicidade, análise | §1 |
| **Informações pessoais: kit do Play Games, nome de jogador e avatar** da conta de jogos (segundo o [Google](https://developer.android.com/games/pgs/data-collection)) | **Coletados** pelo kit; funcionamento do app (recuperar a conta); **opcional** (dá para jogar sem perfil de jogos) | M4-T34; conferir a página no dia do envio |
| **Atividade no app e desempenho: kit do Play Games, uso e diagnóstico** | **Coletados** pelo kit sozinho, para estabilidade e melhoria do kit; finalidade: análise. **Obrigatória**: o kit liga na abertura do app, também para convidado e para quem tem o jogo bloqueado pela idade, e a página do Google não oferece desligar. Criptografados em trânsito; o jogador apaga os dados da conta de jogos pelo perfil do Play Games ou pela conta Google | M4-T34; idem |
| **Atividade no app e desempenho: kit de cobrança do Google (`billing`, com o DataTransport), uso e diagnóstico** | **Coletados** (conteúdo não verificado; declarar é o lado seguro); finalidade: análise. **Obrigatória**: liga para todo jogador do Android ao chegar ao lobby, compre ou não, e o app não oferece desligar | M4-T40; medir em aparelho |
| **Informações financeiras: histórico de compras** | **Coletado**, não compartilhado; funcionamento do app, prevenção de fraude e conformidade legal; só se o jogador tocar em comprar | M4-T39 |
| **Informações pessoais: outras informações** (compra liberada ou não por idade) | **Coletada**, não compartilhada; funcionamento do app e conformidade legal; só se o jogador tocar em comprar. A faixa não sai do aparelho, então não conta como coletada; declarar o "liberada ou não" é o lado seguro | M4-T39, M4-T43; conferir no console qual categoria a loja pede |
| **Informações do app e desempenho: relatórios de falhas e diagnóstico** | Coletados e compartilhados pelo SDK de anúncios (análise, prevenção de fraude) e coletados pelo do Play Games e, por precaução, pelo de cobrança (análise) | §1; linhas do Play Games e da cobrança |
| **Atividade no app: outro conteúdo gerado pelo usuário / histórico** | Histórico de mãos e saldo ficam no servidor; **não** compartilhados com terceiros | §2 |
| Dados opcionais ou obrigatórios? | Responder **obrigatória** para os dados de uso e diagnóstico do Play Games e do kit de cobrança (linhas acima) e para os do kit de anúncios: abrir o Perfil já contata o Google, sem o jogador pedir vídeo. Só o ID de publicidade é controlável (o jogador pode apagá-lo). Declarar a mais é o lado seguro | §1 |

Pontos que o PO confere no Play Console:

1. **Declaração do ID de publicidade** ("Conteúdo do app → ID de publicidade"): **Sim**, usado para **Publicidade ou marketing**. É a que casa com a permissão `com.google.android.gms.permission.AD_ID` (§5).
2. Marque os dados do kit de anúncios como **compartilhados**, como o Google orienta.
3. As respostas têm de bater com a **Política de Privacidade** e com as mensagens configuradas no AdMob (Privacidade e mensagens).

### O que muda no Google Play quando o lote S1 entrar no build / ligar

Só atualizar no Play Console quando o build enviado tiver os recursos ativos:

| Campo do Play ("Segurança dos dados") | O que muda | Origem |
|---|---|---|
| **Informações pessoais: Nome / IDs de usuário / Outras informações** | Passa a incluir o **nick** (opcional, digitado pelo jogador) e o **código de amizade**; finalidade: funcionalidade do app e prevenção de fraude/segurança; **opcional** (só para quem usa Amigos). Conferir no console se o envio do nick no texto da notificação pelo FCM entra como prestador de serviço (dispensado de "compartilhado") ou se convém declarar como compartilhado | `03` §3.10.2, §3.10.3, §3.11.3 |
| **Atividade no app: outro conteúdo gerado pelo usuário / interações no app** | Passa a incluir **nick**, **relações sociais** (amizades, pedidos, bloqueios, preferências de convite), **denúncias** e **decisões de moderação**; finalidade: funcionalidade do app, prevenção de fraude, segurança e conformidade; **opcional** | `03` §3.10.4, §3.10.7, §3.11.2 |
| **Dispositivo ou outros IDs** | Passa a incluir o **token de notificação (FCM)**; finalidade: funcionalidade do app (convites de amigos); **opcional** (só quando o jogador ativa notificações). Ao adicionar `firebase-messaging` (S1-T13), conferir no dia do envio a página de divulgação de dados do Firebase Cloud Messaging (ID de instalação/instância do app e diagnóstico de entrega) e declarar conforme o SDK incluído | `03` §3.11.3, §3.11.4 |
| **Exclusão de dados** | Continua **Sim**; a página `/excluir-conta` e a Política §11 passam a descrever o que é apagado do social/push e o que fica (denúncias contra a conta sem nick até 180 dias; decisões de moderação enquanto a punição durar e, no mínimo, 40 dias) | `03` §3.10.7, §3.11.4 |

## 4. App Store, "App Privacy" (rótulos de privacidade) e ATT

| Pergunta | Resposta proposta |
|---|---|
| Coleta dados? | **Sim** |
| **Identificadores: ID do dispositivo** | Coletado (`device_hash` próprio; o kit de anúncios). **Ligado à identidade: sim** (conta). **Usado para rastreamento: não**, com a proposta abaixo |
| **Identificadores: ID de usuário** | Coletado (`users.id` e o código embaralhado do identificador do Game Center); funcionalidade do app e prevenção de fraude. O `teamPlayerID` tem de ser declarado, como pede a Apple |
| **Dados de uso: interação com o produto** | Coletado pelo SDK (anúncios e análise) |
| **Diagnóstico: dados de falha e de desempenho** | Coletado pelo SDK |
| **Localização: aproximada** | Coletada pelo SDK a partir do IP; publicidade |
| **Dados de uso: dados de publicidade** | Coletados pelo SDK |
| **Compras: histórico de compras** | Coletado, **ligado à identidade**, funcionalidade do app e prevenção de fraude; não usado para rastreamento |
| **Outros dados** (compra liberada ou não por idade) | Coletada, ligada à conta, funcionalidade do app; a faixa de idade não sai do aparelho; não usada para rastreamento |
| Contatos, fotos, dados de cartão, saúde, conteúdo do usuário | Não coleta |

**Rastreamento (ATT): proposta = não rastrear.** O app só pede anúncio não personalizado no Brasil, então **não publique no AdMob a mensagem de explicação do IDFA** (ela está salva como rascunho, P-206). Sem ela o aviso de rastreamento não aparece, o kit não recebe o IDFA e o rótulo fica **"rastreamento: não"**. O `Info.plist` segue com `NSUserTrackingUsageDescription` e `SKAdNetworkItems` (M4-T28); se a revisão da Apple reclamar de o texto existir sem o aviso, a correção é remover a chave numa task do app. Se um dia o PO quiser anúncio personalizado, publica a mensagem, muda o rótulo para "sim" e atualiza a Política antes.

Também confira a **privacy manifest** (`PrivacyInfo.xcprivacy`) que o SDK da Google traz no framework, e a do app, no primeiro build.

**Câmera (S1-T17):** o `Info.plist` traz `NSCameraUsageDescription`, usada só para ler o QR de amizade ou de sala quando o jogador toca em `Ler QR`. A leitura é feita no aparelho pelo AVFoundation, sem guardar nem enviar imagem, então **não muda o rótulo** (câmera e fotos seguem "não coleta"). A chave fica no build mesmo com `Social:Enabled = false`: se a revisão da Apple perguntar pela câmera sem ver o botão, explicar nas notas da revisão que o recurso está desligado no servidor.

### O que muda na App Store quando o lote S1 entrar no build / ligar

Só atualizar no App Store Connect quando o build enviado tiver os recursos ativos:

| Categoria ("App Privacy") | O que muda |
|---|---|
| **Identificadores: ID do dispositivo** | Passa a incluir o **token APNs** de notificação (quando ativado). Ligado à identidade: **sim**. Rastreamento: **não**. Finalidade: funcionalidade do app. (O iOS usa APNs direto, sem Firebase) |
| **Identificadores: ID de usuário** | Passa a incluir o **código de amizade** e identificadores internos de relação. Ligado à identidade: **sim**. Rastreamento: **não**. Finalidade: funcionalidade do app e prevenção de fraude/segurança |
| **Conteúdo do usuário: outro conteúdo do usuário** | Passa a declarar o **nick** escolhido pelo jogador e os registros de **denúncias** (continua sem chat nem texto livre além do nick). Ligado à identidade: **sim**. Rastreamento: **não**. Finalidade: funcionalidade do app e prevenção de fraude/segurança |
| **Dados de uso / relações sociais** | Amizades, pedidos, bloqueios, preferências de convite e decisões de moderação: declarar na categoria correspondente do console (funcionalidade do app e prevenção de fraude/segurança), **ligado à identidade: sim**, **rastreamento: não** |

## 5. Permissões do manifesto mesclado Android (P-198, P-656)

Lidas do APK de release que o `ci-mobile` compila (IDs fictícios; D-221). A lista aprovada, com quem declara cada uma, é `tools/android_permissions.txt`: **permissão nova ou faltando reprova o CI**, `com.android.vending.BILLING` é exigida e localização é proibida.

| Permissão | Quem declara | Para quê | Decisão |
|---|---|---|---|
| `android.permission.INTERNET` | app e SDKs do Google | falar com o servidor e o Google | fica |
| `com.google.android.gms.permission.AD_ID` | **app, de forma explícita (M4-T28)**; `play-services-ads-api`, `-ads-identifier` e `-measurement-sdk-api` mesclam de qualquer jeito | ID de publicidade, pedido personalizado (conforme a escolha no UMP) | **fica**. Remover (`tools:node="remove"`) só se o PO decidir por anúncio **sempre** não personalizado, com revisão do Security (muda o que o SDK coleta) |
| `com.android.vending.BILLING` | `billing` 9.1.0 | cobrar pela Play Store | fica |
| `android.permission.ACCESS_NETWORK_STATE` | SDK de anúncios, WorkManager e o DataTransport do `billing` | saber se há rede | fica |
| `android.permission.ACCESS_ADSERVICES_AD_ID`, `_ATTRIBUTION`, `_TOPICS` | `play-services-ads-api` (Privacy Sandbox) | atribuição e tópicos de anúncio em aparelhos com a API | ficam. Aparecem no formulário via "Dispositivo ou outros IDs" e "Interações no app" |
| `android.permission.WAKE_LOCK` | `play-services-measurement-sdk-api` 20.1.2 e `work-runtime` 2.7.0 (trazidos pelo SDK de anúncios) | manter o processador acordado em tarefa de segundo plano dos kits; o código do app não usa | fica (P-676); permissão normal, sem aviso ao jogador |
| `android.permission.FOREGROUND_SERVICE` | `work-runtime` 2.7.0 (WorkManager, trazido pelo SDK de anúncios) | serviço em primeiro plano do WorkManager; o código do app não usa | fica (P-676); conferir se o Play Console pede declaração |
| `android.permission.CAMERA` | app e `zxing-android-embedded` 4.3.0 (S1-T17) | ler o QR de amizade e de sala, só quando o jogador toca em `Ler QR` | fica; permissão pedida no toque, leitura no aparelho com o ZXing, sem guardar nem enviar imagem. Continua "não coleta" câmera nem fotos |
| `tech.mastsoft.limiar.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION` | `androidx.core` | permissão do próprio app, declarada e usada por ele, que impede outros apps de falar com receivers internos | fica; não é coleta de dado |

**No APK não há:** permissão de localização (apesar de o `billing` trazer o `play-services-location`), `ACCESS_ADSERVICES_CUSTOM_AUDIENCE` (a versão anterior desta tabela a listava) nem `RECEIVE_BOOT_COMPLETED` (o `play-services-ads-api` a remove do WorkManager).

**Falta:** repetir no AAB assinado de produção (`bundletool dump manifest --bundle app.aab`), que leva os IDs reais (P-207). O que o kit de cobrança envia só se mede em aparelho. O iOS não foi conferido.

### Permissões novas previstas no Android quando o push entrar no build (lote S1, S1-T13)

Ainda **não** estão no APK nem em `tools/android_permissions.txt`: entram na S1-T13, com atualização da lista de permissões do CI e revisão do Security.

| Permissão | Quem declara | Para quê | Decisão prevista |
|---|---|---|---|
| `android.permission.POST_NOTIFICATIONS` | app (e/ou `firebase-messaging`, Android 13+ / API 33+) | exibir notificações de convite de amigos | entra na S1-T13; permissão de tempo de execução pedida **só quando o jogador toca em ativar avisos de convite**, com explicação antes, nunca na abertura (`03` §3.11.3). Recusar não impede jogar |
| `com.google.android.c2dm.permission.RECEIVE` | `firebase-messaging` (Firebase Cloud Messaging) | receber mensagens push do Google no aparelho | entra na S1-T13; permissão normal, sem aviso ao jogador |

## 6. Questionário de classificação (IARC no Play; idade na Apple)

Responda com a verdade; a faixa sai do questionário.

| Pergunta (nomes aproximados) | Resposta | Por quê |
|---|---|---|
| Há jogo de azar simulado? | **Sim**, e **frequente** (há aposta em toda mão) | [Apple](https://developer.apple.com/help/app-store-connect/reference/app-information/age-ratings-values-and-definitions/): "Simulated Gambling" sem dinheiro que possa virar dinheiro |
| É possível ganhar dinheiro ou prêmios reais? | **Não** | Sem saque, sem prêmio |
| Há compras digitais? | **Sim** (4 pacotes de fichas; nada aleatório) | D-184; `02` §8.1 |
| Há itens de sorte ou "caixas"? | **Não** | A loja de itens tem preço fixo e item escolhido |
| Os usuários interagem entre si? (**Google Play**) | **Não** (respondido em 2026-12-29) | A pergunta é sobre trocar **conteúdo** criado pelo usuário. A ajuda do Google: responder sim "if users can freely exchange content they have created", e "multiplayer functionality by itself (with no means for communication or sharing) would not require indicating \"Yes\"" ([Online Interaction or Content Exchange](https://support.google.com/googleplay/android-developer/answer/6161115?hl=en), para onde vai o link `answer/536`). Não há chat, texto, voz nem imagem; o nome é gerado pelo servidor e o avatar é escolhido entre os do jogo |
| Conteúdo de usuário e mensagens (**Apple**, itens `User-Generated Content` e `Messaging and Chat`) | **Não** nos dois | Na Apple, mensagens é "Users can directly communicate with one another through features within the app", e conteúdo de usuário é o criado por eles e amplamente distribuído ([definições](https://developer.apple.com/help/app-store-connect/reference/app-information/age-ratings-values-and-definitions/)). Jogar na mesma mesa não é nenhum dos dois |
| Há anúncios? | **Sim** (vídeo premiado opcional) | `02` §3.3 |
| Violência, sexo, drogas, palavrão | **Não** | — |
| Compartilha localização? | **Não** (o kit pode estimar a região pelo IP) | §1 |

Na Apple, a resposta de jogo de azar frequente dá **18+**.

**O que saiu no Google Play (2026-12-29):**

| Região | Classificação |
|---|---|
| Brasil (ClassInd) | **14** |
| Europa (PEGI) | **18** |
| Coreia do Sul | **Bloqueada** até análise local |

O público-alvo segue **18+**. A opção de restringir o acesso de menores ficou **desmarcada**, por decisão do PO.

No Play, o público-alvo declarado em "Público-alvo e conteúdo" é **somente 18+**, e os Termos pedem 18 anos em qualquer faixa. Com o questionário alterado, a Apple e o Google podem pedir nova resposta: reenviar ao mudar compra, anúncio ou chat.

**Quando o lote S1 (nick, Amigos e sala privada) for ligado no app:** reavaliar e reenviar as perguntas de interação e conteúdo de usuário nas duas lojas (Google Play: "Os usuários interagem entre si?"; Apple: `User-Generated Content`). Continua sem chat, voz nem imagem, mas a justificativa atual ("o nome é gerado pelo servidor") muda porque o jogador passa a escolher um nick visível a amigos e a desconhecidos na sala privada por link (com filtro, bloqueio e denúncia). Reavaliar também a linha "palavrão": o filtro do nick passa a barrar ofensa a grupos, e não mais o palavrão comum (decisão do PO, 2026-12-31).

## 7. O que falta (não é código do app)

| Item | Quem |
|---|---|
| Publicar a **Política de Privacidade** (`politica-de-privacidade.md`) em `https://limiar.mastsoft.tech/privacidade` | PO (site: M4-T31) |
| Configurar no AdMob (Privacidade e mensagens): mensagem das leis europeias; **não** publicar a do IDFA | PO |
| Preencher os dois formulários e o questionário com este arquivo, depois que compra e exclusão estiverem no build | PO |
| Provar em aparelho: formulário do UMP (região forçada), aviso do ATT não aparece, manifesto mesclado, `nonPersonalizedAds` efetivo (P-207) | PO + Mobile |
| Capturar o tráfego de uma abertura que vai direto ao Perfil, sem vídeo (P-215): o que o UMP envia; ajustar este arquivo e a Política §7.1 se o resultado for diferente | PO (aparelho) + Mobile |
| Quando o lote S1 (Amigos, sala privada e push) entrar no build / ligar: conferir a divulgação de dados do `firebase-messaging`, conferir o manifesto mesclado com `POST_NOTIFICATIONS` e `com.google.android.c2dm.permission.RECEIVE`, atualizar os formulários das lojas e reavaliar o questionário de classificação (§6) | PO + DEV + SEC |

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-31 | D-328 | Câmera do leitor de QR (S1-T17): §5 cita também o `zxing-android-embedded` 4.3.0 e §4 explica a `NSCameraUsageDescription` (SEC-S1-104) | Dev Full Stack |
| 2026-12-31 | S1-T9a | Proposta do lote S1 (desligado e sem data): o que muda nos formulários das lojas para nick, relações sociais, denúncias, decisões de moderação, token de notificação (APNs/FCM), permissões `POST_NOTIFICATIONS` e `com.google.android.c2dm.permission.RECEIVE` (S1-T13) e reavaliação do questionário de classificação (§6) | Dev Full Stack |
| 2026-12-29 | D-294 | §6: "os usuários interagem" separada por loja (Play: **Não**, com a fonte; Apple: sem conteúdo de usuário nem mensagens) e a classificação que saiu no Play: ClassInd 14, PEGI 18, Coreia do Sul bloqueada; público-alvo 18+, sem a opção de restringir menores (M4-T53, P-926) | Mobile & Game Feel Dev (decisão do PO) |
| 2026-12-26 | D-232 | §2, linha das compras: quem apresentou a compra em dúvida (P-720); respostas das lojas iguais | Game Designer & Economista |
| 2026-12-26 | D-221 | §5 refeita com o manifesto mesclado do APK de release: entram `WAKE_LOCK`, `FOREGROUND_SERVICE` e a permissão interna do androidx; sai `ACCESS_ADSERVICES_CUSTOM_AUDIENCE`, que não está no APK; a lista passa a ser conferida no CI (P-198, P-656) | Mobile & Game Feel Dev |
| 2026-12-26 | D-215 | Compra no build (M4-T40): kit de cobrança na introdução, linha própria de uso e diagnóstico (obrigatória), `com.android.vending.BILLING` na §5, pedido de compra na §2; saem os ⏳ da compra (SEC-R253-02, P-624) | Mobile & Game Feel Dev |
| 2026-12-25 | D-213 | §2, §3 e §4: a faixa de idade é lida no aparelho e não sai dele; o servidor só recebe "compra liberada ou não" (M4-T43) | Game Designer & Economista |
| 2026-12-24 | D-180 | Compra de fichas (D-184), exclusão e vínculo de conta nas respostas; §6 novo (IARC/Apple); proposta de não rastrear (ATT); sem pontos pendentes de revisão jurídica (M4-T37) | Game Designer & Economista |
| 2026-12-23 | D-172 | Política em rascunho (`politica-de-privacidade.md`); §1: as 24 h valem só no mesmo processo do app; §2: datas, recompensas, sessões de anúncio, sinais de abuso, logs, backups e retenção; §6: onde a política cobre cada item (P-64, P-250) | Orquestrador / Mobile & Game Feel Dev |
| 2026-12-20 | D-096 | Primeira versão (M4-T28, P-170, P-198): dados do SDK segundo o Google, dados do Limiar, rascunho do Data safety e do App Privacy, permissões do manifesto | Mobile & Game Feel Dev |
| 2026-12-22 | D-118 | §1 e §6: terceiro contato com o Google (o toque em `Privacidade dos anúncios` abre o formulário do Google); a atualização do Perfil vale 24 h e é uma só com a do vídeo (P-272, P-274) | Mobile & Game Feel Dev |
| 2026-12-21 | D-110 | §1, §3 e §6: o contato com o Google não é mais só do vídeo (o Perfil atualiza o UMP, uma vez por sessão, e nada sem bloco de anúncio); o que o UMP coleta não está confirmado; o que a Política precisa dizer (SEC-R142-02, SEC-R142-03) | Mobile & Game Feel Dev |
| 2026-12-21 | D-104 | §1: `obtained` só diz que o jogador respondeu (a personalização segue o TC string que o SDK lê); abrir o Perfil passa a atualizar as informações de consentimento com o Google (SEC-R132-01, SEC-R132-02) | Mobile & Game Feel Dev |
