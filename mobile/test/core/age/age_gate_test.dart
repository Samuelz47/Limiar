import 'package:flutter/services.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/content_width.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_gate.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/pixel/pixel.dart';

import '../../support/age_fakes.dart';
import '../../support/table_harness.dart';

const Key _game = Key('game');
const String _code = 'b6f3c1d2-0000-4000-8000-000000000001';

void main() {
  setUpAll(loadAppFonts);

  late FakeAgeSource source;
  late AgeController age;

  setUp(() {
    source = FakeAgeSource();
    age = AgeController(source: source);
  });

  Future<void> pumpGate(
    WidgetTester tester, {
    Size size = const Size(390, 844),
    double text = 1,
    bool isApple = false,
    String? code,
  }) async {
    useScreen(tester, logical: size, dpr: 1);
    addTearDown(age.dispose);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery(
          data: MediaQueryData(size: size, textScaler: TextScaler.linear(text)),
          child: AgeGate(
            age: age,
            isApple: isApple,
            accountCode: () async => code,
            child: const SizedBox.expand(key: _game),
          ),
        ),
      ),
    );
  }

  Future<void> answer(WidgetTester tester, AgeSignal signal) async {
    source.answer(signal);
    await tester.pumpAndSettle();
  }

  testWidgets('MOB-10: fundo, texto, botão aos 10 s; o jogo não é montado', (
    tester,
  ) async {
    await pumpGate(tester);
    expect(source.requests, hasLength(1));
    expect(find.byKey(kAgeWaitKey), findsOneWidget);
    expect(find.byType(Text), findsNothing);
    await tester.pump(const Duration(seconds: 1));
    expect(find.text(kAgeWaitText), findsOneWidget);
    expect(
      tester.getSemantics(find.text(kAgeWaitText)).flagsCollection.isLiveRegion,
      isTrue,
    );
    await tester.pump(const Duration(milliseconds: 8999));
    expect(find.byKey(kAgeSkipKey), findsNothing);
    await tester.pump(const Duration(milliseconds: 1));
    expect(find.text('ENTRAR SEM CONFIRMAR'), findsOneWidget);
    expect(find.byKey(_game), findsNothing);
    await tester.tap(find.byKey(kAgeSkipKey));
    await tester.pump();
    expect(find.byKey(_game), findsOneWidget);
    expect(find.byKey(kAgeWaitKey), findsNothing);
  });

  testWidgets('MOB-10: 2 min sem resposta entra sozinho', (tester) async {
    await pumpGate(tester);
    await tester.pump(const Duration(minutes: 2));
    await tester.pump();
    expect(find.byKey(_game), findsOneWidget);
  });

  testWidgets('MOB-11: minor atrasado desmonta o jogo', (tester) async {
    await pumpGate(tester);
    await tester.pump(const Duration(seconds: 10));
    await tester.tap(find.byKey(kAgeSkipKey));
    await tester.pump();
    await answer(tester, AgeSignal.minor);
    expect(find.byKey(_game), findsNothing);
    expect(find.byKey(kAgeBlockKey), findsOneWidget);
  });

  testWidgets('MOB-12: textos, código, cópias e CONFERIR DE NOVO', (
    tester,
  ) async {
    final copied = <String>[];
    tester.binding.defaultBinaryMessenger.setMockMethodCallHandler(
      SystemChannels.platform,
      (call) async {
        if (call.method == 'Clipboard.setData') {
          copied.add(
            (call.arguments as Map<Object?, Object?>)['text']! as String,
          );
        }
        return null;
      },
    );
    await pumpGate(tester, code: _code);
    await answer(tester, AgeSignal.minor);
    expect(find.text('Só para maiores de 18 anos'), findsOneWidget);
    expect(find.text(kAgeBlockText), findsOneWidget);
    expect(
      find.text(
        'Se a idade estiver errada, corrija na sua conta Google e toque em '
        'CONFERIR DE NOVO. Só a loja muda essa informação. Para ajuda ou para '
        'excluir a conta, escreva para mastsoftware.contato@gmail.com.',
      ),
      findsOneWidget,
    );
    expect(find.text(kAgeApplePathText), findsNothing);
    expect(find.text(_code), findsOneWidget);
    expect(find.text(kAgeGuardianText), findsOneWidget);

    await tester.tap(find.byKey(kAgeCopyCodeKey));
    await tester.pump();
    expect(find.text('COPIADO'), findsOneWidget);
    expect(find.text('COPIAR CÓDIGO'), findsNothing);
    await tester.tap(find.byKey(kAgeCopyEmailKey));
    await tester.pump();
    expect(find.text('COPIAR CÓDIGO'), findsOneWidget);
    expect(find.text('COPIAR E-MAIL'), findsNothing);
    expect(copied, <String>[_code, kAgeSupportEmail]);

    await tester.tap(find.byKey(kAgeRecheckKey));
    await tester.pump();
    expect(source.requests, hasLength(2));
    await tester.pump(const Duration(seconds: 10));
    expect(find.text('VOLTAR'), findsOneWidget);
    await tester.tap(find.byKey(kAgeSkipKey));
    await tester.pump();
    expect(find.byKey(kAgeBlockKey), findsOneWidget);
    await answer(tester, AgeSignal.adult);
    expect(find.byKey(_game), findsOneWidget);
  });

  testWidgets('SEC-R254-03: conta gravada com o bloqueio na tela aparece', (
    tester,
  ) async {
    final changes = ValueNotifier<int>(0);
    addTearDown(changes.dispose);
    addTearDown(age.dispose);
    String? code;
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery(
          data: const MediaQueryData(size: Size(390, 844)),
          child: AgeGate(
            age: age,
            isApple: false,
            accountCode: () async => code,
            accountChanges: changes,
            child: const SizedBox.expand(key: _game),
          ),
        ),
      ),
    );
    await answer(tester, AgeSignal.minor);
    expect(find.text(kAgeCodeLabel), findsNothing);
    code = _code;
    changes.value++;
    await tester.pumpAndSettle();
    expect(find.text(_code), findsOneWidget);
    code = null; // conta excluída
    changes.value++;
    await tester.pumpAndSettle();
    expect(find.text(kAgeCodeLabel), findsNothing);
  });

  testWidgets('MOB-12: sem conta guardada, sem código; na Apple, o caminho', (
    tester,
  ) async {
    await pumpGate(tester, isApple: true);
    await answer(tester, AgeSignal.minor);
    expect(find.text(kAgeCodeLabel), findsNothing);
    expect(find.byKey(kAgeCopyCodeKey), findsNothing);
    expect(find.textContaining('sua conta Apple'), findsOneWidget);
    expect(find.text(kAgeApplePathText), findsOneWidget);
  });

  for (final (name, size, text) in <(String, Size, double)>[
    ('360×640', const Size(360, 640), 1.3),
    ('iPad 13', const Size(1032, 1376), 1.3),
    ('iPad mini', const Size(744, 1133), 1.0),
  ]) {
    testWidgets('MOB-12: $name com texto $text sem estouro', (tester) async {
      await pumpGate(
        tester,
        size: size,
        text: text,
        isApple: true,
        code: _code,
      );
      await tester.pump(const Duration(seconds: 10));
      expect(tester.takeException(), isNull);
      expect(
        tester.getSize(find.byType(PixelPanel)).width,
        lessThanOrEqualTo(kMaxContentWidthDp),
      );
      await answer(tester, AgeSignal.minor);
      expect(tester.takeException(), isNull);
      expect(
        tester.getSize(find.byType(PixelPanel).first).width,
        lessThanOrEqualTo(kMaxContentWidthDp),
      );
      // os botões de baixo são alcançáveis
      await tester.ensureVisible(find.byKey(kAgeCopyEmailKey));
      await tester.pumpAndSettle();
      await tester.tap(find.byKey(kAgeCopyEmailKey));
      await tester.pump();
      expect(find.text('COPIADO'), findsOneWidget);
    });
  }
}
