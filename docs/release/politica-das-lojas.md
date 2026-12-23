# Política das lojas e do AdMob para o jogo (P-171)

> **Para quem:** o PO, antes de investir na publicação. **Data das consultas:** 2026-12-23. **Autor:** Game Designer & Economista.
> Não é parecer jurídico. Os pontos marcados **[REVISÃO JURÍDICA]** precisam de advogado.
>
> Cada afirmação é de um de três tipos: **Política** (o que a página oficial diz, com trecho), **Leitura** (interpretação nossa) e **Só a loja** (ninguém fora dela responde). As siglas `[G1]`, `[A1]` etc. apontam para a lista de fontes no fim.
>
> **Produto avaliado** (`01`, `02`, `ficha-da-loja.md`): cartas com rodadas de aposta em fichas virtuais, 4 a 6 assentos, bots, contas convidadas; sem compra no app, sem saque, sem prêmio; loja de cosméticos paga em fichas, sem item aleatório; login diário em sequência de 7 dias; vídeo premiado do AdMob que credita 300 fichas, até 3 por dia; público inicial no Brasil.

---

## Resumo para o PO

### Veredito

| Onde | Aceita o jogo? | Faixa etária esperada | O que pode travar |
|---|---|---|---|
| **Google Play** | **Sim, pela leitura da política.** Não é jogo de dinheiro real. Não achamos regra que proíba jogo de azar simulado | **18 anos no Brasil é o cenário provável** (critério da ClassInd). Quem decide é o questionário IARC | Classificação abaixo do devido; público-alvo que inclua crianças |
| **App Store** | **Sim, pela leitura das diretrizes.** A Apple chama isto de "Simulated Gambling" | **18+** (A18 no Brasil), porque há aposta em toda mão | Coreia exige número de classificação local; Brasil, Austrália e Singapura bloqueiam quem não provou ser adulto |
| **AdMob** | **Pode exibir anúncios** (a restrição publicada é só a jogo de dinheiro real) | — | **Dúvida aberta:** fichas de anúncio passam a outro jogador quando ele ganha a mão, e a regra do Rewarded pede recompensa intransferível |

Nenhuma fonte lida diz que este app é proibido. Nenhuma diz, com todas as letras, que um jogo como este está aprovado: a aprovação é caso a caso, na revisão de cada loja.

### Riscos, do maior para o menor

| # | Risco | Peso | Por quê |
|---|---|---|---|
| R1 | **Recompensa em fichas contestada pelo AdMob.** As fichas do anúncio entram na carteira, vão para a mesa e podem acabar com outro jogador | Alto | É a única fonte de receita prevista, e a política diz que ponto "que possa ser transferido a outra pessoa" não é permitido `[M1]` |
| R2 | **Classificação 18 anos no Brasil** (e 18+ na Apple). A `ficha-da-loja.md` hoje prevê "12 anos" e "12+/17+", e isso está desatualizado | Alto | Menos público; bloqueio de não verificados; declarar faixa menor pode gerar reclassificação `[B1]` `[B2]` `[A2]` |
| R3 | **Lei brasileira:** o jogo ser tratado como "jogo de azar ou equivalente" proibido para menores, o que exigiria verificação de idade sem autodeclaração e **vedar contas de menores** (o app cria a conta convidada sozinho, no primeiro acesso). **[REVISÃO JURÍDICA]** | Médio | O decreto fala em "equivalentes" "nos termos" de artigos sobre casas de jogos, bilhetes lotéricos e apostas, e não cita jogo simulado: dá para ler estreito ou largo `[B5]` `[B8]` |
| R4 | **AdMob não serve anúncio** sem site do desenvolvedor, `app-ads.txt` e aprovação na revisão de prontidão | Médio | Pré-requisito objetivo, que hoje não está no checklist `[M4]` `[M5]` |
| R5 | **Ficha da loja e capturas** com linguagem de aposta, faixa errada e a frase sobre "apostas reais" | Médio | Revisão humana e clima regulatório: o Brasil proibiu apostas de quota fixa em 2026 `[B6]` |
| R6 | **Login diário em sequência** pode pesar na classificação (recompensa por retorno) | Baixo | Critério D.6.5 da ClassInd (16 anos) e "pressure to play" do PEGI `[B1]` `[I2]`. Fica abaixo de R2 se o app já for 18 |

### Decisões que são suas, com a nossa recomendação

| # | Decisão | Recomendação |
|---|---|---|
| D1 | Qual faixa etária declarar | **Aceitar 18+.** Responder o questionário dizendo que há jogo de azar simulado e que ele é frequente; público-alvo só adulto. Os Termos e o FAQ já dizem 18 anos |
| D2 | Em quais países publicar na v1.0 | **Só Brasil** no início. Deixar a Coreia de fora enquanto não houver número de classificação |
| D3 | Manter o Rewarded pagando fichas apostáveis | **Manter, mas perguntar ao suporte do AdMob antes de publicar** (texto em §3.2). Se a resposta for não, as saídas são: (a) o vídeo paga algo que não vai à mesa (moeda só de cosméticos), ou (b) v1.0 sem anúncio. As duas mudam `02` |
| D4 | Contratar parecer jurídico | **Sim**, um só, com a lista de §5 |
| D5 | Configuração de anúncios | Manter bloqueada a categoria "Gambling & Betting (18+)", bloquear também "Social Casino Games" e as demais categorias adultas, e limitar o teto de classificação dos anúncios no app (task de código) |
| D6 | Corrigir a `ficha-da-loja.md` | **Sim**, com os trechos de §4 |
| D7 | Site do desenvolvedor para o `app-ads.txt` | Criar junto da página de Termos e Política (item 9 do `README.md` desta pasta) |

---

## 1. Google Play

### 1.1 É aceito como jogo de azar simulado?

**Política.** A proibição é sobre dinheiro real **e** prêmio de valor real: "we don't allow content or services that enable or facilitate users’ ability to wager, stake, or participate using real money (including in-app items purchased with money) to obtain a prize of real world monetary value." `[G1]`

Jogo simulado aparece em outro ponto: um app que queira exibir **anúncios de jogo de dinheiro real** não pode ter "simulated gambling content (for example, social casino apps; apps with virtual slot machines)" `[G1]`.

**Leitura.** O jogo não é de dinheiro real: não há dinheiro de entrada nem prêmio. É jogo de azar simulado (aposta, pote, blefe). Consequência prática: **não pode** exibir anúncio de casa de aposta.

**O que o transformaria em jogo de dinheiro real:** dinheiro (ou item comprado com dinheiro) posto na mesa **junto de** prêmio com valor real. No nosso caso, qualquer um destes abriria o problema: saque, troca de fichas por prêmio ou voucher, torneio com brinde, sorteio, ou venda de fichas somada a um jeito de transferir ou revender. Vender fichas sem saque não cai na definição do trecho acima, mas muda classificação e anúncios, e está fora do escopo da v1.0 (`AGENTS.md` regra 10).

**Só a loja.** Se o revisor aceita a apresentação do app.

### 1.2 Classificação etária

**Política.** "All apps must have a content rating from the IARC to be on Google Play." As respostas têm de ser exatas e mantidas em dia `[G2]`. No Brasil a classificação exibida é a da ClassInd, atribuída pelo IARC `[G3]` `[G4]`. No Brasil, EEE, Austrália, Indonésia, Singapura, Suíça e Reino Unido, para quem for identificado como menor, há "Blocking the acquisition and purchase of mature content (such as 18+ rated apps or games)" `[G3]`. A página do Brasil diz o mesmo e avisa que talvez seja preciso reenviar o questionário para receber a classificação nova da ClassInd `[G4]`.

**Política (governo).** O Guia Prático da ClassInd, 5ª edição (2025), tem o eixo "Interatividade", aplicável "a todas obras ou produtos classificáveis", e nele, sob "não recomendado para menores de 18 anos", o item D.7.2, "Funcionalidade de aposta ou simulação de jogos de azar": "Promove, simula ou incentiva a realização de apostas com moeda real, **ou** apresenta probabilidades, rankings ou resultados que reproduzem a lógica e a dinâmica de jogos de azar." `[B1]` (negrito nosso). O parágrafo seguinte liga o risco a apostar, "potencialmente envolvendo transações com moeda real".

**Leitura.** A primeira metade do texto não nos alcança (não há moeda real). A segunda, lida sozinha, alcança: a mesa reproduz a dinâmica de aposta. A redação é ambígua para jogo sem dinheiro; por isso tratamos **18 anos como cenário provável, não certo**. Outros critérios que já dão piso: publicidade no app, 12 anos (D.4.2); mecanismo de retorno frequente, 16 anos (D.6.5) `[B1]`. Anúncio de produto adulto dentro do app leva a 18 (D.7.6, e art. 51 da Portaria 1.048) `[B1]` `[B2]`.

**Outros países** (páginas do IARC e do PEGI, não do questionário): Austrália, mínimo R 18+ para jogo com "simulated gambling" `[I1]`; PEGI, "Simulation of gambling, like games of chance that are normally carried out in casinos or gambling halls, will be classified with a PEGI 18." `[I2]`; ESRB cita "simulated gambling" na faixa Teen e a escala genérica do IARC, na faixa 12+ `[I1]`. As páginas do Google e do IARC ainda listam jogo simulado sob PEGI 12 `[G3]` `[I1]`: divergem do site do PEGI, que usamos.

**Sem resposta.** O texto das perguntas do IARC e a regra que converte resposta em faixa não são públicos nas páginas lidas. Só o preenchimento no Play Console mostra o resultado.

### 1.3 Público-alvo e menores

**Política.** Nas regras para famílias, "Apps that include real or simulated gambling." está entre os exemplos de violação para apps voltados a crianças `[G5]`. Para o ECA Digital, o Google diz que "Você é responsável por determinar como o ECA Digital se aplica ao seu app distribuído no Brasil" e oferece a API Play Age Signals (beta) `[G4]`.

**Leitura.** Declarar em "Público-alvo e conteúdo" só a faixa de 18 anos ou mais. Se o parecer jurídico concluir que o app pode ser acessado por menores, avaliar a API de sinais de idade.

### 1.4 Textos, ícone e capturas

**Política.** "We don't allow apps with misleading, improperly formatted, non-descriptive, irrelevant, excessive, or inappropriate metadata, including but not limited to the app's description, developer name, title, icon, screenshots, and promotional images." E a ficha deve servir a um público geral: "Remember that your listing should be suitable for a general audience." `[G6]` Título, ícone e nome do desenvolvedor não podem indicar preço, ranking ou promoção `[G6]`. A política de dinheiro real dá como violação chamadas como "BET!" para apostar com dinheiro `[G1]`.

**Leitura.** Não achamos regra do Play que proíba a palavra "apostar" na ficha de um jogo simulado. O risco é parecer jogo de dinheiro. O ícone atual (lua e estrela) não tem ficha, roleta nem cifrão: sem problema.

### 1.5 Leis brasileiras que o Google cita

O ECA Digital (Lei 15.211/2025), com duas obrigações destacadas: usar os dados de faixa etária das lojas quando o app for voltado a crianças e adolescentes ou de acesso provável por eles, e não ter caixas de recompensa nesses jogos `[G4]`. A página é traduzida por IA e o próprio Google avisa que pode conter erros. Não temos caixa de recompensa: a loja vende item escolhido, com preço fixo, por fichas que não se compram.

---

## 2. App Store

### 2.1 É aceito?

**Política** (diretrizes, atualizadas em 2026-10-16) `[A1]`:
- 5.3: jogo e aposta "tend to be one of the most regulated offerings on the App Store".
- 5.3.3: compra dentro do app não pode vender crédito "for use in conjunction with real money gaming".
- 5.3.4: quem oferece "real money gaming" precisa de licença, restrição geográfica e app grátis.
- 3.2.2(x): o app pode incentivar ações, "such as by completing a level or watching an ad".

A definição de jogo de azar **real** é apostar com dinheiro real "or in-game currency that may be exchanged for real money"; a de **simulado** é "Betting or wagering without using real money or in-game currency that can be exchanged for real money." `[A2]`

**Leitura.** O jogo é "simulado" pela definição da própria Apple. As regras 5.3.3 e 5.3.4 não se aplicam. O vídeo premiado é permitido. Vira jogo real se as fichas puderem ser trocadas por dinheiro.

**Só a loja.** A regra 5.1.1(ix) pede que apps de áreas muito reguladas, entre elas "gambling", sejam enviados por pessoa jurídica `[A1]`. Lemos como voltada a jogo real, mas se a conta da Apple for de pessoa física, o revisor pode questionar.

### 2.2 Classificação etária

**Política** `[A2]` (a página não mostra data):

| Resposta sobre "Simulated Gambling" | Global | Brasil (autoclassificação) | Austrália | Coreia |
|---|---|---|---|---|
| Ocasional | 13+ | A12 | R 18+ | faixa 12+ |
| Frequente | **18+** | **A18** | R 18+ | faixa 17+, e só publica com número de classificação (RCN) |

No Brasil, só a presença de anúncio já dá A12 `[A2]`. Desde 2026-02-24, "Apple will block users in Australia, Brazil, and Singapore from downloading apps rated 18+ unless they have been confirmed to be adults through reasonable methods", e o desenvolvedor pode ter obrigação própria de confirmar a idade `[A3]`. A regra 2.3.6 exige respostas honestas `[A1]`.

**Leitura.** Todas as mãos têm aposta: a resposta honesta é "frequente", logo 18+. A ficha atual ("12+" ou "17+") usa a escala antiga.

### 2.3 Textos, ícone e capturas

**Política.** 2.3.8: "make sure your app and in-app purchase icons, screenshots, and previews adhere to a 4+ age rating even if your app is rated higher." `[A1]` A faixa 4+ não admite jogo de azar simulado `[A2]`. 2.3.7: nome de até 30 caracteres, sem marca de terceiro nem preço `[A1]`.

**Leitura.** É o ponto mais apertado da Apple: captura da mesa com o botão **APOSTAR** e o seletor de valor aberto é conteúdo de aposta numa imagem que a regra quer "4+". Preferir capturas do lobby, da loja de cosméticos e da mesa em momento de "Puxar ou Parar". **Só a loja** diz o que aceita.

### 2.4 Leis brasileiras que a Apple cita

Para a loja do Brasil, a Apple usa os selos do Ministério da Justiça na autoclassificação `[A2]`; sobe para 18+ o app que declarar caixa de recompensa `[A3]`; e oferece a API Declared Age Range para as obrigações de idade `[A3]`. Também exige licença da Secretaria de Prêmios e Apostas para app com aposta de quota fixa `[A2]`: não é o nosso caso, e essa modalidade foi proibida por medida provisória em setembro de 2026 `[B6]`.

---

## 3. AdMob

### 3.1 Pode exibir anúncios?

**Política.** A restrição de inventário sobre jogo é para quem "enables users to participate in online, real-money gambling or any internet-based game where money or other items of value are paid or wagered in exchange for the opportunity to win real money or prizes based on the outcome of the game." `[M2]`

**Leitura.** Não há prêmio real, então o app não cai na restrição. Não achamos certificação nem pedido prévio para o **app que exibe** anúncios.

Dois pontos fáceis de confundir:
- "Social Casino Games" na página de categorias sensíveis é categoria de **anúncio** (o anunciante), que o app pode bloquear; vem liberada. "Gambling & Betting (18+)" vem bloqueada `[M3]`.
- Se um dia o jogo **for anunciado** pelo Google Ads para ganhar usuários, o anunciante de "social casino" precisa de certificação, avisos de que é para adultos e de que não há dinheiro nem prêmio real, e não pode mirar menores. O Brasil está entre os países permitidos `[M6]`.

### 3.2 O Rewarded pode dar fichas usadas para apostar?

**Política** `[M1]`:
- Recompensa que não é dinheiro é permitida se for usável só dentro do app e intransferível: "physical items or loyalty points that can be transferred to another person are not permitted".
- "'Non-transferable' means a reward that is only redeemable and usable by the same user who received it, and is not directly convertible into direct monetary items or items that can be transferred to a third party."
- Dinheiro, cripto e vale-presente nunca.
- Antes de cada vídeo, dizer com clareza o que fazer e o que se ganha; o vídeo só toca se o jogador escolher, e dá para pular.

**Leitura.** A favor: a ficha não vale dinheiro, não sai do app e não há envio entre contas (`02` §7). Contra: numa mesa com outros humanos, a ficha perdida numa aposta passa a ser do outro. A política não fala de aposta dentro do jogo. **Não dá para afirmar nem um nem outro.** A tela de Recompensas já mostra o valor no botão ("ASSISTIR +300") e é opcional.

**Só a loja.** Pergunta sugerida ao suporte do AdMob (o PO envia):

> "Our free card game uses virtual chips with no real-world value: they cannot be bought, cashed out, gifted or exchanged for prizes. A rewarded ad grants a fixed number of chips. Players later wager chips against other players, so chips can move from one player's balance to another through gameplay. Does this reward comply with the 'non-transferable' requirement in your rewarded ads policy?"

### 3.3 Restrições de inventário, menores e certificação

**Política.**
- O app não serve anúncios por inteiro antes de ter `app-ads.txt` verificado e passar na revisão de prontidão `[M4]`; app reprovado fica sem anúncio `[M5]`.
- O SDK permite limitar a classificação dos anúncios (`maxAdContentRating`) e marcar o tratamento por idade, que substitui as antigas marcas de "criança" e "abaixo da idade de consentimento" `[M7]`.

**Leitura.** Com público 18+, não há marcação de criança a enviar. O app hoje envia `tagForUnderAgeOfConsent: false` no consentimento e **não** define teto de classificação (`mobile/lib/core/ads/`). Vale definir um teto e bloquear categorias adultas, porque no Brasil o anúncio exibido conta na classificação do app `[B1]` `[B2]`. O ECA Digital veda perfilamento para publicidade a crianças e adolescentes `[B4]`: se menores puderem chegar ao app, o caminho é anúncio não personalizado para eles. **[REVISÃO JURÍDICA]**

**Sem resposta.** Não achamos página do AdMob sobre o ECA Digital. A página de políticas do editor `[M8]` não traz regra específica sobre jogo simulado.

### 3.4 Leis brasileiras que o AdMob cita

Nenhuma, nas páginas lidas. O Brasil aparece na lista de exceções das restrições de jogo real `[M2]` e nas regras de anunciante do Google Ads `[M6]`, que não mudam nada para quem só exibe anúncio.

---

## 4. Textos da loja: trechos da `ficha-da-loja.md` em risco

O arquivo não foi editado. O que **não** dizer nem sugerir, em qualquer loja: que dá para ganhar dinheiro ou prêmio; que treina ou prepara para apostar de verdade; marcas, programas ou jogos de terceiros; que é para crianças; cifrão, cédula, ficha de cassino ou roleta no ícone.

| Trecho atual | Risco | Sugestão |
|---|---|---|
| Classificação: "Brasil 12 anos (provável)" | **Alto.** Contraria o critério D.7.2 `[B1]` | "18 anos (provável; o questionário confirma)" |
| App Store: "12+ (…) ou 17+" | **Alto.** Escala antiga; o certo é 18+ `[A2]` | "18+ (Simulated Gambling: frequente)" |
| Notas do IARC: não falam de frequência, público-alvo nem anúncios exibidos | Médio | Declarar público 18+ |
| "Jogar não garante sucesso em jogos de apostas reais." | Médio. Traz "apostas reais" para dentro da ficha e sugere parentesco com elas | Trocar por "Jogo somente para maiores de 18 anos." |
| Descrição longa: "Aposte, aumente, pague ou desista. Blefar também faz parte." | Baixo a médio. Descreve o jogo com verdade; é a linguagem mais "de aposta" da ficha | Manter se o PO aceitar 18+; se não, "Suba a parada, pague ou saia da mão" |
| Legenda de captura "Blefe e aposte" | Médio na Apple (2.3.8) | "Blefe na hora certa" |
| Capturas "reais da mesa" | Médio na Apple: botão APOSTAR visível | Escolher momentos sem o seletor de aposta |
| Subtítulo e descrição curta ("fichas de mentira", "arrisque, blefe e pare no limite") | Baixo | Manter |
| "Fichas virtuais, sem dinheiro de verdade" e o aviso de bots | Nenhum: ajudam | Manter. Acrescentar "maiores de 18" |
| Falta a frase "não oferece apostas nem prêmios" na descrição curta | Baixo | A descrição longa já diz; basta |

O `faq.md` e o `termos.md` já dizem 18 anos, e devem continuar coerentes com a faixa declarada.

---

## 5. Regras brasileiras para o advogado [REVISÃO JURÍDICA]

Só o que está no texto oficial; o enquadramento é do advogado.

| # | Norma | Trecho | Pergunta |
|---|---|---|---|
| J1 | Lei das Contravenções, art. 50, §3º, a `[B7]` | Jogo de azar é "o jogo em que o ganho e a perda dependem exclusiva ou principalmente da sorte" | Sem valor apostado nem prêmio, há jogo de azar? Há sorte "principalmente", num jogo com blefe e decisão? |
| J2 | ECA Digital (Lei 15.211/2025), arts. 6º IV e 9º `[B4]`; Decreto 12.880/2026, arts. 15 e 18 `[B5]` | Proibidos a menores: "jogos de azar, apostas, loterias e equivalentes, nos termos do disposto nos art. 80 e art. 81, caput, inciso VI, da Lei nº 8.069, de 13 de julho 1990, e no art. 26, caput, inciso I, da Lei nº 14.790, de 29 de dezembro de 2023" (detalhe abaixo) | A remissão limita "equivalentes" ao que esses artigos cobrem, ou um jogo simulado sem dinheiro cabe? Se couber, o que o app precisa fazer além da faixa 18 nas lojas? |
| J3 | ECA Digital, arts. 20 e 22 `[B4]` | Veda caixa de recompensa e perfilamento para publicidade a menores | Confirmar que a loja de cosméticos não é caixa de recompensa e como tratar anúncios |
| J4 | Guia da ClassInd, D.7.2 e D.6.5 `[B1]`; Portaria MJSP 1.048/2025, arts. 45, 48, 50 e 51 `[B2]` | App distribuído só em digital é autoclassificado pelo IARC; o MJSP pode revisar. O art. 50 manda exibir a faixa dentro do app nas categorias do art. 48 (entre elas, apps que "promovam a realização de apostas, conforme a Lei nº 14.790") | Qual a faixa correta? O art. 50 nos alcança? |
| J5 | MP 1.394/2026 `[B6]` | Proíbe apostas de quota fixa, inclusive sobre "eventos virtuais de jogos on-line", e manda as lojas impedirem produtos vedados (art. 21). A definição de aposta exige "determinado valor em risco na expectativa de obtenção de prêmio cujo montante é definido por fator de multiplicação" | Confirmar que não nos alcança. A MP tramita no Congresso, com prazo até 2027-03-04, e o texto pode mudar |
| J6 | LGPD | Já em aberto (P-64, P-206) | Incluir no mesmo parecer |

### Detalhe de J2

**O que cada artigo remetido cobre** `[B8]` `[B9]`:
- ECA, art. 80: dever de quem explora comercialmente bilhar, sinuca ou "casas de jogos, assim entendidas as que realizem apostas, ainda que eventualmente" de não deixar entrar nem permanecer criança ou adolescente. O texto fala de estabelecimento e de "local".
- ECA, art. 81, VI: proibição de **venda** a criança ou adolescente de "bilhetes lotéricos e equivalentes".
- Lei 14.790, art. 26, I: vedava a participação, como apostador, de "menor de 18 (dezoito) anos de idade" (lei das apostas de quota fixa). O texto do Planalto o marca como **revogado pela MP 1.394/2026**, que segue em tramitação.

**Leitura.** Os três tratam de casa de apostas, loteria e aposta paga, o que favorece a leitura estreita. O decreto não diz se a remissão limita ou só exemplifica.

**Se o inciso VI nos alcançar:**
- art. 15, I e II: verificação de idade eficaz e impedimento efetivo do acesso;
- art. 15, §2º: para os incisos VI a X, o fornecedor deve "vedar a criação de contas e perfis por crianças e adolescentes" e "identificar e remover" as que existirem. O app hoje cria a conta convidada em silêncio no primeiro acesso, sem perguntar idade.

**De onde vem a vedação à autodeclaração:**
- art. 9º, §1º, da **Lei** 15.211: para o que for "impróprio, inadequado ou proibido para menores de 18", verificação "a cada acesso", "vedada a autodeclaração" `[B4]`;
- art. 18, I, do **Decreto**: no cadastro, "vedado o desbloqueio por autodeclaração", mas para quem "oferte ou intermedeie a compra e a venda" dos produtos do art. 15, §1º, I a VII `[B5]`. O advogado avalia se isso alcança um app gratuito, sem venda. O art. 15 do decreto, sozinho, pede "mecanismos eficazes" e não fala em autodeclaração.

---

## 6. O que ficou sem resposta

| Pergunta | Motivo |
|---|---|
| Faixa que o IARC vai atribuir em cada país | Questionário só no console; regra não publicada |
| Se o Rewarded com fichas apostáveis é aceito | A política não trata; só o AdMob responde (§3.2) |
| Se os revisores aceitam as capturas e os textos | Julgamento caso a caso |
| Se existe norma do Ministério da Fazenda sobre jogo gratuito simulado | Busca em sites do governo não achou; isso não prova que não exista |
| Regulamentos da ANPD sobre verificação de idade | Não lidos nesta pesquisa |
| Regras de outros países além do resumo de §1.2 e §2.2 | Fora do público inicial |

---

## 7. Fontes (todas consultadas em 2026-12-23)

"Sem data" quer dizer que a página não mostra data de atualização.

**Google Play**
- `[G1]` Real-Money Gambling, Games, and Contests (sem data): https://support.google.com/googleplay/android-developer/answer/9877032?hl=en
- `[G2]` Content Ratings (sem data): https://support.google.com/googleplay/android-developer/answer/9898843?hl=en
- `[G3]` Content rating requirements (sem data): https://support.google.com/googleplay/android-developer/answer/9859655?hl=en
- `[G4]` Requisitos para o Brasil, com ECA Digital (sem data; tradução por IA): https://support.google.com/googleplay/android-developer/answer/6223646?hl=pt-BR
- `[G5]` Famílias (sem data): https://support.google.com/googleplay/android-developer/answer/9893335?hl=en
- `[G6]` Metadata (sem data): https://support.google.com/googleplay/android-developer/answer/9898842?hl=en

**AdMob e Google Ads**
- `[M1]` Policies for ad units that offer rewards (sem data): https://support.google.com/admob/answer/7313578?hl=en
- `[M2]` Google Publisher Restrictions (sem data): https://support.google.com/adsense/answer/10437795?hl=en
- `[M3]` List of sensitive categories (sem data): https://support.google.com/admob/answer/3150953?hl=en e Social Casino Games program: https://support.google.com/admob/answer/6166400?hl=en
- `[M4]` Verify your app with app-ads.txt (sem data): https://support.google.com/admob/answer/14538460?hl=en
- `[M5]` About app readiness (sem data): https://support.google.com/admob/answer/10564477?hl=en
- `[M6]` Google Ads, Gambling and games (sem data): https://support.google.com/adspolicy/answer/15132179?hl=en
- `[M7]` Targeting, SDK Android e Flutter: https://developers.google.com/admob/android/targeting e https://developers.google.com/admob/flutter/targeting
- `[M8]` Google Publisher Policies (sem data): https://support.google.com/adsense/answer/10502938?hl=en

**Apple**
- `[A1]` App Review Guidelines (atualizada em 2026-10-16): https://developer.apple.com/app-store/review/guidelines/
- `[A2]` Age ratings values and definitions (sem data): https://developer.apple.com/help/app-store-connect/reference/app-information/age-ratings-values-and-definitions/ . As tabelas (13+, 18+, A12, A18, Austrália, Coreia e RCN) foram lidas no HTML completo da página, baixado direto, e não em resumo de busca. Parte das leituras automáticas não traz as seções recolhidas: conferir abrindo cada seção no navegador
- `[A3]` Age requirements for apps distributed in Brazil, Australia, Singapore, Utah, and Louisiana (2026-02-24): https://developer.apple.com/news/?id=f5zj08ey

**IARC e PEGI**
- `[I1]` IARC, Ratings definitions (sem data): https://globalratings.com/ratings-definitions/
- `[I2]` PEGI, What do the labels mean? (sem data; cita mudanças de junho de 2026): https://pegi.info/what-do-the-labels-mean

**Governo brasileiro**
- `[B1]` Guia Prático de Classificação Indicativa: Audiovisual, Aplicativos e RPG, 5ª ed., 2025 (itens D.4.2, D.6.5, D.7.2, D.7.6): https://www.gov.br/mj/pt-br/assuntos/seus-direitos/classificacao-1/classind-audio-visual-2025-vs-10-nova-faixa.pdf
- `[B2]` Portaria MJSP nº 1.048/2025 (em vigor desde 2025-11-17; arts. 48 a 57 desde 2026-03-17): https://www.gov.br/mj/pt-br/assuntos/seus-direitos/classificacao-1/legislacao/portaria-1048.pdf
- `[B3]` Página do Guia de Classificação: https://www.gov.br/mj/pt-br/assuntos/seus-direitos/classificacao-1/paginas-classificacao-indicativa/guia-de-classificacao
- `[B4]` Lei nº 15.211/2025 (ECA Digital; em vigor desde 2026-03-17): https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2025/lei/l15211.htm
- `[B5]` Decreto nº 12.880, de 2026-03-18: https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2026/decreto/d12880.htm
- `[B6]` MP nº 1.394, de 2026-09-25: https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2026/mpv/mpv1394.htm e tramitação: https://www.congressonacional.leg.br/materias/medidas-provisorias/-/mpv/175871
- `[B7]` Decreto-Lei nº 3.688/1941: https://www.planalto.gov.br/ccivil_03/decreto-lei/del3688.htm
- `[B8]` Lei nº 8.069/1990 (ECA), arts. 80 e 81: https://www.planalto.gov.br/ccivil_03/leis/l8069.htm
- `[B9]` Lei nº 14.790/2023, art. 26: https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2023/lei/l14790.htm

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-173 | Criação: política do Google Play, App Store e AdMob para o jogo, com riscos e decisões do PO (P-171) | Game Designer & Economista |
