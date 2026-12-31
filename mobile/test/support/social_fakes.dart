import 'package:limiar/core/age/age_controller.dart';
import 'package:limiar/core/age/age_signal.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/social/social_invites.dart';
import 'package:limiar/core/social/social_store.dart';

import 'auth_fakes.dart';
import 'shop_fakes.dart';

const String kMyCode = 'K7Q2M9XR4T';
const String kOtherCode = 'A7Q2M9XR4T';
const String kInviteLink = 'https://limiar.mastsoft.tech/amigo#$kOtherCode';

final int _day = DateTime(2026, 12, 20, 12).millisecondsSinceEpoch;

/// Servidor falso do lobby com as rotas de `03` §3.10.
class FakeSocialServer extends FakeShopServer {
  /// `Social:Enabled`: desligado, `/api/me` não traz `nickname` e as rotas respondem `404`.
  bool enabled = true;
  String? nickname = 'Corvo';

  /// Recusa a próxima ação (`POST`): status e código do contrato.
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
        'nicknameNextChangeAt': null,
      });
    }
    if (!r.path.startsWith('/api/friends')) return super.send(r);
    requests.add(r);
    if (!enabled) return const RestResponse(404, null);
    if (r.method == 'GET') {
      if (failList > 0) {
        failList--;
        return const RestResponse(500, null);
      }
      return RestResponse(200, <String, dynamic>{
        'code': kMyCode,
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
