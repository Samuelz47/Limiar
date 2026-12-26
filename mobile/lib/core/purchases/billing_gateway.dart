/// A cobrança da loja, vista pelo app (M4-T40). Só `in_app_purchase_gateway.dart` conhece o
/// pacote; os testes usam uma loja falsa.
library;

import 'dart:async';

/// Quanto esperar uma pergunta à loja. Não vale para a cobrança aberta, que não tem prazo.
const Duration kStoreCallLimit = Duration(seconds: 15);

/// Loja do aparelho. [wire] é o `store` do contrato (`docs/03` §3.9).
enum PurchaseStoreKind {
  google('google'),
  apple('apple');

  const PurchaseStoreKind(this.wire);

  final String wire;
}

enum TransactionState { purchased, pending, canceled, error }

/// Uma compra (ou o desfecho de uma cobrança) que a loja informou.
class StoreTransaction {
  const StoreTransaction({required this.sku, required this.state, this.proof});

  /// Vazio quando a loja não diz o produto (Google: cancelamento e erro).
  final String sku;

  final TransactionState state;

  /// `purchaseToken` (Google) ou número da transação (Apple). **Nunca vai para log.**
  final String? proof;

  /// Sem [proof] de propósito: nada de recibo em log ou mensagem de erro.
  @override
  String toString() => 'StoreTransaction($sku, ${state.name})';
}

class StoreProduct {
  const StoreProduct({required this.sku, required this.price});

  final String sku;

  /// Preço como a loja escreveu, já na moeda do jogador. O app nunca monta preço.
  final String price;
}

/// Compras ainda não finalizadas. [complete] falso: a loja falhou em parte e a lista pode estar
/// incompleta (não serve para concluir que uma compra sumiu).
class UnfinishedPurchases {
  const UnfinishedPurchases(this.items, {this.complete = true});

  final List<StoreTransaction> items;
  final bool complete;
}

enum BillingLaunch {
  /// A tela de pagamento abriu (ou já respondeu); o desfecho vem em [BillingGateway.transactions].
  opened,

  /// Não abriu: nada foi cobrado por este pedido.
  failed,
}

class BillingUnavailable implements Exception {
  const BillingUnavailable();

  @override
  String toString() => 'BillingUnavailable';
}

abstract interface class BillingGateway {
  PurchaseStoreKind get store;

  Future<bool> isAvailable();

  /// Os produtos que a loja conhece entre [skus]. Lança [BillingUnavailable] se a loja falhar.
  Future<List<StoreProduct>> products(Set<String> skus);

  /// Eventos da loja em tempo real.
  Stream<List<StoreTransaction>> get transactions;

  /// Abre a cobrança de [sku], presa à abertura [intentId] (`obfuscatedAccountId` no Google,
  /// `appAccountToken` na Apple). Uma unidade, consumível.
  Future<BillingLaunch> buy(String sku, {required String intentId});

  /// Compras pagas ou pendentes que a loja ainda não deu por entregues.
  Future<UnfinishedPurchases> unfinished();

  /// Dá a compra por entregue na loja. **Só quando o servidor mandar.** No Google não faz nada:
  /// quem consome é o servidor.
  Future<void> finish(StoreTransaction transaction);
}

/// Põe prazo nas perguntas à loja (SEC-R253-04): sem resposta, é falha comum, e a resposta que
/// chegar depois é descartada. [buy] passa direto: uma cobrança aberta nunca é dada como falha.
class TimedBillingGateway implements BillingGateway {
  TimedBillingGateway(this._inner, {this.limit = kStoreCallLimit});

  final BillingGateway _inner;
  final Duration limit;

  @override
  PurchaseStoreKind get store => _inner.store;

  @override
  Stream<List<StoreTransaction>> get transactions => _inner.transactions;

  @override
  Future<bool> isAvailable() =>
      _inner.isAvailable().timeout(limit, onTimeout: () => false);

  @override
  Future<List<StoreProduct>> products(Set<String> skus) => _inner
      .products(skus)
      .timeout(limit, onTimeout: () => throw const BillingUnavailable());

  @override
  Future<BillingLaunch> buy(String sku, {required String intentId}) =>
      _inner.buy(sku, intentId: intentId);

  @override
  Future<UnfinishedPurchases> unfinished() => _inner
      .unfinished()
      .timeout(limit, onTimeout: () => throw const BillingUnavailable());

  @override
  Future<void> finish(StoreTransaction transaction) => _inner
      .finish(transaction)
      .timeout(limit, onTimeout: () => throw const BillingUnavailable());
}
