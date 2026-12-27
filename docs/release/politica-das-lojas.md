# Política das lojas e do AdMob para o jogo (P-171)

> **Para quem:** o PO, antes de investir na publicação. **Data das consultas:** 2026-12-23 (§7, venda de fichas: 2026-12-24). **Autor:** Game Designer & Economista.
> Não é parecer jurídico. Os pontos marcados **[REVISÃO JURÍDICA]** pediriam um advogado; o PO não tem um (2026-12-24), então cada um traz o que a fonte diz e o risco que sobra. **É pesquisa, não parecer.**
>
> Cada afirmação é de um de três tipos: **Política** (o que a página oficial diz, com trecho), **Leitura** (interpretação nossa) e **Só a loja** (ninguém fora dela responde). As siglas `[G1]`, `[A1]` etc. apontam para a lista de fontes no fim.
>
> **Produto avaliado** (`01`, `02`, `ficha-da-loja.md`): cartas com rodadas de aposta em fichas virtuais, 4 a 6 assentos, bots, contas convidadas; **compra de fichas com dinheiro real** pela cobrança da loja (D-184; `02` §8), sem saque, sem prêmio; loja de cosméticos paga em fichas, sem item aleatório; login diário em sequência de 7 dias; vídeo premiado do AdMob que credita 300 fichas, até 3 por dia; público inicial no Brasil.

---

## Resumo para o PO

> **Mudou em 2026-12-24 (D-184):** o jogo passa a vender fichas. O efeito nas lojas, no AdMob e na lei, mais o passo a passo do PO, está em **§7**. O resto do documento foi ajustado onde dependia de "ficha não se compra".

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
| R0 | **Vender fichas de um jogo com aposta, no Brasil** (P-567). **[REVISÃO JURÍDICA]** | Alto | Com dinheiro na entrada, cai o argumento de que não há dinheiro nenhum; e o país acabou de proibir a aposta de quota fixa. Detalhe em §7.5 |
| R1 | **Recompensa em fichas contestada pelo AdMob.** As fichas do anúncio entram na carteira, vão para a mesa e podem acabar com outro jogador | Alto | Era a única receita prevista (agora há também a venda de fichas), e a política diz que ponto "que possa ser transferido a outra pessoa" não é permitido `[M1]` |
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
| D4 | Contratar parecer jurídico | Sem advogado (D-176; o PO confirmou em 2026-12-24). O risco e a recomendação para a venda de fichas estão em §7.5: o PO decidiu lançar com a venda ligada (P-567) |
| D5 | Configuração de anúncios | Manter bloqueada a categoria "Gambling & Betting (18+)", bloquear também "Social Casino Games" e as demais categorias adultas, e limitar o teto de classificação dos anúncios no app (task de código) |
| D6 | Corrigir a `ficha-da-loja.md` | **Sim**, com os trechos de §4 |
| D7 | Site do desenvolvedor para o `app-ads.txt` | Criar junto da página de Termos e Política (item 9 do `README.md` desta pasta) |

---

## 1. Google Play

### 1.1 É aceito como jogo de azar simulado?

**Política.** A proibição é sobre dinheiro real **e** prêmio de valor real: "we don't allow content or services that enable or facilitate users’ ability to wager, stake, or participate using real money (including in-app items purchased with money) to obtain a prize of real world monetary value." `[G1]`

Jogo simulado aparece em outro ponto: um app que queira exibir **anúncios de jogo de dinheiro real** não pode ter "simulated gambling content (for example, social casino apps; apps with virtual slot machines)" `[G1]`.

**Leitura.** O jogo não é de dinheiro real: a ficha pode ser comprada, mas não há prêmio nem volta para dinheiro. É jogo de azar simulado (aposta, pote, blefe). Consequência prática: **não pode** exibir anúncio de casa de aposta.

**O que o transformaria em jogo de dinheiro real:** dinheiro (ou item comprado com dinheiro) posto na mesa **junto de** prêmio com valor real. No nosso caso, qualquer um destes abriria o problema: saque, troca de fichas por prêmio ou voucher, torneio com brinde, sorteio, ou venda de fichas somada a um jeito de transferir ou revender. Vender fichas sem saque não cai na definição do trecho acima, mas pesa na classificação, nos anúncios e na lei: §7.

**Só a loja.** Se o revisor aceita a apresentação do app.

### 1.2 Classificação etária

**Política.** "All apps must have a content rating from the IARC to be on Google Play." As respostas têm de ser exatas e mantidas em dia `[G2]`. No Brasil a classificação exibida é a da ClassInd, atribuída pelo IARC `[G3]` `[G4]`. No Brasil, EEE, Austrália, Indonésia, Singapura, Suíça e Reino Unido, para quem for identificado como menor, há "Blocking the acquisition and purchase of mature content (such as 18+ rated apps or games)" `[G3]`. A página do Brasil diz o mesmo e avisa que talvez seja preciso reenviar o questionário para receber a classificação nova da ClassInd `[G4]`.

**Política (governo).** O Guia Prático da ClassInd, 5ª edição (2025), tem o eixo "Interatividade", aplicável "a todas obras ou produtos classificáveis", e nele, sob "não recomendado para menores de 18 anos", o item D.7.2, "Funcionalidade de aposta ou simulação de jogos de azar": "Promove, simula ou incentiva a realização de apostas com moeda real, **ou** apresenta probabilidades, rankings ou resultados que reproduzem a lógica e a dinâmica de jogos de azar." `[B1]` (negrito nosso). O parágrafo seguinte liga o risco a apostar, "potencialmente envolvendo transações com moeda real".

**Leitura.** A primeira metade do texto não nos alcança (aposta-se ficha, não moeda real; com a venda, a distância diminui: §7.4). A segunda, lida sozinha, alcança: a mesa reproduz a dinâmica de aposta. A redação é ambígua para jogo sem dinheiro; por isso tratamos **18 anos como cenário provável, não certo**. Outros critérios que já dão piso: publicidade no app, 12 anos (D.4.2); mecanismo de retorno frequente, 16 anos (D.6.5) `[B1]`. Anúncio de produto adulto dentro do app leva a 18 (D.7.6, e art. 51 da Portaria 1.048) `[B1]` `[B2]`.

**Outros países** (páginas do IARC e do PEGI, não do questionário): Austrália, mínimo R 18+ para jogo com "simulated gambling" `[I1]`; PEGI, "Simulation of gambling, like games of chance that are normally carried out in casinos or gambling halls, will be classified with a PEGI 18." `[I2]`; ESRB cita "simulated gambling" na faixa Teen e a escala genérica do IARC, na faixa 12+ `[I1]`. As páginas do Google e do IARC ainda listam jogo simulado sob PEGI 12 `[G3]` `[I1]`: divergem do site do PEGI, que usamos.

**Sem resposta.** O texto das perguntas do IARC e a regra que converte resposta em faixa não são públicos nas páginas lidas. Só o preenchimento no Play Console mostra o resultado.

### 1.3 Público-alvo e menores

**Política.** Nas regras para famílias, "Apps that include real or simulated gambling." está entre os exemplos de violação para apps voltados a crianças `[G5]`. Para o ECA Digital, o Google diz que "Você é responsável por determinar como o ECA Digital se aplica ao seu app distribuído no Brasil" e oferece a API Play Age Signals (beta) `[G4]`.

**Leitura.** Declarar em "Público-alvo e conteúdo" só a faixa de 18 anos ou mais. Se o parecer jurídico concluir que o app pode ser acessado por menores, avaliar a API de sinais de idade.

### 1.4 Textos, ícone e capturas

**Política.** "We don't allow apps with misleading, improperly formatted, non-descriptive, irrelevant, excessive, or inappropriate metadata, including but not limited to the app's description, developer name, title, icon, screenshots, and promotional images." E a ficha deve servir a um público geral: "Remember that your listing should be suitable for a general audience." `[G6]` Título, ícone e nome do desenvolvedor não podem indicar preço, ranking ou promoção `[G6]`. A política de dinheiro real dá como violação chamadas como "BET!" para apostar com dinheiro `[G1]`.

**Leitura.** Não achamos regra do Play que proíba a palavra "apostar" na ficha de um jogo simulado. O risco é parecer jogo de dinheiro. O ícone atual (lua e estrela) não tem ficha, roleta nem cifrão: sem problema.

### 1.5 Leis brasileiras que o Google cita

O ECA Digital (Lei 15.211/2025), com duas obrigações destacadas: usar os dados de faixa etária das lojas quando o app for voltado a crianças e adolescentes ou de acesso provável por eles, e não ter caixas de recompensa nesses jogos `[G4]`. A página é traduzida por IA e o próprio Google avisa que pode conter erros. Não temos caixa de recompensa: a loja vende item escolhido, com preço fixo e conhecido antes. A compra de fichas também é de quantidade fixa.

---

## 2. App Store

### 2.1 É aceito?

**Política** (diretrizes, atualizadas em 2026-10-16) `[A1]`:
- 5.3: jogo e aposta "tend to be one of the most regulated offerings on the App Store".
- 5.3.3: compra dentro do app não pode vender crédito "for use in conjunction with real money gaming".
- 5.3.4: quem oferece "real money gaming" precisa de licença, restrição geográfica e app grátis.
- 3.2.2(x): o app pode incentivar ações, "such as by completing a level or watching an ad".

A definição de jogo de azar **real** é apostar com dinheiro real "or in-game currency that may be exchanged for real money"; a de **simulado** é "Betting or wagering without using real money or in-game currency that can be exchanged for real money." `[A2]`

**Leitura.** O jogo é "simulado" pela definição da própria Apple. As regras 5.3.3 e 5.3.4 não se aplicam, mesmo com a venda de fichas (§7.3). O vídeo premiado é permitido. Vira jogo real se as fichas puderem ser trocadas por dinheiro.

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

**Leitura.** Não há prêmio real, então o app não cai na restrição. Com a venda de fichas, a primeira metade do trecho ("money (…) paid or wagered") passa a nos descrever, e só a falta de prêmio real nos deixa fora: por isso a pergunta de §3.2 também cobre este ponto. Não achamos certificação nem pedido prévio para o **app que exibe** anúncios.

Dois pontos fáceis de confundir:
- "Social Casino Games" na página de categorias sensíveis é categoria de **anúncio** (o anunciante), que o app pode bloquear; vem liberada. "Gambling & Betting (18+)" vem bloqueada `[M3]`.
- Se um dia o jogo **for anunciado** pelo Google Ads para ganhar usuários, o anunciante de "social casino" precisa de certificação, avisos de que é para adultos e de que não há dinheiro nem prêmio real, e não pode mirar menores. O Brasil está entre os países permitidos `[M6]`.

### 3.2 O Rewarded pode dar fichas usadas para apostar?

**Política** `[M1]`:
- Recompensa que não é dinheiro é permitida se for usável só dentro do app e intransferível: "physical items or loyalty points that can be transferred to another person are not permitted".
- "'Non-transferable' means a reward that is only redeemable and usable by the same user who received it, and is not directly convertible into direct monetary items or items that can be transferred to a third party."
- Dinheiro, cripto e vale-presente nunca.
- Antes de cada vídeo, dizer com clareza o que fazer e o que se ganha; o vídeo só toca se o jogador escolher, e dá para pular.

**Leitura.** A favor: a ficha não vale dinheiro, não sai do app e não há envio entre contas (`02` §7). Contra: numa mesa com outros humanos, a ficha perdida numa aposta passa a ser do outro; e a mesma ficha agora também é vendida no app. A política não fala de aposta dentro do jogo. **Não dá para afirmar nem um nem outro.** A tela de Recompensas já mostra o valor no botão ("ASSISTIR +300") e é opcional.

**Só a loja.** Pergunta sugerida ao suporte do AdMob (o PO envia):

> "Our free-to-play card game (rated 18+) uses virtual chips. Chips can be obtained for free (daily login and rewarded ads) and can also be purchased with real money through Google Play Billing and Apple In-App Purchase. Chips can never be cashed out, exchanged for money, gifts or prizes, used outside the app, or sent directly to another user. A rewarded ad grants a fixed number of chips, shown before the ad. Players then wager chips against other players, so chips can move from one player's balance to another through gameplay.
>
> 1. Does this reward comply with the 'non-transferable' requirement in your rewarded ads policy?
> 2. Does selling the same chips as an in-app purchase change your answer?
> 3. Since no real money or prize can ever be won, is it correct that the app is not subject to the Online Gambling publisher restriction?"

Se já foi enviada a versão antiga, que dizia "they cannot be bought", **mandar esta como correção**: uma resposta baseada na frase errada não vale para o app. Se a resposta for não, a saída (a) do D3 continua servindo: o vídeo paga algo que não vai à mesa.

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

## 5. Regras brasileiras em dúvida [REVISÃO JURÍDICA]

Só o que está no texto oficial; o enquadramento seria de um advogado. Sem ele, a pergunta fica como risco aceito ou não pelo PO.

| # | Norma | Trecho | Pergunta |
|---|---|---|---|
| J0 | Venda de fichas (§7.5) | Art. 50 das Contravenções, art. 49 e 39 do CDC, Decreto 7.962 e Marco Legal | **A mais importante:** vender fichas sem saque, num jogo com aposta entre jogadores, é lícito a uma pessoa física no Brasil? |
| J1 | Lei das Contravenções, art. 50, §3º, a `[B7]` | Jogo de azar é "o jogo em que o ganho e a perda dependem exclusiva ou principalmente da sorte" | Com fichas que podem ser compradas, mas sem prêmio nem saque, há jogo de azar? Há sorte "principalmente", num jogo com blefe e decisão? |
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
- art. 15, §2º: para os incisos VI a X, o fornecedor deve "vedar a criação de contas e perfis por crianças e adolescentes" e "identificar e remover" as que existirem. Com a M4-T43, o app não cria conta quando a loja informa menor, mas cria sem sinal (opção B, §7.4).

**De onde vem a vedação à autodeclaração:**
- art. 9º, §1º, da **Lei** 15.211: para o que for "impróprio, inadequado ou proibido para menores de 18", verificação "a cada acesso", "vedada a autodeclaração" `[B4]`;
- art. 18, I, do **Decreto**: no cadastro, "vedado o desbloqueio por autodeclaração", mas para quem "oferte ou intermedeie a compra e a venda" dos produtos do art. 15, §1º, I a VII `[B5]`. Com a venda de fichas, há compra e venda no app; falta saber se o jogo é um dos produtos do inciso VI (§7.4). O art. 15 do decreto, sozinho, pede "mecanismos eficazes" e não fala em autodeclaração.

---

## 6. O que ficou sem resposta

| Pergunta | Motivo |
|---|---|
| Faixa que o IARC vai atribuir em cada país | Questionário só no console; regra não publicada |
| Se o Rewarded com fichas apostáveis é aceito | A política não trata; só o AdMob responde (§3.2) |
| Se os revisores aceitam as capturas e os textos | Julgamento caso a caso |
| Se existe norma do Ministério da Fazenda sobre jogo gratuito simulado | Busca em sites do governo não achou; isso não prova que não exista |
| Se o sinal de idade da loja basta para um jogo com aposta simulada e venda de fichas | O guia da ANPD não cita o caso. O PO aceitou o risco com a opção B (§7.4, D-205) |
| Se vender fichas sem saque é lícito | A lei não trata do caso, e o STF ainda julga o Tema 924. Risco aceito pelo PO (§7.5, P-567) |
| Quais impostos o PO paga na venda e como declarar | Os contratos deixam a conta com ele (§7.6), sem dizer quais; contador |
| Se só anúncio, sem venda, já torna público o endereço no Play | A página diz "monetize on Google Play", sem definir. Com a venda, a pergunta perde efeito |
| Regras de outros países além do resumo de §1.2 e §2.2 | Fora do público inicial |

---

## 7. Venda de fichas com dinheiro real (D-184, D-190)

As regras do jogo estão em `02` §8. Aqui está o que as lojas, o AdMob e a lei pedem. Consultas em 2026-12-24.

### 7.1 O que muda, em uma tela

| Onde | Continua aceito? | O que muda |
|---|---|---|
| **Google Play** | **Sim, pela leitura.** Sem prêmio de valor real, segue fora da regra de dinheiro real | Cobrança do Play obrigatória; endereço completo do PO fica público |
| **App Store** | **Sim, pela leitura.** A ficha comprada não volta a ser dinheiro, então segue "Simulated Gambling" | In-App Purchase, contrato de apps pagos; ficha comprada não pode vencer |
| **AdMob** | **Sem resposta.** A dúvida do prêmio intransferível fica mais delicada, porque a mesma ficha agora também se vende | Pergunta nova em §3.2 |
| **Lei brasileira** | **É o maior risco, e está aberto.** Há dinheiro pago para ter fichas que se apostam | §7.5; P-567 |

**Decisão do PO:** lançar com a venda ligada (§7.5). Por isso, P-568 (idade) e P-569 (dados do vendedor) têm de estar resolvidas **antes do lançamento**. O `02` §8.9 pede uma chave para desligar a venda sem publicar o app de novo.

### 7.2 Google Play

**Política.**
- Moeda virtual vendida no app "must use Google Play's billing system", e "In-app virtual currencies must only be used within the app or game title for which they were purchased." `[G7]`
- A cobrança do Play **não** pode ser usada em "content or services that facilitate online gambling" `[G7]`: vale para jogo de dinheiro real, cuja definição inclui apostar "in-app items purchased with money" **para ganhar** "a prize of real world monetary value" `[G1]`.
- Preço e condições claros, e o preço mostrado no app igual ao da tela de cobrança `[G7]`.
- Compra não confirmada pelo desenvolvedor em 3 dias é devolvida sozinha `[G8]`.
- Reembolso: o Google pode devolver pelas regras dele; depois de 48 h da compra, manda o jogador falar com o desenvolvedor, que resolve "de acordo com a legislação e as próprias políticas aplicáveis" `[G9]` `[G21]`. O PO também pode devolver pelo Play Console, "in accordance with your policy" `[G10]`.
- A lista de compras anuladas cobre pedido do jogador, contestação no cartão e devolução, só dos últimos 30 dias; devolução do desenvolvedor sem a opção de revogar não aparece. O Google pede regra igual para todos, gradual e avisada ao jogador `[G11]`.

**Leitura.** Faltando saque e prêmio, a compra não transforma o jogo em dinheiro real. O que transformaria: saque, brinde, ou um mercado de fichas tolerado por nós. Por isso o `02` §8.7 vigia o repasse. A dívida de fichas do `02` §8.6 é a "revogação" que o Google descreve.

**Só a loja.** Se a opção de revogar aparece no Play Console para compra avulsa, ou só pela API (a ajuda lida só a descreve para assinatura).

### 7.3 App Store

**Política** `[A1]`:
- 3.1.1: moeda do jogo só por In-App Purchase; "Any credits or in-game currencies purchased via in-app purchase may not expire".
- 5.3.3: In-App Purchase não pode comprar crédito "for use in conjunction with real money gaming of any kind".
- 2.3.2: descrição e capturas têm de avisar o que exige compra à parte.
- Reembolso: o jogador pede à Apple (reportaproblem.apple.com) `[A4]`. A Apple avisa o servidor, e orienta tratar o saldo do jogo e explicar ao jogador `[A5]`. Ela também pode **desfazer** um reembolso, e aí o conteúdo tem de voltar `[A6]`.
- No pedido de reembolso, a Apple pode perguntar ao servidor quanto foi consumido (`CONSUMPTION_REQUEST`). A resposta vai em até 12 h, pode pedir a recusa (`DECLINE`), e é **um** dos fatores da decisão. Só com consentimento válido do cliente; sem ele, "don't respond" `[A17]`. Fica para depois da v1.0 (`02` §8.9).
- Na revisão, a Apple "evaluates your In-App Purchases in the same sandbox environment you use for testing", sem cobrança real. Só funciona com o contrato de apps pagos em vigor, e restrição de compra por loja ou aparelho tem de ser avisada nas notas da revisão `[A16]`.

**Leitura.** O servidor precisa aceitar o sandbox durante a revisão, sem virar ficha grátis para todos: a regra está no `02` §8.5. A definição de "Gambling" da Apple exige dinheiro real ou moeda do jogo "that may be exchanged for real money" `[A2]`. A nossa se compra, mas não se troca de volta: segue "Simulated Gambling", 18+. O questionário também passa a declarar compras no app.

**Só a loja.** Vender crédito aumenta a chance de o revisor aplicar a 5.1.1(ix), que pede pessoa jurídica para "gambling" (§2.1). A conta do PO é de pessoa física.

### 7.4 Classificação e idade

Links de §7.4 consultados em 2026-12-24. **O PO aprovou a opção B em 2026-12-24 (D-205; proposta na D-202).** O código é a M4-T43, com a spec em `02` §8.3 e `05` §4.9 (D-213), que valem sobre §7.4.5.

#### 7.4.1 Classificação

**Política (governo).** No [Guia da ClassInd](https://www.gov.br/mj/pt-br/assuntos/seus-direitos/classificacao-1/classind-audio-visual-2025-vs-10-nova-faixa.pdf), compra com moeda real que melhora o desempenho no jogo é critério de **14 anos** (D.5.1), e a compra aparece como aviso "Compras on-line" (F.2). O aviso F.3 cobre "mecanismos de aposta ou jogos de azar com valores monetários".

**Leitura.** A compra sozinha não passa de 14. Mas o D.7.2 (18 anos) fala do risco "potencialmente envolvendo transações com moeda real": com venda de fichas, **18 anos deixa de ser só provável e passa a ser o esperado**. Não há item aleatório, então o D.7.5 (caixa de recompensa) não nos alcança. O questionário do IARC tem de ser respondido de novo se a venda entrar depois da primeira publicação. A ClassInd classifica; não achamos nela regra sobre **como** confirmar a idade num jogo como este.

#### 7.4.2 O que a lei e as lojas pedem

**A lei tem duas leituras para o Limiar** ([Lei 15.211](https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2025/lei/l15211.htm), o ECA Digital; [Decreto 12.880](https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2026/decreto/d12880.htm)). Qual vale depende de o jogo ser "equivalente" a jogo de azar (§5, J2), e isso não tem resposta oficial.

| Leitura | O que se aplica |
|---|---|
| **Estreita:** não é jogo de azar, mas é impróprio para menor por ser 18+ (Decreto, art. 2º, I) | Art. 14: seguir a classificação, proteger por padrão e dar supervisão parental. **Art. 26:** quem é de "acesso provável" por menores tem de **receber o sinal de idade** e adaptar o serviço. O [guia de fornecedores da ANPD](https://www.gov.br/anpd/pt-br/centrais-de-conteudo/materiais-educativos-e-publicacoes/guia-fornecedores-de-produtos-ou-servicos-de-tecnologia-da-informacao.pdf/@@display-file/file) **presume** esse acesso para jogo eletrônico (a presunção pode ser afastada com justificativa) |
| **Larga:** é "equivalente" (art. 15, §1º, VI) | Verificação de idade "a cada acesso", "vedada a autodeclaração" (Lei, art. 9º, §1º); impedir o acesso; **proibir conta de menor e remover as que existirem** (Decreto, art. 15, §2º); como vendemos fichas, checar no cadastro ou na compra (art. 18). O [guia de aferição da ANPD](https://www.gov.br/anpd/pt-br/centrais-de-conteudo/materiais-educativos-e-publicacoes/guia-mecanismos-de-afericao-de-idade.pdf/@@display-file/file) diz que, para produto proibido, a verificação é do fornecedor, **"independentemente do sinal de idade recebido"** |

- O mesmo guia diz que o sinal da loja pode bastar "em especial" em "situações de menor risco ou de fornecedores de menor porte", e que o fornecedor deve ter contingência para falhas. Também admite conferir a idade só quando o jogador chega à **função de risco**. **Leitura:** no Limiar a função de risco é o próprio jogo de aposta, não só a compra.
- **Supervisão parental (art. 14). Leitura:** barrando o menor, o jogo não fica disponível para ele, e não há o que os responsáveis supervisionarem. Nenhuma fonte lida diz isso com todas as letras.
- As [perguntas e respostas da ANPD](http://www.gov.br/anpd/pt-br/assuntos/eca-digital/perguntas_respostas_eca_digital_30072026.pdf/@@display-file/file) dizem que nem todo jogo precisa aferir idade e que a única vedação expressa a jogo eletrônico é a caixa de recompensa; no mesmo documento, jogo de azar está na lista do que é proibido.
- **Prazo:** adaptação até **2027-03-17**; fiscalização das soluções a partir de 2027-03-18 ([ANPD](https://www.gov.br/anpd/pt-br/assuntos/noticias/anpd-publica-guia-sobre-mecanismos-de-afericao-de-idade-e-estende-prazo-para-plataformas-se-adaptarem-a-implantacao-dessas-solucoes)). A lei já vale desde 2026-03-17.
- **Se der errado** (Lei, art. 35): advertência com até 30 dias para corrigir; multa de até 10% do faturamento no Brasil ou, sem faturamento, de R$ 10 a R$ 1.000 por usuário cadastrado, até R$ 50 milhões por infração; suspensão ou proibição pela Justiça.

**O que as lojas entregam.**

| | Google Play (Play Age Signals) | Apple (Declared Age Range) |
|---|---|---|
| No Brasil | [A partir de janeiro de 2027](https://developer.android.com/distribute/age-appropriate-experiences/regional-protections), o sinal passa a ser enviado **obrigatoriamente**. Ainda em [beta](https://developer.android.com/google/play/age-signals/overview) | O usuário (ou responsável) [precisa concordar](https://developer.apple.com/support/age-assurance/) em compartilhar |
| Versão do sistema | [Android 6.0 ou mais novo](https://developer.android.com/google/play/age-signals/use-age-signals-api), app instalado pelo Play | A API existe desde o [iOS 26](https://developer.apple.com/documentation/declaredagerange); a Apple diz que **no Brasil exige o [iOS 27.1](https://developer.apple.com/support/age-assurance/)** |
| O que vem | Faixa (como `18+`) e [como a idade foi obtida](https://developer.android.com/google/play/age-signals/understand-age-signals-responses). No nível A, o Google "pode ou não" ter conferido | Faixa e [como foi declarada](https://developer.apple.com/documentation/declaredagerange/agerangeservice/agerangedeclaration), inclusive "autodeclarada" |
| Quando não vem | [Não compartilhado, ou verificação pendente](https://developer.android.com/google/play/age-signals/request-age-signals); [erro](https://developer.android.com/google/play/age-signals/handle-errors): sem Play Store, Play antiga, sem rede, app instalado por fora | [Recusou compartilhar](https://developer.apple.com/documentation/declaredagerange/agerangeservice/response); [erro](https://developer.apple.com/documentation/declaredagerange/agerangeservice/error): indisponível, conta não elegível, sem rede; aparelho abaixo da versão |
| Porta da própria loja (se o app for 18+) | [Bloqueia o download para quem for identificado como menor](https://support.google.com/googleplay/android-developer/answer/9859655?hl=en) | [Bloqueia o download para quem **não provou** ser adulto](https://developer.apple.com/news/?id=f5zj08ey) |

- **Apple:** onde a lei exige, [é preciso conferir a idade de quem **usa o app**](https://developer.apple.com/support/age-assurance/) com a API, mesmo sendo 18+ (o Brasil está na lista de regiões da mesma página). A Apple também diz que o desenvolvedor pode ter obrigação própria.
- **Google:** [cabe ao desenvolvedor](https://support.google.com/googleplay/android-developer/answer/6223646?hl=en) decidir como o ECA Digital se aplica. O dado [só pode ser usado para cumprir a lei](https://support.google.com/googleplay/android-developer/answer/16585319?hl=en): nada de anúncio, análise, perfil ou repasse.

#### 7.4.3 Opções

A compra continua exigindo o sinal `18+` em todas (`02` §8.3). Muda o que acontece **antes de jogar**.

| | **A. Só na compra** (o `02` de hoje) | **B. Na abertura: barra quem for menor** | **C. Na abertura: só entra com `18+`** | **D. Verificação própria** (documento ou rosto, por empresa contratada) |
|---|---|---|---|---|
| Leitura estreita | **Não basta:** menor joga sem que o sinal seja pedido | Atende, pela nossa leitura | Atende, com folga | Atende, além do necessário |
| Leitura larga | Não atende | Não atende (só o sinal não basta) | Não atende (idem) | É o caminho que atende, se feito a cada acesso e sem autodeclaração |
| Lojas | Não cumpre o pedido da Apple de conferir quem usa | Cumpre | Cumpre | Cumpre, se também ler o sinal (o mais restritivo vence, Decreto art. 25, §4º) |
| Sem sinal | Joga; não compra | Joga; não compra | **Não entra** | Depende da verificação |
| Dados pessoais | Faixa lida no aparelho; o servidor guarda "liberada ou não" | O mesmo; a faixa não é guardada | O mesmo | Documento ou biometria (dado sensível), contrato e exclusão imediata da imagem (Decreto, art. 24, §3º) |
| Desenvolvimento | A ponte com as lojas (já necessária para vender) | A mesma ponte, mais uma tela e a checagem na abertura: pouco a mais | Como B | Grande: fornecedor, servidor, telas, contestação |
| Operação | Grátis (o sinal é gratuito, Decreto art. 25) | Grátis | Grátis, mais atendimento a adulto barrado | Paga por verificação; não achamos preço em fonte oficial |
| Entrada do jogador | Igual à de hoje | Pode aparecer um pedido da loja na primeira abertura | **Perde** iPhone abaixo do iOS 27.1, quem recusa e quem dá erro | Alta desistência esperada (leitura nossa) |
| Risco que sobra | Alto | Médio | Médio, com muito adulto de fora | Baixo na lei; novo risco com dado sensível |

#### 7.4.4 Recomendação (proposta)

**B: pedir o sinal de idade na abertura do app, barrar quem a loja disser que é menor, deixar jogar quando não vier sinal (sem vender) e continuar exigindo `18+` para comprar.**

- Pela nossa leitura, é o mínimo que atende o art. 26 e o pedido da Apple. A opção A não atende.
- Custa pouco a mais: a parte cara (falar com as duas lojas) a venda já exige.
- C barra muito adulto e **não** ganha a leitura larga. Contra o menor sem sinal, a porta da própria loja já ajuda, sobretudo a da Apple.
- D só se o PO quiser fechar a leitura larga, ou se uma autoridade disser que o jogo é "equivalente".

**O que sobra com B (o PO aceita ao aprovar):**
1. Na leitura larga, o app não cumpre a lei: falta verificação própria.
2. Sem sinal, um menor joga (não compra).
3. A idade informada pela loja pode ser autodeclarada, e um app adulterado ignora o bloqueio.
4. No Brasil, iPhone abaixo do iOS 27.1 pode **não conseguir comprar** (vale também para A). A Apple publica a [fatia por versão](https://developer.apple.com/support/app-store/), mas o dado lido é anterior ao iOS 27.

**Rever** antes de 2027-03-17, e sempre que a ANPD ou um tribunal falar de jogo com aposta simulada.

#### 7.4.5 Se o PO aprovar B: o que muda no código

**M4-T40 (app):**
- Spec em `05` antes: a tela de bloqueio ("só para maiores de 18 anos"), com contestação pelo suporte (Decreto, art. 27).
- Ponte nativa com as duas lojas: Kotlin com `com.google.android.play:age-signals` (pacote novo: pede `D-xxx`) e Swift com `DeclaredAgeRange`, com a [permissão própria no app](https://developer.apple.com/documentation/bundleresources/entitlements/com.apple.developer.declared-age-range) e compilação com SDK iOS 26.2 ou mais novo. Não achamos plugin oficial do Flutter.
- Checagem **a cada abertura**, **antes** de criar a conta convidada e antes de qualquer anúncio. A faixa fica só na memória.
- Três resultados: menor → tela de bloqueio, sem criar conta; `18+` → entra e pode comprar; sem sinal, erro ou demora além do limite → entra e a compra fica fechada.
- Testes dos três resultados e prova em aparelho das duas lojas.

**M4-T39 (servidor):** **nada além do que a compra já pede** (`02` §8.3): receber só "liberada ou não". O bloqueio de entrada fica no app. Se o PO quiser também bloquear ou remover a conta no servidor (só a leitura larga pede), é rota e estado novos, com revisão do Security.

Como o bloqueio não depende da compra, pode virar task própria e não esperar a T39.

**Se B for aprovada, atualizar também:** `02` §8.3 e §8.9; `05`; `04` (checklist); `docs/release/README.md` (R3), política de privacidade, formulário de dados, FAQ e Termos; §5 e §6 deste arquivo.

#### 7.4.6 O que não achamos em fonte oficial

- Regra sobre o que fazer quando o sinal não vem (o guia só pede contingência).
- Se o Limiar é "equivalente" a jogo de azar.
- Se o Google vai conferir a idade dos brasileiros ou só repassar a declarada.
- Quantos iPhones no Brasil têm o iOS 27.1 ou mais novo.
- Se a Apple confirma a idade de quem baixa em todas as versões do iOS.
- Solução pública de verificação de idade já disponível (o Decreto, art. 28, só diz que o governo "poderá" oferecer).

### 7.5 Lei brasileira

O texto oficial e, onde ele não basta, decisões e notícias com a fonte. **Pesquisa, não parecer.**

| Norma | O que diz | O que a venda muda |
|---|---|---|
| Lei das Contravenções, art. 50 `[B7]` | Contravenção penal: "estabelecer ou explorar jogo de azar (…) mediante o pagamento de entrada **ou sem ele**"; jogo de azar é aquele em que ganho e perda dependem "exclusiva ou principalmente da sorte" | Antes, o argumento era "não há dinheiro nenhum". Agora há dinheiro na entrada das fichas. A favor: não há ganho em dinheiro, e a mão tem decisão e blefe. A lei não responde ao caso |
| MP 1.394/2026, arts. 1º e 3º `[B6]` | Proíbe aposta de quota fixa, inclusive em jogo on-line. Aposta: pôr "determinado valor em risco na expectativa de obtenção de prêmio cujo montante é definido por fator de multiplicação" | Leitura: não alcança. O pote vem dos jogadores, sem multiplicador, e não é prêmio em dinheiro. A MP tramita e pode mudar |
| Marco Legal dos Jogos, Lei 14.852/2024, art. 5º, p. único `[B13]` | Não é "jogo eletrônico" o jogo "que ofereça algum tipo de aposta, com prêmios em ativos reais **ou virtuais**, ou que envolva resultado aleatório" | Pela letra, o Limiar pode ficar **fora** do Marco Legal, com ou sem venda, e sem os benefícios dele. O art. 17 (compra por criança só com consentimento do responsável) é atendido por não vender a menor |
| CDC, art. 49 `[B14]` | Quem contrata fora do estabelecimento pode desistir em **7 dias** e recebe tudo de volta | O texto não abre exceção para conteúdo digital já usado, e não diz que ela existe. O art. 51, II anula cláusula que subtraia "a opção de reembolso da quantia já paga, nos casos previstos neste código". A pesquisa achou casos contra a empresa (abaixo). Por isso o `02` §8.6 **devolve sempre nos 7 dias**, mesmo com ficha gasta |
| CDC, art. 39, IX `[B14]` | Veda recusar venda a quem paga à vista | **Dúvida:** se proteger o jogador e conter abuso é justa causa para suspender a compra depois de 3 reembolsos (`02` §8.7). O mesmo vale para a trava de 3 compras por dia do comprador novo. Mitigação: regra escrita nos Termos, igual para todos, com revisão manual |
| Decreto 7.962/2013, arts. 2º, 4º e 5º `[B15]` | Quem vende por meio eletrônico mostra "em local de destaque" **nome, CPF ou CNPJ, endereço físico** e eletrônico; resumo antes da compra; confirmação imediata; resposta em até 5 dias; como exercer o arrependimento | Pelos contratos, no Brasil **quem vende é o desenvolvedor, nas duas lojas**: no Play, ele é o "merchant of record" fora dos países da lista do Google, e o Brasil não está nela `[G18]` `[G19]`; na Apple, ela age só como **agente** dele `[A15]`. **Leitura:** o fornecedor é o PO, e a oferta deve dar acesso fácil a nome, CPF ou CNPJ e endereço. **Decisão do PO (D-265):** a aba de fichas mostra o nome e o botão "Termos e dados do vendedor", que abre os Termos com o resto; sem parecer de advogado, há o risco de alguém entender que um toque a mais não é "destaque". **Dúvida:** se a ficha pública da loja já cumpre isso (P-569) |

**(b) Dá para recusar o reembolso nos 7 dias porque a ficha foi gasta? Não com segurança.** Fontes: dois textos do JOTA; as decisões em si não foram lidas.
- Call of Duty Mobile, TJSP, processo 1016091-34.2022.8.26.0405: o jogador comprou moedas, trocou por itens e se arrependeu. A sentença negou; o acórdão reformou e aplicou o art. 49 `[K1]`.
- Sniper 3D, TJRJ, processo 0052168-83.2019.8.19.0203: item comprado, pedido cinco dias depois, ação procedente contra a empresa e o Google `[K1]`.
- MPSP contra a Sony, processo 4153952-14.2026.8.26.0100: ataca a cláusula que nega reembolso depois do download. Liminar negada; sem decisão final na notícia, de 2026-11-13 `[K2]`.
- A favor da empresa: os autores do artigo criticam as duas decisões e citam a professora Cláudia Lima Marques, para quem o bem virtual incorporado na hora afasta o arrependimento `[K1]`. Não achamos decisão favorável com moeda de jogo já gasta; a busca foi curta.
- **Resultado:** o jogo devolve sempre nos 7 dias. Risco resolvido na regra.

**(a) É lícito vender fichas, sem saque, num jogo com aposta? Sem resposta, e o STF está julgando a lei agora.**
- A lei pune explorar jogo em que ganho e perda dependem "exclusiva ou principalmente da sorte", com pena de prisão simples de três meses a um ano e multa, "mediante o pagamento de entrada ou sem ele" `[B7]`. A pena é da **pessoa** que explora: vendendo como pessoa física ou por empresa, o risco chega ao PO.
- **STF, Tema 924 (RE 966.177):** decide se esse art. 50 continua valendo. Em agosto de 2026, dois ministros votaram que sim (Fux, relator, e Dino, que pediu vista) `[K3]`. O processo voltou da vista em 2026-11-12 e aguarda o Plenário; em 2026-12-24 o andamento não mostra resultado `[K4]`.
- **A favor:** não há ganho em dinheiro; a mão tem aposta, blefe e decisão. Uma vara criminal de São Paulo rejeitou denúncia por entender que o pôquer não depende principalmente da sorte `[K5]`. É 1ª instância e outro jogo: ninguém avaliou o Limiar, que também tem compra de cartas até um limite.
- **Contra:** a sorte pesa na compra de cartas; o clima é de aperto, com a MP 1.394; e não achamos norma do Ministério da Fazenda que diga que jogo com ficha sem saque está fora.
- **Risco que sobra:** baixa chance, dano alto. Não dá para dar número a isso.

**(c) A dívida de fichas é ônus ao consumidor? Risco baixo.** O CDC manda devolver o valor pago "de imediato" (art. 49, p. único) e anula obrigação que ponha o consumidor "em desvantagem exagerada" (art. 51, IV) `[B14]`. No `02` §8.6, o dinheiro volta sem esperar a dívida, ela só existe em ficha, não tem juros nem cobrança e não tira o acesso ao jogo. É a devolução do que foi recebido. O ponto fraco: quem gastou tudo fica dias sem poder jogar com ficha grátis.

**Decisão do PO (2026-12-24, P-567): lançar com a venda ligada.** O PO recebeu a pesquisa acima e a recomendação do Game Designer, que era lançar com a venda desligada até o STF concluir o Tema 924. Conhecendo o risco de (a), inclusive que a pena recai sobre quem explora, decidiu ligar a venda já no lançamento. Condições:
1. A **chave de desligar a venda** (`02` §8.9) existe e é testada antes do lançamento.
2. O **Tema 924 é acompanhado**. Quando o STF concluir, ou se a regra mudar antes, a decisão é reavaliada; se a tese alcançar jogo sem prêmio em dinheiro, a chave é a primeira medida.
3. Como a venda sai junto, **P-568 (idade) e P-569 (vendedor, endereço, CPF ou CNPJ e imposto) bloqueiam o lançamento**, e não só a venda.

**Precedente (ajuda, mas não prova que é lícito).** Jogos de pôquer 18+, com fichas que se compram, estão à venda nas lojas do Brasil:

| App | Onde | Preço por item |
|---|---|---|
| PokerStars Play Money (A18) `[X1]` | App Store | R$ 9,90 a R$ 329,00 |
| Zynga Poker (A18) `[X2]` `[X3]` | App Store; Google Play | até R$ 599,90; R$ 1,59 a R$ 3.749,99 |
| WSOP, da Playtika (18 anos) `[X4]` | Google Play | R$ 0,30 a R$ 4.549,99 |

- Limite de gasto publicado por eles: **não encontrado**. Os termos de uso não foram lidos, então isso não quer dizer que não exista.
- Estar na loja mostra que Apple e Google aceitam o formato. Não mostra que uma autoridade brasileira o examinou.
- **Contra:** em 2026-02-03 a procuradoria do estado de Washington (EUA) processou, entre outras, a Playtika e a Aristocrat, por 16 apps com fichas compradas e **sem saque**, entre eles World Series of Poker e Governor of Poker 3. A base é a lei de lá, que define jogo de azar pela aposta de "thing of value", e uma decisão de 2018 que incluiu a ficha virtual nisso `[X5]`. A lei brasileira usa outra definição, mas o caso mostra que "sem saque" não encerra a discussão em todo lugar.

### 7.6 Quanto a loja fica

| Loja | Hoje no Brasil | Depois |
|---|---|---|
| **App Store** | Com o Small Business Program: comissão de **10% + 5%** de processamento = 15%. Sem o programa: 21% + 5% = 26% `[A8]` | — |
| **Google Play** | **15%** no primeiro US$ 1 milhão por ano, com inscrição; 30% acima `[G13]` | 10% + taxa de cobrança a partir de **2027-09-30** ("Rest of World"; o Brasil não é citado pelo nome). A taxa de cobrança fora dos mercados já lançados ainda não foi divulgada `[G14]` |

Exemplo, antes de imposto: no pacote de R$ 4,90, ficam R$ 4,17 com os programas de 15%; na App Store sem o programa, R$ 3,63.

**Imposto.** Pelos dois contratos, a conta é do desenvolvedor:
- **Apple** (anexo de 2026-11-18): no Brasil ela não recolhe imposto sobre a venda; o desenvolvedor é "o único responsável" por apurar, declarar e pagar. Se houver imposto retido na remessa do dinheiro para fora, ele é descontado do que o PO recebe. Residente no Brasil tem de informar **CPF ou CNPJ**, sob pena de o app sair da loja brasileira `[A15]`.
- **Google:** o desenvolvedor responde pelos impostos da transação, salvo em países à parte, e o Google pode descontar imposto retido `[G19]`. A página de impostos não traz seção sobre o Brasil além de exigir preço com imposto incluído `[G20]`.

#### Imposto como pessoa física (P-569; pesquisa de 2026-12-26, D-236)

Pesquisa em texto oficial. **Não é parecer de contador.**

| Pergunta | Resposta | Fonte |
|---|---|---|
| Pode ser MEI? | **Não.** A lista de ocupações do MEI não tem desenvolvimento nem licenciamento de software ou jogos | [Anexo XI da Res. CGSN 140/2018](https://www8.receita.fazenda.gov.br/simplesnacional/arquivos/manual/anexo_xi.pdf) |
| Vender como pessoa física obriga a ter CNPJ? | **Zona cinzenta.** Quem vende bens ou serviços com habitualidade e fim de lucro é equiparado a empresa (art. 162, §1º, II). Fica fora quem explora **diretamente a própria obra** artística ou científica (§2º, VII), e software é protegido como obra (Lei 9.609/98, art. 2º). O texto não cita jogo nem venda de moeda virtual | [RIR, art. 162](https://www.planalto.gov.br/ccivil_03/_ato2015-2018/2018/decreto/d9580.htm) |
| Qual imposto como pessoa física? | Dinheiro pago do exterior entra no **carnê-leão** do mês (RIR, art. 118). Em 2026, até **R$ 5.000 por mês** o imposto é zero; há redução até R$ 7.350; acima, a tabela progressiva. **Conferir no 1º extrato quem paga:** se for empresa brasileira, a retenção é na fonte | [RIR](https://www.planalto.gov.br/ccivil_03/_ato2015-2018/2018/decreto/d9580.htm); [Receita, tabelas de 2026](https://www.gov.br/receitafederal/pt-br/assuntos/meu-imposto-de-renda/tabelas/2026) |
| IBS e CBS? | Com receita abaixo de **R$ 40.500 por ano** (metade do teto do MEI) é nanoempreendedor, não contribuinte. Acima, com habitualidade, é contribuinte | [LC 214/2025, arts. 21 e 26](https://www.planalto.gov.br/ccivil_03/leis/lcp/lcp214.htm) |
| E se abrir empresa? | No Simples, 1ª faixa (até R$ 180 mil por ano): **6%** se a folha (com pró-labore) for 28% ou mais da receita; senão **15,5%**. Há custo de contabilidade, não pesquisado | [LC 123, art. 18, §§5º-D e 5º-M](https://www.planalto.gov.br/ccivil_03/leis/lcp/lcp123.htm); [LC 155, Anexos III e V](https://www.planalto.gov.br/ccivil_03/leis/lcp/lcp155.htm) |

**Não pesquisado:** ISS do município.

**Decisão:** segue a D-205 (pessoa física no lançamento), pela exceção do autor da obra. **Risco que sobra:** a Receita entender que há equiparação e cobrar como empresa, com multa. **Rever** quando o repasse chegar a R$ 5.000 num mês ou a receita a R$ 40.500 no ano, o que vier primeiro.

### 7.7 Pessoa física: o que fica público (P-538, P-571)

- **Google Play:** conta pessoal mostra nome legal, país e e-mail; "If you monetize on Google Play, Google displays your full address." `[G15]` **Vender fichas é monetizar no Play: o endereço completo do PO fica público.** O perfil de pagamentos não aceita caixa postal, e o nome dele aparece ao cliente e no recibo `[G16]`.
- **App Store:** a conta individual mostra o **nome legal** como vendedor `[A9]`. Endereço público só achamos exigido para "trader" na União Europeia; como a v1.0 é só Brasil, não se publica, mas a declaração tem de ser feita `[A10]`.
- **Como não expor a casa:** conta de organização, que mostra os dados da empresa. Exige pessoa jurídica e número D-U-N-S (grátis, até 30 dias) `[G15]`. Se um CNPJ com endereço comercial serve ao PO, e qual tipo, é pergunta para contador. **Melhor decidir antes de criar as contas.**

### 7.8 Passo a passo do PO

**Antes de tudo:** decidir pessoa física ou empresa (§7.7). Trocar depois dá trabalho nas duas lojas.

**App Store** (App Store Connect, com a conta titular)
1. Aceitar a versão atual do contrato do Apple Developer Program. Os termos do Brasil estão nela `[A8]`.
2. **Business → Agreements → Paid Apps → View and Agree to Terms.** Sem isso não se vende. Não dá para desfazer `[A11]`.
3. Na mesma tela, **Bank Accounts → Add Bank Account**. O titular da conta tem de ser quem está inscrito no programa `[A12]`.
4. Informar o **CPF ou CNPJ** na conta `[A15]`. Depois, **Tax Forms → Add Tax Info.** Todo desenvolvedor preenche um formulário dos EUA; fora de lá, a tela faz perguntas e escolhe o certo (W-8BEN, W-8BEN-E ou W-8ECI) `[A13]`. Depois de enviado, correção só pelo suporte.
5. Inscrever-se no **App Store Small Business Program** (10% em vez de 21%) `[A14]`.
6. Declarar a situação de "trader", mesmo sem vender na Europa `[A10]`.
7. Criar os 4 produtos **consumíveis**: `chips_5k`, `chips_15k`, `chips_35k`, `chips_80k`, com os preços do `02` §8.1, só no Brasil. Refazer o questionário de idade.
8. No envio para revisão, escrever em **App Review Information → Notes** que a compra exige o sinal de idade 18+ e só abre fora da mesa `[A16]`. Pedir para ligar a chave de sandbox do servidor antes e **desligar** ao fim da revisão (`02` §8.5).
9. Gerar a chave da API do servidor e cadastrar o endereço dos avisos de reembolso. A M4-T39 dirá o endereço e onde guardar a chave. **Nunca** colar a chave em conversa ou no repositório.

**Google Play** (Play Console, com a conta proprietária)
1. **Settings → Payments profile → Create payments profile**: nome legal, endereço físico, e-mail de atendimento e o nome que sai na fatura `[G16]`. O país não muda depois.
2. Cadastrar a conta bancária, no **mesmo país** do perfil `[G16]`.
3. Responder à verificação do Brasil quando o Google pedir (e-mail "Informações importantes sobre sua Conta do Google" e aviso no console): nome, endereço com comprovante, CPF e, para empresa, CNPJ `[G4]`.
4. **Associated developer accounts:** criar o grupo de contas e aceitar a **taxa de 15%**. Sem inscrição, ela não vale `[G17]`.
5. Criar os mesmos 4 produtos, com os mesmos preços, só no Brasil. Refazer a classificação de conteúdo e declarar compras no app.
6. Criar a conta de serviço para o servidor, com permissão de ver dados financeiros (a lista de compras anuladas exige) `[G11]`. O passo exato sai na M4-T39.
7. Ao devolver dinheiro: primeiro o comando do servidor, que confere a regra e retira as fichas (`02` §8.6.1); depois a devolução, sempre com **revogar** a compra (§7.2).

**Depois, nas duas:** uma compra de teste e um reembolso de teste com a M4-T40, antes do lançamento. Testar também a chave que desliga a venda.

---

## 8. Fontes (consultadas em 2026-12-23; as de §7, em 2026-12-24)

"Sem data" quer dizer que a página não mostra data de atualização.

**Google Play**
- `[G1]` Real-Money Gambling, Games, and Contests (sem data): https://support.google.com/googleplay/android-developer/answer/9877032?hl=en
- `[G2]` Content Ratings (sem data): https://support.google.com/googleplay/android-developer/answer/9898843?hl=en
- `[G3]` Content rating requirements (sem data): https://support.google.com/googleplay/android-developer/answer/9859655?hl=en
- `[G4]` Requisitos para o Brasil, com ECA Digital (sem data; tradução por IA): https://support.google.com/googleplay/android-developer/answer/6223646?hl=pt-BR
- `[G5]` Famílias (sem data): https://support.google.com/googleplay/android-developer/answer/9893335?hl=en
- `[G6]` Metadata (sem data): https://support.google.com/googleplay/android-developer/answer/9898842?hl=en
- `[G7]` Payments (sem data): https://support.google.com/googleplay/android-developer/answer/9858738?hl=en
- `[G8]` One-time product purchase lifecycle: https://developer.android.com/google/play/billing/lifecycle/one-time
- `[G9]` Request a refund on Google Play (sem data): https://support.google.com/googleplay/answer/15574897?hl=en
- `[G10]` Manage your app's orders and issue refunds (sem data): https://support.google.com/googleplay/android-developer/answer/2741495?hl=en
- `[G11]` Voided Purchases API: https://developers.google.com/android-publisher/voided-purchases
- `[G12]` Play Age Signals (beta): https://developer.android.com/google/play/age-signals/overview e https://developer.android.com/google/play/age-signals/use-age-signals-api
- `[G13]` Service fees (sem data): https://support.google.com/googleplay/android-developer/answer/112622?hl=en
- `[G14]` Understanding Google Play's lower service fees (sem data; calendário por região): https://support.google.com/googleplay/android-developer/answer/16954621?hl=en
- `[G15]` Required information to create a Play Console developer account (sem data): https://support.google.com/googleplay/android-developer/answer/13628312?hl=en
- `[G16]` Create a payments profile (sem data): https://support.google.com/googleplay/android-developer/answer/7161426?hl=en
- `[G17]` Taxa de 15%, inscrição (sem data): https://support.google.com/googleplay/android-developer/answer/10632485?hl=en
- `[G18]` Merchant of Record (sem data; anuncia mudança na Europa em 2027-03-01, que não afeta o Brasil): https://support.google.com/googleplay/android-developer/answer/7645364?hl=en
- `[G19]` Developer Distribution Agreement, itens 3.4 a 3.6: https://play.google/developer-distribution-agreement.html
- `[G20]` Tax rates and VAT (sem data): https://support.google.com/googleplay/android-developer/answer/138000?hl=en
- `[G21]` Políticas de reembolso de apps, jogos e compras no app (sem data; tradução por IA): https://support.google.com/googleplay/answer/15574908?hl=pt-BR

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
- `[A4]` Solicitar reembolso (2026-09-18): https://support.apple.com/pt-br/118223
- `[A5]` Handling refund notifications: https://developer.apple.com/documentation/storekit/handling-refund-notifications
- `[A6]` notificationType (`REFUND`, `REFUND_REVERSED`): https://developer.apple.com/documentation/appstoreservernotifications/notificationtype
- `[A7]` Age assurance (sem data): https://developer.apple.com/support/age-assurance/
- `[A8]` Changes to iOS in Brazil, taxas (sem data): https://developer.apple.com/support/app-distribution-in-brazil/
- `[A9]` Program enrollment (sem data): https://developer.apple.com/help/account/membership/program-enrollment/
- `[A10]` DSA trader requirements (sem data): https://developer.apple.com/help/app-store-connect/manage-compliance-information/manage-european-union-digital-services-act-trader-requirements/
- `[A11]` Sign and update agreements (sem data): https://developer.apple.com/help/app-store-connect/manage-agreements/sign-and-update-agreements/
- `[A12]` Enter banking information (sem data): https://developer.apple.com/help/app-store-connect/manage-banking-information/enter-banking-information/
- `[A13]` Provide tax information (sem data): https://developer.apple.com/help/app-store-connect/manage-tax-information/provide-tax-information/
- `[A14]` App Store Small Business Program (sem data): https://developer.apple.com/app-store/small-business-program/
- `[A15]` Anexos aos Apensos 2 e 3 do contrato, em português (2026-11-18; Apêndice A item 1, Apêndice B item 2, Apêndice C item 2): https://developer.apple.com/support/downloads/terms/exhibits/Exhibits-to-Schedule-2-and-3-Portuguese-Brazil.pdf
- `[A16]` Configure In-App Purchases for review in the sandbox (sem data): https://developer.apple.com/help/app-review/before-submitting-for-review/configure-in-app-purchases
- `[A17]` Send Consumption Information e refundPreference: https://developer.apple.com/documentation/appstoreserverapi/send-consumption-information e https://developer.apple.com/documentation/appstoreserverapi/refundpreference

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
- `[B10]` Secom, guia da ANPD e prazos (dezembro de 2026): https://www.gov.br/secom/pt-br/acompanhe-a-secom/noticias/2026/12/anpd-publica-guia-sobre-mecanismos-de-afericao-de-idade-e-estende-prazo-para-plataformas-se-adaptarem
- `[B11]` ANPD, Guia Orientativo Mecanismos de Aferição de Idade (dezembro de 2026; p. 27, 28 e 35): https://www.gov.br/anpd/pt-br/centrais-de-conteudo/materiais-educativos-e-publicacoes/guia-mecanismos-de-afericao-de-idade.pdf/@@display-file/file
- `[B12]` ANPD, Perguntas e respostas sobre o ECA Digital (2026-07-30): http://www.gov.br/anpd/pt-br/assuntos/eca-digital/perguntas_respostas_eca_digital_30072026.pdf/@@display-file/file
- `[B13]` Lei nº 14.852/2024 (Marco Legal dos Jogos Eletrônicos): https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2024/lei/l14852.htm ; regulamento, Decreto nº 13.138/2026, que na proteção de menores remete ao Decreto 12.880: https://www.planalto.gov.br/ccivil_03/_ato2023-2026/2026/decreto/d13138.htm
- `[B14]` Lei nº 8.078/1990 (CDC): https://www.planalto.gov.br/ccivil_03/leis/l8078compilado.htm
- `[B15]` Decreto nº 7.962/2013 (comércio eletrônico): https://www.planalto.gov.br/ccivil_03/_ato2011-2014/2013/decreto/d7962.htm

**Decisões e notícias (§7.5; consultadas em 2026-12-24). Não são fonte oficial, salvo `[K4]`**
- `[K1]` JOTA, artigo de opinião de dois advogados (2024-06-07): https://www.jota.info/opiniao-e-analise/artigos/bens-imateriais-direito-de-arrependimento-e-desconexao-regulatoria
- `[K2]` JOTA, reportagem (2026-11-13): https://www.jota.info/justica/mpsp-processa-sony-por-nao-observar-direito-de-arrependimento-em-jogos-do-playstation
- `[K3]` Migalhas (agosto de 2026): https://www.migalhas.com.br/quentes/461812/ao-vivo-stf-julga-exploracao-de-jogos-de-azar-como-contravencao-penal
- `[K4]` STF, andamento do RE 966.177, Tema 924: https://portal.stf.jus.br/jurisprudenciaRepercussao/verAndamentoProcesso.asp?classeProcesso=RE&incidente=4970952&numeroProcesso=966177&numeroTema=924
- `[K5]` Consultor Jurídico (2021-08-01): https://www.conjur.com.br/2021-ago-01/justica-entende-poquer-nao-depende-exclusivamente-sorte/

**Precedentes (§7.5)**
- `[X1]` PokerStars Play Money, App Store Brasil: https://apps.apple.com/br/app/pokerstars-play-money-poker/id606944207
- `[X2]` Zynga Poker, App Store Brasil: https://apps.apple.com/br/app/zynga-poker-texas-holdem/id354902315
- `[X3]` Zynga Poker, Google Play Brasil: https://play.google.com/store/apps/details?id=com.zynga.livepoker&hl=pt_BR&gl=BR
- `[X4]` WSOP, Google Play Brasil: https://play.google.com/store/apps/details?id=com.playtika.wsop.gp&hl=pt_BR&gl=BR
- `[X5]` Washington State Attorney General (2026-02-03): https://www.atg.wa.gov/news/news-releases/ag-s-office-sues-illegal-gambling-apps-have-taken-more-225-million

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-23 | D-173 | Criação: política do Google Play, App Store e AdMob para o jogo, com riscos e decisões do PO (P-171) | Game Designer & Economista |
| 2026-12-24 | D-190 | M4-T38 (D-184): venda de fichas. §7 nova (lojas, idade, lei, taxas, dados públicos e passo a passo do PO); pergunta ao AdMob de §3.2 reescrita; trechos que diziam que ficha não se compra corrigidos; R0, D4 e J0; as fontes viram §8; decisão do PO de lançar com a venda ligada (P-567) | Game Designer & Economista |
| 2026-12-24 | D-202 | P-568 (idade): §7.4 refeita com a lei (leituras estreita e larga), o sinal de cada loja no Brasil, quatro opções comparadas e a **proposta** de pedir o sinal na abertura do app e barrar só quem a loja disser que é menor. A decisão é do PO; nada muda em `02` nem no código até lá | Game Designer & Economista |
| 2026-12-24 | D-205 | §7.4: opção B aprovada (sinal de idade na abertura); vira a M4-T43 | Orquestrador (decisão do PO) |
| 2026-12-25 | D-213 | M4-T43: §7.4 aponta para a spec em `02` §8.3 e `05` §4.9; §5 (J2) e §6 em dia com a opção B | Game Designer & Economista |
| 2026-12-26 | D-236 | §7.6: resposta sobre imposto da venda como pessoa física, em fonte oficial (P-569, P-542), a pedido do PO, que não tem contador | Orquestrador |
| 2026-12-27 | D-265 | §7.5: onde aparecem os dados do vendedor (decisão do PO) e o risco da leitura (P-795) | Orquestrador (decisão do PO) |
