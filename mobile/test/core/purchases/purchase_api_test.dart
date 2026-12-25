/// O contrato de compra no app (`docs/03` §3.9).
library;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/purchases/purchase_api.dart';

import '../../support/shop_fakes.dart' show authedFor;

class Scripted implements RestClient {
  Scripted(this.status, this.json);

  int status;
  Object? json;
  final List<RestRequest> requests = <RestRequest>[];

  @override
  Future<RestResponse> send(RestRequest request) async {
    requests.add(request);
    return RestResponse(status, json);
  }
}

PurchaseApi api(Scripted s) => PurchaseApi(authedFor(s));

void main() {
  test('confirmar manda exatamente a loja e a prova', () async {
    final s = Scripted(200, <String, Object?>{'status': 'pending'});
    await api(s).confirm(store: PurchaseStoreKind.google, proof: 't');
    await api(s).confirm(store: PurchaseStoreKind.apple, proof: '42');
    expect(s.requests.map((r) => r.body), <Object>[
      <String, Object>{'store': 'google', 'purchaseToken': 't'},
      <String, Object>{'store': 'apple', 'transactionId': '42'},
    ]);
  });

  test('só finaliza com finish true e num estado definitivo', () async {
    for (final (status, finish, expected) in <(String, Object?, bool)>[
      ('credited', true, true),
      ('credited', false, false),
      ('credited', null, false),
      ('credited', 'true', false),
      ('already_credited', true, true),
      ('refunded', true, true),
      ('other_account', true, true),
      ('other_account', false, false),
      ('pending', true, false),
      ('rejected', true, false),
      ('estado_novo', true, false),
    ]) {
      final s = Scripted(200, <String, Object?>{
        'status': status,
        'finish': finish,
      });
      final reply =
          await api(s).confirm(store: PurchaseStoreKind.apple, proof: '1');
      expect(reply.finish, expected, reason: '$status $finish');
    }
  });

  test('qualquer coisa que não seja 200 entendido fica sem resposta', () async {
    for (final (status, body) in <(int, Object?)>[
      (400, <String, Object?>{'error': <String, Object?>{'code': 'INVALID_RECEIPT'}}),
      (429, null),
      (500, 'x'),
      (503, <String, Object?>{}),
      (200, <int>[1]),
      (200, <String, Object?>{'finish': true}),
    ]) {
      final reply = await api(Scripted(status, body))
          .confirm(store: PurchaseStoreKind.apple, proof: '1');
      expect(reply.status, ConfirmStatus.unresolved, reason: '$status $body');
      expect(reply.finish, isFalse);
    }
  });

  test('abrir manda a loja, o pacote e a liberação', () async {
    final s = Scripted(200, <String, Object?>{
      'intentId': 'i',
      'sku': 'chips_5k',
      'chips': 5000,
      'expiresAt': 1,
    });
    final reply = await api(s).openIntent(
      store: PurchaseStoreKind.google,
      sku: 'chips_5k',
      ageCleared: true,
    );
    expect((reply as IntentOpened).intentId, 'i');
    expect(s.requests.single.body, <String, Object>{
      'store': 'google',
      'sku': 'chips_5k',
      'ageCleared': true,
    });
  });

  test('abertura de outro pacote não é aceita', () async {
    final s = Scripted(200, <String, Object?>{'intentId': 'i', 'sku': 'x'});
    await expectLater(
      api(s).openIntent(
        store: PurchaseStoreKind.google,
        sku: 'chips_5k',
        ageCleared: true,
      ),
      throwsA(isA<PurchaseFormatException>()),
    );
  });

  test('ofertas fora do formato são erro', () async {
    for (final body in <Object?>[
      null,
      <String, Object?>{'available': 'sim'},
      <String, Object?>{
        'available': true,
        'chipDebt': 0,
        'packs': <Object>[
          <String, Object>{'sku': 'a'},
        ],
        'pending': <Object>[],
      },
    ]) {
      await expectLater(
        api(Scripted(200, body)).offers(),
        throwsA(isA<PurchaseFormatException>()),
        reason: '$body',
      );
    }
  });
}
