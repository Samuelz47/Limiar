<!-- Documento público (site, lojas e app). Fontes, escolhas e riscos: docs/release/README.md. -->

# Política de Privacidade do Limiar

Versão 1.0 · Vale a partir da publicação desta página. Endereço: <https://limiar.mastsoft.tech/privacidade>

## 1. Quem cuida dos seus dados

O controlador dos dados do Limiar ("o jogo") é **Samuel Gomes**, pessoa física, com o nome de estúdio **Mast Studio**.

**Canal de privacidade (dúvidas, pedidos e reclamações): mastsoftware.contato@gmail.com.** Como o Limiar é um projeto de pequeno porte, não há um encarregado (DPO) nomeado; esse e-mail faz esse papel.

## 2. Para quem é o jogo

O jogo é só para **maiores de 18 anos** e não é dirigido a crianças nem adolescentes. Se soubermos que uma conta é de menor de 18 anos, apagamos a conta e os dados dela. Pai, mãe ou responsável pode pedir isso pelo nosso e-mail.

A cada abertura, o app pergunta à loja do seu aparelho (Google Play ou App Store) se você tem 18 anos ou mais; a loja pode pedir a sua autorização.

- **Se ela informar que você é menor,** o jogo não abre. O bloqueio acontece só no aparelho: ele não nos avisa e não apaga sozinho uma conta que já exista. Peça a exclusão pelo nosso e-mail, com o código da conta que aparece na tela.
- **Se a idade estiver errada,** corrija na conta da loja: só ela muda essa informação. Por e-mail, ajudamos com a correção, a exclusão da conta e o reembolso, mas não conseguimos liberar o jogo daqui. Não mande documento.
- **Se a loja não informar a idade,** você joga, mas não compra fichas.
- **A resposta fica só na memória do app.** Não a gravamos nem a usamos em anúncios. Ao abrir uma compra, o servidor recebe apenas se ela está liberada ou não (4.3).

## 3. Resumo

- Você pode **excluir a conta** no app ou pelo site (seção 11).
- Você não precisa informar nome real, e-mail, telefone, senha nem documento para jogar.
- Guardamos o necessário para o jogo funcionar (fichas, itens, mãos jogadas) e para evitar abuso (códigos gerados a partir de um identificador do aparelho e do endereço de rede). Quando Amigos, sala privada e notificações de convite estiverem disponíveis no seu app, também tratamos os dados opcionais desses recursos (4.10).
- Há **vídeos premiados opcionais** do Google (AdMob). O app fala com o Google **antes** de você responder a qualquer aviso de consentimento (seção 7).
- **Não vendemos seus dados.** Não usamos ferramentas de análise nem de relatório de falhas além do que os kits do Google trazem: o de anúncios (seção 7) e, no Android, o do Play Games (4.4) e o de cobrança (4.3).

## 4. Quais dados tratamos

### 4.1 Conta e jogo (no nosso servidor)

| Dado | O que é |
|---|---|
| Identificador da conta | Um código aleatório criado pelo servidor |
| Nome no jogo | Gerado pelo servidor (algo como "adjetivo_animal_número"), sempre usado na mesa pública. Quando o recurso estiver disponível no seu app, você também pode escolher um **nick** opcional (4.10) |
| Datas e situação | Quando a conta foi criada, último acesso e se está ativa ou bloqueada |
| Fichas | Saldo e cada movimentação (bônus, apostas, prêmios, compra de itens), com data e o código da mesa |
| Recompensas | Quais bônus diários e vídeos você resgatou, quando e quanto |
| Itens | Itens de aparência liberados e em uso |
| Mãos jogadas | Quem estava em cada assento, as cartas (**inclusive as fechadas**), apostas, decisões e resultado. Só o servidor acessa; serve para auditoria, disputas e combate a trapaça |
| Acesso | Um código para manter você conectado; guardamos só a versão embaralhada (hash), com a validade |

### 4.2 Segurança e combate a abuso

| Dado | O que é |
|---|---|
| Identificador do aparelho | O app cria um número **aleatório** (não é o número de série, IMEI nem o ID de publicidade). O servidor guarda só um **código embaralhado** dele (hash com chave secreta). É o que garante um bônus de boas-vindas por aparelho |
| Endereço IP | Chega ao servidor em toda conexão. No banco, guardamos só códigos embaralhados do IP e da faixa de rede usados ao criar a conta. Durante o jogo, o IP fica na memória do servidor para limitar excesso de pedidos e não sentar na mesma mesa pública contas da mesma rede. Em alguns erros, ele também entra nos registros técnicos (4.7) |
| Sinais de abuso | Quando uma regra automática vê um padrão suspeito (várias contas, combinação de jogadas, falhas ao confirmar vídeos, abandono repetido), registramos as contas envolvidas, o tipo de sinal e as mãos |
| Ajustes e revisões | Cada ajuste manual de fichas e cada decisão sobre um sinal de abuso ficam registrados, com o motivo e quem operou |

Um código embaralhado continua sendo um dado ligado à sua conta: ele não torna a informação anônima. O mesmo vale para o que fica depois da exclusão com um código aleatório.

### 4.3 Compra de fichas

O pagamento é feito **só pela App Store ou pelo Google Play**: **nós não recebemos o número do seu cartão nem outro dado de pagamento**.

| Dado | O que é |
|---|---|
| Compra | A conta, o pacote, o número de fichas, o preço, a moeda e o país da loja, a loja, o número e o comprovante da transação (um código da loja, sem dado do cartão), a situação e as datas |
| Pedido de compra | Quando você toca em comprar, o servidor cria um código que liga a compra à sua conta, com a hora e o código embaralhado do aparelho (4.2), mesmo que você desista |
| Reembolso e fichas a devolver | Se a loja devolveu o dinheiro e quantas fichas ainda faltam descontar |
| Atendimento da compra | Cada reembolso ou revisão que fazemos à mão, com a data, o motivo e quem operou |
| Liberação por idade | A loja informa ao app se você tem **18 anos ou mais**. Ao abrir uma compra, o app manda ao servidor só se ela está **liberada ou não**, nunca a faixa de idade nem a resposta da loja. Não pedimos sua data de nascimento |

Se uma compra da App Store for recusada e ficar em dúvida, guardamos também a primeira conta cujo app a enviou ao nosso servidor, a hora e se outra conta a enviou também, para descobrir de quem é o pagamento e atender o jogador. Se essa primeira conta for excluída, apagamos a ligação com ela; a hora e a marca de que houve outra conta ficam no registro da compra.

À loja enviamos um **código da compra**, e não o identificador da sua conta. Se precisarmos devolver o dinheiro fora da loja, você nos informa uma chave Pix por e-mail, usada só para essa devolução; ela fica no e-mail e no comprovante, pelo prazo dos e-mails ligados a uma compra (seção 10).

Para a proteção contra fraude (limite de compras de quem acabou de começar a comprar e suspensão depois de reembolsos repetidos), usamos o código embaralhado do aparelho (4.2). O padrão de repasse de fichas depois de uma compra e de reembolsos repetidos pode virar um sinal de abuso, que uma pessoa analisa.

**No Android, o kit de cobrança do Google (Google Play Billing) liga quando você entra no lobby, mesmo que você nunca compre nada, e pode enviar diagnóstico ao Google.** O app não tem uma opção para desligar isso. Os dados que o kit envia são tratados conforme a [política de privacidade do Google](https://policies.google.com/privacy).

### 4.4 Salvar a conta e excluir

Se o seu celular já estiver com o **Google Play Games** (Android) ou o **Game Center** (iOS), o app pode usar esse perfil para salvar a conta e recuperá-la em outro aparelho. Não há cadastro nem senha, e recusar não impede de jogar. O app pode pedir essa entrada ao sistema já na abertura.

Na primeira abertura, se o perfil estiver disponível, a conta já nasce salva nele. Uma conta que já existe só é salva com o seu toque. **Quem usar esse perfil abre a conta em outro aparelho**, e não dá para trocar de perfil depois.

Do perfil, o nosso servidor guarda **somente um código embaralhado do identificador do jogador**. Não guardamos o nome, a foto, o e-mail nem os códigos de acesso da loja. O Google e a Apple tratam os dados do serviço de jogos deles conforme as políticas próprias.

**No Android, o kit do Google Play Games liga toda vez que o app abre, também para quem joga como convidado, recusa salvar a conta ou tem o jogo bloqueado pela idade.** O Google [declara](https://developer.android.com/games/pgs/data-collection) que o kit coleta sozinho dados de **uso** e de **diagnóstico**, para melhorar o próprio kit, e o nome de jogador e o avatar de quem tem conta de jogos. O Google não oferece uma opção para o app desligar essa coleta. Os dados vão criptografados, e você pode apagar os da sua conta de jogos no perfil do Play Games ou na sua conta Google.

Uma conta salva no Android não abre no iPhone pelo perfil de jogos, e vice-versa.

### 4.5 Anúncios

Quando você pede um vídeo, o servidor abre uma sessão de anúncio (um código de uso único ligado à sua conta, o número do vídeo do dia e a validade). O app envia ao Google o **identificador da conta** e esse código, sem nome, e-mail ou telefone. Depois o Google confirma ao nosso servidor que o vídeo foi exibido; guardamos o identificador dessa confirmação junto com o crédito das fichas. O que o kit do Google coleta por conta própria está na seção 7.

### 4.6 No seu aparelho

| O que fica | Onde |
|---|---|
| Dados de acesso, identificador da conta e identificador aleatório do aparelho | Armazenamento protegido do sistema (Keychain no iOS, Keystore no Android) |
| Preferências de som, vibração e redução de movimento | Armazenamento do app |
| Sua resposta a um aviso de privacidade dos anúncios, se houver | Guardada pelo kit do Google |
| Lembrete de pagamento que espera aprovação (só iPhone e iPad): código da conta, pacote e hora, por até 24 horas | Armazenamento protegido do sistema (Keychain) |

O lembrete é apagado quando a compra tem resposta, quando você exclui a conta pelo app ou, vencido o prazo, na abertura seguinte do app. Ele não é enviado a nós.

No Android, desinstalar o app ou limpar os dados apaga o que fica no aparelho, e o backup do sistema está desligado para o jogo. No iOS, os dados do Keychain **podem continuar no aparelho depois de desinstalar**, e a mesma conta volta ao reinstalar. **Desinstalar não apaga nada do nosso servidor**: para isso, peça a exclusão (seção 11).

### 4.7 Registros técnicos e cópias de segurança

- O servidor grava registros (logs) de funcionamento e segurança, que podem ter o identificador da conta, o código da mesa e códigos de conexão e de confirmação de vídeo.
- Não guardamos registro de acesso do servidor web. Mas, quando há uma falha (por exemplo, o servidor do jogo fora do ar ou um envio interrompido no meio), o **registro de erro** do servidor web pode guardar o **endereço IP** (mascarado ou, em alguns casos, inteiro), o programa usado (User-Agent), a função pedida e o horário, e, se for a confirmação de um vídeo, o identificador da conta e o código da sessão.
- Para apurar um caso de abuso ou diferença de fichas, quem opera o servidor pode guardar, fora do banco, cópias da mão, do registro e do diagnóstico. Elas só servem para apurar o caso.
- Fazemos cópia de segurança diária do banco. A nossa cópia que sai do servidor vai **cifrada**.
- A empresa de hospedagem também faz, por conta dela, **cópias automáticas semanais do servidor inteiro**, guardadas separadas dele ([como funciona](https://docs.hostinger.com/vps/snapshots-and-backups)). Elas incluem os dados desta seção.

### 4.8 Quando você nos escreve

Recebemos o seu e-mail e o que você contar na mensagem.

### 4.9 O que não coletamos

Nome real, documento, telefone, senha, localização precisa (GPS), contatos, fotos, câmera, microfone, mensagens dentro do jogo (não há chat) e dados de saúde. O Google pode estimar a **localização aproximada** pelo IP (seção 7). Quando a leitura de QR code estiver disponível no seu app, a câmera só abre se você tocar em ler e permitir: a leitura é feita no aparelho, e nenhuma imagem é guardada nem enviada.

### 4.10 Amigos, sala privada e notificações (quando o recurso estiver disponível no seu app)

Estes recursos são opcionais e valem apenas **quando estiverem disponíveis no seu app**:

| Dado | O que é |
|---|---|
| Nick e aceite das regras | O **nick** que você escolher (3 a 16 letras ou números, sem acento), a data em que aceitou as regras de conduta, a hora em que poderá trocar de novo (espera de 24 horas entre trocas) e o **nick anterior** por **7 dias** depois de uma troca, para que seus amigos reconheçam você. O nick aparece no lobby, no Perfil, para os seus amigos e na sala privada; na mesa pública continua o nome gerado pelo servidor |
| Código de amizade, amizades, pedidos e bloqueios | Um código aleatório de 10 letras e números para compartilhar, a lista de amigos (com a data de início e se o amigo está conectado ao jogo no momento, sem mostrar "em mesa", "visto por último" nem guardar histórico de conexão), os pedidos enviados e recebidos (que vencem em 30 dias) e os bloqueios. Também guardamos por **30 dias** o registro de relações encerradas (amizade desfeita, pedido recebido ou recusa) para permitir bloquear ou denunciar e evitar pedidos repetidos |
| Sala privada por link e convites | A sala de espera fica só na memória do servidor (acaba sem ninguém ou após 10 minutos sem atividade; o link vale no máximo 60 minutos, e o convite por notificação vale 10 minutos). Quem entra na sala por link **vê o nick e o avatar de todos na sala, mesmo sem ser amigo**. Guardamos por **30 dias** quem esteve na mesma sala que você (para poder bloquear ou denunciar mesmo depois de sair), os limites contra excesso de convites entre contas e as suas escolhas de silenciar convites (geral ou por amigo) |
| Denúncias | Quando alguém denuncia uma conta (por nick ofensivo, assédio ou outro motivo), guardamos quem denunciou, a conta denunciada, o motivo, o nick daquele momento, o nick anterior (se ainda estiver no prazo de 7 dias) e a data |
| Decisões de moderação | A decisão tomada por uma pessoa sobre uma denúncia, o motivo, quem decidiu e eventual medida aplicada (como nick apagado ou suspensão do acesso a Amigos) |
| Código do aparelho para notificação | Quando você ativa os avisos de convite, guardamos o código de entrega gerado pelo sistema do seu celular (Apple no iPhone e iPad; Google/Firebase Cloud Messaging no Android), a plataforma e a data do último uso (até 5 aparelhos por conta). A permissão só é pedida quando você escolhe ativar esses avisos, nunca na abertura do app |
| Convite por notificação | Usamos notificações **somente para avisar quando um amigo chama você para jogar** (nunca para propaganda). O aviso passa pela **Apple** ou pelo **Google** levando o código do convite e o texto da notificação, que por padrão traz o **nick de quem convida** (por exemplo, "Fulano te chamou para jogar"). **Quem recebe pode escolher esconder o nick** nas configurações do app: nesse caso, a notificação vai apenas como "Um amigo te chamou para jogar", sem enviar o nick à Apple nem ao Google |

No Android, para receber essas notificações, o app usa o serviço de mensagens do Google (Firebase Cloud Messaging, sem ferramentas de análise), tratado conforme a [política de privacidade do Google](https://policies.google.com/privacy). No iPhone e iPad, o aviso usa o serviço de notificações da Apple, conforme a [política de privacidade da Apple](https://www.apple.com/br/legal/privacy/). O código do link de amizade ou de sala privada vem depois do `#` no endereço e **nunca chega ao servidor do site**.

## 5. Para que usamos os dados e com que base legal

As bases são as do art. 7º da [Lei Geral de Proteção de Dados (LGPD)](https://www.planalto.gov.br/ccivil_03/_ato2015-2018/2018/lei/l13709.htm).

| Para quê | Dados | Base legal |
|---|---|---|
| Salvar a conta e recuperá-la em outro aparelho, quando você usa o perfil de jogos | Código embaralhado do identificador de jogador | Execução do contrato (V) |
| Oferecer o salvamento da conta pelo Google Play Games (Android) | Dados de uso e de diagnóstico que o kit do Google coleta (4.4) | Legítimo interesse (IX): sem o kit, não há como salvar nem recuperar a conta |
| Excluir a conta a seu pedido | Conta, fichas, identificadores | Obrigação legal (II) e execução do contrato (V) |
| Criar a conta e fazer o jogo funcionar | Conta, fichas, itens, mãos, acesso | Execução do contrato com você (inciso V) |
| Creditar a recompensa de um vídeo que você pediu | Identificador da conta, sessão de anúncio, confirmação do Google | Execução do contrato (inciso V) |
| Vender fichas, atender reembolsos e conter abuso | Registro da compra, conta, código do aparelho | Execução do contrato (V), obrigação legal fiscal e do consumidor (II) e defesa em disputas (VI) |
| Evitar contas múltiplas, combinação de jogadas, automação e fraude | Códigos do aparelho e do IP, mãos, sinais de abuso | Legítimo interesse: proteger o jogo e os jogadores (IX e art. 10) |
| Auditoria, disputas e correção de saldo | Mãos, movimentações, registros técnicos | Execução do contrato (V), legítimo interesse (IX) e defesa em disputas (VI) |
| Segurança, estabilidade e recuperação de desastres | Registros técnicos, cópias de segurança | Legítimo interesse (IX) e dever de segurança (art. 46) |
| Manter a cobrança do Google Play pronta e retomar compras não entregues (Android) | Diagnóstico que o kit de cobrança pode enviar (4.3) | Legítimo interesse (IX): sem o kit, não há compra nem entrega retomada |
| Saber se você tem 18 anos, para jogar e para comprar | Resposta de idade da loja, lida no aparelho | Obrigação legal: proteger menores, ECA Digital (inciso II) |
| Saber se a lei da sua região exige aviso de consentimento e o botão `Privacidade dos anúncios` | No mínimo o endereço IP | Legítimo interesse (IX). Não é consentimento, porque o contato acontece antes dele |
| Mostrar anúncios **não personalizados** nos vídeos, medir e evitar fraude | Dados do kit do Google (seção 7) | Legítimo interesse (IX): é o que sustenta o jogo grátis |
| Oferecer nick, Amigos, sala privada e suas preferências de convite (quando disponível no seu app) | Nick, código de amizade, amizades, pedidos, bloqueios, sala e preferências | Execução do contrato (inciso V) |
| Avisar no celular quando um amigo convida para jogar (quando disponível no seu app e ativado por você) | Código do aparelho para notificação, código do convite e nick de quem convida (se não estiver escondido) | Execução do contrato (V) e a sua escolha ao ativar as notificações no aparelho (consentimento, inciso I) |
| Receber e analisar denúncias, conter assédio e aplicar medidas de moderação (quando disponível no seu app) | Denúncias, histórico de 30 dias de relações e salas, decisões de moderação | Legítimo interesse: proteger os jogadores e o jogo (IX e art. 10) e defesa em disputas (VI) |

Onde a base é o legítimo interesse, usamos só o necessário. Você pode se opor escrevendo para o nosso e-mail; respondemos se o dado for indispensável para proteger o jogo.

## 6. Regras automáticas

O jogo não abre se a loja informar que você é menor de 18 anos (seção 2). Outras decisões também são automáticas: limitar a criação de contas por rede, dar o bônus de boas-vindas uma vez por aparelho e não sentar na mesma mesa pública contas do mesmo aparelho ou rede (na sala privada, quando o recurso estiver disponível no seu app, contas no mesmo aparelho também não ficam na mesma sala, mas pessoas da mesma casa podem jogar juntas em aparelhos diferentes). Com a compra de fichas, também limitar a 3 compras a cada 24 horas quem está na primeira semana comprando e suspender compras novas depois de três reembolsos em 180 dias. Quando Amigos e sala privada estiverem disponíveis no seu app, regras automáticas também recusam nicks fora do formato ou proibidos e limitam excesso de pedidos e convites. Os sinais de abuso e as **denúncias não punem ninguém sozinhos**: uma pessoa analisa antes. Você pode pedir a **revisão** de qualquer decisão automática pelo nosso e-mail (art. 20 da LGPD). No caso da idade, a revisão explica a decisão; quem corrige a informação é a loja.

## 7. Anúncios do Google (AdMob)

O jogo usa o kit de anúncios do Google (AdMob) e a ferramenta de consentimento dele (UMP). Só há **vídeos premiados**: sem banners e sem anúncios entre telas. Ver vídeos é opcional.

### 7.1 Quando o app fala com o Google

1. **Ao abrir o Perfil:** atualiza as informações de consentimento, sem mostrar aviso nem pedir anúncio (com o app aberto, no máximo uma vez a cada 24 horas quando dá certo).
2. **Ao tocar num vídeo:** atualiza o consentimento, mostra o aviso se for exigido e pede o anúncio.
3. **Ao tocar em `Privacidade dos anúncios`:** abre o formulário de privacidade do Google.

Os contatos 1 e 2 acontecem **antes de qualquer resposta sua**, para saber se a lei da sua região exige o aviso e o botão. Vai, no mínimo, o seu **endereço IP**.

### 7.2 O que o Google declara coletar

Pela documentação do kit de anúncios do Google: endereço IP (que pode indicar a localização aproximada), interações com o app e com o vídeo, diagnóstico (falhas, desempenho) e identificadores do aparelho (no Android, o ID de publicidade e o "app set ID"). O Google usa esses dados para publicidade, análise e prevenção de fraude, conforme a [política de privacidade dele](https://policies.google.com/privacy) e, para dados de anúncio, como controlador independente nos [termos entre controladores](https://business.safety.google/controllerterms/).

### 7.3 Sua escolha

- No Brasil, o app pede **anúncio não personalizado**.
- Onde o Google exige um aviso de consentimento, ele aparece antes do primeiro vídeo e vale a sua escolha, inclusive a recusa. Para mudar, use `Perfil → Privacidade dos anúncios` (o botão só aparece onde o Google exige).
- No iPhone, o app não pede permissão de rastreamento.
- No Android, você pode apagar ou redefinir o ID de publicidade nas configurações do sistema.

## 8. Com quem compartilhamos

| Quem | O quê |
|---|---|
| Outros jogadores da mesa pública | Seu nome gerado no jogo, avatar e itens visíveis, fichas na mesa, jogadas e as cartas que a regra revela. Nunca seu nick, IP, identificador do aparelho ou cartas fechadas não reveladas |
| Amigos e pessoas na mesma sala privada (quando disponível no seu app) | Seus amigos veem o seu nick, o seu nick anterior (por 7 dias após troca), o seu avatar e se você está conectado ao jogo. Quem está na sala privada por link vê o **nick e o avatar** de todos os presentes, **mesmo sem ser amigo** |
| Apple e Google, para notificações de convite (quando disponível no seu app) | O código do aparelho para notificação, o código do convite e o texto do aviso, que leva o **nick de quem convida**, salvo se quem recebe tiver escolhido esconder o nick nas configurações (4.10) |
| Google (anúncios e consentimento) | Identificador da conta e código da sessão do vídeo, mais o que o kit coleta (seção 7) |
| Empresa que hospeda o servidor | Os dados do servidor, para operá-lo, inclusive as cópias automáticas dele |
| Google (Google Cloud), que guarda a nossa cópia de segurança externa | Só a cópia **cifrada** (seção 9) |
| App Store e Google Play (e os serviços de jogos deles) | Distribuem o jogo, confirmam o perfil de jogos quando você o usa, no Android recebem os dados do kit do Play Games (4.4) e podem receber diagnóstico do kit de cobrança (4.3) e, nas compras, cobram o pagamento, conforme as políticas deles |
| Autoridades | Quando a lei ou uma ordem válida exigir |

Só trabalhamos com empresas que protegem os dados. Os avisos de operação enviados ao administrador levam só códigos de evento e contagens, sem dados de jogadores.

## 9. Onde os dados ficam e transferência para outros países

**O servidor do jogo e as cópias automáticas que a empresa de hospedagem faz dele ficam no Brasil.**

O Google trata dados fora do Brasil: os de anúncios, usando as [cláusulas-padrão da LGPD](https://business.safety.google/controllerterms/) (art. 33 da LGPD); os do kit do Play Games e do de cobrança, conforme os termos e a política dele; e os e-mails que você nos manda, no serviço de e-mail dele. Quando as notificações de convite estiverem disponíveis no seu app, a Apple e o Google também podem tratar os dados de entrega desses avisos (4.10) fora do Brasil, conforme as políticas próprias deles.

### A nossa cópia de segurança vai para os Estados Unidos

| O quê | Como é |
|---|---|
| O que acontece | Uma vez por dia, o nosso servidor **cifra** uma cópia do banco de dados do jogo (conta, fichas, itens, compras, mãos e os códigos da seção 4) e a envia pela internet ao **Google Cloud Storage**. A chave fica conosco: o Google não consegue abrir a cópia |
| Para quê | Só para recuperar o jogo depois de um desastre |
| Por quanto tempo | **30 dias**: o próprio armazenamento apaga sozinho. O Google pode levar até **180 dias** para remover de vez dos sistemas dele a cópia apagada, sempre cifrada |
| País de destino | **Estados Unidos** |
| Quem responde | Nós, o controlador: Samuel Gomes, **mastsoftware.contato@gmail.com**. O Google guarda a cópia em nosso nome, como operador: a Google Cloud Brasil, com a Google LLC, nos Estados Unidos |
| Com quem mais | O Google usa a cópia só para prestar o serviço. Para isso, pode contar com empresas do grupo dele e com os [prestadores que ele lista](https://cloud.google.com/terms/subprocessors), para operar o serviço e dar suporte |
| Segurança | Cifra antes do envio, conexão criptografada, armazenamento sem acesso público e uma credencial do nosso servidor que só envia e lê essa cópia: não apaga nem troca |
| Garantia legal | As cláusulas-padrão da [Resolução CD/ANPD nº 19/2024](https://www.gov.br/anpd/pt-br/acesso-a-informacao/institucional/atos-normativos/regulamentacoes_anpd/resolucao-cd-anpd-no-19-de-23-de-agosto-de-2024) (art. 33 da LGPD), que fazem parte do [contrato de dados do Google Cloud](https://cloud.google.com/terms/data-processing-addendum) ([texto das cláusulas](https://cloud.google.com/sccs/br-p2p-intra-group?hl=pt-br)). Se você pedir uma cópia pelo nosso e-mail, enviamos em até **15 dias**, sem custo |
| Seus direitos | Os da seção 11, pelo mesmo e-mail. Você também pode reclamar de nós à ANPD |

## 10. Por quanto tempo guardamos

"⏳" quer dizer que a limpeza automática desse prazo ainda está sendo construída.

| Dado | Prazo |
|---|---|
| Conta, nome, itens e saldo | Enquanto a conta existir. Não apagamos contas por falta de uso |
| Vínculo com o perfil de jogos, itens liberados, sessões e registro de bônus e vídeos | Enquanto a conta existir; apagados na exclusão |
| Movimentações de fichas | Enquanto o jogo existir, porque são o registro contábil das mesas; depois da exclusão, ficam só com um código aleatório |
| Registro das compras | **5 anos**, contados do 1º dia do ano seguinte à compra; com fichas a devolver, até quitar |
| Pedido de compra (4.3) | **180 dias**; apagado antes se a conta for excluída |
| Reembolsos e revisões de compra feitos à mão | Sem prazo automático nesta versão: explicam movimentações de fichas. Uma lista **cifrada** deles também vai para a cópia externa (seção 9) e cobre os últimos 40 dias ⏳ |
| Sessões de anúncio | **7 dias** depois de vencerem |
| Código de acesso (para manter conectado) | Apagado quando vence, 180 dias depois de emitido |
| Códigos embaralhados do IP e da rede do cadastro | **8 dias** a contar do cadastro |
| Marca de "bônus já usado" de conta excluída (aparelho e perfil de jogos, embaralhados) | **12 meses** depois da exclusão |
| Marca do aparelho nas compras de conta excluída | **180 dias** depois da exclusão |
| Mãos jogadas | **30 dias** no banco e mais **30 dias** nas cópias de segurança remotas (mais o prazo do Google para remover a cópia apagada, seção 9) |
| Nossas cópias de segurança | 7 dias no servidor e 30 dias na cópia remota; depois de apagada, o Google pode levar até 180 dias para removê-la de vez, sempre cifrada (seção 9). Exceção: se restaurarmos o banco a partir de uma cópia, ou se ele ficar travado para conferência, as cópias antigas do servidor não são apagadas até ele ser conferido e liberado. A cópia remota segue o prazo normal |
| Cópias automáticas do servidor feitas pela hospedagem | Semanais; cada uma fica até ser substituída por mais novas (a hospedagem guarda algumas recentes) |
| Lista de contas excluídas (para não voltarem numa restauração de cópia) | **40 dias** ⏳ |
| Sinais de abuso | **180 dias** |
| Ajustes manuais de fichas e decisões de revisão | Sem prazo automático nesta versão: explicam lançamentos de fichas |
| Nick, código de amizade, amizades, bloqueios e preferências de convite (quando disponível no seu app) | Enquanto a conta existir; apagados na exclusão |
| Nick anterior, após troca (quando disponível no seu app) | **7 dias** depois da troca; apagado antes na exclusão |
| Pedidos de amizade (quando disponível no seu app) | **30 dias** até vencerem (limpeza diária); na exclusão, os enviados são apagados e os recebidos perdem a ligação com a conta |
| Histórico de relação encerrada e de quem esteve na mesma sala (quando disponível no seu app) | **30 dias**; apagado antes na exclusão |
| Sala privada de espera, link e convites de sala (quando disponível no seu app) | A sala fica só na memória e acaba sem ninguém ou após **10 minutos** sem atividade; o link vale no máximo **60 minutos** e cada convite por notificação vale **10 minutos**. O registro dos convites e a contagem diária de salas e links que você cria ficam **24 horas** (limpeza diária); apagados antes na exclusão |
| Denúncias (quando disponível no seu app) | Até **180 dias**; depois de decidida, sai antes disso, junto com o registro da decisão (limpeza diária); na exclusão, denúncias feitas por você perdem a autoria e denúncias contra você perdem o nick, mantendo só o código aleatório da conta até o fim desse prazo |
| Decisões de moderação (quando disponível no seu app) | **Enquanto a punição durar** e, no mínimo, **40 dias** depois da decisão: 30 para você contestar e até 10 para decidirmos a contestação (limpeza diária) |
| Código do aparelho para notificação (quando disponível no seu app) | Apagado ao sair ou trocar de conta, ao excluir a conta, quando a Apple ou o Google informam que ele não existe mais, ou após **60 dias** sem uso |
| Cópias guardadas para apurar um caso | Até a apuração terminar e no máximo **30 dias** depois de copiadas |
| Registros técnicos (logs), inclusive de erro | Trocados por tamanho (até 3 arquivos de 10 MB por serviço); o mais antigo é substituído |
| E-mails de atendimento | **12 meses** depois de resolvido; ligados a uma compra, **5 anos** |
| Dados no seu aparelho | Até você apagar ou desinstalar (ver 4.6 sobre iOS) |
| Dados com o Google | Conforme a política do Google |

Um dado já apagado do banco pode continuar nas cópias de segurança até o prazo delas acabar, inclusive nas da hospedagem, que não editamos. Se uma cópia for restaurada, voltamos a apagar o que já tinha sido excluído, usando a lista de contas excluídas. Como essa lista vale 40 dias, não restauramos cópia mais antiga que isso, inclusive as da hospedagem. Quando o recurso Amigos estiver disponível no seu app, uma cópia restaurada pode trazer de volta uma amizade desfeita ou perder um bloqueio recente.

Podemos guardar um dado por mais tempo só se a lei obrigar, se uma autoridade pedir ou para nos defender numa disputa que já começou.

## 11. Seus direitos e como excluir a conta

Pela LGPD (art. 18), você pode pedir: confirmação de que tratamos seus dados, acesso, correção, anonimização, bloqueio ou eliminação do que for desnecessário, portabilidade, informação sobre com quem compartilhamos, informação sobre não consentir, revogação de consentimento e oposição. Escreva para **mastsoftware.contato@gmail.com** com o seu nome no jogo. Não cobramos nada e respondemos em até **15 dias**. Se não ficar satisfeito, você pode reclamar à [Autoridade Nacional de Proteção de Dados (ANPD)](https://www.gov.br/anpd/pt-br/canais_atendimento/cidadao-titular-de-dados).

### Excluir a conta

Esta seção vale para o jogo **Limiar**, do **Mast Studio**.

**Como pedir**
- **No app:** `Perfil → Excluir conta`, marcar `Entendi que não há volta.` e confirmar. A exclusão é na hora e **não tem volta**. Se você estiver numa mesa, você sai dela e a exclusão termina quando as fichas voltarem.
- **Pelo site, sem o app:** escreva para o nosso e-mail com o **código da conta** (aparece no Perfil) ou com o nome que você usa no jogo e mais **duas** informações que os outros jogadores não veem: o mês do cadastro, um tema de mesa comprado, o número do recibo de uma compra na loja ou onde a conta está salva (Google, Apple ou nenhum). Nome, saldo aproximado, último dia de jogo, avatar e verso das cartas não servem para confirmar, porque aparecem na mesa. Não excluímos por palpite.
- A exclusão pedida pelo site acontece **em até 30 dias** (7 quando o pedido traz o código da conta, um tema comprado ou um recibo). Nessa espera, quem abrir o app vê o aviso e pode **cancelar** (protege contra pedido de outra pessoa) ou excluir na hora. Se o pedido veio **sem o código da conta** e a conta foi usada durante a espera sem ninguém tocar em excluir, o pedido é descartado.
- A resposta ao e-mail é sempre a mesma, exista ou não a conta, e você pode mandar o código da conta ou mais informações.
- Conta suspensa também pode ser excluída, pelo site.

**O que é apagado:** o vínculo com o perfil de jogos, os acessos, os itens, as sessões de anúncio, o registro de bônus e vídeos, a carteira e o comprovante e o país guardados com as compras. Quando Amigos, sala privada e notificações estiverem disponíveis no seu app, também são apagados o nick (e o nick anterior), o código de amizade, as amizades, os pedidos enviados, os bloqueios, o histórico recente de relações e salas, as preferências de convite e os códigos do aparelho para notificação; nos pedidos recebidos a ligação com a sua conta é removida, e nas denúncias feitas por você a autoria é apagada. As **fichas que sobram, inclusive as compradas, são perdidas**. Excluir não é pedir reembolso. Se você quer reembolso, **peça antes de excluir** (Termos §5.1): depois da exclusão, só o número do recibo localiza a compra.

**O que fica, e por quê:**

| Fica | Por quê | Por quanto tempo |
|---|---|---|
| Um registro vazio da conta ("Conta excluída"), só com um código aleatório | As movimentações e as mãos apontam para ele | Enquanto o jogo existir |
| Movimentações de fichas, só com o código aleatório | São a contabilidade das mesas e dos outros jogadores e não podem ser editadas | Enquanto o jogo existir |
| Códigos embaralhados do IP e da rede do cadastro | Impedem burlar o limite de contas criando e apagando | Até 8 dias do cadastro |
| Marca de "bônus já usado" (aparelho e perfil, embaralhados), sem ligação com a conta | Impede excluir e criar de novo para ganhar o bônus | 12 meses |
| Marca embaralhada do aparelho junto do registro das compras, sem ligação com a conta | Impede excluir e recriar para escapar da suspensão de compras por reembolsos | 180 dias |
| Mãos em que você jogou | Apuração de trapaça e os outros jogadores da mesa | 30 dias depois de cada mão |
| Sinais de abuso, ajustes e revisões | Combate a fraude | Prazos da seção 10 |
| Denúncias contra a sua conta, **sem o seu nick** (só com o código aleatório), quando o recurso estiver disponível no seu app | Impedir que excluir a conta apague o histórico de assédio | Até 180 dias |
| Decisões de moderação, só com o código aleatório, quando o recurso estiver disponível no seu app | Manter o registro da decisão e cumprir eventual medida em vigor | Enquanto a punição durar e, no mínimo, 40 dias depois da decisão |
| Registro das compras, **sem o código da sua conta** | Reembolso e obrigação fiscal | 5 anos (seção 10) |
| Cópias de segurança | Não são editadas | Até 30 dias nas nossas, mais até 180 dias para o Google remover de vez a cópia externa apagada, sempre cifrada (seção 9); nas da hospedagem, até serem substituídas. As do servidor podem ficar mais tempo enquanto o banco, restaurado ou travado, não for conferido e liberado |

**O registro da compra não fica anônimo.** Tiramos dele o código da conta, mas a data e o valor ainda combinam com as movimentações de fichas que ficam, e o número da transação existe também na loja, que sabe quem comprou. Só usamos essa ligação para reembolso, disputa ou obrigação legal.

Veja também a página [Excluir conta](https://limiar.mastsoft.tech/excluir-conta).

## 12. Segurança

Usamos conexão criptografada (HTTPS), no banco de dados, guardamos os códigos de acesso, do aparelho e da rede só embaralhados, limitamos o que o programa do servidor pode fazer no banco e ciframos a nossa cópia de segurança que sai do servidor. Nenhum sistema é 100% seguro. Se um incidente puder causar risco ou dano relevante a você, avisaremos você e a ANPD nos prazos da [Resolução CD/ANPD nº 15/2024](https://www.in.gov.br/en/web/dou/-/resolucao-cd/anpd-n-15-de-24-de-abril-de-2024-556243024).

## 13. Mudanças nesta política

Podemos atualizar esta política. Mudanças importantes serão avisadas no jogo ou nesta página.
