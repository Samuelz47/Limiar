/// Gera (com `--update-goldens`) e confere os prints do tutorial (`docs/05` §4.11.3): a `TableScreen`
/// de verdade, com fontes e sprites reais, recortada na parte que a página explica. Se a mesa mudar
/// de cara, este teste falha: rode
/// `flutter test --update-goldens test/features/tutorial/tutorial_prints_test.dart`.
library;

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/table/layout/table_layout.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/layout/opponent_seat.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';
import 'package:limiar/features/table/widgets/card_sprite.dart';

import '../../support/screen_capture.dart';
import '../../support/table_harness.dart';
import '../../support/tutorial_scenes.dart';

const CaptureSpec _spec = CaptureSpec.tutorial;

/// Folga em volta do que a moldura destaca, em dp.
const double _pad = 4;

/// O CI roda no Linux e os prints são gerados no Mac: o texto é rasterizado um pouco diferente.
/// Aceita até 2% de pixels diferentes; mudança de layout, botão ou carta passa bem disso.
const double _maxDiff = 0.02;

class _AlmostExact extends LocalFileComparator {
  _AlmostExact(super.testFile);

  @override
  Future<bool> compare(Uint8List imageBytes, Uri golden) async {
    final result = await GoldenFileComparator.compareLists(
      imageBytes,
      await getGoldenBytes(golden),
    );
    debugPrint('print ${golden.pathSegments.last}: ${result.diffPercent}');
    if (result.passed || result.diffPercent <= _maxDiff) return true;
    throw FlutterError(await generateFailureOutput(result, golden, basedir));
  }
}

void main() {
  setUpAll(loadAppFonts);
  setUpAll(() {
    final previous = goldenFileComparator as LocalFileComparator;
    goldenFileComparator = _AlmostExact(
      previous.basedir.resolve('tutorial_prints_test.dart'),
    );
    addTearDown(() => goldenFileComparator = previous);
  });

  Future<void> mount(WidgetTester tester, TableState state) => mountForCapture(
    tester,
    _spec,
    tableHarness(state: state, clock: clockFor(state)),
  );

  Future<void> print_(
    WidgetTester tester,
    String name,
    Rect crop, {
    List<Rect> focus = const <Rect>[],
  }) => expectCapture(
    tester,
    _spec,
    '../../../assets/tutorial/$name.png',
    crop: crop,
    focus: focus,
  );

  /// Faixa de um lado a outro da tela entre [top] e [bottom].
  Rect band(double top, double bottom) =>
      Rect.fromLTRB(0, top, _spec.logical.width, bottom);

  Rect thumbZone(WidgetTester tester) {
    final strip = tester.getRect(find.byKey(TableKeys.turnStrip));
    final bottom = tester.getRect(find.byKey(ActionKeysUi.check)).bottom;
    return band(strip.top - _pad, bottom + 2 * _pad);
  }

  testWidgets('limite: o centro da mesa', (tester) async {
    await mount(tester, sceneCheck());
    final center = tester.getRect(find.byKey(TableKeys.center));
    await print_(
      tester,
      'limite',
      band(center.top, center.bottom),
      focus: <Rect>[
        tester.getRect(find.byKey(const Key('limit-plate'))).inflate(_pad),
      ],
    );
  });

  testWidgets('escolha: suas cartas e MOSTRAR', (tester) async {
    await mount(tester, sceneChoose());
    await tester.tap(find.byKey(cardTouchKey(0)));
    await tester.pumpAndSettle();
    final hand = tester.getRect(find.byKey(TableKeys.hand));
    final button = tester.getRect(find.byKey(ActionKeysUi.reveal));
    await print_(
      tester,
      'escolha',
      band(hand.top, button.bottom + 2 * _pad),
      focus: <Rect>[
        // a carta escolhida sobe acima do alvo de toque: a moldura segue o desenho dela
        tester
            .getRect(
              find.descendant(
                of: find.byKey(cardTouchKey(0)),
                // o desenho (dentro da transformação da mola), não a caixa parada
                matching: find.byType(CardSprite),
              ),
            )
            .inflate(_pad),
        button.inflate(_pad),
      ],
    );
  });

  testWidgets('apostar: PASSAR e APOSTAR', (tester) async {
    await mount(tester, sceneCheck());
    await print_(tester, 'apostar', thumbZone(tester));
  });

  testWidgets('pagar: DESISTIR, PAGAR e AUMENTAR', (tester) async {
    await mount(tester, sceneCall());
    final strip = tester.getRect(find.byKey(TableKeys.turnStrip));
    final bottom = tester.getRect(find.byKey(ActionKeysUi.call)).bottom;
    await print_(tester, 'pagar', band(strip.top - _pad, bottom + 2 * _pad));
  });

  testWidgets('puxar: passado do limite, PUXAR e PARAR', (tester) async {
    await mount(tester, sceneHit());
    final hand = tester.getRect(find.byKey(TableKeys.hand));
    final button = tester.getRect(find.byKey(ActionKeysUi.hit));
    final stay = tester.getRect(find.byKey(ActionKeysUi.stay));
    await print_(
      tester,
      'puxar',
      band(hand.top, button.bottom + 2 * _pad),
      focus: <Rect>[hand, button.expandToInclude(stay).inflate(_pad)],
    );
  });

  testWidgets('resultado: 6 com 4 cartas vence', (tester) async {
    await mount(tester, sceneResult());
    final top = tester.getRect(find.byKey(TableKeys.opponents)).top;
    final hand = tester.getRect(find.byKey(TableKeys.hand));
    final crop = band(top, hand.bottom);
    // Nuvem (assento 0, à esquerda) e a sua mão: o 6 com 3 cartas contra o 6 com 4
    final seat = tester.getRect(
      find.ancestor(
        of: find.text('Nuvem'),
        matching: find.byType(OpponentSeat),
      ),
    );
    await print_(tester, 'resultado', crop, focus: <Rect>[seat, hand]);
  });
}
