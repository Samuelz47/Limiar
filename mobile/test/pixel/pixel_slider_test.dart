import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/pixel/pixel_grid.dart';
import 'package:limiar/core/pixel/pixel_slider.dart';

import '../support/pixel_harness.dart';

void main() {
  Widget slider(
    int value,
    ValueChanged<int>? on, {
    int min = 10,
    int max = 590,
  }) =>
      pixelHarness(
        Builder(
          builder: (context) => SizedBox(
            width: 300,
            child: PixelSlider(
              key: const Key('s'),
              min: min,
              max: max,
              value: value,
              onChanged: on,
            ),
          ),
        ),
      );

  testWidgets('alvo de toque com pelo menos 48 dp de altura', (tester) async {
    useArtScale(tester, 3, dpr: 2, heightAp: 140);
    await tester.pumpWidget(slider(10, (_) {}));
    expect(
      tester.getSize(find.byKey(const Key('s'))).height,
      greaterThanOrEqualTo(48),
    );
  });

  testWidgets('arrastar e tocar dão valores dentro de [min, max]',
      (tester) async {
    useArtScale(tester, 4, dpr: 2, heightAp: 140);
    final seen = <int>[];
    var value = 10;
    await tester.pumpWidget(
      StatefulBuilder(
        builder: (context, setState) => slider(value, (v) {
          setState(() => value = v);
          seen.add(v);
        }),
      ),
    );
    await tester.drag(find.byKey(const Key('s')), const Offset(1000, 0));
    await tester.pump();
    expect(value, 590);
    await tester.drag(find.byKey(const Key('s')), const Offset(-1000, 0));
    await tester.pump();
    expect(value, 10);
    expect(seen.every((v) => v >= 10 && v <= 590), isTrue);
    final r = tester.getRect(find.byKey(const Key('s')));
    await tester.tapAt(r.center);
    await tester.pump();
    expect(value, inInclusiveRange(290, 310));
  });

  testWidgets('sem onChanged (ou min == max) não reage', (tester) async {
    useArtScale(tester, 4, dpr: 2, heightAp: 140);
    await tester.pumpWidget(slider(10, null));
    await tester.drag(find.byKey(const Key('s')), const Offset(100, 0));
    await tester.pumpWidget(
      slider(5, (_) => fail('não deveria chamar'), min: 5, max: 5),
    );
    await tester.drag(find.byKey(const Key('s')), const Offset(100, 0));
  });

  testWidgets('valueAt: extremos descontam meio cursor', (tester) async {
    const grid = PixelGridData(artScale: 4, devicePixelRatio: 2);
    const s = PixelSlider(min: 0, max: 100, value: 0, onChanged: null);
    expect(s.valueAt(0, 300, grid), 0);
    expect(s.valueAt(300, 300, grid), 100);
    expect(s.valueAt(150, 300, grid), 50);
  });

  testWidgets('semântica de slider com valor e passos de acessibilidade', (
    tester,
  ) async {
    useArtScale(tester, 4, dpr: 2, heightAp: 140);
    final handle = tester.ensureSemantics();
    var value = 100;
    await tester.pumpWidget(slider(value, (v) => value = v, min: 0, max: 200));
    final node = tester.getSemantics(find.byKey(const Key('s')));
    expect(node.value, '100');
    expect(node.increasedValue, '120');
    handle.dispose();
  });
}
