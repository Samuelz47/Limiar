/// O gateway sobre o `in_app_purchase` (D-215): o que o `docs/03` §3.9 pede da loja.
library;

import 'dart:async';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:in_app_purchase_android/in_app_purchase_android.dart';
import 'package:in_app_purchase_platform_interface/in_app_purchase_platform_interface.dart';
import 'package:in_app_purchase_storekit/store_kit_2_wrappers.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/purchases/in_app_purchase_gateway.dart';

import '../../support/table_harness.dart' show dartFilesUnder;

class FakePlatform extends InAppPurchasePlatform {
  final StreamController<List<PurchaseDetails>> updates =
      StreamController<List<PurchaseDetails>>.broadcast(sync: true);
  bool available = true;
  bool open = true;
  bool throwOnBuy = false;
  List<ProductDetails> catalog = <ProductDetails>[
    ProductDetails(
      id: 'chips_5k',
      title: '5.000 fichas',
      description: '',
      price: 'R\$ 4,90',
      rawPrice: 4.9,
      currencyCode: 'BRL',
    ),
  ];
  IAPError? queryError;
  final List<(PurchaseParam, bool)> bought = <(PurchaseParam, bool)>[];
  int completed = 0;

  @override
  Future<bool> isAvailable() async => available;

  @override
  Stream<List<PurchaseDetails>> get purchaseStream => updates.stream;

  @override
  Future<ProductDetailsResponse> queryProductDetails(
    Set<String> identifiers,
  ) async =>
      ProductDetailsResponse(
        productDetails: catalog.where((p) => identifiers.contains(p.id)).toList(),
        notFoundIDs: const <String>[],
        error: queryError,
      );

  @override
  Future<bool> buyConsumable({
    required PurchaseParam purchaseParam,
    bool autoConsume = true,
  }) async {
    if (throwOnBuy) throw StateError('x');
    bought.add((purchaseParam, autoConsume));
    return open;
  }

  @override
  Future<void> completePurchase(PurchaseDetails purchase) async {
    completed++;
  }
}

PurchaseDetails details({
  String sku = 'chips_5k',
  String? id = '2000000123',
  String token = 'token-abc',
  PurchaseStatus status = PurchaseStatus.purchased,
}) =>
    PurchaseDetails(
      purchaseID: id,
      productID: sku,
      verificationData: PurchaseVerificationData(
        localVerificationData: '{}',
        serverVerificationData: token,
        source: 'x',
      ),
      transactionDate: '1',
      status: status,
    );

void main() {
  late FakePlatform platform;

  setUp(() => platform = FakePlatform());

  InAppPurchaseGateway google({
    Future<QueryPurchaseDetailsResponse> Function()? past,
  }) =>
      InAppPurchaseGateway(
        store: PurchaseStoreKind.google,
        platform: platform,
        googlePast: past,
      );

  test('Google: identificador da abertura na compra e sem consumo automático',
      () async {
    final g = google();
    expect(await g.buy('chips_5k', intentId: 'abc'), BillingLaunch.opened);
    final (param, autoConsume) = platform.bought.single;
    expect(param.applicationUserName, 'abc');
    expect(param.productDetails.id, 'chips_5k');
    expect(autoConsume, isFalse);
  });

  test('Apple: o identificador vira o appAccountToken (applicationUserName)',
      () async {
    final g = InAppPurchaseGateway(
      store: PurchaseStoreKind.apple,
      platform: platform,
    );
    await g.buy('chips_5k', intentId: 'uuid-1');
    expect(platform.bought.single.$1.applicationUserName, 'uuid-1');
  });

  test('a prova é o token no Google e o número da transação na Apple',
      () async {
    final g = google();
    final a = InAppPurchaseGateway(
      store: PurchaseStoreKind.apple,
      platform: platform,
    );
    final fromGoogle = g.transactions.first;
    platform.updates.add(<PurchaseDetails>[details()]);
    expect((await fromGoogle).single.proof, 'token-abc');
    final fromApple = a.transactions.first;
    platform.updates.add(<PurchaseDetails>[details()]);
    expect((await fromApple).single.proof, '2000000123');
  });

  test('estados e prova vazia', () async {
    final g = google();
    final next = g.transactions.first;
    platform.updates.add(<PurchaseDetails>[
      details(status: PurchaseStatus.pending),
      details(status: PurchaseStatus.canceled, sku: '', token: ''),
      details(status: PurchaseStatus.error, sku: '', token: ''),
      details(status: PurchaseStatus.restored),
    ]);
    final list = await next;
    expect(list.map((t) => t.state), <TransactionState>[
      TransactionState.pending,
      TransactionState.canceled,
      TransactionState.error,
      TransactionState.purchased,
    ]);
    expect(list[1].proof, isNull);
  });

  test('o recibo não aparece no toString', () {
    const t = StoreTransaction(
      sku: 'chips_5k',
      state: TransactionState.purchased,
      proof: 'SEGREDO',
    );
    expect('$t', isNot(contains('SEGREDO')));
  });

  test('não há log na compra (recibo, token e transação)', () {
    for (final f in <File>[
      ...dartFilesUnder('lib/core/purchases'),
      ...dartFilesUnder('lib/features/shop'),
    ]) {
      expect(
        f.readAsStringSync(),
        isNot(matches(r'\b(print|debugPrint|log)\s*\(|dart:developer')),
        reason: f.path,
      );
    }
  });

  test('Google nunca finaliza na loja: nada de reconhecer nem consumir',
      () async {
    final g = google();
    await g.finish(
      const StoreTransaction(
        sku: 'chips_5k',
        state: TransactionState.purchased,
        proof: 'token',
      ),
    );
    expect(platform.completed, 0);
    final source = File('lib/core/purchases/in_app_purchase_gateway.dart')
        .readAsStringSync();
    expect(source, isNot(contains('completePurchase(')));
    expect(source, isNot(contains('consumePurchase')));
    expect(source, isNot(contains('acknowledgePurchase')));
  });

  test('Apple finaliza pelo número da transação', () async {
    final finished = <int>[];
    final a = InAppPurchaseGateway(
      store: PurchaseStoreKind.apple,
      platform: platform,
      appleFinish: (id) async => finished.add(id),
    );
    await a.finish(
      const StoreTransaction(
        sku: 'chips_5k',
        state: TransactionState.purchased,
        proof: '2000000123',
      ),
    );
    expect(finished, <int>[2000000123]);
  });

  test('retomada do Google: lista com erro é marcada incompleta', () async {
    final g = google(
      past: () async => QueryPurchaseDetailsResponse(
        pastPurchases: const <GooglePlayPurchaseDetails>[],
        error: IAPError(source: 'x', code: 'c', message: 'm'),
      ),
    );
    final r = await g.unfinished();
    expect(r.items, isEmpty);
    expect(r.complete, isFalse);
  });

  test('retomada da Apple lista as transações não finalizadas', () async {
    final a = InAppPurchaseGateway(
      store: PurchaseStoreKind.apple,
      platform: platform,
      appleUnfinished: () async => <SK2Transaction>[
        SK2Transaction(
          id: '77',
          originalId: '77',
          productId: 'chips_15k',
          purchaseDate: '1',
          appAccountToken: 'u',
        ),
      ],
    );
    final r = await a.unfinished();
    expect(r.complete, isTrue);
    expect(r.items.single.sku, 'chips_15k');
    expect(r.items.single.proof, '77');
  });

  test('preço é o da loja; erro sem produto é loja fora', () async {
    final g = google();
    final products = await g.products(<String>{'chips_5k', 'chips_15k'});
    expect(products.single.price, 'R\$ 4,90');
    platform.catalog = <ProductDetails>[];
    platform.queryError = IAPError(source: 'x', code: 'c', message: 'm');
    await expectLater(
      g.products(<String>{'chips_5k'}),
      throwsA(isA<BillingUnavailable>()),
    );
  });

  test('cobrança que não abre, lança ou sem o produto: falhou', () async {
    platform.open = false;
    expect(
      await google().buy('chips_5k', intentId: 'a'),
      BillingLaunch.failed,
    );
    platform
      ..open = true
      ..throwOnBuy = true;
    expect(
      await google().buy('chips_5k', intentId: 'a'),
      BillingLaunch.failed,
    );
    platform.throwOnBuy = false;
    expect(
      await google().buy('chips_80k', intentId: 'a'),
      BillingLaunch.failed,
    );
  });

  test('loja que lança ao perguntar se existe conta como indisponível',
      () async {
    platform.available = false;
    expect(await google().isAvailable(), isFalse);
  });

  test('só o gateway importa o pacote de compra', () {
    final offenders = dartFilesUnder('lib')
        .where((f) => !f.path.endsWith('in_app_purchase_gateway.dart'))
        .where(
          (f) => f
              .readAsStringSync()
              .contains("import 'package:in_app_purchase"),
        )
        .map((f) => f.path)
        .toList();
    expect(offenders, isEmpty);
  });

  test('as versões ficam fixas', () {
    final spec = File('pubspec.yaml').readAsStringSync();
    for (final line in <String>[
      'in_app_purchase: 3.3.2',
      'in_app_purchase_android: 0.5.5',
      'in_app_purchase_storekit: 0.4.17+1',
      'in_app_purchase_platform_interface: 1.4.1',
    ]) {
      expect(spec, contains(line));
    }
  });
}
