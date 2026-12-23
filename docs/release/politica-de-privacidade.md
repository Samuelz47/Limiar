# Política de Privacidade do Limiar

> **RASCUNHO, NÃO PUBLICADO.** Não vale como política até o **PO** e um advogado revisarem, preencherem os pontos abertos e publicarem. Ela descreve o que o aplicativo e o servidor fazem em 2026-12-23. Se o código mudar, este texto muda junto.
>
> Versão: 0.1 (rascunho) · Vigência: `<data de publicação>` **[PO]**

## Pontos em aberto (apagar esta seção antes de publicar)

**[PO]** = decisão ou dado do dono do projeto. **[REVISÃO JURÍDICA]** = precisa de advogado.

| # | O que falta decidir ou conferir | Quem | Seção |
|---|---|---|---|
| 1 | Quem é o controlador (nome ou razão social, CNPJ/CPF, endereço) | PO + advogado | 1 |
| 2 | Encarregado (quem é, ou se há dispensa) e e-mail de contato público | PO + advogado | 1, 12 |
| 3 | Idade mínima: os Termos dizem 18 anos; a classificação das lojas está em aberto. E o que fazer com conta de menor | PO + advogado | 2 |
| 4 | Base legal de cada finalidade, inclusive do contato com o Google **antes** do consentimento | advogado | 5, 6 |
| 5 | LGPD e anúncio personalizado; mensagens configuradas no AdMob, inclusive a do IDFA (P-206) | PO + advogado | 6 |
| 6 | O que os SDKs do Google enviam de fato, sobretudo o de consentimento e o que acontece na abertura do app: medir em aparelho (P-215) | PO + Mobile | 6 |
| 7 | Provedores de hospedagem e de armazenamento do backup, em que país ficam e a regra de transferência internacional | PO + advogado | 7 |
| 8 | Prazos que hoje **não existem**: conta, carteira e movimentações, códigos de IP e de rede (P-78), sessões de anúncio (P-114), tokens de sessão, sinais de abuso, registros técnicos | PO + advogado | 8 |
| 9 | Direitos do titular, prazos de resposta, como confirmar a identidade de quem pede sem e-mail de cadastro | advogado + PO | 11 |
| 10 | Processo de exclusão de conta e dados: **hoje não existe** no aplicativo nem no servidor | PO + Backend | 11 |
| 11 | Revisão das decisões automáticas e canal de contestação | advogado | 9 |
| 12 | O registro de erro do servidor web guarda o endereço IP (4.5): decidir se o IP passa a ser mascarado; conferir se a configuração na VPS é igual à do repositório (não verificado). O caso da confirmação de vídeo foi visto só por leitura, sem teste | PO + Security | 4.5, 8 |
| 13 | URL pública desta política e o link dela no app, nas lojas e na mensagem do AdMob | PO | 13 |
| 14 | Cópias guardadas no servidor para apurar um caso (4.5): prazo máximo e regra para apagá-las (o roteiro do operador não define nenhum dos dois); prazo dos registros de ajuste manual e de revisão | PO + advogado | 4.2, 4.5, 8 |

---

## 1. Quem é responsável pelos seus dados

O controlador dos dados do Limiar ("o jogo") é `<nome ou razão social, CNPJ/CPF, endereço>` **[PO]** **[REVISÃO JURÍDICA]**.

Contato para assuntos de privacidade: `<e-mail de contato>` **[PO]**. Encarregado pelo tratamento de dados: `<nome e contato>` **[PO]** **[REVISÃO JURÍDICA]**.

## 2. Para quem é o jogo

Os Termos de Uso pedem **18 anos ou mais**, e o jogo não é dirigido a crianças. **[PO]** **[REVISÃO JURÍDICA]**: confirmar a idade mínima junto com a classificação das lojas e definir o que fazer se soubermos que um menor criou conta.

## 3. Resumo

- Não pedimos nome real, e-mail, telefone, senha nem documento. Você joga com uma **conta convidada**, criada automaticamente.
- Guardamos o necessário para o jogo funcionar (fichas, itens, mãos jogadas) e para evitar abuso (códigos gerados a partir de um identificador do aparelho e do endereço de rede).
- O jogo tem **vídeos premiados opcionais** do Google (AdMob). O aplicativo fala com o Google **antes** de você responder a qualquer aviso de consentimento (seção 6).
- Não vendemos fichas, não há compras no aplicativo e não usamos ferramentas de análise ou de relatório de falhas além do que vem no SDK de anúncios do Google.

## 4. Quais dados tratamos

### 4.1 Conta e jogo (no nosso servidor)

| Dado | Detalhe |
|---|---|
| Identificador da conta | Um código interno aleatório, criado pelo servidor |
| Nome de exibição | Gerado pelo servidor (algo como "adjetivo_animal_número"). Você não digita nome |
| Situação e datas da conta | Se está ativa ou bloqueada, quando foi criada e o último acesso |
| Fichas | Saldo e cada movimentação (bônus, apostas, prêmios, compras de itens), com data e o código da mesa. Fichas são virtuais, sem valor em dinheiro |
| Recompensas | Quais bônus diários e vídeos você resgatou, quando e quanto |
| Itens | Cosméticos desbloqueados e em uso |
| Mãos jogadas | Quem estava em cada assento, as cartas (**inclusive as fechadas**), as apostas, as decisões e o resultado. Só o servidor acessa; serve para auditoria, disputas e combate a trapaça |
| Sessão de acesso | Um código para manter você conectado; guardamos só uma versão embaralhada (hash) dele, com a validade |

### 4.2 Segurança e combate a abuso

| Dado | Detalhe |
|---|---|
| Identificador do aparelho | O aplicativo cria um número **aleatório** (não é o número de série, IMEI nem ID de publicidade). O servidor recebe esse número e guarda só um **código embaralhado** (hash com chave secreta) dele. O mesmo código acompanha o registro do bônus de boas-vindas |
| Endereço IP | O IP chega ao servidor em toda conexão. No banco, guardamos códigos embaralhados do IP e da faixa de rede **usados na criação da conta**. Durante o jogo, o IP é usado na memória do servidor, para limitar pedidos em excesso e não sentar na mesma mesa contas da mesma rede. Em caso de falha, ele também entra nos registros de erro (4.5) |
| Sinais de abuso | Quando uma regra automática detecta padrão suspeito (várias contas, combinação de jogadas, falhas na confirmação de vídeos, abandono repetido), registramos as contas envolvidas, o tipo de sinal e referências às mãos |
| Ajustes e revisões | Cada ajuste manual de fichas e cada decisão sobre um sinal de abuso ficam registrados no banco, com o motivo e quem operou |

Um código embaralhado continua sendo um dado pessoal ligado à sua conta: ele não torna a informação anônima.

### 4.3 Anúncios (vídeos premiados)

Quando você pede um vídeo, o servidor abre uma sessão de anúncio (um código de uso único ligado à sua conta, o número do vídeo do dia e a validade). O aplicativo envia ao Google o **identificador da conta** e esse código, sem nome, e-mail ou telefone. Depois, o Google confirma ao nosso servidor que o vídeo foi exibido; guardamos o identificador dessa confirmação junto com o crédito das fichas. O que o SDK do Google coleta por conta própria está na seção 6.

### 4.4 No seu aparelho

| O que fica | Onde |
|---|---|
| Dados de acesso, identificador da conta e identificador aleatório do aparelho | Armazenamento protegido do sistema (Keychain no iOS, Keystore no Android) |
| Preferências de som, vibração e redução de movimento | Armazenamento local do aplicativo |
| Sua resposta ao aviso de privacidade dos anúncios | Guardada pelo SDK do Google |

No Android, desinstalar o aplicativo ou limpar os dados apaga o que fica no aparelho, e o backup do sistema está desligado para o jogo. No iOS, os dados do Keychain **podem continuar no aparelho depois de desinstalar**, e a mesma conta volta ao reinstalar. Em nenhum dos dois casos desinstalar apaga os dados do servidor.

### 4.5 Registros técnicos e cópias de segurança

- O servidor grava registros (logs) de funcionamento e segurança, que podem conter o **identificador da conta**, o código da mesa, códigos de conexão e de confirmação de vídeo.
- Não mantemos registro de acesso do servidor web. Mas, quando o servidor do jogo está fora do ar ou fecha a conexão antes de responder, o **registro de erro** do servidor web guarda, de quem tentou usar o aplicativo, o **endereço IP**, a identificação do programa usado (User-Agent), o endereço da função acessada e o horário. O token de sessão enviado pelo aplicativo no Android e no iOS não aparece nesse registro.
- Se o servidor do jogo estiver fora quando o Google enviar a confirmação de um vídeo, esse registro de erro pode incluir também o identificador da conta e o código da sessão do vídeo.
- Os registros de erro do servidor web ficam só no servidor.
- Para apurar um caso (suspeita de abuso ou diferença nas fichas), quem opera o servidor pode guardar nele, fora do banco de dados, uma cópia de uma mão usada como prova (com cartas e contas), do registro (log) do servidor do jogo e do diagnóstico de um ajuste. Essas cópias **podem passar dos 30 dias das mãos**. Elas servem só para apurar o caso e devem ser apagadas quando a revisão terminar, com prazo máximo a definir **[PO]** **[REVISÃO JURÍDICA]**.
- Fazemos cópia de segurança diária do banco de dados, que inclui os dados acima guardados no servidor. A cópia enviada para fora do servidor é **cifrada**.

### 4.6 O que não coletamos

O Limiar não coleta nome real, e-mail, telefone, senha, documento, localização precisa (GPS), contatos, fotos, câmera, microfone, mensagens, dados de saúde nem dados de pagamento. O jogo não tem chat nem compras. O SDK do Google pode estimar a **localização aproximada** pelo IP (seção 6). Se você nos escrever, receberemos seu e-mail e o conteúdo da mensagem **[PO]**: definir por quanto tempo ficam.

A versão do aplicativo e o sistema (Android ou iOS) são enviados na criação da conta para conferência e não ficam guardados no banco.

## 5. Para que usamos os dados

| Finalidade | Dados | Base legal |
|---|---|---|
| Criar a conta e fazer o jogo funcionar | Conta, fichas, itens, mãos, sessão de acesso | **[REVISÃO JURÍDICA]** |
| Evitar contas múltiplas, combinação de jogadas, automação e fraude | Códigos do aparelho e do IP, mãos, sinais de abuso | **[REVISÃO JURÍDICA]** |
| Auditoria, disputas e correção de saldo | Mãos, movimentações de fichas, registros técnicos | **[REVISÃO JURÍDICA]** |
| Segurança, estabilidade e recuperação de desastres | Registros técnicos, cópias de segurança | **[REVISÃO JURÍDICA]** |
| Mostrar vídeos premiados e confirmar a recompensa | Identificador da conta, sessão de anúncio, confirmação do Google | **[REVISÃO JURÍDICA]** |
| Saber se a lei da sua região exige aviso de consentimento e o botão `Privacidade dos anúncios` | No mínimo o endereço IP (seção 6) | **[REVISÃO JURÍDICA]**: não pode ser o consentimento, porque o contato vem antes dele |
| Anúncio personalizado, medição e prevenção de fraude pelo Google | Dados do SDK (seção 6) | **[REVISÃO JURÍDICA]** |

## 6. Anúncios do Google (AdMob) e consentimento

O jogo usa o SDK do Google AdMob e a ferramenta de consentimento do Google (User Messaging Platform, "UMP"). Só há **vídeos premiados**: sem banners e sem anúncios entre telas.

### 6.1 Quando o aplicativo fala com o Google

1. **Ao abrir a tela de Perfil**: atualiza as informações de consentimento, sem mostrar aviso e sem pedir anúncio. Enquanto o app continua aberto na memória, não repete se a última atualização que deu certo tiver menos de 24 horas.
2. **Ao tocar num vídeo**: atualiza o consentimento, mostra o aviso se for exigido e pede o anúncio.
3. **Ao tocar em `Privacidade dos anúncios`**: abre o formulário de privacidade do Google.

Os contatos 1 e 2 acontecem **antes de qualquer resposta sua ao consentimento**. Eles servem para saber se a lei da sua região exige o aviso e o botão `Privacidade dos anúncios`. Vai, no mínimo, o seu **endereço IP**; o restante do que o Google recebe nesse momento ainda não foi confirmado **[PO]** (ponto 6 da lista inicial). Também não está confirmado se o SDK faz algum contato só por o aplicativo ser aberto **[PO]**.

### 6.2 O que o Google declara coletar

Segundo a documentação do SDK de anúncios do Google (conferir no dia da publicação **[PO]**):

- endereço IP, que pode indicar a localização aproximada;
- interações com o aplicativo e com o vídeo;
- diagnóstico (falhas, tempo de abertura, travamentos, consumo de energia);
- identificadores do aparelho: no Android, o ID de publicidade e o "app set ID"; no iOS, o IDFA, **somente** se você permitir o rastreamento.

O Google usa esses dados para publicidade, análise e prevenção de fraude, e os trata conforme a política dele: <https://policies.google.com/privacy> **[PO]**: conferir o link.

### 6.3 Sua escolha

- Onde o Google exige, um aviso de consentimento aparece antes do primeiro vídeo. O Google segue a escolha que você fizer nele, inclusive a recusa. Se o Google não liberar o pedido, não há vídeo (o jogo avisa que falta responder).
- Enquanto você não responde, e onde o aviso não é exigido, o aplicativo pede **anúncio não personalizado**. **[PO]** **[REVISÃO JURÍDICA]**: decidir se no Brasil haverá aviso próprio (P-206).
- Para rever a escolha: `Perfil → Privacidade dos anúncios`. O botão **só aparece onde o Google exige**. **[REVISÃO JURÍDICA]**: texto para as demais regiões.
- No iOS, a permissão de rastreamento só é pedida se essa mensagem estiver configurada **[PO]**; você pode mudá-la nos Ajustes do sistema.
- No Android, você pode apagar ou redefinir o ID de publicidade nas configurações do sistema.
- Ver vídeos é opcional. Sem eles, o jogo continua funcionando.

## 7. Com quem compartilhamos

| Quem | O quê |
|---|---|
| Outros jogadores da mesa | Nome de exibição, avatar e itens visíveis, fichas na mesa, suas jogadas e as cartas que a regra revela. Nunca seu IP, identificador do aparelho ou cartas fechadas não reveladas |
| Google (AdMob e UMP) | Identificador da conta e código da sessão do vídeo, mais o que o SDK coleta (seção 6) |
| Provedor que hospeda o servidor | Os dados do servidor, para operá-lo. `<nome e país>` **[PO]** |
| Provedor que guarda o backup | Somente a cópia **cifrada**. `<nome e país>` **[PO]** |
| Autoridades | Quando a lei ou ordem válida exigir **[REVISÃO JURÍDICA]** |

As lojas de aplicativos (Google Play e App Store) distribuem o jogo e tratam dados conforme as políticas delas. Os avisos de operação enviados ao administrador levam só códigos de evento e contagens, sem dados de jogadores.

**Transferência para outros países:** o Google, e possivelmente os provedores acima, tratam dados fora do Brasil. **[PO]** **[REVISÃO JURÍDICA]**: países e mecanismo legal.

## 8. Por quanto tempo guardamos

| Dado | Prazo hoje |
|---|---|
| Mãos jogadas | **30 dias** no banco de dados e até mais **30 dias** nas cópias de segurança remotas (salvo cópia guardada para apurar um caso, abaixo) |
| Cópias de segurança | 7 dias no próprio servidor e 30 dias na cópia remota, em funcionamento normal. Um dado apagado do banco pode continuar nelas até esse prazo acabar |
| Conta, nome, itens, saldo e movimentações de fichas, recompensas | **Sem prazo definido** **[PO]** **[REVISÃO JURÍDICA]** |
| Códigos do aparelho, do IP e da rede | **Sem prazo definido** (o limite de criação de contas olha 24 horas; a detecção de várias contas, 7 dias) **[PO]** |
| Sessões de acesso | Valem até 180 dias; o registro **não é apagado** depois, e não há prazo definido **[PO]** |
| Sessões de anúncio | **Sem prazo definido** **[PO]** |
| Sinais de abuso | **Sem prazo definido** **[PO]** |
| Registros de ajuste manual e de revisão (motivo e operador) | **Sem prazo definido** **[PO]** |
| Cópias guardadas para apurar um caso | Até a revisão terminar; **prazo máximo a definir** **[PO]** **[REVISÃO JURÍDICA]**. Podem passar dos 30 dias das mãos |
| Registros técnicos (logs), inclusive os de erro do servidor web, que têm o IP | **Sem prazo em dias**: até 3 arquivos de 10 MB por serviço, só no servidor; o mais antigo é substituído quando o limite de tamanho é atingido **[PO]** |
| Dados no seu aparelho | Até você apagar, desinstalar (ver 4.4 sobre iOS) ou o app substituí-los |
| Dados do Google | Conforme a política do Google |

## 9. Regras automáticas

Algumas decisões são automáticas: o jogo limita a criação de contas por rede e período, concede o bônus de boas-vindas uma vez por aparelho, não senta na mesma mesa contas do mesmo aparelho ou da mesma rede e marca padrões suspeitos para análise. Os sinais de abuso **não bloqueiam a conta sozinhos**: uma pessoa analisa antes. **[REVISÃO JURÍDICA]**: direito de pedir revisão, canal e prazos.

## 10. Segurança

Usamos conexão criptografada (HTTPS), guardamos códigos de acesso e identificadores do aparelho e de rede só de forma embaralhada, restringimos o que o programa do servidor pode fazer no banco de dados e ciframos a cópia de segurança que sai do servidor. Nenhum sistema é totalmente seguro. **[REVISÃO JURÍDICA]**: comunicação de incidentes.

## 11. Seus direitos e exclusão de dados

A Lei Geral de Proteção de Dados (LGPD) dá direitos a quem tem seus dados tratados. **[REVISÃO JURÍDICA]**: listar os direitos aplicáveis, como exercê-los e os prazos de resposta.

**Exclusão de conta e dados:** o jogo **ainda não tem** botão nem processo automático de exclusão. **[PO]**: definir o processo antes de publicar (as lojas exigem), inclusive:

- como pedir (no aplicativo e numa página na internet);
- como confirmar que a conta é de quem pede, já que não há e-mail de cadastro;
- o que é apagado, o que é anonimizado e o que precisa ser mantido (por exemplo, o registro de movimentação de fichas, que hoje não permite apagar linhas);
- o prazo, lembrando das cópias de segurança (seção 8).

Até lá, escreva para `<e-mail de contato>` **[PO]** informando o nome de exibição.

## 12. Contato

`<e-mail de contato>` **[PO]** (não usar e-mail pessoal sem decisão do PO). Você também pode procurar a Autoridade Nacional de Proteção de Dados (ANPD) **[REVISÃO JURÍDICA]**.

## 13. Mudanças nesta política

Podemos atualizar esta política. Mudanças importantes serão avisadas no aplicativo **[PO]**: o jogo ainda não tem tela de aviso nem link para a política. Endereço público: `<URL>` **[PO]**.
