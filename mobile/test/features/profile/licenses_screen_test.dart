import 'dart:io';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart' show rootBundle;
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

  // P-741: o `rootBundle` guarda o `Future` do `loadString`, e ele fica preso à zona do teste que o
  // criou (o `FakeAsync` de um `testWidgets`). No teste seguinte o `await` desse `Future` nunca
  // volta, e a tela para em "Carregando...". Só passava porque o 1º teste enchia o cache fora dela.
  setUp(rootBundle.clear);

  test(
    'toda família do pubspec tem licença registrada, com o texto da OFL',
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
    },
  );

  Future<Map<String, String>> native(TargetPlatform platform) async {
    debugDefaultTargetPlatformOverride = platform;
    final byName = <String, StringBuffer>{};
    try {
      await for (final e in nativeLicenses()) {
        (byName[e.packages.single] ??= StringBuffer()).writeln(
          e.paragraphs.map((p) => p.text).join('\n'),
        );
      }
    } finally {
      debugDefaultTargetPlatformOverride = null;
    }
    return byName.map((k, v) => MapEntry(k, v.toString()));
  }

  test('P-548: os avisos das bibliotecas nativas do Android', () async {
    final found = await native(TargetPlatform.android);
    expect(found.keys, <String>[
      'AdMob e UMP (Android)',
      'Google Play Games (Android)',
      'Play Age Signals (Android)',
      'Cobrança do Google Play (Android)',
      'DataTransport (Android)',
      'Firebase Cloud Messaging (Android)',
      'AndroidX',
      'Kotlin (Android)',
      'Leitor de QR (Android)',
      'Tink (Android)',
      'Error Prone (Android)',
      'Guava, Gson e outras (Android)',
      'Checker Framework (Android)',
    ]);
    final admob = found['AdMob e UMP (Android)']!;
    expect(admob, contains('Android Software Development Kit License'));
    expect(admob, contains('April 28, 2026'));
    for (final component in <String>['Gson', 'ExoPlayer', 'Volley', 'Dagger']) {
      expect(admob, contains(component));
    }
    final games = found['Google Play Games (Android)']!;
    expect(games, contains('play-services-games-v2'));
    expect(games, contains('Android Software Development Kit License'));
    expect(games, contains('SafeParcelable library'));
    final age = found['Play Age Signals (Android)']!;
    expect(age, contains('Android Software Development Kit License'));
    expect(
      age,
      contains('Play Core Software Development Kit Terms of Service'),
    );
    expect(age, contains('Redistributable Code'));
    final billing = found['Cobrança do Google Play (Android)']!;
    expect(billing, contains('Google Play Billing Library'));
    expect(billing, contains('Android Software Development Kit License'));
    expect(billing, contains('Componentes: '));
    for (final name
        in found.keys
            .skip(4)
            .where((name) => name != 'Checker Framework (Android)')) {
      expect(found[name], contains('Apache License'), reason: name);
      expect(
        found[name],
        contains('END OF TERMS AND CONDITIONS'),
        reason: name,
      );
    }
    expect(found['Tink (Android)'], contains('Redistribution and use'));
    expect(found['AndroidX'], contains('Redistribution and use'));
    final checker = found['Checker Framework (Android)']!;
    expect(checker, contains('MIT License'));
    expect(checker, contains('Checker Framework developers'));
  });

  test('P-549: cada linha do inventário do release está na tela', () async {
    final found = await native(TargetPlatform.android);
    final rows = File('../tools/android_release_libs.txt')
        .readAsLinesSync()
        .where((l) => l.trim().isNotEmpty && !l.startsWith('#'))
        .map((l) => l.split('|').map((c) => c.trim()).toList())
        .toList();
    expect(rows.length, greaterThan(100));
    for (final row in rows) {
      expect(row, hasLength(4), reason: row.join(' | '));
      final [coordinate, _, entry, cited] = row;
      // `auto`: o Flutter registra sozinho (motor e pacotes Dart).
      if (entry == 'auto') {
        expect(
          coordinate.startsWith('io.flutter:') || coordinate.startsWith('so:'),
          isTrue,
          reason: coordinate,
        );
        continue;
      }
      expect(found.keys, contains(entry), reason: coordinate);
      expect(found[entry], contains(cited), reason: '$coordinate em $entry');
    }
  });

  test('P-548: os avisos das bibliotecas nativas do iOS', () async {
    final found = await native(TargetPlatform.iOS);
    expect(found.keys, <String>['AdMob (iOS)', 'UMP (iOS)']);
    expect(found['AdMob (iOS)'], contains('Open Measurement (OM) License'));
    expect(found['UMP (iOS)'], contains('Google LLC'));
  });

  test('fora de Android e iOS não há biblioteca nativa a avisar', () async {
    expect(await native(TargetPlatform.linux), isEmpty);
  });

  testWidgets('P-548: os avisos nativos aparecem na tela e abrem o texto', (
    tester,
  ) async {
    debugDefaultTargetPlatformOverride = TargetPlatform.android;
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 4000);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery.fromView(
          view: tester.view,
          child: const LicensesScreen(),
        ),
      ),
    );
    for (
      var i = 0;
      i < 50 && find.byKey(const Key('licenses-list')).evaluate().isEmpty;
      i++
    ) {
      await tester.runAsync(
        () => Future<void>.delayed(const Duration(milliseconds: 100)),
      );
      await tester.pump();
    }
    for (final name in <String>[
      'AdMob e UMP (Android)',
      'Google Play Games (Android)',
      'Play Age Signals (Android)',
      'Cobrança do Google Play (Android)',
      'DataTransport (Android)',
      'AndroidX',
      'Kotlin (Android)',
      'Tink (Android)',
      'Error Prone (Android)',
      'Guava, Gson e outras (Android)',
      'Checker Framework (Android)',
    ]) {
      expect(find.text(name), findsOneWidget);
    }
    await tester.tap(find.text('Tink (Android)'));
    await tester.pump();
    expect(find.textContaining('tink-android'), findsOneWidget);
    // o binding confere que a troca de plataforma foi desfeita antes do fim do teste
    debugDefaultTargetPlatformOverride = null;
  });

  testWidgets('abre, lista as fontes OFL, mostra o texto e volta', (
    tester,
  ) async {
    var left = 0;
    tester.view
      ..devicePixelRatio = 1
      // a lista é preguiçosa: a tela alta monta até o último pacote
      ..physicalSize = const Size(540, 1600);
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
    for (
      var i = 0;
      i < 50 && find.byKey(const Key('licenses-list')).evaluate().isEmpty;
      i++
    ) {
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
    expect(find.byKey(const Key('license-text-Silkscreen')), findsOneWidget);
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

  testWidgets('pelo app: Perfil → LICENÇAS → VOLTAR volta ao Perfil', (
    tester,
  ) async {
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
          child: LobbyFlow(
            hub: hub,
            rest: authedFor(FakeShopServer(balance: 1)),
          ),
        ),
      ),
    );
    for (final target in <Finder>[
      find.byKey(const Key('lobby-profile')),
      find.text('LICENÇAS'),
    ]) {
      await tester.tap(target);
      await tester.pump();
    }
    expect(find.byType(LicensesScreen), findsOneWidget);
    await tester.tap(find.text('VOLTAR'));
    await tester.pump();
    expect(find.byType(ProfileScreen), findsOneWidget);
  });
}
