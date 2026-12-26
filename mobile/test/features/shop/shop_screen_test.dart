import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';
import 'package:limiar/features/shop/shop_screen.dart';

import '../../support/rewards_fakes.dart' show screenHarness;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart';

void main() {
  setUpAll(loadAppFonts);

  late FakeShopServer server;
  late EquippedStore equipped;
  late WalletStore wallet;
  late ShopController shop;

  setUp(() {
    server = FakeShopServer(balance: 3150);
    final client = authedFor(server);
    equipped = EquippedStore();
    wallet = WalletStore(api: ProfileApi(client));
    shop = ShopController(
      api: ShopApi(client),
      equipped: equipped,
      wallet: wallet,
    );
  });

  tearDown(() {
    shop.dispose();
    wallet.dispose();
    equipped.dispose();
  });

  Future<void> show(WidgetTester tester) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(screenHarness(ShopScreen(controller: shop)));
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    await tester.runAsync(() async {
      for (final element in find.byType(Image).evaluate().toList()) {
        await precacheImage((element.widget as Image).image, element);
      }
    });
    await tester.pump(const Duration(milliseconds: 50));
  }

  Finder button(String label) => find.text(label);

  testWidgets('abre na aba Mesa com saldo do servidor e 4 temas', (
    tester,
  ) async {
    await show(tester);
    expect(find.byKey(const Key('shop-balance')), findsOneWidget);
    for (final sku in <String>[
      'theme_graphite',
      'theme_night_neon',
      'theme_copper',
      'theme_aurora',
    ]) {
      expect(find.byKey(Key('shop-item-$sku')), findsOneWidget, reason: sku);
    }
    expect(find.byKey(const Key('shop-item-back_waves')), findsNothing);
    // o tema padrão já é seu e está equipado; os outros custam
    expect(button('EQUIPADO'), findsOneWidget);
    expect(button('COMPRAR'), findsNWidgets(3));
    expect(find.byKey(const Key('shop-price')), findsNWidgets(3));
  });

  testWidgets('abas Verso e Avatar mostram os 8 versos e os 8 avatares', (
    tester,
  ) async {
    await show(tester);
    await tester.tap(find.text('VERSO'));
    await tester.pump();
    expect(find.byKey(const Key('shop-item-back_matte_gold')), findsOneWidget);
    expect(find.byKey(const Key('preview-back_waves')), findsOneWidget);
    expect(find.byKey(const Key('preview-back_eclipse')), findsOneWidget);
    expect(find.byKey(const Key('preview-back_portal')), findsOneWidget);
    await tester.tap(find.text('AVATAR'));
    await tester.pump();
    expect(find.byKey(const Key('shop-item-avatar_phoenix')), findsOneWidget);
    expect(find.byKey(const Key('preview-avatar_owl')), findsOneWidget);
  });

  testWidgets('comprar verso: saldo cai, vira EQUIPAR; equipar vira EQUIPADO', (
    tester,
  ) async {
    await show(tester);
    await tester.tap(find.text('VERSO'));
    await tester.pump();
    await tester.tap(button('COMPRAR').first);
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    expect(server.balance, 650);
    expect(find.byKey(const Key('shop-notice')), findsOneWidget);
    expect(button('EQUIPAR'), findsOneWidget);
    await tester.tap(button('EQUIPAR'));
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    expect(server.equipped['card_back'], 'back_diamonds');
    expect(equipped.skuOf('card_back'), 'back_diamonds');
    expect(button('EQUIPADO'), findsNWidgets(1));
  });

  testWidgets('saldo insuficiente mostra o erro do servidor', (tester) async {
    await show(tester);
    await tester.tap(
      find.descendant(
        of: find.byKey(const Key('shop-item-theme_night_neon')),
        matching: find.text('COMPRAR'),
      ),
    );
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    expect(find.byKey(const Key('shop-error')), findsOneWidget);
    expect(find.text(kShopInsufficient), findsOneWidget);
  });

  testWidgets('sem rede no catálogo: erro e tentar de novo', (tester) async {
    final bad = ShopController(
      api: ShopApi(authedFor(_Offline())),
      equipped: equipped,
      wallet: wallet,
    );
    addTearDown(bad.dispose);
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(screenHarness(ShopScreen(controller: bad)));
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    expect(find.text(kShopNetworkError), findsWidgets);
    expect(find.text('TENTAR DE NOVO'), findsOneWidget);
  });

  group('goldens', () {
    for (final tab in <(String, String)>[
      ('MESA', 'mesa'),
      ('VERSO', 'verso'),
      ('AVATAR', 'avatar'),
    ]) {
      testWidgets('loja, aba ${tab.$1}', (tester) async {
        server.balance = 7000;
        server.owned.addAll(<String>['theme_night_neon', 'back_waves']);
        server.equipped['card_back'] = 'back_waves';
        equipped.applyFromServer(server.equipped);
        await show(tester);
        if (tab.$1 != 'MESA') {
          await tester.tap(find.text(tab.$1));
          await tester.pump();
          await tester.runAsync(() async {
            for (final e in find.byType(Image).evaluate().toList()) {
              await precacheImage((e.widget as Image).image, e);
            }
          });
          await tester.pump(const Duration(milliseconds: 50));
        }
        expect(tester.takeException(), isNull);
        await expectLater(
          find.byType(ShopScreen),
          matchesGoldenFile('goldens/loja_${tab.$2}.png'),
        );
      });
    }
  });
}

class _Offline implements RestClient {
  @override
  Future<RestResponse> send(RestRequest request) =>
      throw const RestNetworkException('offline');
}
