/// Estado da aba Fichas (M4-T40, `docs/05` §4.10): o que o servidor oferece, o preço que a loja
/// devolve e os impedimentos. Não decide nada sobre fichas: a permissão é do servidor, a entrega é
/// do [PurchaseCoordinator].
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../app/flavor.dart';
import '../../core/purchases/billing_gateway.dart';
import '../../core/purchases/purchase_api.dart';
import '../../core/purchases/purchase_coordinator.dart';
import 'chips_texts.dart';
import 'seller_info.dart';

enum ChipsPhase { loading, ready, failed }

/// O que impede comprar, na ordem em que se mostra.
enum ChipsBlock {
  none,
  buildUnavailable,
  disabled,
  noStore,
  age,
  seated,
  debt,
  suspended,
  limit,
  unavailable,
}

class ChipsController extends ChangeNotifier {
  ChipsController({
    required PurchaseApi api,
    required this.coordinator,
    bool Function()? isGuest,
    Listenable? guestSource,
    this.flavor = Flavor.dev,
    this.seller = SellerInfo.current,
  })  : _api = api,
        _isGuest = isGuest ?? (() => true),
        _guestSource = guestSource {
    coordinator.addListener(_notify);
    _guestSource?.addListener(_notify);
    _deliveries = coordinator.deliveries.listen((_) => unawaited(refresh()));
  }

  final PurchaseApi _api;
  final PurchaseCoordinator coordinator;
  final bool Function() _isGuest;
  final Listenable? _guestSource;
  final Flavor flavor;
  final SellerInfo seller;
  late final StreamSubscription<PurchaseDelivery> _deliveries;

  ChipsPhase _phase = ChipsPhase.loading;
  PurchaseOffers? _offers;
  Map<String, String> _prices = const <String, String>{};
  bool _storeAvailable = true;
  bool _checkingAge = false;
  bool _disposed = false;
  int _load = 0;

  ChipsPhase get phase => _phase;
  PurchaseOffers? get offers => _offers;
  bool get checkingAge => _checkingAge;
  bool get isGuest => _isGuest();
  PurchaseStoreKind get store => coordinator.store;
  PurchaseNotice? get notice => coordinator.notice;

  /// Preço que a loja devolveu para [sku], ou `null` se ela não o conhece.
  String? priceOf(String sku) => _prices[sku];

  /// A venda está fora para este build ou no servidor: não há o que mostrar.
  bool get hidesPacks =>
      block == ChipsBlock.buildUnavailable || block == ChipsBlock.disabled;

  ChipsBlock get block {
    final o = _offers;
    if (!seller.allowsSale(flavor)) return ChipsBlock.buildUnavailable;
    if (o != null && o.reason == 'PURCHASES_DISABLED') {
      return ChipsBlock.disabled;
    }
    if (!_storeAvailable) return ChipsBlock.noStore;
    if (!coordinator.ageGate.cleared) return ChipsBlock.age;
    if (coordinator.atTable()) return ChipsBlock.seated;
    if (o == null) return ChipsBlock.none;
    switch (o.reason) {
      case 'SEATED':
        return ChipsBlock.seated;
      case 'CHIP_DEBT':
        return ChipsBlock.debt;
      case 'PURCHASES_SUSPENDED':
        return ChipsBlock.suspended;
      case 'PURCHASE_LIMIT':
        return ChipsBlock.limit;
    }
    return o.available ? ChipsBlock.none : ChipsBlock.unavailable;
  }

  /// Abrir a aba é um gatilho da retomada (`05` §4.10.5).
  Future<void> load() async {
    if (_offers == null) _phase = ChipsPhase.loading;
    // desfechos de entrega (creditada, recusada...) ficam para o jogador ler; o resto é da
    // visita anterior
    const stale = <PurchaseNoticeKind>{
      PurchaseNoticeKind.canceled,
      PurchaseNoticeKind.failed,
      PurchaseNoticeKind.refused,
      PurchaseNoticeKind.ageRequired,
      PurchaseNoticeKind.seated,
      PurchaseNoticeKind.network,
    };
    if (stale.contains(coordinator.notice?.kind)) coordinator.clearNotice();
    // reabrir a aba esquece a pendência sem recibo (negada, a loja não avisa)
    coordinator.forgetUnproven();
    _notify();
    unawaited(coordinator.recover(manual: true));
    await refresh();
  }

  /// Relê o servidor e a loja, sem piscar a tela.
  Future<void> refresh() async {
    final mine = ++_load;
    PurchaseOffers offers;
    try {
      offers = await _api.offers();
    } on Object {
      if (_disposed || mine != _load) return;
      if (_offers == null) _phase = ChipsPhase.failed;
      _notify();
      return;
    }
    if (_disposed || mine != _load) return;
    var available = true;
    var prices = <String, String>{};
    final sells = offers.reason != 'PURCHASES_DISABLED' &&
        seller.allowsSale(flavor) &&
        offers.packs.isNotEmpty;
    if (sells) {
      try {
        final billing = coordinator.billing;
        available = await billing.isAvailable();
        if (available) {
          final products = await billing.products(
            <String>{for (final p in offers.packs) p.sku},
          );
          prices = <String, String>{for (final p in products) p.sku: p.price};
        }
      } on Object {
        available = false;
      }
      if (_disposed || mine != _load) return;
    }
    _offers = offers;
    _prices = prices;
    _storeAvailable = available;
    _phase = ChipsPhase.ready;
    _notify();
  }

  Future<void> buy(String sku) async {
    if (block != ChipsBlock.none || priceOf(sku) == null) return;
    await coordinator.buy(sku);
    // uma recusa muda o estado (dívida, trava): relê
    if (coordinator.notice?.kind == PurchaseNoticeKind.refused) await refresh();
  }

  Future<void> confirmNow() => coordinator.recover(manual: true);

  /// `CONFERIR DE NOVO` do recado de idade.
  Future<void> recheckAge() async {
    if (_checkingAge) return;
    _checkingAge = true;
    _notify();
    try {
      await coordinator.ageGate.recheck();
    } on Object {
      // sem resposta: fica fechada
    }
    if (_disposed) return;
    _checkingAge = false;
    if (coordinator.ageGate.cleared &&
        coordinator.notice?.kind == PurchaseNoticeKind.ageRequired) {
      coordinator.clearNotice();
    }
    _notify();
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  /// Texto do impedimento atual (e a segunda linha, quando há).
  List<String> blockLines() => switch (block) {
        ChipsBlock.none => const <String>[],
        ChipsBlock.buildUnavailable => const <String>[kChipsBuildUnavailable],
        ChipsBlock.disabled => const <String>[kChipsDisabled],
        ChipsBlock.noStore => const <String>[kChipsNoStore],
        ChipsBlock.age => <String>[ageNotice(store)],
        ChipsBlock.seated => const <String>[kSeatedNotice],
        ChipsBlock.debt => <String>[
            kDebtNotice,
            debtRemaining(_offers?.chipDebt ?? 0),
          ],
        ChipsBlock.suspended => const <String>[kSuspendedNotice],
        ChipsBlock.limit => <String>[
            kLimitNotice,
            limitRelease(_offers?.nextAvailableAt),
          ],
        ChipsBlock.unavailable => const <String>[kChipsDisabled],
      };

  @override
  void dispose() {
    _disposed = true;
    coordinator.removeListener(_notify);
    _guestSource?.removeListener(_notify);
    unawaited(_deliveries.cancel());
    super.dispose();
  }
}
