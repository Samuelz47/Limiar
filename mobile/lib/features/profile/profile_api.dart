/// REST do lobby e do perfil (`docs/03` §3.7, M4-T11): `GET /api/me`, `/api/wallet` e `/api/rooms`,
/// pelo cliente autenticado da M4-T4.
///
/// O app só lê o que o servidor devolveu: saldo, salas e posse nunca são calculados aqui
/// (`AGENTS.md` §4, regra 1).
library;

import '../../core/auth/authed_rest_client.dart';
import '../lobby/rooms.dart';

/// Resposta fora do formato do contrato (ou status ≠ 2xx).
class ProfileFormatException implements Exception {
  const ProfileFormatException(this.what);
  final String what;
  @override
  String toString() => 'ProfileFormatException($what)';
}

/// `GET /api/me`.
class MeInfo {
  const MeInfo({
    required this.userId,
    required this.displayName,
    required this.equipped,
    this.seatedTableId,
    this.linkedGoogle = false,
    this.linkedApple = false,
    this.deletionScheduledFor,
    this.socialEnabled = false,
    this.nickname,
    this.nicknameNextChangeAt,
  });

  final String userId;
  final String displayName;

  /// Cosméticos equipados, `type` → `sku` (`card_back`, `table_theme`, `avatar`). Vazio enquanto o
  /// servidor não devolve o que está equipado (P-211).
  final Map<String, String> equipped;
  final String? seatedTableId;

  /// `links` (`03` §3.8.6): a conta está salva no Play Games e no Game Center.
  final bool linkedGoogle;
  final bool linkedApple;

  /// `deletion.scheduledFor`, em epoch ms: exclusão pedida pelo site.
  final int? deletionScheduledFor;

  /// O servidor está com o social ligado: só então o `/api/me` traz a chave `nickname`.
  final bool socialEnabled;

  /// Campos aditivos, presentes quando o recurso social está ligado (`03` §3.10.2).
  final String? nickname;
  final int? nicknameNextChangeAt;
}

/// `GET /api/wallet`.
class WalletInfo {
  const WalletInfo({required this.balance, required this.inPlay});
  final int balance;
  final int inPlay;
}

class ProfileApi {
  ProfileApi(this._client);

  final AuthedRestClient _client;

  /// Erros de rede sobem como `RestNetworkException`.
  Future<MeInfo> me() async => parseMe(await _get('/api/me'));

  Future<WalletInfo> wallet() async => parseWallet(await _get('/api/wallet'));

  Future<List<RoomConfig>> rooms() async =>
      parseRooms(await _get('/api/rooms'));

  Future<Object?> _get(String path) async {
    final res = await _client.send('GET', path);
    if (!res.ok) throw ProfileFormatException('status ${res.status}');
    return res.json;
  }

  static MeInfo parseMe(Object? json) {
    final j = _map(json, 'me');
    final eq = j['equipped'];
    final equipped = <String, String>{};
    if (eq is Map<String, dynamic>) {
      for (final e in eq.entries) {
        final v = e.value;
        if (v is String && v.isNotEmpty) equipped[e.key] = v;
      }
    }
    final nickname = j['nickname'];
    final nicknameNextChangeAt = j['nicknameNextChangeAt'];
    final seated = j['seatedTableId'];
    final links = j['links'];
    final deletion = j['deletion'];
    final due = deletion is Map<String, dynamic>
        ? deletion['scheduledFor']
        : null;
    return MeInfo(
      userId: _str(j, 'userId'),
      displayName: j['displayName'] is String ? j['displayName'] as String : '',
      equipped: equipped,
      seatedTableId: seated is String ? seated : null,
      linkedGoogle: links is Map<String, dynamic> && links['google'] == true,
      linkedApple: links is Map<String, dynamic> && links['apple'] == true,
      deletionScheduledFor: due is int ? due : null,
      socialEnabled: j.containsKey('nickname'),
      nickname: nickname is String ? nickname : null,
      nicknameNextChangeAt: nicknameNextChangeAt is int
          ? nicknameNextChangeAt
          : null,
    );
  }

  static WalletInfo parseWallet(Object? json) {
    final j = _map(json, 'wallet');
    return WalletInfo(balance: _int(j, 'balance'), inPlay: _int(j, 'inPlay'));
  }

  /// Salas do servidor; o nome é o da tabela local (texto da UI, não do servidor). Tier que o app
  /// não conhece usa o próprio `tier` como nome.
  static List<RoomConfig> parseRooms(Object? json) {
    if (json is! List) throw const ProfileFormatException('rooms');
    final rooms = <RoomConfig>[];
    for (final item in json) {
      final j = _map(item, 'room');
      final tier = _str(j, 'tier');
      final known = kRooms.where((r) => r.tier == tier);
      final online = j['playersOnline'];
      rooms.add(
        RoomConfig(
          tier: tier,
          name: known.isEmpty ? tier : known.first.name,
          ante: _int(j, 'ante'),
          minBuyIn: _int(j, 'minBuyIn'),
          maxBuyIn: _int(j, 'maxBuyIn'),
          minBalance: _int(j, 'minBuyIn'),
          playersOnline: online is int ? online : null,
        ),
      );
    }
    if (rooms.isEmpty) throw const ProfileFormatException('rooms vazio');
    return rooms;
  }

  static Map<String, dynamic> _map(Object? v, String what) =>
      v is Map<String, dynamic> ? v : throw ProfileFormatException(what);

  static int _int(Map<String, dynamic> m, String key) {
    final v = m[key];
    return v is int ? v : throw ProfileFormatException(key);
  }

  static String _str(Map<String, dynamic> m, String key) {
    final v = m[key];
    return v is String && v.isNotEmpty ? v : throw ProfileFormatException(key);
  }
}
