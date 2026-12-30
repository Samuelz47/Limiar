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

  Future<void> show(
    WidgetTester tester, {
    Size size = const Size(360, 640),
    double textScale = 1,
  }) async {
    useScreen(tester, logical: size, dpr: 2, textScale: textScale);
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

  Future<void> tapKey(WidgetTester tester, String key) async {
    final finder = find.byKey(Key(key));
    await tester.ensureVisible(finder);
    await tester.pump();
    await tester.tap(finder);
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump(const Duration(milliseconds: 300));
  }

  int purchases() =>
      server.requests.where((r) => r.path == '/api/shop/purchase').length;

  testWidgets(
    'abre em Mesas com o saldo, a prateleira e o equipado escolhido',
    (tester) async {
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
      expect(find.byKey(const Key('piece-theme_graphite')), findsOneWidget);
      expect(find.text('Clássica'), findsOneWidget);
      expect(find.text('Na sua coleção'), findsOneWidget);
      expect(find.text('Equipado'), findsOneWidget);

      await tapKey(tester, 'shop-item-theme_night_neon');
      expect(find.byKey(const Key('piece-theme_night_neon')), findsOneWidget);
      expect(find.text('Cratera Lunar'), findsOneWidget);
      expect(find.text('6.000'), findsOneWidget);
      expect(find.text('Comprar'), findsOneWidget);
      expect(
        find.bySemanticsLabel('Cratera Lunar, Raro, preço 6.000 fichas'),
        findsOneWidget,
      );
    },
  );

  testWidgets('Versos mostra os 8; Avatares esconde Dragão e Fênix', (
    tester,
  ) async {
    await show(tester);
    await tapKey(tester, 'shop-tab-card_back');
    for (final sku in <String>['waves', 'eclipse', 'portal', 'matte_gold']) {
      expect(find.byKey(Key('preview-back_$sku')), findsOneWidget);
    }
    await tapKey(tester, 'shop-tab-avatar');
    expect(find.byKey(const Key('preview-avatar_owl')), findsOneWidget);
    expect(find.byKey(const Key('shop-item-avatar_astronaut')), findsOneWidget);
    expect(find.byKey(const Key('shop-item-avatar_dragon')), findsNothing);
    expect(find.byKey(const Key('shop-item-avatar_phoenix')), findsNothing);
  });

  testWidgets('Dragão some até para quem o tem; a vitrine cai no primeiro', (
    tester,
  ) async {
    server.owned.add('avatar_dragon');
    server.equipped['avatar'] = 'avatar_dragon';
    await show(tester);
    await tapKey(tester, 'shop-tab-avatar');
    expect(find.byKey(const Key('shop-item-avatar_dragon')), findsNothing);
    expect(find.byKey(const Key('preview-avatar_fox')), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('comprar pede confirmação; saldo cai, vira Equipar e Equipado', (
    tester,
  ) async {
    await show(tester);
    await tapKey(tester, 'shop-tab-card_back');
    await tapKey(tester, 'shop-item-back_diamonds');
    await tapKey(tester, 'shop-action');
    expect(find.text('Losangos · 2.500 fichas'), findsOneWidget);
    expect(purchases(), 0);
    await tapKey(tester, 'shop-confirm-cancel');
    expect(find.byKey(const Key('shop-confirm')), findsNothing);
    expect(purchases(), 0);

    await tapKey(tester, 'shop-action');
    await tapKey(tester, 'shop-confirm-buy');
    expect(purchases(), 1);
    expect(server.balance, 650);
    expect(find.byKey(const Key('shop-notice')), findsOneWidget);
    expect(find.text('Equipar'), findsOneWidget);
    await tapKey(tester, 'shop-action');
    expect(server.equipped['card_back'], 'back_diamonds');
    expect(equipped.skuOf('card_back'), 'back_diamonds');
    expect(find.text('Equipado'), findsOneWidget);
  });

  testWidgets('experimentar mostra a mesa sem comprar nem equipar', (
    tester,
  ) async {
    await show(tester);
    await tapKey(tester, 'shop-item-theme_copper');
    final before = server.requests.length;
    await tapKey(tester, 'shop-try');
    expect(find.byKey(const Key('shop-trying')), findsOneWidget);
    expect(server.requests.length, before);
    expect(server.equipped['table_theme'], 'theme_graphite');

    // o voltar fecha primeiro a confirmação, depois a mesa, e só então sai da Loja
    shop.askBuy('theme_copper');
    await tester.pump();
    expect(shop.closeOverlay(), isTrue);
    await tester.pump();
    expect(find.byKey(const Key('shop-confirm')), findsNothing);
    expect(find.byKey(const Key('shop-trying')), findsOneWidget);
    await tapKey(tester, 'scene-back');
    expect(find.byKey(const Key('shop-trying')), findsNothing);
    expect(shop.closeOverlay(), isFalse);
    // tocar na mesa flutuante faz o mesmo que o botão
    await tapKey(tester, 'piece-theme_copper');
    expect(find.byKey(const Key('shop-trying')), findsOneWidget);
  });

  testWidgets('saldo insuficiente mostra o erro do servidor', (tester) async {
    await show(tester);
    await tapKey(tester, 'shop-item-theme_night_neon');
    await tapKey(tester, 'shop-action');
    await tapKey(tester, 'shop-confirm-buy');
    expect(purchases(), 1);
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
    expect(find.text('Tentar de novo'), findsOneWidget);
  });

  group('goldens', () {
    Future<void> decode(WidgetTester tester) async {
      await tester.runAsync(() async {
        for (final e in find.byType(Image).evaluate().toList()) {
          await precacheImage((e.widget as Image).image, e);
        }
      });
      await tester.pump(const Duration(milliseconds: 300));
    }

    for (final (tab, name) in <(String, String)>[
      ('table_theme', 'mesa'),
      ('card_back', 'verso'),
      ('avatar', 'avatar'),
    ]) {
      testWidgets('loja, aba $name', (tester) async {
        server.balance = 7000;
        server.owned.addAll(<String>['theme_night_neon', 'back_waves']);
        server.equipped['card_back'] = 'back_waves';
        equipped.applyFromServer(server.equipped);
        await show(tester);
        await tapKey(tester, 'shop-tab-$tab');
        await decode(tester);
        expect(tester.takeException(), isNull);
        await expectLater(
          find.byType(ShopScreen),
          matchesGoldenFile('goldens/loja_$name.png'),
        );
      });
    }

    testWidgets('confirmar e experimentar, texto 1.3', (tester) async {
      await show(tester, size: const Size(390, 844), textScale: 1.3);
      await tapKey(tester, 'shop-item-theme_aurora');
      await decode(tester);
      await expectLater(
        find.byType(ShopScreen),
        matchesGoldenFile('goldens/loja_390x844_texto1_3.png'),
      );
      await tapKey(tester, 'shop-action');
      await expectLater(
        find.byType(ShopScreen),
        matchesGoldenFile('goldens/loja_confirmar.png'),
      );
      await tapKey(tester, 'shop-confirm-cancel');
      await tapKey(tester, 'shop-try');
      await decode(tester);
      expect(tester.takeException(), isNull);
      await expectLater(
        find.byType(ShopScreen),
        matchesGoldenFile('goldens/loja_experimentar.png'),
      );
    });
  });
}

class _Offline implements RestClient {
  @override
  Future<RestResponse> send(RestRequest request) =>
      throw const RestNetworkException('offline');
}
