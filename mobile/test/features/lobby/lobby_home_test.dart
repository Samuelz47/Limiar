import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/table_themes.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/table/background/felt_background.dart';

import '../../support/hub_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts, useScreen;
import '../../support/shop_fakes.dart';

/// M4-T10/T11/P-121: o lobby com o REST ligado (saldo, salas, atalhos, tema equipado).
void main() {
  setUpAll(loadAppFonts);

  late FakeTransport transport;
  late HubClient hub;
  late FakeShopServer server;

  setUp(() async {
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

  Future<void> open(WidgetTester tester) async {
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: Builder(
          builder: (context) => MediaQuery.fromView(
            view: View.of(context),
            child: LobbyFlow(hub: hub, rest: authedFor(server)),
          ),
        ),
      ),
    );
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
  }

  Future<void> tapText(WidgetTester tester, String text) async {
    await tester.tap(find.text(text));
    await tester.pump();
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
  }

  testWidgets('saldo do /api/wallet e salas do /api/rooms (com jogadores)',
      (tester) async {
    await open(tester);
    expect(find.byKey(const Key('lobby-balance')), findsOneWidget);
    expect(find.text('Novato'), findsOneWidget);
    expect(find.text('Intermediária'), findsOneWidget);
    expect(find.text('Alta'), findsNothing); // o servidor só devolveu duas
    expect(find.text('37 jogando'), findsOneWidget);
    expect(
      server.requests.map((r) => r.path),
      containsAll(<String>['/api/wallet', '/api/me', '/api/rooms']),
    );
  });

  testWidgets('sem rede nas salas: segue com a lista local', (tester) async {
    server.rooms = <Map<String, Object?>>[];
    await open(tester); // lista vazia = fora do contrato
    expect(find.text('Alta'), findsOneWidget);
    expect(find.textContaining('jogando'), findsNothing);
  });

  testWidgets('atalhos: Recompensas, Loja e Perfil abrem e voltam', (tester) async {
    await open(tester);
    await tapText(tester, 'PRÊMIOS');
    expect(find.text('Recompensas'), findsOneWidget);
    await tapText(tester, 'VOLTAR');
    expect(find.text('JOGAR'), findsOneWidget);

    await tapText(tester, 'LOJA');
    expect(find.text('Loja'), findsOneWidget);
    expect(find.text('Grafite'), findsWidgets);
    await tapText(tester, 'VOLTAR');

    await tapText(tester, 'PERFIL');
    expect(find.byKey(const Key('profile-name')), findsOneWidget);
    expect(find.text('Jogador_482'), findsOneWidget);
    expect(find.byKey(const Key('profile-guest')), findsOneWidget);
    await tapText(tester, 'VOLTAR');
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('voltar do sistema nas telas internas volta ao lobby', (tester) async {
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    // o botão voltar do Android chega pelo `Navigator` do `WidgetsApp`
    await tester.pumpWidget(
      WidgetsApp(
        color: const Color(0xFF000000),
        pageRouteBuilder: <T>(settings, builder) => PageRouteBuilder<T>(
          settings: settings,
          pageBuilder: (context, a, b) => builder(context),
        ),
        home: LobbyFlow(hub: hub, rest: authedFor(server)),
      ),
    );
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    await tapText(tester, 'LOJA');
    expect(find.text('Loja'), findsOneWidget);
    await tester.binding.handlePopRoute();
    await tester.pump();
    expect(find.text('Loja'), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('voltar ao lobby refaz a consulta do saldo', (tester) async {
    await open(tester);
    final before =
        server.requests.where((r) => r.path == '/api/wallet').length;
    await tapText(tester, 'LOJA');
    await tapText(tester, 'VOLTAR');
    expect(
      server.requests.where((r) => r.path == '/api/wallet').length,
      greaterThan(before),
    );
  });

  testWidgets('tema equipado no servidor tinge o feltro da mesa', (tester) async {
    server.equipped['table_theme'] = 'theme_night_neon';
    await open(tester);
    transport.push(snapshotFrame(1));
    await tester.pump();
    final felt = tester.widget<FeltBackground>(find.byType(FeltBackground).first);
    expect(felt.theme.sku, TableThemeData.nightNeon.sku);
  });

  testWidgets('servidor sem equipped (P-211): mesa no tema padrão', (tester) async {
    server.meReturnsEquipped = false;
    await open(tester);
    transport.push(snapshotFrame(1));
    await tester.pump();
    final felt = tester.widget<FeltBackground>(find.byType(FeltBackground).first);
    expect(felt.theme.sku, TableThemeData.graphite.sku);
  });

  testWidgets('golden: lobby com saldo, jogadores e atalhos', (tester) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: Builder(
          builder: (context) => MediaQuery.fromView(
            view: View.of(context),
            child: LobbyFlow(hub: hub, rest: authedFor(server)),
          ),
        ),
      ),
    );
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 50));
    expect(tester.takeException(), isNull);
    await expectLater(
      find.byType(LobbyFlow),
      matchesGoldenFile('goldens/lobby_com_rest.png'),
    );
  });
}
