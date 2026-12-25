/// Rotas da conta (`03` §3.8): o que o app manda e como lê a resposta.
library;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/account_api.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/auth/store_platform.dart';

import '../../support/auth_fakes.dart';

RestResponse error(int status, String? code) => RestResponse(
      status,
      code == null
          ? null
          : <String, dynamic>{
              'error': <String, dynamic>{'code': code, 'message': 'x'},
            },
    );

Matcher failure(AccountFailure f) =>
    isA<AccountException>().having((e) => e.failure, 'failure', f);

const Map<String, dynamic> kTokens = <String, dynamic>{
  'userId': 'u',
  'accessToken': 'a',
  'accessExpiresAt': 1,
  'refreshToken': 'r',
};

void main() {
  late FakeRestClient rest;
  late HttpAccountApi api;

  setUp(() {
    rest = FakeRestClient();
    api = HttpAccountApi(rest);
  });

  test('store: corpo do 03 §3.8.3 e created', () async {
    rest.script.add(
      const RestResponse(200, <String, dynamic>{...kTokens, 'created': true}),
    );
    final s = await api.storeSignIn(
      provider: StoreProvider.apple,
      deviceId: 'device-1',
      platform: 'ios',
      appVersion: '1.0',
      proof: <String, Object>{'teamPlayerId': 'T:_x', 'timestamp': 5},
    );
    expect(s.created, isTrue);
    expect(s.tokens.userId, 'u');
    final r = rest.requests.single;
    expect('${r.method} ${r.path}', 'POST /api/auth/store/apple');
    expect(r.bearer, isNull);
    expect(r.body, <String, Object>{
      'deviceId': 'device-1',
      'platform': 'ios',
      'appVersion': '1.0',
      'proof': <String, Object>{'teamPlayerId': 'T:_x', 'timestamp': 5},
    });
  });

  test('link: salva; o refresh vai no corpo e o access no cabeçalho', () async {
    rest.script.add(const RestResponse(200, <String, dynamic>{'linked': true}));
    final conflict = await api.link(
      access: 'a1',
      refreshToken: 'r1',
      provider: StoreProvider.google,
      proof: <String, Object>{'authCode': 'c'},
    );
    expect(conflict, isNull);
    final r = rest.requests.single;
    expect(r.path, '/api/auth/link/google');
    expect(r.bearer, 'a1');
    expect(r.body, <String, Object>{
      'refreshToken': 'r1',
      'proof': <String, Object>{'authCode': 'c'},
    });
  });

  test('link: 409 LINK_CONFLICT traz as duas contas e o ticket', () async {
    rest.script.add(
      const RestResponse(409, <String, dynamic>{
        'error': <String, dynamic>{'code': 'LINK_CONFLICT', 'message': 'x'},
        'saved': <String, dynamic>{
          'displayName': 'Audaz_Corvo_221',
          'balance': 5400,
          'createdAt': 1796320800000,
        },
        'current': <String, dynamic>{
          'displayName': 'Feliz_Lobo_407',
          'balance': 2000,
          'linked': false,
        },
        'ticket': 'k_1',
        'ticketExpiresAt': 1798113900000,
      }),
    );
    final c = (await api.link(
      access: 'a',
      refreshToken: 'r',
      provider: StoreProvider.google,
      proof: <String, Object>{},
    ))!;
    expect(c.savedName, 'Audaz_Corvo_221');
    expect(c.savedBalance, 5400);
    expect(c.currentBalance, 2000);
    expect(c.currentLinked, isFalse);
    expect(c.ticket, 'k_1');
  });

  test('conflito fora do formato não vira escolha', () async {
    rest.script.add(error(409, 'LINK_CONFLICT'));
    await expectLater(
      api.link(
        access: 'a',
        refreshToken: 'r',
        provider: StoreProvider.google,
        proof: <String, Object>{},
      ),
      throwsA(failure(AccountFailure.server)),
    );
  });

  test('switch e delete: corpo e resposta', () async {
    rest.script
      ..add(const RestResponse(200, kTokens))
      ..add(
        const RestResponse(200, <String, dynamic>{
          'status': 'deleted',
          'backupUntil': 1800705600000,
        }),
      )
      ..add(
        const RestResponse(202, <String, dynamic>{
          'status': 'deleting',
          'backupUntil': null,
        }),
      )
      ..add(const RestResponse(200, <String, dynamic>{'status': 'active'}));
    await api.switchAccount(access: 'a', refreshToken: 'r', ticket: 'k_1');
    expect(rest.requests.last.body, <String, String>{
      'ticket': 'k_1',
      'refreshToken': 'r',
    });
    final done = await api.deleteAccount(access: 'a', refreshToken: 'r');
    expect(rest.requests.last.path, '/api/me/delete');
    expect(rest.requests.last.body, <String, String>{
      'refreshToken': 'r',
      'confirm': 'EXCLUIR',
    });
    expect(done.finished, isTrue);
    expect(done.backupUntil, 1800705600000);
    final waiting = await api.deleteAccount(access: 'a', refreshToken: 'r');
    expect(waiting.finished, isFalse);
    expect(waiting.backupUntil, isNull);
    await api.cancelDeletion('a');
    expect(rest.requests.last.path, '/api/me/delete/cancel');
    expect(rest.requests.last.body, isNull);
  });

  test('códigos de erro do 03 §3.8.9', () async {
    final cases = <(int, String?, AccountFailure)>[
      (401, null, AccountFailure.accessRejected),
      (401, 'UNAUTHORIZED', AccountFailure.accessRejected),
      (401, 'INVALID_REFRESH', AccountFailure.invalidRefresh),
      (401, 'INVALID_PROOF', AccountFailure.invalidProof),
      (401, 'PROOF_USED', AccountFailure.invalidProof),
      (401, 'INVALID_TICKET', AccountFailure.invalidTicket),
      (403, 'ACCOUNT_BANNED', AccountFailure.banned),
      (409, 'ACCOUNT_DELETING', AccountFailure.deleting),
      (409, 'ALREADY_LINKED', AccountFailure.alreadyLinked),
      (409, 'SEATED', AccountFailure.seated),
      (409, 'NOTHING_SCHEDULED', AccountFailure.nothingScheduled),
      (429, 'GUEST_LIMIT', AccountFailure.guestLimit),
      (429, 'RATE_LIMITED', AccountFailure.rateLimited),
      (400, 'INVALID_REQUEST', AccountFailure.invalidRequest),
      (501, 'NOT_IMPLEMENTED', AccountFailure.notImplemented),
      (503, 'PROVIDER_UNAVAILABLE', AccountFailure.unavailable),
      (500, null, AccountFailure.server),
    ];
    for (final (status, code, expected) in cases) {
      rest.script.add(error(status, code));
      await expectLater(
        api.cancelDeletion('a'),
        throwsA(failure(expected)),
        reason: '$status $code',
      );
    }
    rest.script.add(const RestNetworkException('x'));
    await expectLater(
      api.cancelDeletion('a'),
      throwsA(failure(AccountFailure.network)),
    );
  });
}
