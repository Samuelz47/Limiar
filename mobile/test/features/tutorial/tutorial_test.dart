/// "Como jogar" (`docs/05` §4.11, M4-T52): quando aparece, como fecha, como reabre e se cabe.
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/limiar_app.dart';
import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_gate.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/clareira.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';
import 'package:limiar/features/tutorial/tutorial_pages.dart';
import 'package:limiar/features/tutorial/tutorial_store.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/auth_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';
import '../lobby/back_button.dart';

const Key _tutorial = Key('tutorial');

void main() {
  setUpAll(loadAppFonts);

  late FakeTransport transport;
  late HubClient hub;
  late FakeShopServer server;

  setUp(() async {
    SharedPreferences.setMockInitialValues(<String, Object>{});
    transport = FakeTransport();
    hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
    server = FakeShopServer(balance: 3150);
  });

  tearDown(() => hub.dispose());

  Future<void> settle(WidgetTester tester) async {
    for (var i = 0; i < 3; i++) {
      await tester.runAsync(() => Future<void>.delayed(Duration.zero));
      await tester.pump(const Duration(milliseconds: 250));
    }
  }

  Widget app(Widget home) => WidgetsApp(
    color: const Color(0xFF000000),
    pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
      settings: settings,
      pageBuilder: (context, a, b) => builder(context),
    ),
    home: home,
  );

  /// Abre o app no lobby; cada chamada é uma abertura nova, com o mesmo armazenamento.
  Future<void> open(
    WidgetTester tester, {
    TutorialStore? store,
    Size size = const Size(360, 640),
    double textScale = 1,
    double dpr = 2,
  }) async {
    useScreen(
      tester,
      logical: size,
      dpr: dpr,
      safe: const EdgeInsets.only(top: 24),
      textScale: textScale,
    );
    await tester.pumpWidget(const SizedBox());
    await tester.pumpWidget(
      app(
        LobbyFlow(
          key: UniqueKey(),
          hub: hub,
          rest: authedFor(server),
          tutorial: store ?? TutorialStore(),
        ),
      ),
    );
    await settle(tester);
  }

  Future<void> tap(WidgetTester tester, Finder f) async {
    await tester.tap(f);
    await settle(tester);
  }

  Future<void> back(WidgetTester tester) async {
    await tester.binding.handlePopRoute();
    await settle(tester);
  }

  int currentPage(WidgetTester tester) {
    final count = tester.widget<DigitText>(
      find.byKey(const Key('tutorial-count')),
    );
    return int.parse(count.text.split(' / ').first) - 1;
  }

  Future<int?> seen() async =>
      (await SharedPreferences.getInstance()).getInt(TutorialStore.seenKey);

  testWidgets('aparece na 1ª entrada e não na 2ª', (tester) async {
    await open(tester);
    expect(find.byKey(_tutorial), findsOneWidget);
    expect(find.text('O OBJETIVO'), findsOneWidget);
    expect(await seen(), isNull);
    await tap(tester, find.text('Pular'));
    expect(find.byKey(_tutorial), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
    expect(await seen(), kTutorialVersion);

    await open(tester);
    expect(find.byKey(_tutorial), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('concluir: Próximo até o Entendi, que grava a marca', (
    tester,
  ) async {
    await open(tester);
    for (var i = 0; i < kTutorialPages.length - 1; i++) {
      expect(currentPage(tester), i);
      expect(find.text('Pular'), i == 0 ? findsOneWidget : findsNothing);
      expect(find.text('Voltar'), i == 0 ? findsNothing : findsOneWidget);
      expect(find.text('Entendi'), findsNothing);
      await tap(tester, find.text('Próximo'));
    }
    expect(find.text('Próximo'), findsNothing);
    expect(await seen(), isNull);
    await tap(tester, find.text('Entendi'));
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), kTutorialVersion);
  });

  testWidgets('deslizar troca de página e Voltar volta', (tester) async {
    await open(tester);
    await tester.drag(find.byKey(_tutorial), const Offset(-300, 0));
    await settle(tester);
    expect(currentPage(tester), 1);
    await tap(tester, find.text('Voltar'));
    expect(currentPage(tester), 0);
  });

  testWidgets('o X pula de qualquer página; o lobby segue por baixo', (
    tester,
  ) async {
    await open(tester);
    expect(find.text('JOGAR'), findsOneWidget);
    // nenhum toque passa para o lobby
    await tester.tap(find.text('Loja'), warnIfMissed: false);
    await settle(tester);
    expect(find.byKey(_tutorial), findsOneWidget);
    expect(await seen(), isNull);
    await tap(tester, find.text('Próximo'));
    await tap(tester, find.byKey(const Key('tutorial-close')));
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), kTutorialVersion);
  });

  testWidgets('voltar do sistema: volta uma página e, na primeira, pula', (
    tester,
  ) async {
    await open(tester);
    await tap(tester, find.text('Próximo'));
    await back(tester);
    expect(currentPage(tester), 0);
    expect(await seen(), isNull);
    await back(tester);
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), kTutorialVersion);
  });

  testWidgets('mesa retomada: não aparece por cima e fica para depois', (
    tester,
  ) async {
    // o `/api/me` diz que há mesa antes de o snapshot chegar
    server.seatedTableId = 'tbl_a';
    await open(tester);
    expect(find.byKey(_tutorial), findsNothing);
    transport.push(snapshotFrame(1));
    await settle(tester);
    expect(find.byKey(const Key('table-screen')), findsOneWidget);
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), isNull);
  });

  testWidgets('a mesa chega com o tutorial aberto: ele sai sem contar', (
    tester,
  ) async {
    await open(tester);
    expect(find.byKey(_tutorial), findsOneWidget);
    transport.push(snapshotFrame(1));
    await settle(tester);
    expect(find.byKey(const Key('table-screen')), findsOneWidget);
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), isNull);
  });

  testWidgets('sem o /api/me não se sabe se há mesa: não aparece', (
    tester,
  ) async {
    server.failMe = true;
    await open(tester);
    expect(find.byKey(_tutorial), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  /// Sessão com um par guardado; [expired] faz o primeiro pedido de token renovar.
  AuthSession session(FakeAuthApi api, {bool expired = false}) {
    final now = DateTime.utc(2026, 12, 29, 12);
    final s = AuthSession(
      api: api,
      store: MemoryTokenStore(
        tokens: fakeTokens(
          100,
          expiresAt: now.millisecondsSinceEpoch + (expired ? 5000 : 3600000),
        ),
      ),
      platform: 'android',
      appVersion: '1',
      now: () => now,
    );
    addTearDown(s.dispose);
    return s;
  }

  Future<void> openWithSession(WidgetTester tester, AuthSession auth) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(
      app(
        AuthGate(
          session: auth,
          child: LobbyFlow(
            hub: hub,
            rest: authedFor(server),
            tutorial: TutorialStore(),
          ),
        ),
      ),
    );
    await settle(tester);
  }

  Future<void> askToken(WidgetTester tester, AuthSession auth) async {
    await tester.runAsync(() async {
      try {
        await auth.accessToken();
      } on Object {
        // a recusa é o que põe o aviso na tela
      }
    });
    await settle(tester);
  }

  testWidgets('só aparece depois da conta pronta', (tester) async {
    final auth = session(FakeAuthApi());
    await openWithSession(tester, auth);
    expect(find.byKey(_tutorial), findsNothing);
    await askToken(tester, auth);
    expect(find.byKey(_tutorial), findsOneWidget);
  });

  testWidgets('sessão perdida: não aparece', (tester) async {
    final auth = session(
      FakeAuthApi()
        ..script.add(
          const AuthException(AuthFailure.invalidRefresh, status: 401),
        ),
      expired: true,
    );
    await openWithSession(tester, auth);
    await askToken(tester, auth);
    expect(find.byKey(kAuthNoticeKey), findsOneWidget);
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), isNull);
  });

  testWidgets('aviso que chega com o tutorial aberto: ele sai sem contar', (
    tester,
  ) async {
    await open(tester);
    expect(find.byKey(_tutorial), findsOneWidget);
    // conta aberta em outro aparelho: tela cheia do hub (§4.3)
    transport.push(noticeFrame('SessionReplaced'));
    await settle(tester);
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), isNull);
  });

  testWidgets('bloqueio de idade: não aparece', (tester) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(
      LimiarApp(
        hub: hub,
        rest: authedFor(server),
        tutorial: TutorialStore(),
        age: AgeController(source: const FixedAgeSignalSource(AgeSignal.minor)),
      ),
    );
    await settle(tester);
    expect(find.byKey(const Key('age-block')), findsOneWidget);
    expect(find.byKey(_tutorial), findsNothing);
    expect(await seen(), isNull);
  });

  testWidgets('falha do armazenamento não trava o app', (tester) async {
    final broken = TutorialStore(
      open: () async => throw StateError('sem armazenamento'),
    );
    await open(tester, store: broken);
    // leitura falhou: vale "não visto"; a gravação falha e ele não volta nesta abertura
    expect(find.byKey(_tutorial), findsOneWidget);
    await tap(tester, find.text('Pular'));
    expect(find.text('JOGAR'), findsOneWidget);
    await tap(tester, find.text('Loja'));
    await tap(tester, backButton());
    expect(find.byKey(_tutorial), findsNothing);
    expect(tester.takeException(), isNull);
  });

  testWidgets('reabre pelo ? do lobby e volta para o lobby', (tester) async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      TutorialStore.seenKey: kTutorialVersion,
    });
    await open(tester);
    expect(find.byKey(_tutorial), findsNothing);
    final help = find.byKey(const Key('lobby-help'));
    expect(tester.getSize(help).height, greaterThanOrEqualTo(48));
    expect(find.bySemanticsLabel('Como jogar'), findsOneWidget);
    await tap(tester, help);
    expect(find.byKey(_tutorial), findsOneWidget);
    await tap(tester, find.text('Pular'));
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('reabre pelo Perfil e volta para o Perfil', (tester) async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      TutorialStore.seenKey: kTutorialVersion,
    });
    await open(tester);
    await tap(tester, find.byKey(const Key('lobby-profile')));
    await tester.ensureVisible(find.text('COMO JOGAR'));
    await tap(tester, find.text('COMO JOGAR'));
    expect(find.byKey(_tutorial), findsOneWidget);
    await back(tester);
    expect(find.byKey(_tutorial), findsNothing);
    expect(find.byKey(const Key('profile-name')), findsOneWidget);
  });

  testWidgets('"Reduzir movimento": troca de página sem animar', (
    tester,
  ) async {
    tester.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(tester.platformDispatcher.clearAccessibilityFeaturesTestValue);
    await open(tester);
    await tester.tap(find.text('Próximo'));
    await tester.pump();
    expect(currentPage(tester), 1);
    expect(find.text('O BARALHO'), findsOneWidget);
    expect(find.text('O OBJETIVO'), findsNothing);
    // um quadro a mais: a barra de rolagem da página nova se redesenha (não é animação)
    await tester.pump();
    expect(tester.hasRunningAnimations, isFalse);
  });

  for (final (name, size, dpr, scale) in <(String, Size, double, double)>[
    ('360x640', const Size(360, 640), 2, 1.0),
    ('360x640, texto 1,3', const Size(360, 640), 2, 1.3),
    ('iPad 13"', const Size(1032, 1376), 2, 1.0),
    ('iPad 13", texto 1,3', const Size(1032, 1376), 2, 1.3),
  ]) {
    testWidgets('sem estouro em $name; botões na tela; lobby cabe', (
      tester,
    ) async {
      await open(tester, size: size, dpr: dpr, textScale: scale);
      for (var i = 0; i < kTutorialPages.length; i++) {
        await settleImages(tester);
        expect(tester.takeException(), isNull, reason: 'página ${i + 1}');
        for (final label in <String>[
          i == 0 ? 'Pular' : 'Voltar',
          i == kTutorialPages.length - 1 ? 'Entendi' : 'Próximo',
        ]) {
          final rect = tester.getRect(find.text(label));
          expect(rect.bottom, lessThanOrEqualTo(size.height));
          // zona do polegar: metade de baixo
          expect(rect.top, greaterThan(size.height / 2));
        }
        if (i < kTutorialPages.length - 1) {
          await tap(tester, find.text('Próximo'));
        }
      }
      await tap(tester, find.text('Entendi'));
      expect(tester.takeException(), isNull);
    });
  }

  testWidgets('360x640, texto 1,0: nenhuma página rola', (tester) async {
    await open(tester);
    for (var i = 0; i < kTutorialPages.length; i++) {
      await settleImages(tester);
      final scroll = tester.state<ScrollableState>(
        find.descendant(
          of: find.byKey(Key('tutorial-page-$i')),
          matching: find.byType(Scrollable),
        ),
      );
      expect(scroll.position.maxScrollExtent, 0, reason: 'página ${i + 1}');
      if (i < kTutorialPages.length - 1) {
        await tap(tester, find.text('Próximo'));
      }
    }
  });

  testWidgets('leitor de tela: página, título e descrição de cada print', (
    tester,
  ) async {
    final handle = tester.ensureSemantics();
    await open(tester);
    for (var i = 0; i < kTutorialPages.length; i++) {
      final page = kTutorialPages[i];
      expect(find.bySemanticsLabel('Página ${i + 1} de 8'), findsOneWidget);
      expect(find.text(page.title), findsOneWidget);
      for (final print in page.blocks.whereType<TutorialPrint>()) {
        await tester.ensureVisible(find.bySemanticsLabel(print.description));
      }
      if (i < kTutorialPages.length - 1) {
        await tap(tester, find.text('Próximo'));
      }
    }
    handle.dispose();
  });

  testWidgets('as cartas de exemplo são o CardWidget do jogo, paradas', (
    tester,
  ) async {
    await open(tester);
    final cards = tester
        .widgetList<CardWidget>(find.byType(CardWidget))
        .toList();
    expect(cards.map((c) => c.value), <int>[4, 3, 1]);
    expect(cards.every((c) => !c.idle && c.onTap == null), isTrue);
  });

  testWidgets('leitor de tela: cada carta do baralho e cada mão numa frase', (
    tester,
  ) async {
    final handle = tester.ensureSemantics();
    await open(tester);
    await tap(tester, find.text('Próximo'));
    for (final (name, copies) in <(String, int)>[
      ('−1', 7),
      ('1', 7),
      ('2', 6),
      ('3', 5),
      ('4', 4),
      ('5', 3),
      ('6', 2),
      ('7', 1),
    ]) {
      expect(
        find.bySemanticsLabel('Carta $name: $copies no baralho'),
        findsOneWidget,
      );
    }
    for (var i = 1; i < kTutorialPages.length - 1; i++) {
      await tap(tester, find.text('Próximo'));
    }
    expect(
      find.bySemanticsLabel('Você: cartas 4, 3, 2; soma 9'),
      findsOneWidget,
    );
    expect(
      find.bySemanticsLabel('Nuvem: cartas 3, 3, 2; soma 8'),
      findsOneWidget,
    );
    handle.dispose();
  });
}
