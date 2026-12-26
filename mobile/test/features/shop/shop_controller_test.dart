import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/features/profile/equipped_store.dart';
import 'package:limiar/features/profile/profile_api.dart';
import 'package:limiar/features/profile/wallet_store.dart';
import 'package:limiar/features/shop/shop_api.dart';
import 'package:limiar/features/shop/shop_controller.dart';
import 'package:limiar/features/table/fx/haptics.dart';

import '../../support/fx_fakes.dart';
import '../../support/shop_fakes.dart';

void main() {
  late FakeShopServer server;
  late EquippedStore equipped;
  late WalletStore wallet;
  late RecordingSfxBackend sfxBackend;
  late RecordingHaptics hapticSink;
  late ShopController shop;
  var keyN = 0;

  setUp(() {
    keyN = 0;
    server = FakeShopServer(balance: 3150);
    final client = authedFor(server);
    equipped = EquippedStore();
    wallet = WalletStore(api: ProfileApi(client));
    sfxBackend = RecordingSfxBackend();
    hapticSink = RecordingHaptics();
    shop = ShopController(
      api: ShopApi(client),
      equipped: equipped,
      wallet: wallet,
      sfx: SfxService(backend: sfxBackend),
      haptics: Haptics(hapticSink),
      newKey: () => 'key-${++keyN}',
    );
  });

  tearDown(() {
    shop.dispose();
    wallet.dispose();
    equipped.dispose();
  });

  test('load: catálogo e saldo vêm do servidor', () async {
    await shop.load();
    await Future<void>.delayed(Duration.zero);
    expect(shop.phase, ShopPhase.ready);
    expect(shop.items, hasLength(18));
    expect(shop.balance, 3150);
    expect(shop.visibleItems.map((i) => i.type).toSet(), {'table_theme'});
    shop.selectTab(CosmeticType.cardBack);
    expect(shop.visibleItems, hasLength(6));
  });

  test('comprar: saldo é o do servidor, item vira seu, som e haptic', () async {
    await shop.load();
    await shop.buy('back_waves');
    expect(server.balance, 650);
    expect(shop.balance, 650);
    expect(shop.items.firstWhere((i) => i.sku == 'back_waves').owned, isTrue);
    expect(shop.notice, 'Ondas é seu!');
    expect(sfxBackend.sounds, contains(Sfx.purchase));
    expect(hapticSink.fired, contains(HapticKind.medium));
    // não equipa sozinho
    expect(equipped.skuOf(CosmeticType.cardBack), 'back_plain');
  });

  test(
    'saldo insuficiente: o servidor recusa, o app mostra o erro e não toca som',
    () async {
      await shop.load();
      await shop.buy('theme_aurora'); // 35000 > 3150
      expect(shop.error, kShopInsufficient);
      expect(shop.balance, 3150);
      expect(sfxBackend.played, isEmpty);
      expect(server.debits, 0);
    },
  );

  test('sem rede na compra: a nova tentativa repete a mesma chave e não debita duas vezes', () async {
    await shop.load();
    server.dropPurchaseResponses =
        1; // o servidor debitou, a resposta se perdeu
    await shop.buy('back_waves');
    expect(shop.error, kShopNetworkError);
    expect(shop.notice, isNull);
    await shop.buy('back_waves');
    expect(
      server.requests
          .where((r) => r.path == '/api/shop/purchase')
          .map((r) => (r.body as Map)['idempotencyKey'])
          .toSet(),
      {'key-1'},
    );
    expect(server.debits, 1);
    expect(shop.balance, 650);
    expect(shop.items.firstWhere((i) => i.sku == 'back_waves').owned, isTrue);
  });

  test('item já seu: 409 ALREADY_OWNED só atualiza a posse', () async {
    await shop.load();
    server.owned.add('back_diamonds'); // comprado em outro aparelho
    await shop.buy('back_diamonds');
    expect(shop.error, isNull);
    expect(
      shop.items.firstWhere((i) => i.sku == 'back_diamonds').owned,
      isTrue,
    );
    expect(server.debits, 0);
  });

  test(
    'equipar: o servidor aceita, o store muda e dá haptic de seleção',
    () async {
      await shop.load();
      await shop.buy('theme_night_neon').then((_) {}); // 6000 > 3150: recusado
      expect(equipped.theme.sku, 'theme_graphite');
      server.balance = 10000;
      await shop.buy('theme_night_neon');
      await shop.equip('theme_night_neon');
      expect(server.equipped['table_theme'], 'theme_night_neon');
      expect(equipped.theme.sku, 'theme_night_neon');
      expect(hapticSink.fired, contains(HapticKind.selection));
    },
  );

  test('não envia equipar de item que o catálogo diz não ser seu', () async {
    await shop.load();
    final before = server.requests.length;
    await shop.equip('back_waves');
    expect(server.requests.length, before);
  });

  test('NOT_OWNED no equipar: recarrega a posse do servidor', () async {
    await shop.load();
    server.owned.add('back_waves');
    await shop.load();
    server.owned.remove('back_waves'); // o servidor revogou
    await shop.equip('back_waves');
    expect(equipped.skuOf(CosmeticType.cardBack), 'back_plain');
    expect(shop.items.firstWhere((i) => i.sku == 'back_waves').owned, isFalse);
  });

  test('um toque duplo não envia duas compras', () async {
    await shop.load();
    final a = shop.buy('back_waves');
    final b = shop.buy('back_waves');
    await Future.wait(<Future<void>>[a, b]);
    expect(server.debits, 1);
  });
}
