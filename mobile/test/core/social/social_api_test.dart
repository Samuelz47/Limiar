import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/social/social_api.dart';
import 'package:limiar/core/social/social_models.dart';
import 'package:limiar/features/profile/profile_api.dart';

import '../../support/auth_fakes.dart';

void main() {
  late SocialApi api;
  late FakeRestClient rest;

  setUp(() {
    rest = FakeRestClient();
    final session = AuthSession(
      api: FakeAuthApi(),
      store: MemoryTokenStore(tokens: fakeTokens(1, expiresAt: 5000000000000)),
      platform: 'android',
      appVersion: '1',
    );
    addTearDown(session.dispose);
    api = SocialApi(AuthedRestClient(rest: rest, session: session));
  });

  void expectRequest(String method, String path, [Object? body]) {
    final req = rest.requests.single;
    expect((req.method, req.path, req.bearer), (method, path, 'access-1'));
    expect(req.body, body);
  }

  test(
    'GET me aceita perfil antigo e lê os campos novos quando presentes',
    () async {
      const old = {'userId': 'me', 'displayName': 'Nome gerado'};
      final newProfile = {
        ...old,
        'nickname': 'Corvo',
        'nicknameNextChangeAt': 123,
      };
      rest.script.addAll([
        const RestResponse(200, old),
        RestResponse(200, newProfile),
      ]);
      final before = await api.nickname();
      final after = await api.nickname();
      expect((before.nickname, before.nextChangeAt), (null, null));
      expect((after.nickname, after.nextChangeAt), ('Corvo', 123));
      expect(ProfileApi.parseMe(newProfile).displayName, 'Nome gerado');
      expect(rest.requests.map((r) => (r.method, r.path)), [
        ('GET', '/api/me'),
        ('GET', '/api/me'),
      ]);
    },
  );

  for (final nickname in ['Corvo', null]) {
    test('PUT nickname $nickname', () async {
      final rulesAccepted = nickname == null ? null : true;
      rest.script.add(
        RestResponse(200, {
          'nickname': nickname,
          'nextChangeAt': 123,
          'extra': true,
        }),
      );
      final result = await api.setNickname(
        nickname,
        rulesAccepted: rulesAccepted,
      );
      expect((result.nickname, result.nextChangeAt), (nickname, 123));
      expectRequest('PUT', '/api/me/nickname', {
        'nickname': nickname,
        if (rulesAccepted != null) 'rulesAccepted': rulesAccepted,
      });
    });
  }

  test('presença do amigo: true, false, nula, ausente e tipo errado', () {
    bool? read(Map<String, Object?> extra) => Friend.fromJson(<String, dynamic>{
      'friendId': 'f',
      'since': 1,
      ...extra,
    }).online;
    expect(read({'online': true}), isTrue);
    expect(read({'online': false}), isFalse);
    expect(read({'online': null}), isNull);
    expect(read({}), isNull);
    expect(() => read({'online': 'true'}), throwsFormatException);
  });

  test('GET friends lê projeções e ignora extras', () async {
    rest.script.add(
      const RestResponse(200, {
        'code': 'K7Q2M9XR4T',
        'friends': [
          {
            'friendId': 'f',
            'nickname': null,
            'displayName': 'Nome gerado',
            'previousNickname': 'Corvo',
            'avatarSku': 'owl',
            'since': 1,
          },
        ],
        'incoming': [
          {
            'requestId': 'r',
            'nickname': null,
            'displayName': 'Outro nome gerado',
            'avatarSku': null,
            'similarToFriend': true,
            'createdAt': 2,
          },
        ],
        'outgoing': [
          {
            'requestId': 'o',
            'createdAt': 3,
            'expiresAt': 4,
            'nickname': 'ignorado',
          },
        ],
        'blocked': [
          {
            'blockId': 'b',
            'nickname': null,
            'displayName': 'Terceiro nome gerado',
            'since': 5,
          },
        ],
        'extra': true,
      }),
    );
    final result = (await api.friends())!;
    expect(result.code, 'K7Q2M9XR4T');
    final friend = result.friends.single;
    expect(
      (friend.friendId, friend.nickname, friend.avatarSku, friend.since),
      ('f', null, 'owl', 1),
    );
    expect(friend.previousNickname, 'Corvo');
    final incoming = result.incoming.single;
    expect(
      (
        incoming.requestId,
        incoming.nickname,
        incoming.avatarSku,
        incoming.createdAt,
      ),
      ('r', null, null, 2),
    );
    expect(incoming.similarToFriend, isTrue);
    final outgoing = result.outgoing.single;
    expect(
      (outgoing.requestId, outgoing.createdAt, outgoing.expiresAt),
      ('o', 3, 4),
    );
    final blocked = result.blocked.single;
    expect((blocked.blockId, blocked.nickname, blocked.since), ('b', null, 5));
    expectRequest('GET', '/api/friends');
  });

  test('GET friends 404 indica recurso desligado', () async {
    rest.script.add(const RestResponse(404, null));
    expect(await api.friends(), isNull);
    expectRequest('GET', '/api/friends');
  });

  test('POST rotate', () async {
    rest.script.add(
      const RestResponse(200, {'code': 'K7Q2M9XR4T', 'extra': true}),
    );
    expect(await api.rotateCode(), 'K7Q2M9XR4T');
    expectRequest('POST', '/api/friends/code/rotate');
  });

  for (final (http, status, expected) in [
    (202, 'pending', FriendRequestStatus.pending),
    (200, 'friends', FriendRequestStatus.friends),
  ]) {
    test('POST requests $http $status', () async {
      rest.script.add(RestResponse(http, {'status': status, 'extra': true}));
      expect(await api.request('k7q2m-9xr4t'), expected);
      expectRequest('POST', '/api/friends/requests', {'code': 'K7Q2M9XR4T'});
    });
  }

  test('POST accept', () async {
    rest.script.add(
      const RestResponse(200, {'status': 'friends', 'extra': true}),
    );
    await api.accept('r');
    expectRequest('POST', '/api/friends/requests/accept', {'requestId': 'r'});
  });

  const incoming = IncomingFriendRequest(
    'r',
    null,
    null,
    0,
    similarToFriend: false,
  );
  final noContent =
      <(String, Map<String, String>, Future<void> Function(SocialApi))>[
        (
          '/api/friends/requests/decline',
          {'requestId': 'r'},
          (api) => api.decline('r'),
        ),
        (
          '/api/friends/requests/cancel',
          {'requestId': 'r'},
          (api) => api.cancel('r'),
        ),
        ('/api/friends/remove', {'friendId': 'f'}, (api) => api.remove('f')),
        (
          '/api/friends/blocks',
          {'friendId': 'f'},
          (api) => api.block(const SocialBlockTarget.friend('f')),
        ),
        (
          '/api/friends/blocks',
          {'requestId': 'r', 'report': 'harassment'},
          (api) => api.block(
            SocialBlockTarget.incoming(incoming),
            report: SocialReportReason.harassment,
          ),
        ),
        (
          '/api/friends/blocks/remove',
          {'blockId': 'b'},
          (api) => api.unblock('b'),
        ),
        (
          '/api/friends/reports',
          {'friendId': 'f', 'reason': 'offensive_name'},
          (api) => api.report(
            const SocialBlockTarget.friend('f'),
            SocialReportReason.offensiveName,
          ),
        ),
        (
          '/api/friends/reports',
          {'requestId': 'r', 'reason': 'harassment'},
          (api) => api.report(
            SocialBlockTarget.incoming(incoming),
            SocialReportReason.harassment,
          ),
        ),
        (
          '/api/friends/reports',
          {'blockId': 'b', 'reason': 'other'},
          (api) => api.report(
            const SocialTarget.block('b'),
            SocialReportReason.other,
          ),
        ),
      ];

  for (final (path, body, call) in noContent) {
    test('POST $path $body', () async {
      rest.script.add(const RestResponse(204, null));
      await call(api);
      expectRequest('POST', path, body);
    });
  }

  for (final (status, code, failure) in [
    (400, 'NICKNAME_INVALID', SocialFailure.nicknameInvalid),
    (409, 'NICKNAME_NOT_ALLOWED', SocialFailure.nicknameNotAllowed),
    (409, 'NICKNAME_REQUIRED', SocialFailure.nicknameRequired),
    (409, 'RULES_REQUIRED', SocialFailure.rulesRequired),
    (429, 'NICKNAME_COOLDOWN', SocialFailure.nicknameCooldown),
    (404, 'FRIEND_CODE_INVALID', SocialFailure.friendCodeInvalid),
    (409, 'SELF', SocialFailure.self),
    (409, 'ALREADY_FRIENDS', SocialFailure.alreadyFriends),
    (409, 'BLOCKED_BY_YOU', SocialFailure.blockedByYou),
    (409, 'FRIENDS_FULL', SocialFailure.friendsFull),
    (404, 'NOT_FOUND', SocialFailure.notFound),
    (429, 'RATE_LIMITED', SocialFailure.rateLimited),
    (400, 'INVALID_REQUEST', SocialFailure.invalidRequest),
  ]) {
    test('erro tipado $code', () async {
      final cooldown = failure == SocialFailure.nicknameCooldown;
      rest.script.add(
        RestResponse(status, {
          'error': {
            'code': code,
            'message': 'texto interno',
            if (cooldown) 'nextChangeAt': 123,
          },
        }),
      );
      final operation = switch (code) {
        'NOT_FOUND' => api.remove('f'),
        'NICKNAME_REQUIRED' => api.accept('r'),
        'RULES_REQUIRED' => api.setNickname('Corvo'),
        _ when code.startsWith('NICKNAME_') => api.setNickname('Corvo'),
        _ => api.request('K7Q2M9XR4T'),
      };
      await expectLater(
        operation,
        throwsA(
          isA<SocialException>()
              .having((e) => e.failure, 'failure', failure)
              .having((e) => e.status, 'status', status)
              .having(
                (e) => e.nextChangeAt,
                'nextChangeAt',
                cooldown ? 123 : null,
              )
              .having(
                (e) => e.toString(),
                'mensagem',
                isNot(contains('texto interno')),
              ),
        ),
      );
    });
  }

  test('cooldown aceita nextChangeAt no corpo do erro', () async {
    rest.script.add(
      const RestResponse(429, {
        'error': {'code': 'NICKNAME_COOLDOWN'},
        'nextChangeAt': 456,
      }),
    );
    await expectLater(
      api.setNickname('Corvo'),
      throwsA(
        isA<SocialException>().having(
          (e) => e.nextChangeAt,
          'nextChangeAt',
          456,
        ),
      ),
    );
  });

  test('resposta fora do contrato é erro tipado', () async {
    rest.script.add(const RestResponse(200, {'code': 'invalid'}));
    await expectLater(
      api.friends(),
      throwsA(
        isA<SocialException>().having(
          (e) => e.failure,
          'failure',
          SocialFailure.server,
        ),
      ),
    );
  });

  test('falha de rede é tipada', () async {
    rest.script.add(const RestNetworkException('timeout'));
    await expectLater(
      api.friends(),
      throwsA(
        isA<SocialException>().having(
          (e) => e.failure,
          'failure',
          SocialFailure.network,
        ),
      ),
    );
  });
}
