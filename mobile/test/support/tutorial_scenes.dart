/// Cenas dos prints do tutorial (`docs/05` §4.11.3): estados de mesa montados à mão, no formato do
/// `TableSnapshot`, possíveis pelas regras do `docs/01`. Apelidos fictícios. A sala é a Iniciante
/// (ante 10), a mesa tem 4 jogadores e você está no assento 3.
library;

import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';

const int kSceneNow = 1796320800000;
const int kYouSeat = 3;
const List<String> kSceneNames = <String>['Nuvem', 'Pipa', 'Seixo'];
const List<String> _avatars = <String>[
  'avatar_owl',
  'avatar_cat',
  'avatar_fox',
  'avatar_robot',
];

/// Uma carta: sua (`own`) ou de outro. `origin` nulo = fechada para a mesa.
Map<String, Object?> _card(
  int value, {
  required bool own,
  int? slot,
  String? origin,
}) => <String, Object?>{
  if (own || origin != null) 'value': value,
  if (own && slot != null) 'slot': slot,
  if (origin != null) 'origin': origin,
  'faceUp': origin != null,
};

/// Cartas de um assento: as três iniciais (`initial`), qual delas é a revelada (`shown`, `null`
/// antes da revelação) e as compradas.
class SceneHand {
  const SceneHand(this.initial, {this.shown, this.bought = const <int>[]});

  final List<int> initial;
  final int? shown;
  final List<int> bought;

  List<Map<String, Object?>> cards({required bool own}) =>
      <Map<String, Object?>>[
        for (var i = 0; i < initial.length; i++)
          _card(
            initial[i],
            own: own,
            slot: i,
            origin: i == shown ? 'reveal' : null,
          ),
        for (final v in bought) _card(v, own: own, origin: 'hit'),
      ];
}

Map<String, Object?> _envelope(
  String type,
  int version,
  Map<String, Object?> payload,
) => <String, Object?>{
  'type': type,
  'tableId': 'tbl_tutorial',
  'handId': 'hand_tutorial',
  'stateVersion': version,
  'serverTime': kSceneNow,
  'payload': payload,
};

TableState _snapshot({
  required String phase,
  String? step,
  required int limit,
  required int buttonSeat,
  required int deckCount,
  required List<SceneHand> hands,
  required List<int> stacks,
  required List<int> round,
  required List<int> contrib,
  List<String> status = const <String>['active', 'active', 'active', 'active'],
  Map<String, Object?>? turn,
  Map<String, Object?>? reveal,
  int currentBet = 0,
}) {
  final state = reduceTable(
    null,
    EventEnvelope.fromJson(
      _envelope('TableSnapshot', 10, <String, Object?>{
        'protocolVersion': 1,
        'tier': 'rookie',
        'ante': 10,
        'phase': phase,
        'step': step,
        'buttonSeat': buttonSeat,
        'handNumber': 1,
        'limit': limit,
        'deckCount': deckCount,
        'yourSeat': kYouSeat,
        'seats': <Object?>[
          for (var i = 0; i < 4; i++)
            <String, Object?>{
              'seat': i,
              'status': status[i],
              'playerId': 'p_tutorial_$i',
              'displayName': i == kYouSeat ? 'Você' : kSceneNames[i],
              'avatarSku': _avatars[i],
              'cardBackSku': 'back_plain',
              'stack': stacks[i],
              'roundContrib': round[i],
              'handContrib': contrib[i],
              'afkStrikes': 0,
              'isYou': i == kYouSeat,
              'cards': hands[i].cards(own: i == kYouSeat),
            },
          for (var i = 4; i < 6; i++)
            <String, Object?>{'seat': i, 'status': 'empty'},
        ],
        'pots': <Object?>[
          <String, Object?>{
            'index': 0,
            'amount': contrib.reduce((a, b) => a + b),
            'eligibleSeats': <int>[0, 1, 2, 3],
          },
        ],
        'turn': turn,
        'reveal': reveal,
        'currentBet': currentBet,
        'ending': null,
      }),
    ),
  );
  return state!;
}

Map<String, Object?> _turn(
  String phase,
  Map<String, Object?> legal, {
  int? bettingRound,
}) => <String, Object?>{
  'turnId': 7,
  'seat': kYouSeat,
  'phase': phase,
  'bettingRound': bettingRound,
  'deadline': kSceneNow + 10000,
  'legal': legal,
};

// ── Mão A: limite 9, você tem 4, 3 e 1 (páginas 1 a 3) ──────────────────────────────────────

const int kLimitA = 9;
const SceneHand kYourHandA = SceneHand(<int>[4, 3, 1]);
const List<SceneHand> _openA = <SceneHand>[
  SceneHand(<int>[5, 1, 2], shown: 0),
  SceneHand(<int>[2, 1, 3], shown: 0),
  SceneHand(<int>[3, 2, 1], shown: 0),
  SceneHand(<int>[4, 3, 1], shown: 0),
];

/// Escolha da carta a mostrar: ninguém viu nada ainda; o pote são os quatro antes.
TableState sceneChoose() => _snapshot(
  phase: 'Dealing',
  step: 'ChoosingReveal',
  limit: kLimitA,
  buttonSeat: 2,
  deckCount: 23,
  hands: <SceneHand>[
    for (var i = 0; i < 3; i++) SceneHand(_openA[i].initial),
    kYourHandA,
  ],
  stacks: <int>[590, 590, 590, 590],
  round: <int>[0, 0, 0, 0],
  contrib: <int>[10, 10, 10, 10],
  reveal: <String, Object?>{
    'deadline': kSceneNow + 10000,
    'readySeats': <int>[],
    'yourChoice': <String, Object?>{'slot': null},
  },
);

/// Primeira rodada de apostas, você é o primeiro a agir: `PASSAR` e `APOSTAR`.
TableState sceneCheck() => _snapshot(
  phase: 'Betting',
  limit: kLimitA,
  buttonSeat: 2,
  deckCount: 23,
  hands: _openA,
  stacks: <int>[590, 590, 590, 590],
  round: <int>[0, 0, 0, 0],
  contrib: <int>[10, 10, 10, 10],
  turn: _turn('Betting', <String, Object?>{
    'canCheck': true,
    'callAmount': 0,
    'canFold': false,
    'minBet': 10,
    'minRaiseTo': null,
    'maxRaiseTo': 590,
    'allInAmount': 590,
    'halfPotTo': 20,
    'potTo': 40,
  }, bettingRound: 1),
);

/// Nuvem apostou 20 e os outros pagaram: `DESISTIR`, `PAGAR 20` e `AUMENTAR`.
TableState sceneCall() => _snapshot(
  phase: 'Betting',
  limit: kLimitA,
  buttonSeat: kYouSeat,
  deckCount: 23,
  hands: _openA,
  stacks: <int>[570, 570, 570, 590],
  round: <int>[20, 20, 20, 0],
  contrib: <int>[30, 30, 30, 10],
  currentBet: 20,
  turn: _turn('Betting', <String, Object?>{
    'canCheck': false,
    'callAmount': 20,
    'canFold': true,
    'minBet': null,
    'minRaiseTo': 40,
    'maxRaiseTo': 590,
    'allInAmount': 590,
    'halfPotTo': 80,
    'potTo': 140,
  }, bettingRound: 1),
);

// ── Mão B: limite 6, você tem 3, 2 e 2 = 7 e depois compra o −1 (páginas 4 e 5) ──────────────

const int kLimitB = 6;
const SceneHand kYourHandB = SceneHand(<int>[3, 2, 2], shown: 0);
const List<SceneHand> kOthersB = <SceneHand>[
  SceneHand(<int>[1, 1, 4], shown: 0),
  SceneHand(<int>[5, 2, 1], shown: 0),
  SceneHand(<int>[2, 2, 1], shown: 0),
];

/// Sua vez nas compras, já passado do limite; os outros três já pararam.
TableState sceneHit() => _snapshot(
  phase: 'HitOrStay',
  limit: kLimitB,
  buttonSeat: kYouSeat,
  deckCount: 23,
  hands: const <SceneHand>[...kOthersB, kYourHandB],
  status: <String>['stayed', 'stayed', 'stayed', 'active'],
  stacks: <int>[570, 570, 570, 570],
  round: <int>[0, 0, 0, 0],
  contrib: <int>[30, 30, 30, 30],
  turn: _turn('HitOrStay', <String, Object?>{'canHit': true, 'canStay': true}),
);

/// Fim da mão B: você comprou o −1 (6 com 4 cartas) e leva o pote de Nuvem (6 com 3 cartas).
const List<int> kYourBoughtB = <int>[-1];
const int kPotB = 120;

TableState sceneResult() {
  final yours = SceneHand(kYourHandB.initial, shown: 0, bought: kYourBoughtB);
  var state = _snapshot(
    phase: 'HitOrStay',
    limit: kLimitB,
    buttonSeat: kYouSeat,
    deckCount: 22,
    hands: <SceneHand>[...kOthersB, yours],
    status: <String>['stayed', 'stayed', 'stayed', 'stayed'],
    stacks: <int>[570, 570, 570, 570],
    round: <int>[0, 0, 0, 0],
    contrib: <int>[30, 30, 30, 30],
  );

  Map<String, Object?> open(int value, String origin) => <String, Object?>{
    'value': value,
    'origin': origin,
    'faceUp': true,
  };
  Map<String, Object?> hand(
    int seat,
    SceneHand h, {
    required int total,
    required bool busted,
    required int rank,
  }) => <String, Object?>{
    'seat': seat,
    'cards': <Object?>[
      for (var i = 1; i < h.initial.length; i++) open(h.initial[i], 'showdown'),
      open(h.initial[0], 'reveal'),
      for (final v in h.bought) open(v, 'hit'),
    ],
    'total': total,
    'busted': busted,
    'cardCount': h.initial.length + h.bought.length,
    'rank': rank,
  };

  for (final (type, payload) in <(String, Map<String, Object?>)>[
    (
      'ShowdownRevealed',
      <String, Object?>{
        'limit': kLimitB,
        'hands': <Object?>[
          hand(kYouSeat, yours, total: 6, busted: false, rank: 1),
          hand(0, kOthersB[0], total: 6, busted: false, rank: 2),
          hand(2, kOthersB[2], total: 5, busted: false, rank: 3),
          hand(1, kOthersB[1], total: 8, busted: true, rank: 4),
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
            'amount': kPotB,
            'eligibleSeats': <int>[0, 1, 2, 3],
            'winners': <Object?>[
              <String, Object?>{'seat': kYouSeat, 'amount': kPotB},
            ],
          },
        ],
        'stacks': <Object?>[
          for (var i = 0; i < 4; i++)
            <String, Object?>{
              'seat': i,
              'stack': i == kYouSeat ? 570 + kPotB : 570,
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
