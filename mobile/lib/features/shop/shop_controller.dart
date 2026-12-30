/// Estado da Loja (M4-T10): carrega o catálogo do servidor e envia as intenções de comprar e
/// equipar. Preço, posse e saldo são sempre os do servidor (`AGENTS.md` §4, regra 1); o app não
/// decide se o jogador "pode" comprar.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../core/audio/sfx_service.dart';
import '../../core/auth/auth_api.dart';
import '../../core/auth/rest_client.dart';
import '../../core/net/hub_client.dart' show newCommandId;
import '../../core/scenery.dart' show cosmeticName;
import '../profile/equipped_store.dart';
import '../profile/wallet_store.dart';
import '../table/fx/haptics.dart';
import 'shop_api.dart';

enum ShopPhase { loading, ready, failed }

const String kShopLoadError =
    'Não foi possível carregar a loja. Tente de novo.';
const String kShopNetworkError = 'Sem conexão com o servidor. Tente de novo.';
const String kShopPurchaseError =
    'Não foi possível comprar agora. Tente de novo.';

/// Erro inesperado na compra: o pedido pode ter chegado ao servidor, então o texto não afirma que
/// comprou nem que não comprou. Tentar de novo é seguro (mesma chave de idempotência).
const String kShopPurchaseUnknown =
    'Não foi possível confirmar a compra. Tente de novo.';
const String kShopInsufficient = 'Fichas insuficientes para esse item.';
const String kShopEquipError = 'Não foi possível equipar agora. Tente de novo.';

/// Sessão que só o jogador destrava: o `AuthGate` mostra o aviso. O resto (refresh sem rede, 5xx,
/// limite de taxa) é tratado como falha de rede.
bool _sessionHeld(AuthException e) => switch (e.failure) {
  AuthFailure.invalidRefresh ||
  AuthFailure.accountBanned ||
  AuthFailure.guestLimit => true,
  AuthFailure.rateLimited ||
  AuthFailure.invalidRequest ||
  AuthFailure.network ||
  AuthFailure.server => false,
};

class ShopController extends ChangeNotifier {
  ShopController({
    required this._api,
    required this._equipped,
    required this._wallet,
    this._sfx,
    this._haptics,
    String Function()? newKey,
  }) : _newKey = newKey ?? newCommandId {
    // o saldo também muda por fora da Loja (compra de fichas)
    _wallet.addListener(_notify);
  }

  final ShopApi _api;
  final EquippedStore _equipped;
  final WalletStore _wallet;
  final SfxService? _sfx;
  final Haptics? _haptics;
  final String Function() _newKey;

  ShopPhase _phase = ShopPhase.loading;
  List<CatalogItem> _items = const <CatalogItem>[];
  String _tab = CosmeticType.tableTheme;
  String? _busySku;
  String? _error;
  String? _notice;
  String? _trying;
  String? _confirming;
  bool _disposed = false;

  /// Chave de idempotência por item: uma falha de rede repete a **mesma** chave, então o servidor
  /// nunca debita duas vezes (`03` §3.7).
  final Map<String, String> _keys = <String, String>{};

  ShopPhase get phase => _phase;
  List<CatalogItem> get items => _items;
  String get tab => _tab;
  String? get busySku => _busySku;
  String? get error => _error;
  String? get notice => _notice;
  int? get balance => _wallet.balance;

  /// Mesa sendo experimentada (só a prévia do cenário: nada é enviado), ou `null`.
  CatalogItem? get trying => _find(_trying);

  /// Item esperando o jogador confirmar a compra, ou `null`.
  CatalogItem? get confirming => _find(_confirming);

  /// Itens da aba atual, na ordem do servidor.
  List<CatalogItem> get visibleItems =>
      _items.where((i) => i.type == _tab).toList(growable: false);

  bool isEquipped(CatalogItem item) =>
      _equipped.isEquipped(item.type, item.sku);

  void tryTable(String sku) {
    if (_find(sku)?.type != CosmeticType.tableTheme) return;
    _trying = sku;
    _error = null;
    _notice = null;
    _notify();
  }

  /// Abre a confirmação; a intenção só sai em [confirmBuy].
  void askBuy(String sku) {
    final item = _find(sku);
    if (_busySku != null || item == null || item.owned) return;
    _confirming = sku;
    _error = null;
    _notice = null;
    _notify();
  }

  Future<void> confirmBuy() async {
    final sku = _confirming;
    if (sku == null) return;
    _confirming = null;
    await buy(sku);
  }

  /// Fecha a confirmação ou, sem ela, a mesa experimentada. `false`: não havia nada aberto. O
  /// voltar do sistema chama isto antes de sair da Loja.
  bool closeOverlay() {
    if (_confirming != null) {
      _confirming = null;
    } else if (_trying != null) {
      _trying = null;
    } else {
      return false;
    }
    _notify();
    return true;
  }

  void selectTab(String type) {
    if (_tab == type) return;
    _tab = type;
    _error = null;
    _notice = null;
    _notify();
  }

  Future<void> load() async {
    _trying = null;
    _confirming = null;
    _error = null;
    _notice = null;
    if (_items.isEmpty) _phase = ShopPhase.loading;
    _notify();
    unawaited(_wallet.refresh());
    try {
      _items = await _api.catalog();
      _phase = ShopPhase.ready;
    } on RestNetworkException {
      _fail(kShopNetworkError);
    } on ShopFormatException {
      _fail(kShopLoadError);
    } on AuthException catch (e) {
      // sessão perdida ou bloqueada: o `AuthGate` avisa; a loja só sai do `loading`
      _fail(_sessionHeld(e) ? kShopLoadError : kShopNetworkError);
    } on Object {
      // Keychain/Keystore, TLS etc.: a tela nunca fica em `loading` (P-248)
      _fail(kShopLoadError);
    }
    _notify();
  }

  /// Envia a intenção de comprar [sku].
  Future<void> buy(String sku) async {
    if (_busySku != null || _phase != ShopPhase.ready) return;
    final item = _find(sku);
    if (item == null || item.owned) return;
    _busySku = sku;
    _error = null;
    _notice = null;
    _notify();
    final key = _keys.putIfAbsent(sku, _newKey);
    try {
      final outcome = await _api.purchase(sku, key);
      switch (outcome) {
        case PurchaseOk(:final balance):
          _keys.remove(sku);
          _wallet.set(balance);
          _markOwned(sku);
          _notice = '${cosmeticName(item.sku, item.name)} é seu!';
          _sfx?.play(Sfx.purchase);
          _haptics?.play(HapticKind.medium);
        case PurchaseAlreadyOwned():
          _keys.remove(sku);
          _markOwned(sku);
        case PurchaseInsufficient():
          _keys.remove(sku);
          _error = kShopInsufficient;
        case PurchaseFailed(:final networkError):
          // sem resposta: mantém a chave para a nova tentativa ser a mesma compra
          if (!networkError) _keys.remove(sku);
          _error = networkError ? kShopNetworkError : kShopPurchaseError;
      }
    } on AuthException catch (e) {
      // o token não saiu: a chave fica guardada; sessão perdida ou bloqueada é com o `AuthGate`
      if (!_sessionHeld(e)) _error = kShopNetworkError;
    } on Object {
      // desfecho desconhecido (P-273): a chave fica guardada
      _error = kShopPurchaseUnknown;
    } finally {
      _busySku = null;
      _notify();
    }
  }

  /// Envia a intenção de equipar [sku] (o servidor confere a posse).
  Future<void> equip(String sku) async {
    if (_busySku != null || _phase != ShopPhase.ready) return;
    final item = _find(sku);
    if (item == null || !item.owned) return;
    _busySku = sku;
    _error = null;
    _notice = null;
    _notify();
    try {
      final outcome = await _api.equip(item.type, sku);
      switch (outcome) {
        case EquipOk():
          _equipped.didEquip(item.type, sku);
          _haptics?.play(HapticKind.selection);
        case EquipNotOwned():
          _error = kShopEquipError;
          _notify();
          await load(); // a posse que o app achava ter não existe: mostra a do servidor
        case EquipFailed(:final networkError):
          _error = networkError ? kShopNetworkError : kShopEquipError;
      }
    } on AuthException catch (e) {
      if (!_sessionHeld(e)) _error = kShopNetworkError;
    } on Object {
      _error = kShopEquipError;
    } finally {
      _busySku = null;
      _notify();
    }
  }

  CatalogItem? _find(String? sku) {
    for (final i in _items) {
      if (i.sku == sku) return i;
    }
    return null;
  }

  void _markOwned(String sku) {
    _items = <CatalogItem>[
      for (final i in _items) i.sku == sku ? i.copyWith(owned: true) : i,
    ];
  }

  void _fail(String message) {
    _error = message;
    _phase = _items.isEmpty ? ShopPhase.failed : ShopPhase.ready;
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    _wallet.removeListener(_notify);
    super.dispose();
  }
}
