# Ficha da loja: rascunho (M4-T17)

> Rascunho 100% original em PT-BR. **Sujeito ao nome final** (`busca-de-marca.md`). Não cita programa, série, emissora, marca ou jogo de terceiros, e **não** usa as palavras "poker", "blackjack" nem "cassino". Nenhuma imagem foi gerada nesta task: as capturas de tela e o ícone vêm de assets já aprovados (M3).

## Identidade

| Campo | Texto | Limite |
|---|---|---|
| Nome | **Limiar** (provisório, ver `busca-de-marca.md`) | 30 caracteres (Google Play e App Store) |
| Subtítulo (App Store) | Cartas, blefe e fichas de mentira | 30 |
| Descrição curta (Google Play) | Jogo de cartas online com fichas virtuais: arrisque, blefe e pare no limite. | 80 |
| Categoria | Jogos > Cartas (Card) | — |
| Preço | Grátis, sem compras no app | — |
| Idioma principal | Português (Brasil) | — |

## Descrição longa

> **Chegue o mais perto do limite, sem passar.**
>
> No Limiar, cada mão sorteia um limite entre 5 e 12. Você recebe três cartas, mostra uma delas e aposta. Depois escolhe: **Puxar** mais uma carta ou **Parar**. Quem chegar mais perto do limite sem estourar leva o pote.
>
> **Como funciona**
> • Mesas de 4 a 6 jogadores, em salas para todo ritmo: Novato, Intermediária e Alta.
> • Cartas com valor de −1 a 7: uma carta pode salvar uma mão estourada.
> • Aposte, aumente, pague ou desista. Blefar também faz parte.
> • Rodadas rápidas, pensadas para jogar com uma mão só.
>
> **Fichas virtuais, sem dinheiro de verdade**
> As fichas do Limiar não têm valor em dinheiro, não podem ser compradas nem trocadas por prêmios. Você começa com fichas de boas-vindas, ganha mais com o bônus diário e, se quiser, assistindo a vídeos opcionais.
>
> **Personalize sua mesa**
> Troque o verso das cartas, o avatar e o tema da mesa na loja de cosméticos, usando apenas as fichas do jogo.
>
> **Jogo justo**
> O servidor embaralha, confere cada jogada e decide o resultado: o seu celular só envia o que você quer fazer. As cartas ocultas nunca saem do servidor.
>
> **Bom saber**
> • Algumas cadeiras nas mesas são ocupadas por **jogadores controlados pelo sistema (bots)**. Eles seguem as mesmas regras que você.
> • O Limiar é um jogo de entretenimento, não oferece apostas com dinheiro de verdade nem chance de ganhar dinheiro ou prêmios reais.
> • Contém anúncios em vídeo opcionais (com recompensa).
> • Jogar não garante sucesso em jogos de apostas reais.

## Palavras-chave (App Store, 100 caracteres)

`cartas,jogo de cartas,multijogador,blefe,estratégia,mesa,fichas,pixel,casual,online` (84 caracteres; sem termos de marca)

Evitar: poker, blackjack, 21, cassino, bet, aposta de verdade, nomes de programas e de jogos de terceiros.

## Classificação etária sugerida

| Sistema | Sugestão | Motivo |
|---|---|---|
| Brasil (ClassInd / IARC no Google Play) | **12 anos** (provável, a confirmar no questionário) | Hipótese a confirmar: o questionário do IARC pergunta sobre jogos de azar simulados, e é comum que isso eleve a faixa mesmo sem dinheiro. Sem sexo, sem violência, sem compras. **Não verifiquei os guias oficiais da ClassInd/IARC nesta task.** |
| Google Play (IARC) | Responder: "simulated gambling: sim"; "compras de dinheiro real: não"; "anúncios: sim" | Fichas virtuais, sem compra, sem resgate. |
| App Store | **12+** ("Simulated Gambling: Infrequent/Mild") ou **17+** se escolher "Frequent/Intense" | A Apple pede a frequência de "Simulated Gambling"; como todas as mãos envolvem apostas simuladas, o mais seguro é responder "frequente" e aceitar 17+; a decisão exata é do PO ao preencher o questionário. |
| PEGI/USK (se aplicável) | Não verificado; PEGI não é exigido nas lojas-alvo | Idem. |

Por que essa faixa: o produto é uma **simulação de jogo de cartas com apostas em fichas virtuais sem valor, sem compra e sem prêmio real**; ainda assim, as lojas classificam "apostas simuladas" como tema de maior idade. **Pendência do PO:** responder os questionários oficiais e confirmar a faixa final (revisão jurídica sugerida, especialmente quanto à regulação brasileira de apostas e à política de "Real-Money Gambling" do Google e da Apple, que **não** se aplica a este app por não envolver dinheiro).

## Segurança dos dados (rascunho, a validar)

| Item | Coleta | Observação |
|---|---|---|
| Identificadores do dispositivo (hash) | Sim | Usado só para anti-abuso (bônus único por dispositivo); guardado como hash SHA-256 com sal (`docs/02` §7). |
| Endereço IP | Sim | Anti-abuso (colusão, contas múltiplas). |
| Nome de exibição, avatar, saldo de fichas, histórico de mãos | Sim | Necessários para jogar. |
| Dados de anúncios (AdMob) | Sim | Identificador de publicidade e dados do SDK de anúncios. Consentimento (UMP) no app desde a M4-T28; a declaração dos dados do SDK está rascunhada em `formulario-de-dados.md`. **Pendente:** o PO preencher o formulário e configurar as mensagens no AdMob. |
| Dados financeiros, localização precisa, contatos, fotos | Não | — |

## Capturas e vídeo

Usar capturas reais da mesa, do lobby e da loja (M3), sem texto de terceiros. Legenda sugerida, nesta ordem: "Chegue ao limite, sem passar", "Puxar ou parar?", "Blefe e aposte", "Personalize sua mesa", "Fichas virtuais, zero dinheiro real".

## Links exigidos pelas lojas (a publicar, ver `README.md`)

- URL pública dos **Termos de Uso** (de `termos.md`) e da **Política de Privacidade** (ainda não existe).
- E-mail de contato: `<e-mail de contato>`.
