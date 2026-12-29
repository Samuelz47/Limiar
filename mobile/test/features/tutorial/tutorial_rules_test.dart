/// Os exemplos do "Como jogar" (`docs/05` §4.11.2) contra o `docs/01`. Totais, limites e vencedor
/// estão **escritos à mão** aqui: o app não soma nem compara nada (`AGENTS.md` §4, regra 1).
library;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/tutorial/tutorial_pages.dart';

import '../../support/tutorial_scenes.dart';

/// `01` §2: cópias de cada valor no baralho de 35.
const Map<int, int> _deck = <int, int>{
  -1: 7,
  1: 7,
  2: 6,
  3: 5,
  4: 4,
  5: 3,
  6: 2,
  7: 1,
};

/// Todo o texto de uma página, sem as imagens.
String _text(int page) => <String>[
  for (final block in kTutorialPages[page].blocks)
    switch (block) {
      TutorialText() => block.text,
      TutorialCards() => block.caption,
      TutorialPrint() => block.description,
      TutorialDeck() => '',
      TutorialHands() => '',
    },
].join(' ');

void _fitsDeck(List<int> cards) {
  for (final value in cards) {
    expect(_deck.keys, contains(value));
    expect(
      cards.where((c) => c == value).length,
      lessThanOrEqualTo(_deck[value]!),
    );
  }
}

void main() {
  test('pág. 1: limite de 5 a 12 (§3) e 4 + 3 + 1 = 8 de 9', () {
    expect(_text(0), contains('limite de 5 a 12'));
    final cards = kTutorialPages[0].blocks.whereType<TutorialCards>().single;
    expect(cards.values, <int>[4, 3, 1]);
    expect(cards.caption, '4 + 3 + 1 = 8: dentro do limite.');
    expect(kLimitA, 9);
  });

  test('pág. 2: 35 cartas e as 8 quantidades do §2', () {
    final deck = kTutorialPages[1].blocks.whereType<TutorialDeck>().single;
    expect(deck.cards, <(int, int)>[
      (-1, 7),
      (1, 7),
      (2, 6),
      (3, 5),
      (4, 4),
      (5, 3),
      (6, 2),
      (7, 1),
    ]);
    expect(<int, int>{for (final (v, n) in deck.cards) v: n}, _deck);
    expect(
      <int>[for (final (_, n) in deck.cards) n].reduce((a, b) => a + b),
      35,
    );
    expect(_text(1), contains('São 35 cartas, de −1 a 7'));
    expect(_text(1), contains('a cada mão'));
    expect(_text(1), contains('mostra quantas cartas restam'));
  });

  test('pág. 3: 3 cartas e revelação de 1 (§5, §5.1)', () {
    expect(kYourHandA.initial, <int>[4, 3, 1]);
    expect(_text(2), contains('3 cartas'));
    expect(_text(2), contains('o jogo sorteia uma'));
  });

  test('págs. 4 e 5: 2 rodadas (§5) e os botões de cada situação (§5.2)', () {
    expect(_text(3), contains('2 rodadas de apostas'));
    final check = sceneCheck().view.turn!.legal;
    final call = sceneCall().view.turn!.legal;
    expect(check.toString(), contains('canCheck: true'));
    expect(call.toString(), contains('callAmount: 20'));
    for (final label in <String>['PASSAR', 'APOSTAR']) {
      expect(_text(3), contains(label));
    }
    for (final label in <String>['PAGAR 20', 'AUMENTAR', 'DESISTIR']) {
      expect(_text(4), contains(label));
    }
  });

  test('pág. 6: 3 + 2 + 2 = 7 passa de 6; com um −1 volta a 6 (§5.3)', () {
    expect(kYourHandB.initial, <int>[3, 2, 2]);
    expect(kLimitB, 6);
    expect(kYourBoughtB, <int>[-1]);
    expect(_text(5), contains('tem 7 e o limite é 6'));
    expect(_text(5), contains('volta para 6'));
  });

  test('pág. 7: 6 com 4 cartas ganha de 6 com 3; 5 perde; 8 passou (§6)', () {
    // Nuvem 1+1+4 = 6, Pipa 5+2+1 = 8 (passou), Seixo 2+2+1 = 5; você 3+2+2−1 = 6
    expect(
      <List<int>>[for (final h in kOthersB) h.initial],
      <List<int>>[
        <int>[1, 1, 4],
        <int>[5, 2, 1],
        <int>[2, 2, 1],
      ],
    );
    final result = sceneResult();
    final shown = <int, (int, int, bool)>{
      for (final h in result.showdown!.hands)
        h.seat: (h.total, h.cardCount, h.busted),
    };
    expect(shown, <int, (int, int, bool)>{
      kYouSeat: (6, 4, false),
      0: (6, 3, false),
      1: (8, 3, true),
      2: (5, 3, false),
    });
    final pot = result.awards!.pots.single;
    expect(pot.winners.single.seat, kYouSeat);
    expect(pot.amount, 120);
    expect(_text(6), contains('6 com 4 cartas ganha do 6 com 3 cartas'));
    expect(_text(6), contains('quem tem mais cartas'));
  });

  test('pág. 8: todos passados, vence a maior soma (§6)', () {
    final hands = kTutorialPages[7].blocks.whereType<TutorialHands>().single;
    expect(
      <(String, List<int>, int)>[
        for (final h in hands.hands) (h.name, h.values, h.total),
      ].toString(),
      '[(Você, [4, 3, 2], 9), (Nuvem, [3, 3, 2], 8)]',
    );
    // 4 + 3 + 2 = 9 e 3 + 3 + 2 = 8, os dois acima do limite 6
    _fitsDeck(<int>[4, 3, 2, 3, 3, 2]);
    expect(_text(7), contains('Limite 6. Entre quem não desistiu'));
    expect(_text(7), contains('vence você, com a maior soma'));
    expect(
      _text(7),
      contains('Basta uma pessoa dentro do limite para ela vencer'),
    );
    expect(_text(7), contains('Empate total divide o pote'));
  });

  test(
    'pág. 8: 10 s por jogada e saída na 2ª ação automática seguida (§7)',
    () {
      expect(_text(7), contains('10 segundos'));
      expect(_text(7), contains('passa, desiste ou para por você'));
      expect(
        _text(7),
        contains('Na 2ª seguida sem responder, você sai da mesa'),
      );
    },
  );

  test('as cenas cabem no baralho de 35 (§2)', () {
    _fitsDeck(<int>[4, 3, 1, 5, 1, 2, 2, 1, 3, 3, 2, 1]);
    _fitsDeck(<int>[
      ...kYourHandB.initial,
      ...kYourBoughtB,
      for (final h in kOthersB) ...h.initial,
    ]);
  });
}
