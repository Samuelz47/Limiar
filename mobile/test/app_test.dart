import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/app/limiar_app.dart';

void main() {
  testWidgets('app abre e mostra o nome do flavor', (tester) async {
    await tester.pumpWidget(const LimiarApp(flavor: Flavor.staging));
    expect(find.text('Limiar (staging)'), findsOneWidget);
  });

  test('somente retrato e permitido', () {
    expect(kAllowedOrientations, <DeviceOrientation>[
      DeviceOrientation.portraitUp,
    ]);
  });

  test('Flavor.parse recusa nome desconhecido (P-27)', () {
    expect(Flavor.parse('staging'), Flavor.staging);
    expect(Flavor.parse('prod'), Flavor.prod);
    expect(() => Flavor.parse('xyz'), throwsArgumentError);
  });
}
