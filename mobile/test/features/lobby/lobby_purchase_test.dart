/// M4-T40: a compra ligada ao lobby (retomada, saldo do servidor e mesa).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/purchases/purchase_api.dart';
import 'package:limiar/core/purchases/purchase_coordinator.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/shop/shop_screen.dart';
import 'package:limiar/features/shop/chips_texts.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fx_fakes.dart';
import '../../support/hub_fakes.dart';
import '../../support/purchase_fakes.dart';
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts;
import 'back_button.dart';

/// O servidor inteiro visto pelo lobby: a compra num falso, o resto noutro.
class Routed implements RestClient {
  Routed(this.shop, this.purchases);

  final RestClient shop;
  final RestClient purchases;

  @override
  Future<RestResponse> send(RestRequest request) =>
      (request.path.startsWith('/api/purchases') ? purchases : shop).send(
        request,
      );
}

void main() {
  setUpAll(loadAppFonts);

  late FakeStore shop;
  late FakePurchaseServer purchaseServer;
  late PurchaseCoordinator coordinator;
  late RecordingSfxBackend sounds;

  setUp(() {
    shop = FakeStore();
    purchaseServer = FakePurchaseServer(shop);
  });

  Future<void> settle(WidgetTester tester) async {
    for (var i = 0; i < 4; i++) {
      await tester.runAsync(() => Future<void>.delayed(Duration.zero));
      await tester.pump(const Duration(milliseconds: 10));
    }
  }

  /// O lobby como no app: a loja de cosméticos num servidor falso e a compra noutro.
  Future<void> open(
    WidgetTester tester, {
    Flavor? flavor,
    bool routed = false,
  }) async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      JuiceSettingsStore.soundKey: true,
    });
    final store = JuiceSettingsStore();
    await store.load();
    final transport = FakeTransport()
      ..autoReply['JoinMatchmaking'] = (_) => <String, dynamic>{
        'ok': true,
        'commandId': 'c',
        'stateVersion': 1,
        'error': null,
      };
    final hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
    addTearDown(hub.dispose);
    coordinator = PurchaseCoordinator(
      api: PurchaseApi(authedFor(purchaseServer)),
      store: shop.store,
      billing: () => shop,
      accountId: () => 'user-1',
      ageGate: FakeAgeGate(),
      retries: const <Duration>[],
    );
    addTearDown(coordinator.dispose);
    sounds = RecordingSfxBackend();
    tester.view
      ..devicePixelRatio = 1
      ..physicalSize = const Size(540, 1000);
    addTearDown(tester.view.reset);
    final flow = LobbyFlow(
      hub: hub,
      settings: store,
      rest: authedFor(
        Routed(FakeShopServer(balance: routed ? 9000 : 3150), purchaseServer),
      ),
      purchases: coordinator,
      flavor: flavor,
      sfxBackend: sounds,
    );
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery.fromView(
          view: tester.view,
          child: routed
              ? WidgetsApp(
                  color: const Color(0xFF000000),
                  onGenerateRoute: (settings) => PageRouteBuilder<void>(
                    settings: settings,
                    pageBuilder: (_, _, _) => flow,
                  ),
                )
              : flow,
        ),
      ),
    );
    await settle(tester);
  }

  Future<void> tap(WidgetTester tester, Finder f) async {
    expect(f, findsOneWidget);
    await tester.ensureVisible(f);
    await tester.pump();
    await tester.tap(f);
    await settle(tester);
  }

  String balanceOf(WidgetTester tester, String key) =>
      tester.widget<PixelDigits>(find.byKey(Key(key))).text;

  testWidgets('compra deixada para trás é entregue ao abrir o lobby', (
    tester,
  ) async {
    shop.charge('chips_5k');
    await open(tester);
    expect(purchaseServer.balances['user-1'], 5100);
    expect(balanceOf(tester, 'lobby-balance'), formatChips(5100));
    // creditada agora: som de compra (`05` §4.10.3)
    expect(sounds.sounds, contains(Sfx.purchase));
  });

  testWidgets('comprar na Loja: o saldo é o do servidor, com o som', (
    tester,
  ) async {
    await open(tester);
    await tap(tester, find.text('Loja'));
    await tap(tester, find.byKey(const Key('shop-tab-chips')));
    await tap(tester, find.byKey(const Key('chips-buy-chips_15k')));
    expect(purchaseServer.intentCalls, 1);
    expect(balanceOf(tester, 'shop-balance'), formatChips(15100));
    expect(sounds.sounds, contains(Sfx.purchase));
    await tap(tester, backButton());
  });

  testWidgets('em prod a aba vende sem dados do vendedor no build (D-265)', (
    tester,
  ) async {
    await open(tester, flavor: Flavor.prod);
    await tap(tester, find.text('Loja'));
    await tap(tester, find.byKey(const Key('shop-tab-chips')));
    await tap(tester, find.byKey(const Key('chips-buy-chips_15k')));
    expect(purchaseServer.intentCalls, 1);
    expect(balanceOf(tester, 'shop-balance'), formatChips(15100));
  });

  testWidgets('com a cobrança abrindo não se entra em sala (SEC-R253-03)', (
    tester,
  ) async {
    shop.onBuy = (sku, intent) async => BillingLaunch.opened;
    await open(tester);
    await tap(tester, find.text('Loja'));
    await tap(tester, find.byKey(const Key('shop-tab-chips')));
    await tap(tester, find.byKey(const Key('chips-buy-chips_5k')));
    await tap(tester, backButton());
    await tap(tester, find.text('JOGAR'));
    await tap(tester, find.text('Entrar'));
    expect(find.text(kPurchaseOpeningNotice), findsOneWidget);
    expect(coordinator.atTable(), isFalse);

    // loja muda: o prazo solta o jogador, e o recado sai sozinho
    await tester.pump(kLaunchHold);
    await settle(tester);
    expect(find.text(kPurchaseOpeningNotice), findsNothing);
    await tap(tester, find.text('JOGAR'));
    await tap(tester, find.text('Entrar'));
    expect(coordinator.atTable(), isTrue);
  });

  testWidgets('procurando mesa conta como sentado', (tester) async {
    await open(tester);
    expect(coordinator.atTable(), isFalse);
    await tap(tester, find.text('JOGAR'));
    await tap(tester, find.text('Entrar'));
    expect(coordinator.atTable(), isTrue);
  });

  testWidgets('voltar do sistema fecha a confirmação e a prova antes de sair '
      'da Loja (SEC-1)', (tester) async {
    await open(tester, routed: true);
    await tap(tester, find.text('Loja'));
    await tap(tester, find.byKey(const Key('shop-item-theme_night_neon')));

    await tap(tester, find.byKey(const Key('shop-action')));
    expect(find.byKey(const Key('shop-confirm')), findsOneWidget);
    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(find.byKey(const Key('shop-confirm')), findsNothing);
    expect(find.byType(ShopScreen), findsOneWidget);

    await tap(tester, find.byKey(const Key('shop-try')));
    expect(find.byKey(const Key('shop-trying')), findsOneWidget);
    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(find.byKey(const Key('shop-trying')), findsNothing);
    expect(find.byType(ShopScreen), findsOneWidget);

    await tester.binding.handlePopRoute();
    await settle(tester);
    expect(find.byType(ShopScreen), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });
}
