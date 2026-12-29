/// Cenas das capturas da loja (M4-T53): a mesma mão da sala Intermediária em dois momentos,
/// montada à mão no formato do `TableSnapshot` e possível pelas regras do `docs/01`. Apelidos
/// fictícios. [checkStoreHand] confere a conta (baralho, fichas, ranking) antes de desenhar.
library;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';

const int _now = 1796320800000;
const int _you = 3;

// A CONTA DA MESA
//
// Sala Intermediária (`docs/02` §2): ante 50, buy-in de 1.000 a 5.000, 4 a 6 jogadores.
// Botão no assento 2, então a ordem de ação é 3, 4, 5, 0, 1, 2 (você é o 3). Limite 10.
//
// Fichas: cada um pagou o ante (50) e, nas Apostas 1, uma aposta de 100 que os seis pagaram:
// 150 por jogador, pote de 900. Nas Apostas 2 todos passam.
//
//   assento    0      1      2      3      4      5     soma
//   buy-in   3000   5000   2000   3000   4000   1500   18500
//   stack    2850   4850   1850   2850   3850   1350   17600   + pote 900 = 18500
//
// Cartas (a primeira de cada trio é a revelada). Compras, 1ª volta: 3 puxa 1, 4 puxa 3, 5 puxa 1,
// 0 puxa 4, 1 para, 2 puxa 5. Na 2ª volta é a sua vez (captura 1): você soma 4+1+2+1 = 8.
// Depois você puxa o 2 (soma 10), todos param e vem o showdown (captura 2):
//
//   assento  cartas        soma  nº   posição
//   3 você   4 1 2 · 1 2    10    5    1º (mesmo total do assento 2, com mais cartas: `01` §6)
//   2        1 3 1 · 5      10    4    2º
//   0        4 2 -1 · 4      9    4    3º
//   5        3 3 2 · 1       9    4    3º
//   1        6 1 -1          6    3    5º
//   4        5 2 1 · 3      11    4    6º (estourou)
//
// Baralho: 35 cartas, 18 na distribuição, 5 compradas na captura 1 (sobram 12) e 6 na captura 2
// (sobram 11).

const int kStoreLimit = 10;
const int kStorePot = 900;
const List<int> _buyIns = <int>[3000, 5000, 2000, 3000, 4000, 1500];
const List<int> _stacks = <int>[2850, 4850, 1850, 2850, 3850, 1350];
const List<String> _names = <String>[
  'Nuvem',
  'Pipa',
  'Seixo',
  'Você',
  'Brisa',
  'Trevo',
];
const List<String> _avatars = <String>[
  'avatar_owl',
  'avatar_cat',
  'avatar_wolf',
  'avatar_fox',
  'avatar_dragon',
  'avatar_astronaut',
];

/// Iniciais (a revelada primeiro) e compradas de cada assento, na captura 1.
const List<(List<int>, List<int>)> _hands = <(List<int>, List<int>)>[
  (<int>[4, 2, -1], <int>[4]),
  (<int>[6, 1, -1], <int>[]),
  (<int>[1, 3, 1], <int>[5]),
  (<int>[4, 1, 2], <int>[1]),
  (<int>[5, 2, 1], <int>[3]),
  (<int>[3, 3, 2], <int>[1]),
];

/// A carta que você puxa entre a captura 1 e a 2.
const int _yourSecondHit = 2;

/// Composição do baralho (`01` §2).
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

List<int> _bought(int seat, {required bool showdown}) => <int>[
  ..._hands[seat].$2,
  if (showdown && seat == _you) _yourSecondHit,
];

List<int> _all(int seat, {required bool showdown}) => <int>[
  ..._hands[seat].$1,
  ..._bought(seat, showdown: showdown),
];

int _total(int seat) => _all(seat, showdown: true).reduce((a, b) => a + b);

/// Chave de `01` §6: menor é melhor.
List<int> _key(int seat) => <int>[
  _total(seat) <= kStoreLimit ? 0 : 1,
  -_total(seat),
  -_all(seat, showdown: true).length,
];

int _compare(List<int> a, List<int> b) {
  for (var i = 0; i < a.length; i++) {
    if (a[i] != b[i]) return a[i].compareTo(b[i]);
  }
  return 0;
}

/// Posição de 1 a 6; empatados repetem a posição.
int _rank(int seat) =>
    1 +
    <int>[
      0,
      1,
      2,
      3,
      4,
      5,
    ].where((o) => _compare(_key(o), _key(seat)) < 0).length;

/// Falha se a mesa não fechar com o `docs/01`.
void checkStoreHand() {
  for (final showdown in <bool>[false, true]) {
    final used = <int, int>{};
    for (var s = 0; s < 6; s++) {
      for (final v in _all(s, showdown: showdown)) {
        used[v] = (used[v] ?? 0) + 1;
      }
    }
    for (final e in used.entries) {
      expect(
        e.value,
        lessThanOrEqualTo(_deck[e.key]!),
        reason: 'carta ${e.key}',
      );
    }
  }
  expect(_deck.values.reduce((a, b) => a + b), 35);
  expect(
    _stacks.reduce((a, b) => a + b) + kStorePot,
    _buyIns.reduce((a, b) => a + b),
  );
  expect(
    <int>[for (var s = 0; s < 6; s++) _total(s)],
    <int>[9, 6, 10, 10, 11, 9],
  );
  expect(<int>[for (var s = 0; s < 6; s++) _rank(s)], <int>[3, 5, 2, 1, 6, 3]);
}

int _deckCount({required bool showdown}) =>
    35 -
    <int>[for (var s = 0; s < 6; s++) _all(s, showdown: showdown).length]
        .reduce((a, b) => a + b);

Map<String, Object?> _envelope(
  String type,
  int version,
  Map<String, Object?> payload,
) => <String, Object?>{
  'type': type,
  'tableId': 'tbl_loja',
  'handId': 'hand_loja',
  'stateVersion': version,
  'serverTime': _now,
  'payload': payload,
};

TableState _snapshot({required bool showdown, Map<String, Object?>? turn}) {
  List<Map<String, Object?>> cards(int seat) {
    final own = seat == _you;
    Map<String, Object?> card(int value, {int? slot, String? origin}) =>
        <String, Object?>{
          if (own || origin != null) 'value': value,
          if (own && slot != null) 'slot': slot,
          'origin': ?origin,
          'faceUp': origin != null,
        };
    final initial = _hands[seat].$1;
    return <Map<String, Object?>>[
      for (var i = 0; i < initial.length; i++)
        card(initial[i], slot: i, origin: i == 0 ? 'reveal' : null),
      for (final v in _bought(seat, showdown: showdown)) card(v, origin: 'hit'),
    ];
  }

  return reduceTable(
    null,
    EventEnvelope.fromJson(
      _envelope('TableSnapshot', 10, <String, Object?>{
        'protocolVersion': 1,
        'tier': 'mid',
        'ante': 50,
        'phase': 'HitOrStay',
        'step': null,
        'buttonSeat': 2,
        'handNumber': 4,
        'limit': kStoreLimit,
        'deckCount': _deckCount(showdown: showdown),
        'yourSeat': _you,
        'seats': <Object?>[
          for (var i = 0; i < 6; i++)
            <String, Object?>{
              'seat': i,
              // na captura 1 só o assento 1 parou; no showdown, todos
              'status': showdown || i == 1 ? 'stayed' : 'active',
              'playerId': 'p_loja_$i',
              'displayName': _names[i],
              'avatarSku': _avatars[i],
              'cardBackSku': 'back_plain',
              'stack': _stacks[i],
              'roundContrib': 0,
              'handContrib': 150,
              'afkStrikes': 0,
              'isYou': i == _you,
              'cards': cards(i),
            },
        ],
        'pots': <Object?>[
          <String, Object?>{
            'index': 0,
            'amount': kStorePot,
            'eligibleSeats': <int>[0, 1, 2, 3, 4, 5],
          },
        ],
        'turn': turn,
        'reveal': null,
        'currentBet': 0,
        'ending': null,
      }),
    ),
  )!;
}

/// Captura 1: a sua vez de `PUXAR` ou `PARAR`, somando 8 com limite 10.
TableState sceneStorePlay() => _snapshot(
  showdown: false,
  turn: <String, Object?>{
    'turnId': 21,
    'seat': _you,
    'phase': 'HitOrStay',
    'bettingRound': null,
    'deadline': _now + 10000,
    'legal': <String, Object?>{'canHit': true, 'canStay': true},
  },
);

/// Captura 2: showdown da mesma mão, o pote de 900 é seu.
TableState sceneStoreShowdown() {
  var state = _snapshot(showdown: true);
  final order = <int>[0, 1, 2, 3, 4, 5]
    ..sort((a, b) => _rank(a).compareTo(_rank(b)));
  Map<String, Object?> open(int value, String origin) => <String, Object?>{
    'value': value,
    'origin': origin,
    'faceUp': true,
  };
  for (final (type, payload) in <(String, Map<String, Object?>)>[
    (
      'ShowdownRevealed',
      <String, Object?>{
        'limit': kStoreLimit,
        'hands': <Object?>[
          for (final s in order)
            <String, Object?>{
              'seat': s,
              'cards': <Object?>[
                for (final v in _hands[s].$1.skip(1)) open(v, 'showdown'),
                open(_hands[s].$1.first, 'reveal'),
                for (final v in _bought(s, showdown: true)) open(v, 'hit'),
              ],
              'total': _total(s),
              'busted': _total(s) > kStoreLimit,
              'cardCount': _all(s, showdown: true).length,
              'rank': _rank(s),
            },
        ],
      },
    ),
    (
      'PotsAwarded',
      <String, Object?>{
        'byForfeit': false,
        'pots': <Object?>[
          <String, Object?>{
            'index': 0,
            'amount': kStorePot,
            'eligibleSeats': <int>[0, 1, 2, 3, 4, 5],
            'winners': <Object?>[
              <String, Object?>{'seat': _you, 'amount': kStorePot},
            ],
          },
        ],
        'stacks': <Object?>[
          for (var i = 0; i < 6; i++)
            <String, Object?>{
              'seat': i,
              'stack': _stacks[i] + (i == _you ? kStorePot : 0),
            },
        ],
      },
    ),
  ]) {
    state = reduceTable(
      state,
      EventEnvelope.fromJson(_envelope(type, state.stateVersion + 1, payload)),
    )!;
  }
  return state.copyWith(view: state.view.copyWith(phase: TablePhases.payout));
}
