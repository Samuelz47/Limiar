import 'dart:io';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/licenses.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/profile/licenses_screen.dart';

import '../../support/hub_fakes.dart' show FakeTransport;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts;

/// P-65: tela de Licenças.
void main() {
  setUpAll(loadAppFonts);
  setUpAll(registerFontLicenses);
  // o binding de teste não lê o NOTICES do build: um pacote de mentira faz o papel das dependências
  setUpAll(
    () => LicenseRegistry.addLicense(
      () => Stream<LicenseEntry>.value(
        const LicenseEntryWithLineBreaks(<String>['pacote_x'], 'Texto X'),
      ),
    ),
  );

  test('toda família do pubspec tem licença registrada, com o texto da OFL',
      () async {
    TestWidgetsFlutterBinding.ensureInitialized();
    final families = RegExp(r'family:\s*(\w+)')
        .allMatches(File('pubspec.yaml').readAsStringSync())
        .map((m) => m.group(1)!)
        .toSet();
    expect(
      kFontLicenses.keys.map((k) => k.replaceAll(' ', '')).toSet(),
      families,
    );
    await for (final e in fontLicenses()) {
      final text = e.paragraphs.map((p) => p.text).join('\n');
      expect(text, contains('SIL OPEN FONT LICENSE Version 1.1'));
      expect(text, contains('PERMISSION & CONDITIONS'));
    }
  });

  testWidgets('abre, lista as fontes OFL, mostra o texto e volta',
      (tester) async {
    var left = 0;
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery.fromView(
          view: tester.view,
          child: LicensesScreen(onBack: () => left++),
        ),
      ),
    );
    // o registro lê os arquivos do bundle: precisa de I/O de verdade
    for (var i = 0;
        i < 50 && find.byKey(const Key('licenses-list')).evaluate().isEmpty;
        i++) {
      await tester.runAsync(
        () => Future<void>.delayed(const Duration(milliseconds: 100)),
      );
      await tester.pump();
    }
    expect(find.text('Fontes (SIL OFL 1.1)'), findsOneWidget);
    expect(find.text('Pixelify Sans'), findsOneWidget);
    expect(find.text('Silkscreen'), findsOneWidget);
    expect(find.text('Bibliotecas'), findsOneWidget);
    expect(find.text('pacote_x'), findsOneWidget);

    await tester.tap(find.text('Silkscreen'));
    await tester.pump();
    expect(
      find.byKey(const Key('license-text-Silkscreen')),
      findsOneWidget,
    );
    expect(
      find.textContaining('The Silkscreen Project Authors'),
      findsOneWidget,
    );

    await tester.tap(find.text('VOLTAR'));
    await tester.pump();
    expect(find.byKey(const Key('licenses-list')), findsOneWidget);
    expect(left, 0);
    await tester.tap(find.text('VOLTAR'));
    expect(left, 1);
  });

  testWidgets('pelo app: Perfil → LICENÇAS → VOLTAR volta ao Perfil',
      (tester) async {
    final hub = HubClient(
      transport: FakeTransport(),
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    addTearDown(hub.dispose);
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery.fromView(
          view: tester.view,
          child:
              LobbyFlow(hub: hub, rest: authedFor(FakeShopServer(balance: 1))),
        ),
      ),
    );
    for (final text in <String>['PERFIL', 'LICENÇAS']) {
      await tester.tap(find.text(text));
      await tester.pump();
    }
    expect(find.byType(LicensesScreen), findsOneWidget);
    await tester.tap(find.text('VOLTAR'));
    await tester.pump();
    expect(find.byType(ProfileScreen), findsOneWidget);
  });
}
