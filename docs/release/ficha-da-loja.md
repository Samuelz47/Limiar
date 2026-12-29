# Ficha da loja do Limiar

> Textos para colar no Google Play Console e no App Store Connect. O nome **Limiar** e o estúdio **Mast Studio** foram decididos (D-176); a busca de marca está em `busca-de-marca.md`. Fontes e riscos: `README.md`.
>
> A compra de fichas (M4-T39, M4-T40) e salvar a conta (M4-T34) já estão no app. Ele é lançado com a venda de fichas ligada (decisão do PO).

## Identidade

| Campo | Texto | Limite |
|---|---|---|
| Nome | **Limiar** | 30 caracteres |
| Desenvolvedor (nome de estúdio) | **Mast Studio** (na Apple e no Play, a conta pessoal mostra o nome legal, não o do estúdio: P-538) | — |
| Subtítulo (App Store) | Pare no limite. Blefe na mesa. | 30 |
| Descrição curta (Google Play) | Jogo de cartas online: arrisque, blefe e pare no limite. Só maiores de 18. | 80 |
| Categoria | Jogos > Cartas | — |
| Preço | Grátis, **com compras no app** | — |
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
> As fichas não valem dinheiro, não podem ser sacadas e não se trocam por prêmios. Você começa com fichas de boas-vindas, ganha mais com o bônus diário e, se quiser, assistindo a vídeos. Há **compras opcionais no app** de pacotes com um número fixo de fichas; tudo o que se compra também se consegue de graça.
>
> **Personalize sua mesa**
> Troque o verso das cartas, o avatar e o tema da mesa na loja de itens, com as fichas do jogo.
>
> **Jogo justo**
> O servidor embaralha, confere cada jogada e decide o resultado: o seu celular só envia o que você quer fazer. As cartas ocultas nunca saem do servidor. Comprar fichas não muda as suas cartas nem as suas chances.
>
> **Bom saber**
> • **Somente para maiores de 18 anos.**
> • Algumas cadeiras nas mesas são ocupadas por **bots** do sistema, que seguem as mesmas regras que você.
> • Jogo só para diversão: não há prêmio nem saque.
> • Contém anúncios em vídeo opcionais, com recompensa.

## Palavras-chave (App Store, 100 caracteres)

`cartas,jogo de cartas,multijogador,blefe,estratégia,mesa,fichas,pixel,casual,online` (84)

Não usar nomes de outros jogos, programas ou marcas, nem termos que sugiram jogo com dinheiro (cassino, apostas reais, ganhar dinheiro).

## Produtos de compra no app (cadastrar nas duas lojas)

Fonte: `docs/02` §8.1. São produtos **consumíveis**, só no Brasil. Os preços são para o cadastro no console: **não escrever preço** no nome, no subtítulo, na descrição nem nos Termos (o app mostra o preço que a loja devolve).

| Produto (SKU) | Fichas | Preço (BRL) |
|---|---|---|
| `chips_5k` | 5.000 | R$ 4,90 |
| `chips_15k` | 15.000 | R$ 12,90 |
| `chips_35k` | 35.000 | R$ 24,90 |
| `chips_80k` | 80.000 | R$ 49,90 |

## Novidades da primeira versão

> Primeira versão do Limiar: mesas online de 4 a 6 jogadores, três salas, bônus diário, vídeos premiados e itens para personalizar a mesa.

## Classificação etária

| Loja | Resposta | Faixa |
|---|---|---|
| App Store | Jogo de azar simulado **frequente**; anúncios; compras no app | **18+** ([valores da Apple](https://developer.apple.com/help/app-store-connect/reference/app-information/age-ratings-values-and-definitions/)) |
| Google Play (IARC, no Brasil ClassInd) | Respostas verdadeiras (`formulario-de-dados.md` §6) | Saiu em 2026-12-29: ClassInd **14**, PEGI **18**, Coreia do Sul bloqueada (`formulario-de-dados.md` §6). Público-alvo: **só 18+** |

Os Termos pedem 18 anos em qualquer caso.

## Texto durante o teste fechado (sem venda de fichas)

Os textos acima são os do lançamento, com a venda ligada. Enquanto a venda estiver **desligada**, colar a descrição longa com estas três mudanças. A frase das compras só volta quando a venda for ligada.

1. Em **Fichas virtuais**, trocar o parágrafo por:

> As fichas não valem dinheiro, não podem ser sacadas e não se trocam por prêmios. Você começa com fichas de boas-vindas, ganha mais com o bônus diário e, se quiser, assistindo a vídeos.

2. Em **Jogo justo**, apagar a última frase ("Comprar fichas não muda as suas cartas nem as suas chances.").
3. Não cadastrar nem citar os produtos de compra. O selo "compras no app" do Play é automático; não escrever isso no texto.

## Imagens do Google Play (M4-T53)

As imagens ficam em `art/loja/play/`. Nenhuma entra no app nem no `pubspec.yaml`.

| Arquivo | O que mostra | Formato |
|---|---|---|
| `01_puxar_ou_parar.png` | mesa na sua vez de **Puxar** ou **Parar** | 1080×1920 |
| `02_showdown.png` | showdown: a mesma mão, o pote é seu | 1080×1920 |
| `03_salas.png` | lobby com as três salas | 1080×1920 |
| `04_loja.png` | loja de itens, aba Avatar | 1080×1920 |
| `05_recompensas.png` | login diário e vídeos | 1080×1920 |
| `destaque_a.png` | recurso gráfico: três cartas somam o limite (recomendado) | 1024×500 |
| `destaque_b.png` | recurso gráfico: os personagens em volta do limite | 1024×500 |

Todas em PNG de 24 bits, sem transparência. Enviar as capturas nesta ordem e **um** dos dois recursos gráficos.

**Sem legenda nas capturas.** O Google aceita uma frase curta, só quando necessária e em até 20% da imagem, e proíbe nela preço, promoção, ranking e chamada para instalar ([regras](https://support.google.com/googleplay/android-developer/answer/9866151)). "Fichas grátis todo dia" não passaria. As telas vão limpas.

**Texto alternativo** (campo do console, até 140 caracteres), na ordem da tabela:

1. Mesa do Limiar com limite 10: sua mão soma 8 e os botões Puxar e Parar.
2. Fim da mão: sua mão soma exatamente 10, o limite, e leva o pote.
3. Escolha entre as salas Novato, Intermediária e Alta.
4. Loja de itens com avatares de raposa, coruja, gato e autômato.
5. Calendário de sete dias em fases da lua e vídeos opcionais.
6. Recurso gráfico A: Limiar. Pare no limite. Cartas 3, 4 e 2 somam 9.
7. Recurso gráfico B: Limiar, com quatro personagens em volta do limite 10.

**Como as imagens diferem do aparelho:** saem de um teste, não de um celular. Não há barra de status nem de navegação; a tela é de 360×640 dp a 3×; o feltro animado aparece parado num instante (o mesmo shader, pintado no teste); cartas e efeitos estão parados ("Reduzir movimento"). Em Recompensas, a lista está rolada para nada ficar pela metade.

**Como refazer** (quando a mesa, o lobby, a loja ou as recompensas mudarem de cara), em `mobile/`:

```bash
flutter test tool/store_images/screenshots_test.dart tool/store_images/feature_graphic_test.dart
```

O gerador fica em `mobile/tool/store_images/`, fora de `test/`: o `flutter test` comum e o CI não o rodam. Depois de refazer, **abrir cada imagem** e conferir com `sips -g pixelWidth -g pixelHeight -g hasAlpha -g format ../art/loja/play/*.png`. As cenas estão em `store_scenes.dart`, com a conta da mesa.

## Outras imagens (falta produzir)

| Item | Formato | Quantidade |
|---|---|---|
| Ícone do Google Play | PNG 512×512 (já há arte do ícone; só exportar) | 1 |
| Capturas de iPhone com Dynamic Island (App Store) | tamanhos da [tabela da Apple](https://developer.apple.com/help/app-store-connect/reference/app-information/screenshot-specifications/) | pelo menos 1; usar 5 |
| Capturas de iPad de 13" (App Store) | O app sai também para iPad (PO): tiradas no **simulador de iPad de 13" do Xcode**, no Mac do PO (roteiro abaixo). O layout foi conferido por teste (M4-T42) | 5, as mesmas telas do iPhone (mínimo 1) ⏳ |
| Captura da tela de compra (revisão de cada produto na Apple) | 1 por produto de compra, do app real | 4 ⏳ |

Telas a capturar na Apple, na mesma ordem das do Play; se usar legenda: (1) "Chegue ao limite, sem passar"; (2) "Revele e leve o pote"; (3) "Três salas, seu ritmo"; (4) "Personalize sua mesa"; (5) "Fichas grátis todo dia". Em 1 e 2, **evitar o seletor de valor de aposta aberto** (a Apple pede imagens que sirvam a todas as idades, regra 2.3.8). A Apple também pede que as imagens deixem claro o que é pago (2.3.2): a captura da loja de fichas, se usada, mostra "compra no app".

## Roteiro: capturas de 13" no simulador do Xcode

Para o PO, no Mac, depois do merge da M4-T42.

1. Atualizar o código: `git checkout main && git pull`, depois `cd mobile && flutter pub get`.
2. Abrir o simulador: `open -a Simulator`, menu **File → Open Simulator → iPad Pro 13-inch** (M4 ou M5; se não existir, criar em Xcode → Window → Devices and Simulators). Deixar em retrato.
3. `flutter devices` para ver o nome exato do simulador, depois `flutter run -d "<nome>" --dart-define=FLAVOR=staging` (conta convidada, criada sozinha no staging). **Sem** `SYNC_PROBE` (o selo apareceria na imagem).
4. Limpar a barra de status (outro terminal): `xcrun simctl status_bar booted override --time "9:41" --batteryState charged --batteryLevel 100 --wifiBars 3`.
5. Capturar, nesta ordem, com `xcrun simctl io booted screenshot ~/Desktop/ipad-1.png` (mudando o número; ou ⌘S no Simulator):
   1. mesa na sua vez de **Puxar ou Parar**;
   2. **showdown** (dura poucos segundos: capturar várias vezes e ficar com a melhor);
   3. **lobby** com as salas;
   4. **loja** de itens, aba Mesa ou Avatar;
   5. **recompensas**.
6. Conferir: 2064 × 2752 px, retrato, nada cortado, nenhum dado pessoal (o nome é o gerado), sem o seletor de valor de aposta aberto.
7. A Apple não aceita transparência: converter para JPEG com `for f in ~/Desktop/ipad-*.png; do sips -s format jpeg -s formatOptions best "$f" --out "${f%.png}.jpg"; done`.
8. No App Store Connect, enviar os `.jpg` em **iPad 13" Display**. Se algo sair cortado ou estranho, mandar a imagem ao Orquestrador em vez de publicar.

Ao terminar: `xcrun simctl status_bar booted clear`.

## Changelog
| Data | ID | Resumo | Autor |
|---|---|---|---|
| 2026-12-29 | D-294 | Imagens do Google Play em `art/loja/play/` e como refazer; texto da loja no teste fechado, sem a frase das compras; capturas sem legenda; classificação que saiu no Play (M4-T53) | Mobile & Game Feel Dev (decisão do PO) |
