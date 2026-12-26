import 'dart:io';

import 'package:flutter/services.dart' show FontLoader, rootBundle;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';

import 'hub_fakes.dart';

/// Estado da mesa depois de aplicar as primeiras [lines] linhas da fixture [name] da M2-T11
/// (`backend/tests/fixtures/frames`), pelo mesmo `reduceTable` do app.
TableState stateAfter(String name, int lines) {
  final file = fixtureFiles().firstWhere((f) => f.path.contains(name));
  TableState? state;
  for (final line in fixtureLines(file).take(lines)) {
    if (line['kind'] == 'ack:Resync') break;
    final env = EventEnvelope.fromJson(line['frame'] as Map<String, dynamic>);
    state = reduceTable(state, env);
  }
  return state!;
}

/// Mesa de 4 em fase de compras: fixture 04 até o `TurnStarted` do assento 2 (você é o assento 3,
/// já comprou uma carta; os oponentes têm a revelada e as compradas abertas).
TableState hitOrStayState() => stateAfter('04-aposta-call-compra', 30);

/// Janela de escolha da revelada: fixture 04, só o snapshot inicial (3 cartas suas).
TableState choosingState() => stateAfter('04-aposta-call-compra', 1);

/// Mesa em apostas: fixture 04 até o `TurnStarted` do assento 3 (a sua vez, com `legal`).
TableState bettingState() => stateAfter('04-aposta-call-compra', 7);

/// Leva [base] (4 jogadores, você no assento 3) a [players] jogadores (4, 5 ou 6) acrescentando
/// os assentos 4 e 5 com cartas e stacks variados (texto longo, stack de 5 dígitos, desistente).
TableState withPlayers(TableState base, int players) {
  assert(players >= 4 && players <= 6);
  final seats = List<SeatDto>.of(base.view.seats);
  if (players >= 5) {
    seats[4] = const SeatDto(
      seat: 4,
      status: SeatStatus.active,
      playerId: 'p_000000000005',
      displayName: 'Jogador_105',
      avatarSku: 'avatar_fox',
      cardBackSku: 'back_plain',
      stack: 1250,
      roundContrib: 0,
      handContrib: 10,
      afkStrikes: 0,
      isYou: false,
      cards: <CardDto>[
        HiddenCardDto(),
        HiddenCardDto(),
        PublicCardDto(value: 4, origin: CardOrigin.reveal),
      ],
    );
  }
  if (players == 6) {
    seats[5] = const SeatDto(
      seat: 5,
      status: SeatStatus.allIn,
      playerId: 'p_000000000006',
      displayName: 'Intermediária_999',
      avatarSku: 'avatar_wolf',
      cardBackSku: 'back_plain',
      stack: 12599,
      roundContrib: 0,
      handContrib: 110,
      afkStrikes: 0,
      isYou: false,
      cards: <CardDto>[
        HiddenCardDto(),
        HiddenCardDto(),
        PublicCardDto(value: 2, origin: CardOrigin.reveal),
        PublicCardDto(value: 7, origin: CardOrigin.hit),
        PublicCardDto(value: -1, origin: CardOrigin.hit),
      ],
    );
    seats[1] = seats[1].copyWith(status: SeatStatus.folded);
  }
  return base.copyWith(view: base.view.copyWith(seats: seats));
}

/// Relógio parado em [msBeforeDeadline] antes do prazo do turno (ou da janela de revelação).
ServerClock clockFor(TableState s, {int msBeforeDeadline = 6200}) {
  final deadline = s.view.turn?.deadline ?? s.view.reveal?.deadline;
  final now = deadline == null ? s.serverTime : deadline - msBeforeDeadline;
  return ServerClock(localNow: () => now);
}

class _FixedStore extends TableStore {
  _FixedStore(this.initial);

  final TableState? initial;

  @override
  TableState? build() => initial;
}

/// Raiz de teste da mesa: `ProviderScope` com [state] no store e [clock], `MediaQuery` da tela
/// de teste e a `PixelGrid`.
Widget tableHarness({
  required TableState? state,
  required ServerClock clock,
  Widget screen = const TableScreen(),
}) {
  return ProviderScope(
    overrides: [
      tableStoreProvider.overrideWith(() => _FixedStore(state)),
      serverClockProvider.overrideWithValue(clock),
    ],
    child: Directionality(
      textDirection: TextDirection.ltr,
      child: Builder(
        builder: (context) => MediaQuery.fromView(
          view: View.of(context),
          child: PixelGrid(child: screen),
        ),
      ),
    ),
  );
}

/// Tela de teste de [logical] dp com [dpr], safe area [safe] e escala de texto [textScale].
void useScreen(
  WidgetTester tester, {
  required Size logical,
  required double dpr,
  EdgeInsets safe = EdgeInsets.zero,
  double textScale = 1,
}) {
  tester.view
    ..devicePixelRatio = dpr
    ..physicalSize = logical * dpr
    ..padding = FakeViewPadding(
      left: safe.left * dpr,
      top: safe.top * dpr,
      right: safe.right * dpr,
      bottom: safe.bottom * dpr,
    )
    ..viewPadding = FakeViewPadding(
      left: safe.left * dpr,
      top: safe.top * dpr,
      right: safe.right * dpr,
      bottom: safe.bottom * dpr,
    );
  tester.platformDispatcher.textScaleFactorTestValue = textScale;
  addTearDown(() {
    tester.view.reset();
    tester.platformDispatcher.clearTextScaleFactorTestValue();
  });
}

/// Decodifica os sprites (avatares e cartas) antes do golden.
Future<void> settleImages(WidgetTester tester) async {
  await tester.runAsync(() async {
    for (final element in find.byType(Image).evaluate().toList()) {
      final image = element.widget as Image;
      await precacheImage(image.image, element);
    }
  });
  await tester.pumpAndSettle();
}

/// Arquivos `.dart` de `lib/` sob [dir].
List<File> dartFilesUnder(String dir) =>
    Directory(dir)
        .listSync(recursive: true)
        .whereType<File>()
        .where((f) => f.path.endsWith('.dart'))
        .toList();

/// Carrega as fontes empacotadas (Pixelify Sans e Silkscreen) no motor de teste: sem isso o
/// `flutter test` desenha todo texto com a fonte Ahem (blocos) e o golden não mostra o texto real.
Future<void> loadAppFonts() async {
  Future<void> load(String family, List<String> assets) async {
    final loader = FontLoader(family);
    for (final a in assets) {
      loader.addFont(rootBundle.load(a));
    }
    await loader.load();
  }

  await load('PixelifySans', ['assets/fonts/PixelifySans-Variable.ttf']);
  await load('Silkscreen', [
    'assets/fonts/Silkscreen-Regular.ttf',
    'assets/fonts/Silkscreen-Bold.ttf',
  ]);
}
