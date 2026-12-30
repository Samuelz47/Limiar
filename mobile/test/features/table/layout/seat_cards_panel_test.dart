/// M4-T44 (`docs/05` §4.4, D-252; P-342): tocar num assento com `+k` abre um painel com todas as
/// cartas daquele oponente.
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/layout/opponent_seat.dart';
import 'package:limiar/features/table/layout/seat_cards_panel.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_layout.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';

import '../../../support/table_harness.dart';

const HiddenCardDto _hidden = HiddenCardDto();

PublicCardDto _open(int value, [CardOrigin origin = CardOrigin.hit]) =>
    PublicCardDto(value: value, origin: origin);

/// Pior caso de `docs/05` §4.4: 2 fechadas + 24 à mostra (a revelada e 23 compradas, com alguns
/// −1, que são as cartinhas mais largas). Ordem do snapshot: as três iniciais e as compradas.
final List<CardDto> _worst = <CardDto>[
  _hidden,
  _open(6, CardOrigin.reveal),
  _hidden,
  for (var i = 0; i < 23; i++) _open(i % 5 == 4 ? -1 : 1 + i % 3),
];

/// O painel mostra: a revelada, as duas fechadas e as compradas.
final List<String> _worstLabels = <String>[
  'carta 6',
  'carta fechada',
  'carta fechada',
  for (var i = 0; i < 23; i++) i % 5 == 4 ? 'carta −1' : 'carta ${1 + i % 3}',
];

TableState _seat(TableState s, int seat, SeatDto Function(SeatDto) change) {
  final seats = List<SeatDto>.of(s.view.seats);
  seats[seat] = change(seats[seat]);
  return s.copyWith(view: s.view.copyWith(seats: seats));
}

/// Campos que o `copyWith` não troca.
SeatDto _with(SeatDto s, Map<String, dynamic> fields) =>
    SeatDto.fromJson(<String, dynamic>{...s.toJson(), ...fields});

/// Mesa de 6 com o assento 0 (a lateral ou o topo, conforme o arco) com [cards].
TableState _state([List<CardDto>? cards]) => _seat(
  withPlayers(hitOrStayState(), 6),
  0,
  (s) => s.copyWith(cards: cards ?? _worst, status: SeatStatus.active),
);

class _Store extends TableStore {
  _Store(this.initial);

  final TableState initial;

  @override
  TableState? build() => initial;

  void show(TableState? next) => state = next;
}

const List<(String, Size, double, EdgeInsets, double)> _screens =
    <(String, Size, double, EdgeInsets, double)>[
      ('360x640_texto1_0', Size(360, 640), 2, EdgeInsets.only(top: 24), 1.0),
      ('360x640_texto1_3', Size(360, 640), 2, EdgeInsets.only(top: 24), 1.3),
      (
        '430x932_texto1_0',
        Size(430, 932),
        3,
        EdgeInsets.only(top: 47, bottom: 34),
        1.0,
      ),
      (
        'ipad13_texto1_0',
        Size(1032, 1376),
        2,
        EdgeInsets.only(top: 24, bottom: 20),
        1.0,
      ),
    ];

void main() {
  setUpAll(loadAppFonts);

  late _Store store;

  Future<void> pump(
    WidgetTester tester,
    TableState s, {
    Size size = const Size(360, 640),
    double dpr = 2,
    EdgeInsets safe = const EdgeInsets.only(top: 24),
    double textScale = 1,
    Widget? actionBar,
  }) async {
    useScreen(
      tester,
      logical: size,
      dpr: dpr,
      safe: safe,
      textScale: textScale,
    );
    store = _Store(s);
    final clock = clockFor(s);
    await tester.pumpWidget(
      ProviderScope(
        overrides: [
          tableStoreProvider.overrideWith(() => store),
          serverClockProvider.overrideWithValue(clock),
        ],
        // `WidgetsApp`: o voltar do sistema precisa de uma rota
        child: WidgetsApp(
          color: const Color(0xFF000000),
          debugShowCheckedModeBanner: false,
          pageRouteBuilder:
              <T>(RouteSettings settings, WidgetBuilder builder) =>
                  PageRouteBuilder<T>(
                    settings: settings,
                    pageBuilder: (context, _, _) => builder(context),
                  ),
          // sem estilo herdado, o texto sairia com o sublinhado de erro no golden
          home: DefaultTextStyle(
            style: const TextStyle(decoration: TextDecoration.none),
            child: PixelGrid(
              child: TableScreen(onLeave: () {}, actionBar: actionBar),
            ),
          ),
        ),
      ),
    );
    await settleImages(tester);
    expect(tester.takeException(), isNull);
  }

  Future<void> openPanel(WidgetTester tester, [int seat = 0]) async {
    await tester.tap(find.byKey(Key('opponent-tap-$seat')));
    await settleImages(tester);
    expect(tester.takeException(), isNull);
  }

  final panel = find.byKey(SeatCardsPanelKeys.panel);

  Finder panelTiles() =>
      find.descendant(of: panel, matching: find.byType(SeatCardTile));

  List<int?> panelValues(WidgetTester tester) => <int?>[
    for (final t in tester.widgetList<SeatCardTile>(panelTiles())) t.value,
  ];

  group('abre', () {
    for (final (name, size, dpr, safe, textScale) in _screens) {
      testWidgets('pior caso inteiro, sem cobrir ações nem relógio: $name', (
        tester,
      ) async {
        await pump(
          tester,
          _state(),
          size: size,
          dpr: dpr,
          safe: safe,
          textScale: textScale,
        );
        // sem isto o caso não testaria nada: o assento resume compradas
        expect(find.byKey(const Key('opponent-overflow')), findsOneWidget);
        final target = tester.getRect(find.byKey(const Key('opponent-tap-0')));
        expect(target.width, greaterThanOrEqualTo(48));
        expect(target.height, greaterThanOrEqualTo(48));

        await openPanel(tester);
        expect(panelTiles(), findsNWidgets(26));
        expect(panelValues(tester), <int?>[
          6,
          null,
          null,
          for (var i = 0; i < 23; i++) i % 5 == 4 ? -1 : 1 + i % 3,
        ]);

        final box = tester.getRect(panel);
        final screen = Offset.zero & size;
        expect(screen.contains(box.topLeft), isTrue);
        expect(box.right, lessThanOrEqualTo(size.width));
        expect(box.width, lessThanOrEqualTo(600));
        // entre a barra superior e a zona do polegar (tira do turno + barra de ações)
        expect(
          box.top,
          greaterThanOrEqualTo(
            tester.getRect(find.byKey(TableKeys.topBar)).bottom,
          ),
        );
        for (final key in <Key>[
          TableKeys.actions,
          TableKeys.turnStrip,
          TableKeys.actionSlot,
        ]) {
          expect(box.overlaps(tester.getRect(find.byKey(key))), isFalse);
          expect(
            tester
                .getRect(find.byKey(SeatCardsPanelKeys.scrim))
                .overlaps(tester.getRect(find.byKey(key))),
            isFalse,
          );
        }
        // todas as cartas à vista, sem rolagem
        final scroll = tester.getRect(
          find.descendant(
            of: panel,
            matching: find.byType(SingleChildScrollView),
          ),
        );
        for (var i = 0; i < 26; i++) {
          final card = tester.getRect(panelTiles().at(i));
          expect(scroll.contains(card.topLeft), isTrue, reason: 'carta $i');
          expect(scroll.contains(card.bottomRight), isTrue, reason: 'carta $i');
        }
        final close = tester.getRect(find.byKey(SeatCardsPanelKeys.close));
        expect(close.height, greaterThanOrEqualTo(48));

        await expectLater(
          find.byKey(const Key('table-screen')),
          matchesGoldenFile('goldens/t44_painel_$name.png'),
        );
      });
    }

    testWidgets('sem `+k` o assento não recebe toque', (tester) async {
      await pump(tester, _state(<CardDto>[_hidden, _open(5)]));
      expect(find.byKey(const Key('opponent-tap-0')), findsNothing);
      await tester.tap(find.byKey(const ValueKey<String>('opponent-0')));
      await tester.pump();
      expect(panel, findsNothing);
    });

    testWidgets('o verso é o do dono; melhor mão e desistência seguem', (
      tester,
    ) async {
      await pump(
        tester,
        _seat(
          _state(),
          0,
          (s) => _with(s, <String, dynamic>{
            'cardBackSku': 'back_waves',
            'status': SeatStatus.folded.wire,
          }),
        ),
      );
      await openPanel(tester);
      for (final t in tester.widgetList<SeatCardTile>(panelTiles())) {
        expect(t.backSku, 'back_waves');
        expect(t.brightness, 0.55);
        expect(t.bestHand, isFalse);
      }
      final images = find.descendant(of: panel, matching: find.byType(Image));
      expect(images, findsNWidgets(2));
      for (final image in tester.widgetList<Image>(images)) {
        expect(
          (image.image as AssetImage).assetName,
          'assets/sprites/backs/back_waves_mini.png',
        );
      }
    });
  });

  group('fecha', () {
    testWidgets('tocar fora fecha; tocar dentro, não', (tester) async {
      await pump(tester, _state());
      await openPanel(tester);
      await tester.tapAt(tester.getRect(panel).topLeft + const Offset(4, 4));
      await tester.pump();
      expect(panel, findsOneWidget);
      final scrim = tester.getRect(find.byKey(SeatCardsPanelKeys.scrim));
      await tester.tapAt(Offset(scrim.center.dx, scrim.bottom - 2));
      await tester.pump();
      expect(panel, findsNothing);
    });

    testWidgets('FECHAR fecha', (tester) async {
      await pump(tester, _state());
      await openPanel(tester);
      await tester.tap(find.byKey(SeatCardsPanelKeys.close));
      await tester.pumpAndSettle();
      expect(panel, findsNothing);
    });

    testWidgets('o voltar do sistema fecha só o painel', (tester) async {
      await pump(tester, _state());
      await openPanel(tester);
      await tester.binding.handlePopRoute();
      await tester.pump();
      expect(panel, findsNothing);
      expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
      // o seguinte é o voltar de sempre
      await tester.binding.handlePopRoute();
      await tester.pump();
      expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
    });

    testWidgets('o toque na barra superior fecha e vale', (tester) async {
      await pump(tester, _state());
      await openPanel(tester);
      await tester.tap(find.byKey(SettingsKeys.open));
      await tester.pumpAndSettle();
      expect(panel, findsNothing);
      expect(find.byKey(SettingsKeys.sheet), findsOneWidget);
    });

    testWidgets('o toque na zona do polegar fecha e chega à barra de ações', (
      tester,
    ) async {
      var taps = 0;
      await pump(
        tester,
        _state(),
        actionBar: GestureDetector(
          behavior: HitTestBehavior.opaque,
          onTap: () => taps++,
          child: const SizedBox.expand(),
        ),
      );
      await openPanel(tester);
      await tester.tap(find.byKey(TableKeys.actionSlot));
      await tester.pumpAndSettle();
      expect(taps, 1);
      expect(panel, findsNothing);
    });

    final ends = <String, TableState? Function(TableState)>{
      'outra mão': (s) => s.copyWith(handId: 'h_outra'),
      'a mão acaba (mesa limpa)': (s) => _seat(
        s.copyWith(handId: null),
        0,
        (seat) => seat.copyWith(cards: const <CardDto>[]),
      ),
      'o assento esvazia': (s) =>
          _seat(s, 0, (_) => const SeatDto(seat: 0, status: SeatStatus.empty)),
      'outro jogador no assento': (s) => _seat(
        s,
        0,
        (seat) => _with(seat, <String, dynamic>{'playerId': 'p_outro'}),
      ),
      'sair da mesa': (_) => null,
    };
    for (final end in ends.entries) {
      testWidgets(end.key, (tester) async {
        final s = _state();
        await pump(tester, s);
        await openPanel(tester);
        store.show(end.value(s));
        await tester.pump();
        expect(panel, findsNothing);
        expect(tester.takeException(), isNull);
        // e não volta quando a mesa volta a ser o que era
        store.show(s);
        await tester.pump();
        expect(panel, findsNothing);
      });
    }
  });

  testWidgets('acompanha o snapshot: compra, abertura e a sua vez', (
    tester,
  ) async {
    final s = _state();
    await pump(tester, s);
    await openPanel(tester);

    final bought = _seat(
      s,
      0,
      (seat) => seat.copyWith(cards: <CardDto>[..._worst, _open(7)]),
    );
    store.show(bought);
    await settleImages(tester);
    expect(panelTiles(), findsNWidgets(27));
    expect(panelValues(tester).last, 7);

    final opened = _seat(
      bought,
      0,
      (seat) => seat.copyWith(
        cards: <CardDto>[_open(4, CardOrigin.showdown), ...seat.cards!.skip(1)],
      ),
    );
    // a sua vez chega com o painel aberto
    final turn = opened.view.turn!;
    store.show(
      opened.copyWith(
        view: opened.view.copyWith(
          turn: TurnDto.fromJson(<String, dynamic>{
            ...turn.toJson(),
            'turnId': turn.turnId + 1,
            'seat': opened.yourSeat,
            'legal': const HitOrStayLegalDto(
              canHit: true,
              canStay: true,
            ).toJson(),
          }),
        ),
      ),
    );
    await settleImages(tester);
    expect(panel, findsOneWidget);
    expect(panelValues(tester).take(3), <int?>[6, 4, null]);
    expect(tester.takeException(), isNull);
  });

  testWidgets('nenhum total na tela e carta fechada sem valor', (tester) async {
    final handle = tester.ensureSemantics();
    await pump(tester, _state());
    expect(
      tester.getSemantics(find.byKey(const ValueKey<String>('opponent-0'))),
      isSemantics(isButton: true, hasTapAction: true),
    );
    await openPanel(tester);

    final name = _state().view.seats[0].displayName!;
    final texts = <String>[
      for (final t in tester.widgetList<Text>(
        find.descendant(of: panel, matching: find.byType(Text)),
      ))
        t.data ?? t.textSpan!.toPlainText(),
    ];
    expect(texts, <String>[name, 'FECHAR']);
    // só há um número por carta à mostra, o valor dela
    final digits = <String>[
      for (final d in tester.widgetList<PixelDigits>(
        find.descendant(of: panel, matching: find.byType(PixelDigits)),
      ))
        d.text,
    ];
    expect(digits.length, 24);
    for (final d in digits) {
      expect(int.parse(d), inInclusiveRange(1, 7));
    }

    for (var i = 0; i < _worstLabels.length; i++) {
      // o índice da chave é o do snapshot: 1 é a revelada, 0 e 2 são as fechadas
      final snapshot = switch (i) {
        0 => 1,
        1 => 0,
        _ => i,
      };
      final node = tester.getSemantics(
        find.byKey(SeatCardsPanelKeys.card(snapshot)),
      );
      expect(node.label, _worstLabels[i]);
      expect(node.value, isEmpty);
      expect(node.hint, isEmpty);
    }
    handle.dispose();
  });
}
