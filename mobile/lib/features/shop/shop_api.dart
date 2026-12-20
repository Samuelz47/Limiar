/// REST da loja (`docs/03` §3.7, M4-T9): `GET /api/shop/catalog`, `POST /api/shop/purchase` e
/// `POST /api/cosmetics/equip`, pelo cliente autenticado da M4-T4.
///
/// Preço, posse e saldo são do servidor: o app envia só o `sku` e a chave de idempotência
/// (`AGENTS.md` §4, regra 1).
library;

import '../../core/auth/authed_rest_client.dart';
import '../../core/auth/rest_client.dart';

/// `type` do catálogo.
abstract final class CosmeticType {
  static const String tableTheme = 'table_theme';
  static const String cardBack = 'card_back';
  static const String avatar = 'avatar';

  /// Ordem das abas da loja (`docs/05` §4.2: Mesa, Verso, Avatar).
  static const List<String> all = <String>[tableTheme, cardBack, avatar];
}

class CatalogItem {
  const CatalogItem({
    required this.sku,
    required this.type,
    required this.name,
    required this.rarity,
    required this.price,
    required this.owned,
  });

  final String sku;
  final String type;
  final String name;
  final String rarity;
  final int price;
  final bool owned;

  CatalogItem copyWith({bool? owned}) => CatalogItem(
        sku: sku,
        type: type,
        name: name,
        rarity: rarity,
        price: price,
        owned: owned ?? this.owned,
      );
}

/// Resposta fora do formato do contrato (ou status inesperado).
class ShopFormatException implements Exception {
  const ShopFormatException(this.what);
  final String what;
  @override
  String toString() => 'ShopFormatException($what)';
}

sealed class PurchaseOutcome {
  const PurchaseOutcome();
}

/// Comprou (ou repetiu a mesma chave): [balance] é o saldo do servidor.
final class PurchaseOk extends PurchaseOutcome {
  const PurchaseOk(this.balance);
  final int balance;
}

final class PurchaseAlreadyOwned extends PurchaseOutcome {
  const PurchaseAlreadyOwned();
}

final class PurchaseInsufficient extends PurchaseOutcome {
  const PurchaseInsufficient();
}

final class PurchaseFailed extends PurchaseOutcome {
  const PurchaseFailed({required this.networkError});

  /// `true` se não houve resposta (sem rede); `false` se o servidor recusou.
  final bool networkError;
}

sealed class EquipOutcome {
  const EquipOutcome();
}

final class EquipOk extends EquipOutcome {
  const EquipOk();
}

final class EquipNotOwned extends EquipOutcome {
  const EquipNotOwned();
}

final class EquipFailed extends EquipOutcome {
  const EquipFailed({required this.networkError});
  final bool networkError;
}

class ShopApi {
  ShopApi(this._client);

  final AuthedRestClient _client;

  /// `GET /api/shop/catalog`. Rede: `RestNetworkException`; o resto: [ShopFormatException].
  Future<List<CatalogItem>> catalog() async {
    final res = await _client.send('GET', '/api/shop/catalog');
    if (!res.ok) throw ShopFormatException('status ${res.status}');
    return parseCatalog(res.json);
  }

  /// `POST /api/shop/purchase`. [idempotencyKey] (uuid) repete igual no reenvio da mesma compra.
  Future<PurchaseOutcome> purchase(String sku, String idempotencyKey) async {
    final RestResponse res;
    try {
      res = await _client.send(
        'POST',
        '/api/shop/purchase',
        body: <String, Object?>{'sku': sku, 'idempotencyKey': idempotencyKey},
      );
    } on RestNetworkException {
      return const PurchaseFailed(networkError: true);
    }
    if (res.status == 409 && res.errorCode == 'ALREADY_OWNED') {
      return const PurchaseAlreadyOwned();
    }
    if (res.status == 402 && res.errorCode == 'INSUFFICIENT_BALANCE') {
      return const PurchaseInsufficient();
    }
    if (!res.ok) return const PurchaseFailed(networkError: false);
    final body = res.json;
    final balance = body is Map<String, dynamic> ? body['balance'] : null;
    if (balance is! int) return const PurchaseFailed(networkError: false);
    return PurchaseOk(balance);
  }

  /// `POST /api/cosmetics/equip`.
  Future<EquipOutcome> equip(String type, String sku) async {
    final RestResponse res;
    try {
      res = await _client.send(
        'POST',
        '/api/cosmetics/equip',
        body: <String, Object?>{'type': type, 'sku': sku},
      );
    } on RestNetworkException {
      return const EquipFailed(networkError: true);
    }
    if (res.status == 403 && res.errorCode == 'NOT_OWNED') {
      return const EquipNotOwned();
    }
    if (!res.ok) return const EquipFailed(networkError: false);
    return const EquipOk();
  }

  static List<CatalogItem> parseCatalog(Object? json) {
    if (json is! List) throw const ShopFormatException('catalog');
    final items = <CatalogItem>[];
    for (final e in json) {
      if (e is! Map<String, dynamic>) throw const ShopFormatException('item');
      final sku = e['sku'];
      final type = e['type'];
      final name = e['name'];
      final rarity = e['rarity'];
      final price = e['price'];
      final owned = e['owned'];
      if (sku is! String ||
          type is! String ||
          name is! String ||
          rarity is! String ||
          price is! int ||
          owned is! bool) {
        throw const ShopFormatException('item');
      }
      items.add(
        CatalogItem(
          sku: sku,
          type: type,
          name: name,
          rarity: rarity,
          price: price,
          owned: owned,
        ),
      );
    }
    return items;
  }
}
