# Formulário de dados das lojas (rascunho): Data safety (Google Play) e App Privacy (App Store)

**Rascunho da M4-T28 (D-096, P-170, P-198), a revisar pelo PO e por um advogado antes de enviar.** Quem preenche o formulário e responde por ele é o **PO**: as lojas pedem que o desenvolvedor decida as respostas, e o Google diz o mesmo sobre o SDK. Este arquivo só reúne o que o app e o servidor fazem hoje, e o que o SDK do AdMob declara, para o PO não partir do zero. Complementa `ficha-da-loja.md` ("Segurança dos dados") e depende da **Política de Privacidade** (P-64): há um rascunho em `politica-de-privacidade.md` (D-172), não revisado nem publicado.

Estado do código descrito aqui: `main` em 2026-12-23 (conferido na D-172). Dependências do app que tratam dado de jogador: **só o `google_mobile_ads`** (AdMob, com o UMP). As demais (`flutter_riverpod`, `signalr_netcore`, `audioplayers`, `flutter_secure_storage`) não enviam dado a terceiros. **Não há** SDK de analytics, de relatório de falhas, de login social nem de pagamento.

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
| Endereço IP | Usado no pedido; o servidor guarda no banco **hashes** do IP (limite de contas por rede, colusão). O **log de erro do proxy** grava o IP em claro, com o User-Agent, a rota e o horário, quando a api está fora ou fecha a conexão antes de responder (até 3 arquivos de 10 MB, rotação por tamanho, sem prazo em dias; mascarar o IP é decisão pendente do PO) | Anti-abuso e segurança | Sim, à conta | Não |
| Nome de exibição | Gerado pelo servidor (o jogador não digita nome real) | Funcionamento do jogo | Sim | Visível a outros jogadores da mesa |
| Avatar e cosméticos escolhidos | Escolha dentro do app | Funcionamento do jogo | Sim | Visível a outros jogadores da mesa |
| Saldo de fichas, ledger, histórico de mãos | Fichas **virtuais** sem valor (`02`) | Funcionamento do jogo e prevenção de fraude | Sim | Não |
| Datas da conta, recompensas resgatadas e sessões de anúncio | Criação e último acesso; bônus e vídeos com data e valor; sessão do vídeo e o identificador da confirmação do Google | Funcionamento e prevenção de fraude | Sim | Não |
| Sinais de abuso | Contas envolvidas, tipo de sinal e referências às mãos (`04` A5) | Prevenção de fraude | Sim | Não |
| Registros técnicos (logs) e backups | Logs com o ID da conta; backup diário do banco, cifrado na cópia remota | Segurança e recuperação | Sim | Só com os provedores de hospedagem e de backup (a definir pelo PO) |
| Compras | **Nenhuma** (sem IAP na v1.0) | — | — | — |
| Localização precisa, contatos, fotos, microfone, câmera, saúde, finanças, mensagens | **Não coleta** | — | — | — |

Retenção: as mãos ficam 30 dias no banco e até mais 30 no backup remoto (D-150); os demais dados **não têm prazo definido** (`politica-de-privacidade.md` §8). Exclusão de conta/dados: **não existe** (`README.md` item 13). As duas lojas exigem a resposta.

## 3. Rascunho: Google Play, seção "Segurança dos dados"

Tudo abaixo é **proposta**; o PO decide.

| Pergunta do Play | Resposta proposta | Origem |
|---|---|---|
| O app coleta ou compartilha algum dado? | **Sim** | §1, §2 |
| Os dados são criptografados em trânsito? | **Sim** (HTTPS pelo Caddy no servidor, `03` §3.7 e §7; TLS no SDK) | `03`; Google |
| Os usuários podem pedir a exclusão dos dados? | **A definir**: depende do processo de exclusão (`README.md` item 13) | P-64 |
| **Localização aproximada** | Coletada (IP → localização geral, pelo SDK); **compartilhada** com o Google; finalidade: publicidade, análise, prevenção de fraude | §1 |
| **Informações pessoais: IDs de usuário** | Coletado (`users.id`, `device_hash`); compartilhado: **o `user_id` do SSV com o Google**; finalidade: funcionamento do app, prevenção de fraude | §1, §2 |
| **Dispositivo ou outros IDs** | Coletado e compartilhado (Ad ID e app set ID, pelo SDK); finalidade: publicidade, análise, prevenção de fraude | §1 |
| **Atividade no app: interações no app** | Coletada e compartilhada (SDK: toques, abertura, vídeo); finalidade: publicidade, análise | §1 |
| **Informações do app e desempenho: relatórios de falhas e diagnóstico** | Coletados e compartilhados (SDK); finalidade: análise, prevenção de fraude | §1 |
| **Atividade no app: outro conteúdo gerado pelo usuário / histórico** | Histórico de mãos e saldo ficam no servidor; **não** compartilhados com terceiros | §2 |
| Dados opcionais ou obrigatórios? | Os do SDK: **opcionais** só quanto ao Ad ID (o jogador pode zerá-lo). O restante **não é só do vídeo**: abrir o Perfil (num build com anúncio) já contata o Google, mesmo sem o jogador pedir vídeo. Se isso torna a coleta obrigatória na resposta do Play é decisão do PO e do advogado **[REVISÃO JURÍDICA]**; o que o UMP envia nesse contato não está confirmado (§1) | Google; §1 |

Pontos que o PO confere no Play Console:

1. **Declaração do ID de publicidade** ("Conteúdo do app → ID de publicidade"): **Sim**, usado para **Publicidade ou marketing**. É a que casa com a permissão `com.google.android.gms.permission.AD_ID` (§5).
2. A resposta "compartilhado com terceiros" para os dados do SDK é a que o Google orienta; os dados de anúncio não são "vendidos" no sentido da Apple, mas **não** afirme isso sem o advogado.
3. As respostas têm de bater com o que a **Política de Privacidade** diz (P-64) e com a mensagem configurada no AdMob (Privacidade e mensagens).

## 4. Rascunho: App Store, "App Privacy" (rótulos de privacidade) e ATT

| Pergunta | Resposta proposta |
|---|---|
| Coleta dados? | **Sim** |
| **Identificadores: ID do dispositivo** | Coletado (`device_hash` próprio; IDFA do SDK se o ATT for permitido). **Ligado à identidade do usuário: sim** (conta). **Usado para rastreamento: sim**, *se* houver anúncio personalizado com ATT permitido (a decisão final é do PO e do advogado, ver "Rastreamento" abaixo) |
| **Identificadores: ID de usuário** | Coletado (`users.id`); funcionalidade do app e prevenção de fraude |
| **Dados de uso: interação com o produto** | Coletado pelo SDK (anúncios e análise) |
| **Diagnóstico: dados de falha e de desempenho** | Coletado pelo SDK |
| **Localização: aproximada** | Coletada pelo SDK a partir do IP; publicidade |
| **Dados de uso: dados de publicidade** | Coletados pelo SDK |
| Compras, contatos, fotos, finanças, saúde, conteúdo do usuário | Não coleta |

**Rastreamento (ATT).** O app declara `NSUserTrackingUsageDescription` e a lista `SKAdNetworkItems` do Google no `Info.plist` (M4-T28). O **prompt do ATT** não é chamado por código do app: o formulário do UMP o mostra **se** o PO configurar no AdMob (Privacidade e mensagens) a **mensagem de explicação do IDFA**. Sem a configuração, o prompt não aparece, o SDK não recebe o IDFA e o app **não rastreia**; com ela, "rastreamento" passa a ser **sim** no rótulo e o ATT passa a ser exigido pela Apple. A resposta do rótulo tem de acompanhar essa escolha (P-206).

Também confira a **privacy manifest** (`PrivacyInfo.xcprivacy`) que o SDK da Google traz no framework, e a do app, no primeiro build.

## 5. Permissões que o SDK mescla no manifesto Android (P-198)

| Permissão | Quem declara | Para quê | Decisão |
|---|---|---|---|
| `android.permission.INTERNET` | app | falar com o servidor e o Google | fica |
| `com.google.android.gms.permission.AD_ID` | **app, de forma explícita (M4-T28)**; o SDK a mescla de qualquer jeito | ID de publicidade, pedido personalizado (conforme a escolha no UMP) | **fica**. Remover (`tools:node="remove"`) só se o PO decidir por anúncio **sempre** não personalizado, com revisão do Security (muda o que o SDK coleta) |
| `android.permission.ACCESS_NETWORK_STATE` | SDK (mesclada no build) | saber se há rede antes de pedir anúncio | fica (sem ação do app) |
| `android.permission.ACCESS_ADSERVICES_AD_ID`, `_ATTRIBUTION`, `_CUSTOM_AUDIENCE`, `_TOPICS` | SDK (mescladas no build, Privacy Sandbox) | atribuição e tópicos de anúncio em aparelhos com a API | ficam; sem ação do app. Aparecem no formulário via "Dispositivo ou outros IDs" e "Interações no app" |

**Conferir no primeiro build real** (este ambiente não tem Android SDK): `bundletool dump manifest --bundle app.aab` (ou `apkanalyzer manifest print app.apk`) e comparar com a tabela. Qualquer permissão fora dela volta ao Security.

## 6. O que falta (não é código do app)

| Item | Quem |
|---|---|
| Revisar, completar e publicar a **Política de Privacidade** (rascunho em `politica-de-privacidade.md`; os pontos em aberto estão no começo dela) | PO + advogado (P-64) |
| Decidir a política da **LGPD** para anúncio: `notRequired` = não personalizado (proposta) ou configurar a mensagem do AdMob também para o Brasil | PO + advogado (P-206) |
| Configurar no AdMob (Privacidade e mensagens): mensagem GDPR (EEA/Reino Unido/Suíça), mensagem de explicação do IDFA (ATT), idioma PT-BR | PO |
| Preencher os dois formulários com base neste rascunho | PO |
| Provar em aparelho: formulário do UMP (região forçada), prompt do ATT, manifesto mesclado, `nonPersonalizedAds` efetivo | PO + Mobile (P-207) |
| Capturar o tráfego de uma abertura que vai direto ao Perfil, sem vídeo (destino e dados); conferir o que o toque em `Privacidade dos anúncios` envia | PO (aparelho) + Mobile (P-215) |

**O que a Política de Privacidade precisa dizer sobre o contato com o Google** (SEC-R142-03) **[REVISÃO JURÍDICA]**. O rascunho já cobre os cinco itens (entre parênteses, a seção); o texto final é do PO e do advogado:

1. O Google é contatado ao **abrir o Perfil** (com o app aberto, no máximo uma atualização bem-sucedida a cada 24 h) e ao tocar num vídeo, **antes de qualquer resposta de consentimento**, e ao tocar em `Privacidade dos anúncios`, que abre o formulário do Google (política §6.1).
2. Para quê: saber se a lei da região exige o aviso de consentimento e o botão `Privacidade dos anúncios` (§6.1).
3. Quais dados vão: no mínimo o **endereço IP**; o restante conforme o que a P-215 medir (§1) (política §6.1).
4. A **base legal** desse contato, a definir pelo advogado. Não é o consentimento, porque o contato vem antes dele (política §5, em aberto).
5. Como o jogador revê a escolha: pelo botão `Privacidade dos anúncios` no Perfil, que só existe onde o UMP exige; o texto para as demais regiões é do advogado (política §6.3).

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-172 | Política em rascunho (`politica-de-privacidade.md`); §1: as 24 h valem só no mesmo processo do app; §2: datas, recompensas, sessões de anúncio, sinais de abuso, logs, backups e retenção; §6: onde a política cobre cada item (P-64, P-250) | Orquestrador / Mobile & Game Feel Dev |
| 2026-12-20 | D-096 | Primeira versão (M4-T28, P-170, P-198): dados do SDK segundo o Google, dados do Limiar, rascunho do Data safety e do App Privacy, permissões do manifesto | Mobile & Game Feel Dev |
| 2026-12-22 | D-118 | §1 e §6: terceiro contato com o Google (o toque em `Privacidade dos anúncios` abre o formulário do Google); a atualização do Perfil vale 24 h e é uma só com a do vídeo (P-272, P-274) | Mobile & Game Feel Dev |
| 2026-12-21 | D-110 | §1, §3 e §6: o contato com o Google não é mais só do vídeo (o Perfil atualiza o UMP, uma vez por sessão, e nada sem bloco de anúncio); o que o UMP coleta não está confirmado; o que a Política precisa dizer (SEC-R142-02, SEC-R142-03) | Mobile & Game Feel Dev |
| 2026-12-21 | D-104 | §1: `obtained` só diz que o jogador respondeu (a personalização segue o TC string que o SDK lê); abrir o Perfil passa a atualizar as informações de consentimento com o Google (SEC-R132-01, SEC-R132-02) | Mobile & Game Feel Dev |
