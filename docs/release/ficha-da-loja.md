# Ficha da loja do Limiar

> Textos para colar no Google Play Console e no App Store Connect. O nome **Limiar** e o estúdio **Mast Studio** foram decididos (D-176); a busca de marca está em `busca-de-marca.md`. Fontes e riscos: `README.md`.
>
> **A ficha abaixo não fala em compra de fichas**: a venda pode estar ligada ou desligada no lançamento (decisão do PO ainda em aberto). Se o build enviado tiver a venda ligada, aplicar também "Se a venda de fichas estiver ligada", no fim.
> ⏳ A frase sobre salvar a conta só vale quando a função estiver no app enviado (M4-T33/T34).

## Identidade

| Campo | Texto | Limite |
|---|---|---|
| Nome | **Limiar** | 30 caracteres |
| Desenvolvedor (nome de estúdio) | **Mast Studio** (na Apple e no Play, a conta pessoal mostra o nome legal, não o do estúdio: P-538) | — |
| Subtítulo (App Store) | Pare no limite. Blefe na mesa. | 30 |
| Descrição curta (Google Play) | Jogo de cartas online: arrisque, blefe e pare no limite. Só maiores de 18. | 80 |
| Categoria | Jogos > Cartas | — |
| Preço | Grátis | — |
| Idioma | Português (Brasil) | — |
| País | Só Brasil | — |
| Site | `https://limiar.mastsoft.tech` | — |
| E-mail de suporte | mastsoftware.contato@gmail.com | — |
| Política de Privacidade | `https://limiar.mastsoft.tech/privacidade` | — |
| Termos de Uso | `https://limiar.mastsoft.tech/termos` | — |
| Exclusão de conta (Play) | `https://limiar.mastsoft.tech/excluir-conta` | — |

## Descrição longa

> **Chegue o mais perto do limite, sem passar.**
>
> No Limiar, cada mão sorteia um limite entre 5 e 12. Você recebe três cartas, mostra uma delas e aposta. Depois escolhe: **Puxar** mais uma carta ou **Parar**. Quem chegar mais perto do limite sem estourar leva o pote.
>
> **Como funciona**
> • Mesas de 4 a 6 jogadores, em salas para todo ritmo: Novato, Intermediária e Alta.
> • Cartas com valor de −1 a 7: uma carta pode salvar uma mão estourada.
> • Aposte, aumente, pague ou desista. Blefar também faz parte.
> • Rodadas rápidas.
>
> **Fichas virtuais**
> As fichas não valem dinheiro, não podem ser sacadas e não se trocam por prêmios. Você começa com fichas de boas-vindas, ganha mais com o bônus diário e, se quiser, assistindo a vídeos.
>
> **Personalize sua mesa**
> Troque o verso das cartas, o avatar e o tema da mesa na loja de itens, com as fichas do jogo.
>
> **Jogo justo**
> O servidor embaralha, confere cada jogada e decide o resultado: o seu celular só envia o que você quer fazer. As cartas ocultas nunca saem do servidor.
>
> **Bom saber**
> • **Somente para maiores de 18 anos.**
> • Algumas cadeiras nas mesas são ocupadas por **bots** do sistema, que seguem as mesmas regras que você.
> • Jogo só para diversão: não há prêmio nem saque.
> • Contém anúncios em vídeo opcionais, com recompensa.

## Palavras-chave (App Store, 100 caracteres)

`cartas,jogo de cartas,multijogador,blefe,estratégia,mesa,fichas,pixel,casual,online` (84)

Não usar nomes de outros jogos, programas ou marcas, nem termos que sugiram jogo com dinheiro (cassino, apostas reais, ganhar dinheiro).

## Novidades da primeira versão

> Primeira versão do Limiar: mesas online de 4 a 6 jogadores, três salas, bônus diário, vídeos premiados e itens para personalizar a mesa.

## Classificação etária

| Loja | Resposta | Faixa |
|---|---|---|
| App Store | Jogo de azar simulado **frequente**; anúncios; compras no app só com a venda ligada | **18+** ([valores da Apple](https://developer.apple.com/help/app-store-connect/reference/app-information/age-ratings-values-and-definitions/)) |
| Google Play (IARC, no Brasil ClassInd) | Respostas verdadeiras (`formulario-de-dados.md` §6) | A que o questionário der; o esperado é **18** (`politica-das-lojas.md` §1.2). Público-alvo: **só 18+** |

Os Termos pedem 18 anos em qualquer caso.

## Capturas de tela e arte (falta produzir)

**Nenhuma imagem foi gerada nesta task.** Falta, e precisa da decisão do PO sobre quem produz (`AGENTS.md`, regra 13):

| Item | Formato | Quantidade |
|---|---|---|
| Ícone do Google Play | PNG 512×512 (já há arte do ícone; só exportar) | 1 |
| Imagem de destaque do Google Play | 1024×500, sem transparência (conferir no console) | 1 |
| Capturas de celular (Play) | JPEG ou PNG de 24 bits sem transparência, cada lado entre 320 e 3840 px, de preferência 1080×1920; [regras](https://support.google.com/googleplay/android-developer/answer/9866151) | 4 a 8 (mínimo 2) |
| Capturas de iPhone com Dynamic Island (App Store) | tamanhos da [tabela da Apple](https://developer.apple.com/help/app-store-connect/reference/app-information/screenshot-specifications/) | pelo menos 1; usar 5 |
| Capturas de iPad de 13" (App Store) | O app sai também para iPad (PO): tiradas no **simulador de iPad de 13" do Xcode**, no Mac do PO. O layout no iPad **ainda não foi conferido** (task do app): tirar só depois dela | 5, as mesmas telas do iPhone (mínimo 1) |
| Captura da tela de compra (revisão de cada produto na Apple), só com a venda ligada | 1 por produto de compra, do app real | 4 ⏳ |

Telas a capturar, nesta ordem, com a legenda: (1) mesa em "Puxar ou Parar" — "Chegue ao limite, sem passar"; (2) showdown — "Revele e leve o pote"; (3) lobby e salas — "Três salas, seu ritmo"; (4) loja de itens — "Personalize sua mesa"; (5) recompensas — "Fichas grátis todo dia". Em 1 e 2, **evitar o seletor de valor de aposta aberto** (a Apple pede imagens que sirvam a todas as idades, regra 2.3.8). Com a venda ligada, a Apple pede que as imagens deixem claro o que é pago (2.3.2): a captura da loja de fichas, se usada, mostra "compra no app".

## Se a venda de fichas estiver ligada

- **Preço:** "Grátis, com compras no app".
- **Descrição longa, em "Fichas virtuais",** acrescentar: "Há compras opcionais no app de pacotes com um número fixo de fichas; tudo o que se compra também se consegue de graça."
- **Descrição longa, em "Jogo justo",** acrescentar: "Comprar fichas não muda as suas cartas nem as suas chances."
- **Questionários:** "compras digitais: sim". Se a venda for ligada depois da primeira publicação, refazer os questionários.
