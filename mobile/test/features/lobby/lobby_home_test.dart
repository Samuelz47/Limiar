import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/table_themes.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/pixel/pixel_slider.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/buy_in_picker.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/lobby/queue_screen.dart';
import 'package:limiar/features/lobby/rooms.dart';
import 'package:limiar/features/shop/shop_screen.dart';
import 'package:limiar/features/table/background/table_backdrop.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';

import '../../support/hub_fakes.dart';
import '../../support/table_harness.dart'
    show loadAppFonts, settleImages, useScreen;
import '../../support/shop_fakes.dart';
import 'back_button.dart';

/// Segura a resposta de `/api/rooms` até [gate] completar.
class _LateRooms extends FakeShopServer {
  _LateRooms() : super(balance: 3150);

  final Completer<void> gate = Completer<void>();

  @override
  Future<RestResponse> send(RestRequest r) async {
    if (r.path == '/api/rooms') await gate.future;
    return super.send(r);
  }
}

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

  /// Como [open], no tamanho de tela que o teste já escolheu.
  Future<void> openRaw(WidgetTester tester) async {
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

  Future<void> tapOn(WidgetTester tester, Finder target) async {
    await tester.tap(target);
    await tester.pump();
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
  }

  Future<void> tapText(WidgetTester tester, String text) =>
      tapOn(tester, find.text(text));

  /// "Reduzir movimento": o cenário e o leque parados, para os goldens.
  void stillLife(WidgetTester tester) {
    tester.platformDispatcher.accessibilityFeaturesTestValue =
        const FakeAccessibilityFeatures(disableAnimations: true);
    addTearDown(tester.platformDispatcher.clearAccessibilityFeaturesTestValue);
  }

  final nextRange = find.byKey(const Key('lobby-range-next'));
  final previousRange = find.byKey(const Key('lobby-range-previous'));

  testWidgets('saldo do /api/wallet e salas do /api/rooms (com jogadores)', (
    tester,
  ) async {
    await open(tester);
    expect(find.byKey(const Key('lobby-balance')), findsOneWidget);
    expect(find.text('200 – 1.000'), findsOneWidget);
    await tapOn(tester, nextRange);
    expect(find.text('1.000 – 5.000'), findsOneWidget);
    // o servidor só devolveu duas: a seguinte é a primeira de novo
    await tapOn(tester, nextRange);
    expect(find.text('200 – 1.000'), findsOneWidget);
    for (final r in kRooms) {
      expect(find.textContaining(r.name), findsNothing);
    }
    expect(find.textContaining('jogando'), findsNothing);
    expect(
      server.requests.map((r) => r.path),
      containsAll(<String>['/api/wallet', '/api/me', '/api/rooms']),
    );
  });

  testWidgets('sem rede nas salas: segue com a lista local', (tester) async {
    server.rooms = <Map<String, Object?>>[];
    await open(tester); // lista vazia = fora do contrato
    await tapOn(tester, previousRange);
    expect(find.text('5.000 – 25.000'), findsOneWidget);
    expect(find.textContaining('jogando'), findsNothing);
  });

  testWidgets('atalhos: Recompensas, Loja e Perfil abrem e voltam', (
    tester,
  ) async {
    await open(tester);
    await tapText(tester, 'Recompensas');
    expect(find.text('Recompensas'), findsOneWidget);
    await tapOn(tester, backButton());
    expect(find.text('JOGAR'), findsOneWidget);

    await tapText(tester, 'Loja');
    expect(find.byType(ShopScreen), findsOneWidget);
    await tapOn(tester, backButton());

    await tapOn(tester, find.byKey(const Key('lobby-profile')));
    expect(find.byKey(const Key('profile-name')), findsOneWidget);
    expect(find.text('Jogador_482'), findsOneWidget);
    // sem conta (token fixo de teste), o painel não aparece; o aviso antigo saiu
    expect(find.textContaining('vincular em breve'), findsNothing);
    await tapOn(tester, backButton());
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
    await tapText(tester, 'Loja');
    expect(find.byType(ShopScreen), findsOneWidget);
    await tester.binding.handlePopRoute();
    await tester.pump();
    expect(find.byType(ShopScreen), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('voltar ao lobby refaz a consulta do saldo', (tester) async {
    await open(tester);
    final before = server.requests.where((r) => r.path == '/api/wallet').length;
    await tapText(tester, 'Loja');
    await tapOn(tester, backButton());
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
      await tapText(tester, 'Entrar');
      await tapText(tester, 'Sair da fila');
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
    final table = tester.widget<TableBackdrop>(
      find.byType(TableBackdrop).first,
    );
    expect(table.sku, TableThemeData.nightNeon.sku);
  });

  testWidgets('servidor sem equipped (P-211): mesa no tema padrão', (
    tester,
  ) async {
    server.meReturnsEquipped = false;
    await open(tester);
    transport.push(snapshotFrame(1));
    await tester.pump();
    final table = tester.widget<TableBackdrop>(
      find.byType(TableBackdrop).first,
    );
    expect(table.sku, TableThemeData.graphite.sku);
  });

  testWidgets('entrada: atalhos, passo de um ante e limites da faixa', (
    tester,
  ) async {
    transport.autoReply['JoinMatchmaking'] = (_) => <String, dynamic>{
      'ok': true,
      'commandId': 'c',
      'stateVersion': 1,
      'error': null,
    };
    await open(tester);
    await tapOn(tester, nextRange);
    await tapText(tester, 'JOGAR');
    final less = find.byKey(BuyInPickerKeys.less);
    final more = find.byKey(BuyInPickerKeys.more);
    int value() =>
        tester.widget<BuyInPicker>(find.byKey(BuyInPickerKeys.panel)).value;
    expect(value(), 1000);
    expect(find.text('Ante 50'), findsOneWidget);
    await tapOn(tester, less); // já está no mínimo
    expect(value(), 1000);
    await tapOn(tester, more);
    expect(value(), 1050);
    await tapText(tester, 'Máxima');
    expect(value(), 5000);
    await tapOn(tester, more);
    expect(value(), 5000);
    // o deslizante para em múltiplos do ante, sem sair da faixa
    final bar = tester.getRect(find.byType(PixelSlider));
    await tester.tapAt(Offset(bar.left + bar.width * 0.37, bar.center.dy));
    await tester.pump();
    expect(value() % 50, 0);
    expect(value(), inInclusiveRange(1000, 5000));
    final chosen = value();
    // fechar não entra e guarda o valor
    await tapOn(tester, find.byKey(BuyInPickerKeys.close));
    expect(find.byType(BuyInPicker), findsNothing);
    expect(transport.calls('JoinMatchmaking'), isEmpty);
    await tapText(tester, 'JOGAR');
    expect(value(), chosen);
    await tapText(tester, 'Entrar');
    final sent = transport.calls('JoinMatchmaking').single.argument;
    expect(sent['tier'], 'mid');
    expect(sent['buyIn'], chosen);
  });

  testWidgets('na fila, o valor é o que foi enviado, mesmo se a faixa mudar', (
    tester,
  ) async {
    final late = _LateRooms();
    server = late;
    transport.autoReply['JoinMatchmaking'] = (_) => <String, dynamic>{
      'ok': true,
      'commandId': 'c',
      'stateVersion': 1,
      'error': null,
    };
    await open(tester);
    await tapText(tester, 'JOGAR');
    await tapText(tester, 'Máxima');
    await tapText(tester, 'Entrar');
    final sent = transport.calls('JoinMatchmaking').single.argument['buyIn'];
    int shown() => tester.widget<QueueContent>(find.byType(QueueContent)).buyIn;
    expect(shown(), sent);
    // as salas chegam com outro teto: a escolha seria cortada, o que está na fila não
    late.rooms = <Map<String, Object?>>[
      <String, Object?>{...late.rooms.first, 'maxBuyIn': 600},
    ];
    late.gate.complete();
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    expect(sent, greaterThan(600));
    expect(shown(), sent);
  });

  testWidgets('voltar do sistema fecha a entrada e os ajustes, sem sair', (
    tester,
  ) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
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
    await tapText(tester, 'JOGAR');
    expect(find.byType(BuyInPicker), findsOneWidget);
    await tester.binding.handlePopRoute();
    await tester.pump();
    expect(find.byType(BuyInPicker), findsNothing);
    await tapOn(tester, find.byKey(const Key('lobby-settings')));
    expect(find.byType(SettingsSheet), findsOneWidget);
    await tester.binding.handlePopRoute();
    await tester.pump();
    expect(find.byType(SettingsSheet), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  // P-462: 360×640 com as barras do sistema (status e 3 botões) e texto 1,3
  testWidgets('tela baixa com texto 1,3: lobby e entrada cabem sem rolar', (
    tester,
  ) async {
    useScreen(
      tester,
      logical: const Size(360, 640),
      dpr: 2,
      safe: const EdgeInsets.only(top: 24, bottom: 48),
      textScale: 1.3,
    );
    stillLife(tester);
    await openRaw(tester);
    expect(tester.takeException(), isNull);
    for (final t in <String>[
      '200 – 1.000',
      'JOGAR',
      'Como jogar',
      'Loja',
      'Recompensas',
    ]) {
      final rect = tester.getRect(find.text(t));
      expect(rect.top, greaterThanOrEqualTo(24), reason: t);
      expect(rect.bottom, lessThanOrEqualTo(592), reason: t);
    }
    final scroll = tester.state<ScrollableState>(
      find.descendant(
        of: find.byKey(const Key('lobby-scroll')),
        matching: find.byType(Scrollable),
      ),
    );
    expect(scroll.position.maxScrollExtent, 0);
    await settleImages(tester);
    await expectLater(
      find.byType(LobbyFlow),
      matchesGoldenFile('goldens/lobby_baixo_texto1_3.png'),
    );
    await tapText(tester, 'JOGAR');
    await tester.pump(const Duration(milliseconds: 400));
    expect(tester.takeException(), isNull);
    for (final t in <String>['Mínima', 'Média', 'Máxima', 'Entrar']) {
      expect(tester.getRect(find.text(t)).bottom, lessThanOrEqualTo(592));
    }
  });

  for (final (name, size, dpr) in <(String, Size, double)>[
    ('360x640', const Size(360, 640), 2),
    ('412x915', const Size(412, 915), 2.625),
    ('ipad', const Size(1032, 1376), 2),
  ]) {
    testWidgets('golden: lobby, entrada, fila e tutorial em $name', (
      tester,
    ) async {
      transport.autoReply['JoinMatchmaking'] = (_) => <String, dynamic>{
        'ok': true,
        'commandId': 'c',
        'stateVersion': 1,
        'error': null,
      };
      useScreen(tester, logical: size, dpr: dpr);
      stillLife(tester);
      await openRaw(tester);
      Future<void> shot(String screen) async {
        await settleImages(tester);
        await tester.pump(const Duration(milliseconds: 400));
        expect(tester.takeException(), isNull);
        await expectLater(
          find.byType(LobbyFlow),
          matchesGoldenFile('goldens/clareira_${screen}_$name.png'),
        );
      }

      await shot('lobby');
      await tapOn(tester, find.byKey(const Key('lobby-help')));
      await shot('tutorial');
      await tapText(tester, 'Pular');
      await tapText(tester, 'JOGAR');
      await shot('entrada');
      await tapText(tester, 'Entrar');
      await shot('fila');
    });
  }
}
