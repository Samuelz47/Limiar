/// [BillingGateway] sobre o `in_app_purchase` (D-215). Único arquivo do app que importa o pacote.
///
/// O que o `03` §3.9 pede e como o pacote atende:
/// - a abertura do servidor vai presa à compra: `applicationUserName` vira `obfuscatedAccountId`
///   (Google) e `appAccountToken` (Apple);
/// - a prova é o `purchaseToken` (Google) ou o número da transação (Apple);
/// - no Google o app **não consome nem reconhece** (`completePurchase` no Android reconhece a
///   compra, então nunca é chamado): quem consome é o servidor. Na Apple, finaliza só quando o
///   servidor manda.
library;

import 'package:in_app_purchase/in_app_purchase.dart';
import 'package:in_app_purchase_android/in_app_purchase_android.dart';
import 'package:in_app_purchase_platform_interface/in_app_purchase_platform_interface.dart';
import 'package:in_app_purchase_storekit/store_kit_2_wrappers.dart';

import 'billing_gateway.dart';

/// Compras do Google ainda não consumidas (compradas e pendentes).
typedef GooglePastPurchases = Future<QueryPurchaseDetailsResponse> Function();

class InAppPurchaseGateway implements BillingGateway {
  InAppPurchaseGateway({
    required this.store,
    required InAppPurchasePlatform platform,
    GooglePastPurchases? googlePast,
    Future<List<SK2Transaction>> Function()? appleUnfinished,
    Future<void> Function(int id)? appleFinish,
  })  : _platform = platform,
        _googlePast = googlePast,
        _appleUnfinished = appleUnfinished,
        _appleFinish = appleFinish;

  /// A loja do aparelho. Registrar a plataforma já liga a cobrança, então só é criada quando a
  /// compra ou a retomada precisam dela (depois da checagem de idade).
  factory InAppPurchaseGateway.forDevice(PurchaseStoreKind store) {
    InAppPurchase.instance; // registra a plataforma
    final platform = InAppPurchasePlatform.instance;
    if (store == PurchaseStoreKind.google) {
      final addition = InAppPurchasePlatformAddition.instance!
          as InAppPurchaseAndroidPlatformAddition;
      return InAppPurchaseGateway(
        store: store,
        platform: platform,
        googlePast: addition.queryPastPurchases,
      );
    }
    return InAppPurchaseGateway(
      store: store,
      platform: platform,
      appleUnfinished: SK2Transaction.unfinishedTransactions,
      appleFinish: SK2Transaction.finish,
    );
  }

  @override
  final PurchaseStoreKind store;

  final InAppPurchasePlatform _platform;
  final GooglePastPurchases? _googlePast;
  final Future<List<SK2Transaction>> Function()? _appleUnfinished;
  final Future<void> Function(int id)? _appleFinish;

  final Map<String, ProductDetails> _products = <String, ProductDetails>{};

  @override
  Future<bool> isAvailable() async {
    try {
      return await _platform.isAvailable();
    } on Object {
      return false;
    }
  }

  @override
  Future<List<StoreProduct>> products(Set<String> skus) async {
    final ProductDetailsResponse response;
    try {
      response = await _platform.queryProductDetails(skus);
    } on Object {
      throw const BillingUnavailable();
    }
    if (response.error != null && response.productDetails.isEmpty) {
      throw const BillingUnavailable();
    }
    final found = <String, ProductDetails>{};
    for (final d in response.productDetails) {
      // o Google pode devolver uma entrada por oferta; o consumível tem uma só
      if (skus.contains(d.id)) found.putIfAbsent(d.id, () => d);
    }
    _products.addAll(found);
    return <StoreProduct>[
      for (final d in found.values) StoreProduct(sku: d.id, price: d.price),
    ];
  }

  @override
  late final Stream<List<StoreTransaction>> transactions =
      _platform.purchaseStream.map(
    (list) => <StoreTransaction>[for (final p in list) _fromDetails(p)],
  );

  @override
  Future<BillingLaunch> buy(String sku, {required String intentId}) async {
    var details = _products[sku];
    if (details == null) {
      try {
        // antes da cobrança: pode ter prazo
        await products(<String>{sku}).timeout(kStoreCallLimit);
      } on Object {
        return BillingLaunch.failed;
      }
      details = _products[sku];
      if (details == null) return BillingLaunch.failed;
    }
    final param = PurchaseParam(
      productDetails: details,
      applicationUserName: intentId,
    );
    try {
      final opened = await _platform.buyConsumable(
        purchaseParam: param,
        // Google: nunca consumir no app. Apple: o pacote exige `true`, sem efeito no StoreKit 2.
        autoConsume: store == PurchaseStoreKind.apple,
      );
      return opened ? BillingLaunch.opened : BillingLaunch.failed;
    } on Object {
      // p. ex. há transação da Apple não finalizada para o mesmo produto (P-620)
      return BillingLaunch.failed;
    }
  }

  @override
  Future<UnfinishedPurchases> unfinished() async {
    if (store == PurchaseStoreKind.google) {
      final response = await _googlePast!();
      return UnfinishedPurchases(
        <StoreTransaction>[
          for (final p in response.pastPurchases) _fromDetails(p),
        ],
        complete: response.error == null,
      );
    }
    final list = await _appleUnfinished!();
    return UnfinishedPurchases(<StoreTransaction>[
      for (final t in list)
        StoreTransaction(
          sku: t.productId,
          state: TransactionState.purchased,
          proof: t.id,
        ),
    ]);
  }

  @override
  Future<void> finish(StoreTransaction transaction) async {
    if (store == PurchaseStoreKind.google) return;
    final id = int.tryParse(transaction.proof ?? '');
    if (id == null) return;
    await _appleFinish!(id);
  }

  StoreTransaction _fromDetails(PurchaseDetails p) {
    final proof = store == PurchaseStoreKind.google
        ? p.verificationData.serverVerificationData
        : p.purchaseID;
    return StoreTransaction(
      sku: p.productID,
      state: switch (p.status) {
        PurchaseStatus.pending => TransactionState.pending,
        PurchaseStatus.purchased ||
        PurchaseStatus.restored =>
          TransactionState.purchased,
        PurchaseStatus.canceled => TransactionState.canceled,
        PurchaseStatus.error => TransactionState.error,
      },
      proof: proof == null || proof.isEmpty ? null : proof,
    );
  }
}
