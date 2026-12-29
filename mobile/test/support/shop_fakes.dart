import 'dart:io' show SocketException;

import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';

import 'auth_fakes.dart';

final DateTime _t0 = DateTime.utc(2026, 12, 20, 12);

/// Cliente autenticado de teste sobre [rest] (token válido, sem refresh).
AuthedRestClient authedFor(RestClient rest) => AuthedRestClient(
  rest: rest,
  session: AuthSession(
    api: FakeAuthApi(),
    store: MemoryTokenStore(
      tokens: fakeTokens(
        1,
        expiresAt: _t0.millisecondsSinceEpoch + 10 * 60 * 1000,
      ),
    ),
    platform: 'android',
    appVersion: '1',
    now: () => _t0,
  ),
);

/// (sku, type, name, rarity, price): os itens que importam para os testes, do seed de
/// `backend/src/Limiar.Persistence/Seed/cosmetics.sql`.
const List<(String, String, String, String, int)> kSeedItems =
    <(String, String, String, String, int)>[
      ('theme_graphite', 'table_theme', 'Grafite', 'free', 0),
      ('theme_night_neon', 'table_theme', 'Néon Noturno', 'rare', 6000),
      ('theme_copper', 'table_theme', 'Cobre & Carvão', 'epic', 15000),
      ('theme_aurora', 'table_theme', 'Aurora Austral', 'legendary', 35000),
      ('back_plain', 'card_back', 'Liso', 'free', 0),
      ('back_diamonds', 'card_back', 'Losangos', 'common', 2500),
      ('back_waves', 'card_back', 'Maré', 'common', 2500),
      ('back_constellation', 'card_back', 'Constelação', 'rare', 6000),
      ('back_eclipse', 'card_back', 'Eclipse', 'rare', 6000),
      ('back_stained_glass', 'card_back', 'Vitral', 'epic', 15000),
      ('back_portal', 'card_back', 'Portal', 'epic', 15000),
      ('back_matte_gold', 'card_back', 'Ouro Fosco', 'legendary', 35000),
      ('avatar_fox', 'avatar', 'Raposa', 'free', 0),
      ('avatar_owl', 'avatar', 'Coruja', 'free', 0),
      ('avatar_cat', 'avatar', 'Gato de Óculos', 'common', 2500),
      ('avatar_robot', 'avatar', 'Autômato', 'common', 2500),
      ('avatar_wolf', 'avatar', 'Lobo', 'rare', 6000),
      ('avatar_dragon', 'avatar', 'Dragão de Papel', 'epic', 15000),
      ('avatar_astronaut', 'avatar', 'Astronauta', 'epic', 15000),
      ('avatar_phoenix', 'avatar', 'Fênix', 'legendary', 35000),
    ];

/// Servidor falso de loja/lobby: dono do saldo, da posse e do equipado (o app só envia intenções).
/// Aplica as regras de `03` §3.7: `409 ALREADY_OWNED`, `402 INSUFFICIENT_BALANCE`, `403 NOT_OWNED`,
/// chave idempotente presa ao item.
class FakeShopServer implements RestClient {
  FakeShopServer({this.balance = 3150});

  int balance;

  /// `inPlay` do `GET /api/wallet` (escrow do assento, `03` §3.7).
  int inPlay = 0;

  /// Quantas das próximas leituras do saldo caem na rede.
  int failWallet = 0;
  final Set<String> owned = <String>{
    'theme_graphite',
    'back_plain',
    'avatar_fox',
    'avatar_owl',
  };
  final Map<String, String> equipped = <String, String>{
    'table_theme': 'theme_graphite',
    'card_back': 'back_plain',
    'avatar': 'avatar_fox',
  };
  final List<RestRequest> requests = <RestRequest>[];
  final Map<String, String> _keys = <String, String>{};

  /// Débitos feitos (para provar que repetir a chave não debita de novo).
  int debits = 0;

  /// Se `true`, `GET /api/me` devolve o `equipped` (P-211).
  bool meReturnsEquipped = true;

  /// Mesa em que o `GET /api/me` diz que o jogador está sentado.
  String? seatedTableId;

  /// `GET /api/me` sem rede.
  bool failMe = false;

  /// Falhas de rede a injetar nas próximas chamadas de compra.
  int dropPurchaseResponses = 0;

  List<Map<String, Object?>> rooms = <Map<String, Object?>>[
    <String, Object?>{
      'tier': 'rookie',
      'ante': 10,
      'minBuyIn': 200,
      'maxBuyIn': 1000,
      'playersOnline': 37,
    },
    <String, Object?>{
      'tier': 'mid',
      'ante': 50,
      'minBuyIn': 1000,
      'maxBuyIn': 5000,
      'playersOnline': 12,
    },
  ];

  @override
  Future<RestResponse> send(RestRequest r) async {
    requests.add(r);
    final body = r.body is Map<String, dynamic>
        ? r.body as Map<String, dynamic>
        : const <String, dynamic>{};
    switch ('${r.method} ${r.path}') {
      case 'GET /api/shop/catalog':
        return RestResponse(200, <Object?>[
          for (final i in kSeedItems)
            <String, Object?>{
              'sku': i.$1,
              'type': i.$2,
              'name': i.$3,
              'rarity': i.$4,
              'price': i.$5,
              'owned': owned.contains(i.$1),
            },
        ]);
      case 'POST /api/shop/purchase':
        final sku = body['sku'] as String;
        final key = body['idempotencyKey'] as String;
        final item = kSeedItems.where((i) => i.$1 == sku).toList();
        if (item.isEmpty) return _err(404, 'UNKNOWN_ITEM');
        final seen = _keys[key];
        if (seen != null) {
          return seen == sku
              ? RestResponse(200, <String, Object?>{'balance': balance})
              : _err(409, 'IDEMPOTENCY_CONFLICT');
        }
        if (owned.contains(sku)) return _err(409, 'ALREADY_OWNED');
        if (balance < item.single.$5) return _err(402, 'INSUFFICIENT_BALANCE');
        balance -= item.single.$5;
        debits++;
        owned.add(sku);
        _keys[key] = sku;
        if (dropPurchaseResponses > 0) {
          dropPurchaseResponses--;
          throw const RestNetworkException('timeout');
        }
        return RestResponse(200, <String, Object?>{'balance': balance});
      case 'POST /api/cosmetics/equip':
        final sku = body['sku'] as String;
        if (!owned.contains(sku)) return _err(403, 'NOT_OWNED');
        equipped[body['type'] as String] = sku;
        return const RestResponse(204, null);
      case 'GET /api/wallet':
        if (failWallet > 0) {
          failWallet--;
          throw const RestNetworkException('timeout');
        }
        return RestResponse(200, <String, Object?>{
          'balance': balance,
          'inPlay': inPlay,
        });
      case 'GET /api/me':
        if (failMe) throw const SocketException('sem rede');
        return RestResponse(200, <String, Object?>{
          'userId': 'u-1',
          'displayName': 'Jogador_482',
          'equipped': meReturnsEquipped ? equipped : <String, Object?>{},
          'seatedTableId': seatedTableId,
        });
      case 'GET /api/rooms':
        return RestResponse(200, rooms);
    }
    return _err(404, 'NOT_FOUND');
  }

  /// O `cardBackSku` que a projeção da mesa mostra aos outros jogadores para este jogador
  /// (`03` §3.7 + snapshot): o verso equipado no servidor.
  String get cardBackSkuOnTable => equipped['card_back']!;

  RestResponse _err(int status, String code) =>
      RestResponse(status, <String, Object?>{
        'error': <String, Object?>{'code': code, 'message': 'x'},
      });
}
