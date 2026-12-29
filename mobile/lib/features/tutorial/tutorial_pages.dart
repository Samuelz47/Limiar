/// As sete páginas do "Como jogar" (`docs/05` §4.11.2). Só **constantes**: texto, imagem e carta.
/// Nada aqui soma cartas, compara mãos ou decide vencedor (`AGENTS.md` §4, regra 1); o teste
/// confere cada número contra o `docs/01`.
library;

import 'package:flutter/foundation.dart';

/// Um pedaço de página, na ordem em que aparece.
@immutable
sealed class TutorialBlock {
  const TutorialBlock();
}

/// Frase em widget.
final class TutorialText extends TutorialBlock {
  const TutorialText(this.text);

  final String text;
}

/// Print de uma tela do app (`assets/tutorial/<name>.png`, §4.11.3). [width] × [height] em pixels.
final class TutorialPrint extends TutorialBlock {
  const TutorialPrint(this.name, this.width, this.height, this.description);

  final String name;
  final int width;
  final int height;

  /// O que o leitor de tela fala.
  final String description;

  String get asset => 'assets/tutorial/$name.png';
}

/// Cartas de exemplo (o `CardWidget` do jogo) com a conta escrita.
final class TutorialCards extends TutorialBlock {
  const TutorialCards(this.values, this.caption);

  final List<int> values;
  final String caption;
}

@immutable
final class TutorialPage {
  const TutorialPage(this.title, this.blocks);

  final String title;
  final List<TutorialBlock> blocks;
}

const List<TutorialPage> kTutorialPages = <TutorialPage>[
  TutorialPage('O OBJETIVO', <TutorialBlock>[
    TutorialText(
      'Cada mão sorteia um limite de 5 a 12. Vence a maior soma das cartas '
      'sem passar dele.',
    ),
    TutorialPrint(
      'limite',
      720,
      248,
      'Centro da mesa: a placa LIMITE 9 em destaque, com o baralho e o pote.',
    ),
    TutorialText('As cartas valem −1 ou de 1 a 7. Exemplo com limite 9:'),
    TutorialCards(<int>[4, 3, 1], '4 + 3 + 1 = 8: dentro do limite.'),
  ]),
  TutorialPage('SUAS CARTAS', <TutorialBlock>[
    TutorialText(
      'Você recebe 3 cartas. Toque na que quer mostrar a todos e depois em '
      'MOSTRAR.',
    ),
    TutorialPrint(
      'escolha',
      720,
      562,
      'Suas cartas 4, 3 e 1, com o 4 escolhido, a soma 8 de 9 e o botão '
          'MOSTRAR.',
    ),
    TutorialText(
      'As outras 2 só você vê. Se o tempo acabar sem escolha, o jogo sorteia '
      'uma.',
    ),
  ]),
  TutorialPage('AS APOSTAS', <TutorialBlock>[
    TutorialText(
      'Todos pagam uma entrada (ante). Há 2 rodadas de apostas: antes e depois '
      'das compras.',
    ),
    TutorialText('Ninguém apostou ainda:'),
    TutorialPrint(
      'apostar',
      720,
      288,
      'Sua vez, com os botões PASSAR e APOSTAR.',
    ),
    TutorialText('PASSAR segue sem pagar. APOSTAR põe fichas no pote.'),
  ]),
  TutorialPage('ALGUÉM APOSTOU', <TutorialBlock>[
    TutorialText('Se alguém apostou 20, na sua vez aparece:'),
    TutorialPrint(
      'pagar',
      720,
      288,
      'Sua vez, com os botões DESISTIR, PAGAR 20 e AUMENTAR.',
    ),
    TutorialText('PAGAR 20 cobre a aposta.'),
    TutorialText('AUMENTAR sobe o valor.'),
    TutorialText('DESISTIR sai da mão; o que você já pôs fica no pote.'),
  ]),
  TutorialPage('PUXAR OU PARAR', <TutorialBlock>[
    TutorialText(
      'Na sua vez, PUXAR compra 1 carta, aberta para todos. PARAR encerra suas '
      'compras nesta mão.',
    ),
    TutorialPrint(
      'puxar',
      720,
      562,
      'Limite 6: suas cartas 2, 2 e 3 somam 7. Embaixo, os botões PUXAR e '
          'PARAR.',
    ),
    TutorialText(
      'Aqui você tem 7 e o limite é 6. Passou, mas segue na mão: se puxar um '
      '−1, volta para 6.',
    ),
  ]),
  TutorialPage('QUEM VENCE', <TutorialBlock>[
    TutorialText(
      'Vence a maior soma sem passar do limite. No empate, quem tem mais '
      'cartas.',
    ),
    TutorialPrint(
      'resultado',
      720,
      888,
      'Fim da mão, limite 6. Suas cartas 2, 2, 3 e −1 somam 6 e levam o pote '
          'de 120. Nuvem tem 1, 1 e 4; Pipa tem 5, 2 e 1; Seixo tem 2, 2 e 1.',
    ),
    TutorialText(
      'Você puxou o −1: seu 6 com 4 cartas ganha do 6 com 3 cartas de Nuvem.',
    ),
  ]),
  TutorialPage('EMPATES E TEMPO', <TutorialBlock>[
    TutorialText('Se todos passarem do limite, vence a maior soma.'),
    TutorialText('Empate total divide o pote.'),
    TutorialText(
      'Cada jogada tem 10 segundos. Sem resposta, o jogo escolhe a carta, '
      'passa, desiste ou para por você.',
    ),
    TutorialText('Na 2ª seguida sem responder, você sai da mesa.'),
  ]),
];
