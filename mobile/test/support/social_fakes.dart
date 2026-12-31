import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/social/social_invites.dart';
import 'package:limiar/core/social/social_store.dart';

import 'auth_fakes.dart';
import 'shop_fakes.dart';

const String kMyCode = 'K7Q2M9XR4T';
const String kNewCode = 'B8R3N0YS5V';
const String kOtherCode = 'A7Q2M9XR4T';
const String kInviteLink = 'https://limiar.mastsoft.tech/amigo#$kOtherCode';

/// Agora do servidor nos testes de nick: 31/12/2026, 12h no fuso do aparelho.
final int kNickServerNow = DateTime(2026, 12, 31, 12).millisecondsSinceEpoch;

final int _day = DateTime(2026, 12, 20, 12).millisecondsSinceEpoch;

/// Servidor falso do lobby com as rotas de `03` §3.10.
class FakeSocialServer extends FakeShopServer {
  /// `Social:Enabled`: desligado, `/api/me` não traz `nickname` e as rotas respondem `404`.
  bool enabled = true;
  String? nickname = 'Corvo';
  int? nicknameNextChangeAt;

  /// Aceite das regras já gravado na conta.
  bool rulesAccepted = false;

  /// A próxima troca de nick cai na rede.
  bool dropNickname = false;
  String code = kMyCode;

  /// Recusa a próxima ação (`POST` ou `PUT`): status e código do contrato.
  (int, String)? refuse;

  /// Próximas leituras da lista que falham com `500`.
  int failList = 0;

  List<Map<String, Object?>> friends = <Map<String, Object?>>[
    _person('friendId', 'f1', 'Luna', 'avatar_cat', 'since')
      ..['previousNickname'] = null,
    _person('friendId', 'f2', 'Ravi', 'avatar_wolf', 'since')
      ..['previousNickname'] = 'Ravi_Antigo',
    _person('friendId', 'f3', null, null, 'since')..['previousNickname'] = null,
  ];
  List<Map<String, Object?>> incoming = <Map<String, Object?>>[
    _person('requestId', 'r1', 'Theo', 'avatar_robot', 'createdAt')
      ..['similarToFriend'] = false,
    _person('requestId', 'r2', 'Lvna', 'avatar_owl', 'createdAt')
      ..['similarToFriend'] = true,
  ];
  List<Map<String, Object?>> outgoing = <Map<String, Object?>>[
    <String, Object?>{
      'requestId': 'o1',
      'createdAt': _day,
      'expiresAt': _day + 30 * 86400000,
    },
  ];
  List<Map<String, Object?>> blocked = <Map<String, Object?>>[
    <String, Object?>{'blockId': 'b1', 'nickname': 'Tigre_9', 'since': _day},
  ];

  static Map<String, Object?> _person(
    String idKey,
    String id,
    String? nickname,
    String? avatar,
    String dateKey,
  ) => <String, Object?>{
    idKey: id,
    'nickname': nickname,
    'avatarSku': avatar,
    dateKey: _day,
  };

  void empty() {
    friends = [];
    incoming = [];
    outgoing = [];
    blocked = [];
  }

  Iterable<RestRequest> get socialCalls =>
      requests.where((r) => r.path.startsWith('/api/friends'));

  RestRequest get lastPost => requests.lastWhere((r) => r.method == 'POST');

  @override
  Future<RestResponse> send(RestRequest r) async {
    if (r.path == '/api/me') {
      final res = await super.send(r);
      final me = res.json;
      if (!enabled || me is! Map<String, dynamic>) return res;
      return RestResponse(200, <String, dynamic>{
        ...me,
        'nickname': nickname,
        'nicknameNextChangeAt': nicknameNextChangeAt,
      });
    }
    if (r.path == '/api/me/nickname') return _putNickname(r);
    if (!r.path.startsWith('/api/friends')) return super.send(r);
    requests.add(r);
    if (!enabled) return const RestResponse(404, null);
    if (r.method == 'GET') {
      if (failList > 0) {
        failList--;
        return const RestResponse(500, null);
      }
      return RestResponse(200, <String, dynamic>{
        'code': code,
        'friends': friends,
        'incoming': incoming,
        'outgoing': outgoing,
        'blocked': blocked,
      });
    }
    final no = refuse;
    if (no != null) {
      refuse = null;
      return RestResponse(no.$1, <String, dynamic>{
        'error': <String, dynamic>{'code': no.$2},
      });
    }
    if (r.path == '/api/friends/code/rotate') {
      code = kNewCode;
      incoming = [];
      return RestResponse(200, <String, dynamic>{'code': code});
    }
    final body = r.body! as Map<String, dynamic>;
    bool gone(Map<String, Object?> e) => e.values.any(body.values.contains);
    switch (r.path) {
      case '/api/friends/requests':
        return const RestResponse(202, <String, dynamic>{'status': 'pending'});
      case '/api/friends/requests/accept':
        incoming = incoming.where((e) => !gone(e)).toList();
        return const RestResponse(200, <String, dynamic>{'status': 'friends'});
      case '/api/friends/reports':
        return const RestResponse(204, null);
      default:
        friends = friends.where((e) => !gone(e)).toList();
        incoming = incoming.where((e) => !gone(e)).toList();
        outgoing = outgoing.where((e) => !gone(e)).toList();
        blocked = blocked.where((e) => !gone(e)).toList();
        return const RestResponse(204, null);
    }
  }

  RestResponse _putNickname(RestRequest r) {
    requests.add(r);
    if (dropNickname) {
      dropNickname = false;
      throw const RestNetworkException('sem rede');
    }
    final body = r.body! as Map<String, dynamic>;
    final wanted = body['nickname'] as String?;
    var no = refuse;
    refuse = null;
    if (no == null &&
        wanted != null &&
        !rulesAccepted &&
        body['rulesAccepted'] != true) {
      no = (409, 'RULES_REQUIRED');
    }
    if (no != null) {
      return RestResponse(no.$1, <String, dynamic>{
        'error': <String, dynamic>{'code': no.$2},
        if (no.$2 == 'NICKNAME_COOLDOWN') 'nextChangeAt': nicknameNextChangeAt,
      });
    }
    nickname = wanted;
    if (wanted != null) {
      rulesAccepted = true;
      nicknameNextChangeAt = kNickServerNow + 86400000;
    }
    return RestResponse(200, <String, dynamic>{
      'nickname': nickname,
      'nextChangeAt': nicknameNextChangeAt,
    });
  }
}

/// Serviços com a sessão pronta e a idade liberada.
Future<SocialServices> readySocial(RestClient rest) async {
  final age = AgeController(source: const FixedAgeSignalSource(AgeSignal.adult))
    ..start();
  await Future<void>.delayed(Duration.zero);
  final session = AuthSession(
    api: FakeAuthApi(),
    store: MemoryTokenStore(tokens: fakeTokens(1, expiresAt: 5000000000000)),
    platform: 'android',
    appVersion: '1',
    isOpen: () => age.entered,
  );
  await session.accessToken();
  return SocialServices(
    session: session,
    age: age,
    rest: rest,
    links: FriendInviteLinks('limiar.mastsoft.tech'),
  );
}
