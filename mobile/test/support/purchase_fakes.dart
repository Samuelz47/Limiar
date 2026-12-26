/// Loja e servidor de compra falsos (M4-T40). A loja guarda o que ainda não foi dado por entregue;
/// o servidor decide dono, crédito e `finish`, como em `docs/03` §3.9.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/purchases/billing_gateway.dart';
import 'package:limiar/core/purchases/purchase_age_gate.dart';

/// Liberação de idade controlada pelo teste.
class FakeAgeGate extends ChangeNotifier implements PurchaseAgeGate {
  FakeAgeGate({bool cleared = true}) : _cleared = cleared;

  bool _cleared;

  /// O que o próximo [recheck] deixa.
  bool recheckResult = true;
  int rechecks = 0;

  /// Segura o [recheck] até completar.
  Completer<void>? holdRecheck;

  @override
  bool get cleared => _cleared;

  set cleared(bool value) {
    _cleared = value;
    notifyListeners();
  }

  @override
  Future<bool> recheck() async {
    rechecks++;
    await holdRecheck?.future;
    cleared = recheckResult;
    return _cleared;
  }
}

/// Uma compra na loja falsa.
class FakePurchase {
  FakePurchase(this.sku, this.proof, {this.intentId, this.pending = false});

  final String sku;
  final String proof;
  final String? intentId;
  bool pending;

  /// Google: consumida pelo servidor. Apple: finalizada pelo app.
  bool closed = false;
}

/// Loja do aparelho: sobrevive ao "app fechado" (o teste cria outro coordenador sobre ela).
class FakeStore implements BillingGateway {
  FakeStore({this.store = PurchaseStoreKind.google});

  @override
  final PurchaseStoreKind store;

  final StreamController<List<StoreTransaction>> _events =
      StreamController<List<StoreTransaction>>.broadcast(sync: true);

  bool available = true;
  bool failProducts = false;
  bool failUnfinished = false;
  bool incompleteUnfinished = false;
  int failFinish = 0;

  /// Segura a resposta até completar (loja que não responde).
  Completer<void>? holdAvailable;
  Completer<void>? holdProducts;
  Completer<void>? holdUnfinished;
  Completer<void>? holdFinish;

  /// O que o próximo [buy] faz: `null` = cobra e entrega (o padrão).
  Future<BillingLaunch> Function(String sku, String intentId)? onBuy;

  Map<String, String> prices = <String, String>{
    'chips_5k': 'R\$ 4,90',
    'chips_15k': 'R\$ 12,90',
    'chips_35k': 'R\$ 24,90',
    'chips_80k': 'R\$ 49,90',
  };

  final List<FakePurchase> purchases = <FakePurchase>[];

  /// (sku, intentId) de cada cobrança aberta.
  final List<(String, String)> launches = <(String, String)>[];
  final List<String> finished = <String>[];

  /// Quantas vezes o app pediu as compras não finalizadas.
  int unfinishedCalls = 0;
  int _next = 1;

  String _proof() => store == PurchaseStoreKind.google
      ? 'google-token-${_next++}'
      : '20000000${_next++}';

  /// A loja cobra: cria a compra e devolve o evento (sem emitir).
  FakePurchase charge(String sku, {String? intentId, bool pending = false}) {
    final p = FakePurchase(
      sku,
      _proof(),
      intentId: intentId,
      pending: pending,
    );
    purchases.add(p);
    return p;
  }

  StoreTransaction tx(FakePurchase p, {TransactionState? state}) =>
      StoreTransaction(
        sku: p.sku,
        state: state ??
            (p.pending ? TransactionState.pending : TransactionState.purchased),
        proof: p.proof,
      );

  void emit(StoreTransaction t) => _events.add(<StoreTransaction>[t]);

  FakePurchase? find(String proof) {
    for (final p in purchases) {
      if (p.proof == proof) return p;
    }
    return null;
  }

  /// O servidor consumiu (Google).
  void consume(String proof) => find(proof)?.closed = true;

  /// O Google devolveu o dinheiro de uma recusada, ou anulou a pendente.
  void vanish(String proof) => purchases.removeWhere((p) => p.proof == proof);

  @override
  Future<bool> isAvailable() async {
    await holdAvailable?.future;
    return available;
  }

  @override
  Future<List<StoreProduct>> products(Set<String> skus) async {
    await holdProducts?.future;
    if (failProducts) throw const BillingUnavailable();
    return <StoreProduct>[
      for (final e in prices.entries)
        if (skus.contains(e.key)) StoreProduct(sku: e.key, price: e.value),
    ];
  }

  @override
  Stream<List<StoreTransaction>> get transactions => _events.stream;

  @override
  Future<BillingLaunch> buy(String sku, {required String intentId}) async {
    launches.add((sku, intentId));
    final custom = onBuy;
    if (custom != null) return custom(sku, intentId);
    final p = charge(sku, intentId: intentId);
    scheduleMicrotask(() => emit(tx(p)));
    return BillingLaunch.opened;
  }

  @override
  Future<UnfinishedPurchases> unfinished() async {
    unfinishedCalls++;
    await holdUnfinished?.future;
    if (failUnfinished) throw const BillingUnavailable();
    return UnfinishedPurchases(
      <StoreTransaction>[
        for (final p in purchases)
          if (!p.closed) tx(p),
      ],
      complete: !incompleteUnfinished,
    );
  }

  @override
  Future<void> finish(StoreTransaction transaction) async {
    await holdFinish?.future;
    if (failFinish > 0) {
      failFinish--;
      throw StateError('finish');
    }
    finished.add(transaction.proof!);
    if (store == PurchaseStoreKind.apple) {
      find(transaction.proof!)?.closed = true;
    }
  }
}

/// O uuid que o servidor falso dá à [n]-ésima abertura.
String intentIdOf(int n) =>
    '00000000-0000-4000-8000-${n.toString().padLeft(12, '0')}';

const Map<String, int> kPackChips = <String, int>{
  'chips_5k': 5000,
  'chips_15k': 15000,
  'chips_35k': 35000,
  'chips_80k': 80000,
};

/// O que o servidor falso faz com o próximo `confirm`.
enum ServerFault {
  /// Aplica e a resposta se perde.
  lostResponse,

  /// Sem rede: nada é aplicado.
  offline,
  unavailable,
  invalidReceipt,
  rateLimited,
}

/// Servidor de compra: dono do saldo, da abertura e do que já foi creditado.
class FakePurchaseServer implements RestClient {
  FakePurchaseServer(this.shop);

  final FakeStore shop;

  /// Conta do pedido atual (a do JWT).
  String account = 'user-1';
  final Map<String, int> balances = <String, int>{'user-1': 100, 'user-2': 200};

  /// Abertura → conta.
  final Map<String, String> intents = <String, String>{};

  /// Recibo → conta creditada.
  final Map<String, String> credited = <String, String>{};
  final Set<String> rejected = <String>{};
  final Set<String> refunded = <String>{};
  int chipDebt = 0;
  String? reason;
  int? nextAvailableAt;
  bool offersDown = false;
  List<Map<String, Object>> pendingOffers = <Map<String, Object>>[];

  /// Recusa do próximo `intents`.
  (int, String, Map<String, Object?>)? refuseIntent;
  bool intentOffline = false;

  final List<ServerFault> faults = <ServerFault>[];

  /// Resposta fixa para o próximo `confirm`.
  Map<String, Object?>? nextConfirm;

  final List<RestRequest> requests = <RestRequest>[];

  /// Segura o próximo `confirm`/`intents` até completar.
  Completer<void>? holdConfirm;
  Completer<void>? holdIntent;
  int _intent = 0;

  /// O servidor do SEC-R253-01: na Apple, recusada e de outra conta vêm com `finish: true`.
  bool appleFinishesRefusals = false;

  /// Força o `intentId` da próxima abertura (para os malformados).
  String? nextIntentId;

  int get confirms =>
      requests.where((r) => r.path == '/api/purchases/confirm').length;
  int get intentCalls =>
      requests.where((r) => r.path == '/api/purchases/intents').length;

  int creditsFor(String accountId) =>
      credited.values.where((a) => a == accountId).length;

  @override
  Future<RestResponse> send(RestRequest request) async {
    requests.add(request);
    switch (request.path) {
      case '/api/purchases/offers':
        if (offersDown) throw const RestNetworkException('off');
        return RestResponse(200, <String, Object?>{
          'available': reason == null,
          'reason': reason,
          'nextAvailableAt': nextAvailableAt,
          'chipDebt': chipDebt,
          'packs': <Object?>[
            for (final e in kPackChips.entries)
              <String, Object?>{'sku': e.key, 'chips': e.value},
          ],
          'pending': pendingOffers,
        });
      case '/api/purchases/intents':
        await holdIntent?.future;
        if (intentOffline) throw const RestNetworkException('off');
        final refusal = refuseIntent;
        if (refusal != null) {
          refuseIntent = null;
          return RestResponse(refusal.$1, <String, Object?>{
            'error': <String, Object?>{
              'code': refusal.$2,
              'message': 'recado ${refusal.$2}',
            },
            ...refusal.$3,
          });
        }
        final body = request.body! as Map<String, Object>;
        final id = nextIntentId ?? intentIdOf(++_intent);
        intents[id] = account;
        final sku = body['sku']! as String;
        return RestResponse(200, <String, Object?>{
          'intentId': id,
          'sku': sku,
          'chips': kPackChips[sku],
          'expiresAt': 1,
        });
      case '/api/purchases/confirm':
        await holdConfirm?.future;
        return _confirm(request.body! as Map<String, Object>);
      default:
        return const RestResponse(404, null);
    }
  }

  RestResponse _confirm(Map<String, Object> body) {
    final proof = (body['purchaseToken'] ?? body['transactionId'])! as String;
    final fault = faults.isEmpty ? null : faults.removeAt(0);
    switch (fault) {
      case ServerFault.offline:
        throw const RestNetworkException('off');
      case ServerFault.unavailable:
        return const RestResponse(503, <String, Object?>{
          'error': <String, Object?>{'code': 'PROVIDER_UNAVAILABLE'},
        });
      case ServerFault.invalidReceipt:
        return const RestResponse(400, <String, Object?>{
          'error': <String, Object?>{'code': 'INVALID_RECEIPT'},
        });
      case ServerFault.rateLimited:
        return const RestResponse(429, null);
      case ServerFault.lostResponse:
      case null:
        break;
    }
    final fixed = nextConfirm;
    if (fixed != null) {
      nextConfirm = null;
      return RestResponse(200, fixed);
    }
    final response = _apply(proof);
    if (fault == ServerFault.lostResponse) {
      throw const RestNetworkException('lost');
    }
    return RestResponse(200, response);
  }

  Map<String, Object?> _apply(String proof) {
    final p = shop.find(proof);
    if (p == null) return <String, Object?>{'status': 'rejected', 'finish': false};
    if (p.pending) return <String, Object?>{'status': 'pending', 'finish': false};
    if (rejected.contains(proof)) {
      return <String, Object?>{
        'status': 'rejected',
        'finish': appleFinishesRefusals &&
            shop.store == PurchaseStoreKind.apple,
      };
    }
    if (refunded.contains(proof)) {
      _close(proof);
      return <String, Object?>{'status': 'refunded', 'finish': true};
    }
    final owner = intents[p.intentId] ?? account;
    final chips = kPackChips[p.sku]!;
    if (owner != account) {
      final done = credited.containsKey(proof) ||
          (appleFinishesRefusals && shop.store == PurchaseStoreKind.apple);
      return <String, Object?>{'status': 'other_account', 'finish': done};
    }
    if (credited.containsKey(proof)) {
      _close(proof);
      return <String, Object?>{
        'status': 'already_credited',
        'chips': chips,
        'balance': balances[owner],
        'finish': true,
      };
    }
    credited[proof] = owner;
    balances[owner] = (balances[owner] ?? 0) + chips;
    _close(proof);
    return <String, Object?>{
      'status': 'credited',
      'chips': chips,
      'debtPaid': 0,
      'balance': balances[owner],
      'finish': true,
    };
  }

  void _close(String proof) {
    if (shop.store == PurchaseStoreKind.google) shop.consume(proof);
  }
}
