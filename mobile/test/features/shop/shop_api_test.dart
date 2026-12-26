import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/features/shop/shop_api.dart';

import '../../support/auth_fakes.dart';
import '../../support/shop_fakes.dart';

void main() {
  late FakeRestClient rest;
  late ShopApi api;

  setUp(() {
    rest = FakeRestClient();
    api = ShopApi(authedFor(rest));
  });

  RestResponse err(int status, String code) =>
      RestResponse(status, <String, Object?>{
        'error': <String, Object?>{'code': code, 'message': 'x'},
      });

  test('catálogo: lê o contrato de 03 §3.7 com o Bearer', () async {
    rest.script.add(
      const RestResponse(200, <Object?>[
        <String, Object?>{
          'sku': 'back_waves',
          'type': 'card_back',
          'name': 'Ondas',
          'rarity': 'common',
          'price': 2500,
          'owned': false,
        },
      ]),
    );
    final items = await api.catalog();
    expect(rest.requests.single.method, 'GET');
    expect(rest.requests.single.path, '/api/shop/catalog');
    expect(rest.requests.single.bearer, 'access-1');
    expect(items.single.sku, 'back_waves');
    expect(items.single.price, 2500);
    expect(items.single.owned, isFalse);
  });

  test(
    'catálogo fora do contrato ou com status ruim vira ShopFormatException',
    () async {
      rest.script.add(
        const RestResponse(200, <Object?>[
          <String, Object?>{'sku': 'x'},
        ]),
      );
      await expectLater(api.catalog(), throwsA(isA<ShopFormatException>()));
      rest.script.add(const RestResponse(200, <String, Object?>{}));
      await expectLater(api.catalog(), throwsA(isA<ShopFormatException>()));
      rest.script.add(err(500, 'X'));
      await expectLater(api.catalog(), throwsA(isA<ShopFormatException>()));
    },
  );

  test(
    'compra: envia só sku e idempotencyKey; 200 devolve o saldo do servidor',
    () async {
      rest.script.add(
        const RestResponse(200, <String, Object?>{'balance': 650}),
      );
      final o = await api.purchase('back_waves', 'k-1');
      expect(rest.requests.single.method, 'POST');
      expect(rest.requests.single.path, '/api/shop/purchase');
      expect(rest.requests.single.body, <String, Object?>{
        'sku': 'back_waves',
        'idempotencyKey': 'k-1',
      });
      expect((o as PurchaseOk).balance, 650);
    },
  );

  test(
    'compra: 409 ALREADY_OWNED, 402 INSUFFICIENT_BALANCE, outros e rede',
    () async {
      rest.script
        ..add(err(409, 'ALREADY_OWNED'))
        ..add(err(402, 'INSUFFICIENT_BALANCE'))
        ..add(err(404, 'UNKNOWN_ITEM'))
        ..add(const RestResponse(200, <String, Object?>{}))
        ..add(const RestNetworkException('timeout'));
      expect(await api.purchase('a', 'k'), isA<PurchaseAlreadyOwned>());
      expect(await api.purchase('a', 'k'), isA<PurchaseInsufficient>());
      expect(
        (await api.purchase('a', 'k') as PurchaseFailed).networkError,
        isFalse,
      );
      expect(
        (await api.purchase('a', 'k') as PurchaseFailed).networkError,
        isFalse,
      ); // 200 sem saldo: fora do contrato
      expect(
        (await api.purchase('a', 'k') as PurchaseFailed).networkError,
        isTrue,
      );
    },
  );

  test('equipar: 204, 403 NOT_OWNED, outros e rede', () async {
    rest.script
      ..add(const RestResponse(204, null))
      ..add(err(403, 'NOT_OWNED'))
      ..add(err(400, 'INVALID_TYPE'))
      ..add(const RestNetworkException('tls'));
    expect(await api.equip('card_back', 'back_waves'), isA<EquipOk>());
    expect(rest.requests.single.path, '/api/cosmetics/equip');
    expect(rest.requests.single.body, <String, Object?>{
      'type': 'card_back',
      'sku': 'back_waves',
    });
    expect(await api.equip('card_back', 'x'), isA<EquipNotOwned>());
    expect((await api.equip('t', 'x') as EquipFailed).networkError, isFalse);
    expect((await api.equip('t', 'x') as EquipFailed).networkError, isTrue);
  });
}
