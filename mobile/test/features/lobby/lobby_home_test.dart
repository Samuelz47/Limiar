import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/table_themes.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/lobby/lobby_screen.dart' show LobbyButton;
import 'package:limiar/features/table/background/felt_background.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';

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

  testWidgets('saldo do /api/wallet e salas do /api/rooms (com jogadores)', (
    tester,
  ) async {
    await open(tester);
    expect(find.byKey(const Key('lobby-balance')), findsOneWidget);
    expect(find.text('Novato'), findsOneWidget);
    expect(find.text('Intermediária'), findsOneWidget);
    expect(find.text('Alta'), findsNothing); // o servidor só devolveu duas
    expect(find.textContaining('jogando'), findsNothing);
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

  testWidgets('atalhos: Recompensas, Loja e Perfil abrem e voltam', (
    tester,
  ) async {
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
    // sem conta (token fixo de teste), o painel não aparece; o aviso antigo saiu
    expect(find.textContaining('vincular em breve'), findsNothing);
    await tapText(tester, 'VOLTAR');
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('voltar do sistema nas telas internas volta ao lobby', (
    tester,
  ) async {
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
    final before = server.requests.where((r) => r.path == '/api/wallet').length;
    await tapText(tester, 'LOJA');
    await tapText(tester, 'VOLTAR');
    expect(
      server.requests.where((r) => r.path == '/api/wallet').length,
      greaterThan(before),
    );
  });

  group('P-483: volta da mesa', () {
    String balanceShown(WidgetTester tester) =>
        tester.widget<PixelDigits>(find.byKey(const Key('lobby-balance'))).text;

    int walletCalls() =>
        server.requests.where((r) => r.path == '/api/wallet').length;

    Future<void> settle(WidgetTester tester) async {
      await tester.pump();
      await tester.runAsync(() => Future<void>.delayed(Duration.zero));
      await tester.pump();
    }

    /// Lobby com 3150, senta (600 na mesa).
    Future<void> openAndSit(WidgetTester tester) async {
      await open(tester);
      expect(balanceShown(tester), formatChips(3150));
      server
        ..balance = 2550
        ..inPlay = 600;
      transport.push(snapshotFrame(1));
      await settle(tester);
      expect(find.byKey(const Key('table-screen')), findsOneWidget);
    }

    Future<void> tapSair(WidgetTester tester) async {
      transport.autoReply['LeaveTable'] = (_) => <String, dynamic>{
        'ok': true,
        'commandId': 'c',
        'stateVersion': 2,
        'error': null,
      };
      await tester.tap(find.byKey(LeaveConfirmKeys.leave));
      await settle(tester);
    }

    Future<void> leaveByButton(WidgetTester tester) async {
      await tester.tap(find.byKey(kTableBackKey));
      await tester.pump();
      await tapSair(tester);
    }

    void cashOut() => server
      ..balance = 3400
      ..inPlay = 0;

    testWidgets('botão sair: o lobby mostra o saldo do servidor', (
      tester,
    ) async {
      await openAndSit(tester);
      cashOut();
      await leaveByButton(tester);
      expect(balanceShown(tester), formatChips(3400));
    });

    testWidgets(
      'voltar do sistema na mesa não é volta ao lobby: nada é enviado',
      (tester) async {
        tester.view
          ..devicePixelRatio = 1
          ..physicalSize = const Size(540, 1000);
        addTearDown(tester.view.reset);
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
        await settle(tester);
        transport.push(snapshotFrame(1));
        await settle(tester);
        final calls = walletCalls();
        // o app trata o voltar (abre a confirmação, P-502): não sai da mesa nem fecha
        expect(await tester.binding.handlePopRoute(), isTrue);
        await settle(tester);
        expect(find.byKey(const Key('table-screen')), findsOneWidget);
        expect(transport.calls('LeaveTable'), isEmpty);
        expect(walletCalls(), calls);
      },
    );

    testWidgets('expulsão (PlayerRemoved): saldo novo', (tester) async {
      await openAndSit(tester);
      cashOut();
      transport.push(removedFrame(2, reason: 'afk'));
      await settle(tester);
      expect(find.text('JOGAR'), findsOneWidget);
      expect(balanceShown(tester), formatChips(3400));
    });

    testWidgets('conexão caiu e o Resync diz NOT_SEATED: saldo novo', (
      tester,
    ) async {
      await openAndSit(tester);
      cashOut();
      transport.autoReply['Resync'] = (_) => <String, dynamic>{
        'ok': false,
        'commandId': 'c',
        'error': <String, dynamic>{'code': 'NOT_SEATED', 'message': 'x'},
      };
      await tester.runAsync(
        () => hub.resync('tbl_a').then<void>((_) {}, onError: (Object _) {}),
      );
      await settle(tester);
      expect(find.text('JOGAR'), findsOneWidget);
      expect(balanceShown(tester), formatChips(3400));
    });

    testWidgets('sair da fila: nada foi debitado e nada é relido', (
      tester,
    ) async {
      transport.autoReply['JoinMatchmaking'] = (_) => <String, dynamic>{
        'ok': true,
        'commandId': 'c',
        'stateVersion': 1,
        'error': null,
      };
      transport.autoReply['CancelMatchmaking'] =
          transport.autoReply['JoinMatchmaking']!;
      await open(tester);
      final calls = walletCalls();
      await tapText(tester, 'JOGAR');
      await tapText(tester, 'CANCELAR');
      expect(find.text('JOGAR'), findsOneWidget);
      expect(walletCalls(), calls);
      expect(balanceShown(tester), formatChips(3150));
    });

    testWidgets('sem rede na volta: tenta de novo', (tester) async {
      await openAndSit(tester);
      cashOut();
      server.failWallet = 2;
      await leaveByButton(tester);
      expect(balanceShown(tester), formatChips(3150));
      await tester.pump(const Duration(seconds: 1));
      await settle(tester);
      await tester.pump(const Duration(seconds: 2));
      await settle(tester);
      expect(balanceShown(tester), formatChips(3400));
    });

    testWidgets('cash-out atrasado: consulta de novo até o inPlay zerar', (
      tester,
    ) async {
      await openAndSit(tester);
      await leaveByButton(tester); // o ack chega antes do cash-out
      expect(balanceShown(tester), formatChips(2550));
      await tester.pump(const Duration(seconds: 1));
      await settle(tester);
      expect(balanceShown(tester), formatChips(2550));
      cashOut();
      await tester.pump(const Duration(seconds: 2));
      await settle(tester);
      expect(balanceShown(tester), formatChips(3400));
      final calls = walletCalls();
      await tester.pump(const Duration(seconds: 60));
      await settle(tester);
      expect(walletCalls(), calls, reason: 'inPlay 0: para de consultar');
    });

    testWidgets('inPlay 0 na 1ª resposta: confirma uma vez e para', (
      tester,
    ) async {
      await openAndSit(tester);
      // o servidor lê o saldo antes do escrow: a 1ª resposta pode vir com o saldo velho
      server.inPlay = 0;
      final before = walletCalls();
      await leaveByButton(tester);
      server.balance = 3400;
      await tester.pump(const Duration(seconds: 1));
      await settle(tester);
      expect(balanceShown(tester), formatChips(3400));
      await tester.pump(const Duration(seconds: 60));
      await settle(tester);
      expect(walletCalls() - before, 2);
    });

    testWidgets('cash-out preso (quarentena): desiste depois das tentativas', (
      tester,
    ) async {
      await openAndSit(tester);
      final before = walletCalls();
      await leaveByButton(tester);
      for (final d in kCashOutRechecks) {
        await tester.pump(d);
        await settle(tester);
      }
      await tester.pump(const Duration(seconds: 120));
      await settle(tester);
      expect(walletCalls() - before, 1 + kCashOutRechecks.length);
    });

    testWidgets('sentou de novo: para de consultar o saldo da mesa anterior', (
      tester,
    ) async {
      await openAndSit(tester);
      await leaveByButton(tester);
      final calls = walletCalls();
      transport.push(snapshotFrame(3, tableId: 'tbl_b'));
      await settle(tester);
      await tester.pump(const Duration(seconds: 60));
      await settle(tester);
      expect(walletCalls(), calls);
    });
  });

  testWidgets('tema equipado no servidor tinge o feltro da mesa', (
    tester,
  ) async {
    server.equipped['table_theme'] = 'theme_night_neon';
    await open(tester);
    transport.push(snapshotFrame(1));
    await tester.pump();
    final felt = tester.widget<FeltBackground>(
      find.byType(FeltBackground).first,
    );
    expect(felt.theme.sku, TableThemeData.nightNeon.sku);
  });

  testWidgets('servidor sem equipped (P-211): mesa no tema padrão', (
    tester,
  ) async {
    server.meReturnsEquipped = false;
    await open(tester);
    transport.push(snapshotFrame(1));
    await tester.pump();
    final felt = tester.widget<FeltBackground>(
      find.byType(FeltBackground).first,
    );
    expect(felt.theme.sku, TableThemeData.graphite.sku);
  });

  // P-462: 360×640 com as barras do sistema (status e 3 botões) e texto 1,3
  testWidgets('tela baixa com texto 1,3: MÍN/MEIO/MÁX visíveis sem rolar', (
    tester,
  ) async {
    useScreen(
      tester,
      logical: const Size(360, 640),
      dpr: 2,
      safe: const EdgeInsets.only(top: 24, bottom: 48),
      textScale: 1.3,
    );
    server.rooms = <Map<String, Object?>>[
      for (final tier in <String>['rookie', 'mid', 'high'])
        <String, Object?>{
          'tier': tier,
          'ante': 10,
          'minBuyIn': 200,
          'maxBuyIn': 1000,
          'playersOnline': 37,
        },
    ];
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
    expect(tester.takeException(), isNull);
    expect(find.text('Alta'), findsOneWidget);
    final viewport = tester.getRect(find.byKey(const Key('lobby-scroll')));
    for (final label in <String>['MÍN', 'MEIO', 'MÁX']) {
      final button = find.ancestor(
        of: find.text(label),
        matching: find.byType(LobbyButton),
      );
      final rect = tester.getRect(button);
      expect(
        rect.bottom,
        lessThanOrEqualTo(viewport.bottom + 0.5),
        reason: label,
      );
      expect(rect.height, greaterThanOrEqualTo(48));
    }
    await expectLater(
      find.byType(LobbyFlow),
      matchesGoldenFile('goldens/lobby_baixo_texto1_3.png'),
    );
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
