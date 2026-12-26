import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/rest_client.dart';

import '../../support/auth_fakes.dart';

Map<String, Object> _tokensBody() => <String, Object>{
  'userId': 'u-1',
  'accessToken': 'a',
  'accessExpiresAt': 1796320830000,
  'refreshToken': 'r',
};

Map<String, Object> _error(String code) => <String, Object>{
  'error': <String, String>{'code': code, 'message': 'x'},
};

void main() {
  late FakeRestClient rest;
  late HttpAuthApi api;

  setUp(() {
    rest = FakeRestClient();
    api = HttpAuthApi(rest);
  });

  test(
    'createGuest manda exatamente o corpo de 03 §3.7, sem Authorization',
    () async {
      rest.script.add(RestResponse(200, _tokensBody()));
      final tokens = await api.createGuest(
        deviceId: 'device-1234',
        platform: 'ios',
        appVersion: '0.1.0+1',
      );
      expect(tokens.userId, 'u-1');
      final r = rest.requests.single;
      expect(r.method, 'POST');
      expect(r.path, '/api/auth/guest');
      expect(r.bearer, isNull);
      expect(r.body, <String, String>{
        'deviceId': 'device-1234',
        'platform': 'ios',
        'appVersion': '0.1.0+1',
      });
    },
  );

  test('refresh manda só o refreshToken', () async {
    rest.script.add(RestResponse(200, _tokensBody()));
    await api.refresh('antigo');
    final r = rest.requests.single;
    expect(r.path, '/api/auth/refresh');
    expect(r.body, <String, String>{'refreshToken': 'antigo'});
  });

  test('erros do servidor viram a falha certa', () async {
    final cases = <(RestResponse, AuthFailure)>[
      (
        RestResponse(401, _error('INVALID_REFRESH')),
        AuthFailure.invalidRefresh,
      ),
      (RestResponse(403, _error('ACCOUNT_BANNED')), AuthFailure.accountBanned),
      (RestResponse(429, _error('GUEST_LIMIT')), AuthFailure.guestLimit),
      (RestResponse(429, _error('RATE_LIMITED')), AuthFailure.rateLimited),
      (
        RestResponse(400, _error('INVALID_REQUEST')),
        AuthFailure.invalidRequest,
      ),
      (const RestResponse(404, null), AuthFailure.server),
      (const RestResponse(500, null), AuthFailure.server),
      // 401 sem o código esperado não é "refresh inválido" (o app não pode apagar a conta por isso).
      (const RestResponse(401, null), AuthFailure.server),
    ];
    for (final (response, failure) in cases) {
      rest.script.add(response);
      await expectLater(
        api.refresh('r'),
        throwsA(
          isA<AuthException>()
              .having((e) => e.failure, 'failure', failure)
              .having((e) => e.status, 'status', response.status),
        ),
        reason: '${response.status} ${response.errorCode}',
      );
    }
  });

  test('sem resposta vira network (o pedido pode ter chegado)', () async {
    rest.script.add(const RestNetworkException('timeout'));
    await expectLater(
      api.refresh('r'),
      throwsA(
        isA<AuthException>()
            .having((e) => e.failure, 'failure', AuthFailure.network)
            .having((e) => e.status, 'status', isNull),
      ),
    );
  });

  test('2xx sem o par de tokens vira server, não par pela metade', () async {
    rest.script.add(const RestResponse(200, <String, Object>{'userId': 'u'}));
    await expectLater(
      api.refresh('r'),
      throwsA(
        isA<AuthException>().having(
          (e) => e.failure,
          'failure',
          AuthFailure.server,
        ),
      ),
    );
  });
}
