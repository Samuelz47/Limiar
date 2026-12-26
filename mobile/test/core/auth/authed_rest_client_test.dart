import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';

import '../../support/auth_fakes.dart';

final DateTime _t0 = DateTime.utc(2026, 12, 16, 12);

void main() {
  late FakeAuthApi api;
  late MemoryTokenStore store;
  late FakeRestClient rest;
  late AuthSession session;
  late AuthedRestClient client;

  setUp(() {
    api = FakeAuthApi();
    store = MemoryTokenStore(
      tokens: fakeTokens(
        100,
        expiresAt: _t0.millisecondsSinceEpoch + 10 * 60 * 1000,
      ),
    );
    rest = FakeRestClient();
    session = AuthSession(
      api: api,
      store: store,
      platform: 'android',
      appVersion: '1',
      now: () => _t0,
    );
    client = AuthedRestClient(rest: rest, session: session);
  });

  test('põe o Bearer do access atual', () async {
    rest.script.add(const RestResponse(200, <String, Object>{'balance': 1}));
    final res = await client.send('GET', '/api/wallet');
    expect(res.status, 200);
    expect(rest.requests.single.bearer, 'access-100');
    expect(rest.requests.single.path, '/api/wallet');
    expect(api.calls, isEmpty);
  });

  test(
    '401 → renova uma vez e repete a chamada uma vez, com o token novo',
    () async {
      rest
        ..script.add(const RestResponse(401, null))
        ..script.add(const RestResponse(200, <String, Object>{'balance': 1}));

      final res = await client.send(
        'POST',
        '/api/rewards/daily-login/claim',
        body: <String, String>{'k': 'v'},
      );

      expect(res.status, 200);
      expect(api.refreshesSent, <String>['refresh-100']);
      expect(rest.requests.map((r) => r.bearer), <String?>[
        'access-100',
        'access-1',
      ]);
      expect(rest.requests.last.body, <String, String>{'k': 'v'});
    },
  );

  test(
    'segundo 401 depois da repetição volta como está: sem laço de renovação',
    () async {
      rest
        ..script.add(const RestResponse(401, null))
        ..script.add(const RestResponse(401, null));
      final res = await client.send('GET', '/api/me');
      expect(res.status, 401);
      expect(rest.requests, hasLength(2));
      expect(api.refreshesSent, hasLength(1));
    },
  );

  test('várias chamadas com 401 ao mesmo tempo → UM refresh só', () async {
    api.hold = Completer<void>();
    var calls = 0;
    // `FakeRestClient` responde em ordem; aqui o 401 depende do token enviado.
    final byToken = _TokenAwareRest();
    final c = AuthedRestClient(rest: byToken, session: session);

    final all = Future.wait(<Future<RestResponse>>[
      for (var i = 0; i < 6; i++) c.send('GET', '/api/x$i'),
    ]);
    await pumpEventQueue();
    api.hold!.complete();
    final results = await all;
    calls = api.refreshesSent.length;

    expect(results.map((r) => r.status), everyElement(200));
    expect(calls, 1);
    expect(api.refreshesSent, <String>['refresh-100']);
  });

  test('sem rede na chamada: o erro sobe e nenhum refresh é gasto', () async {
    rest.script.add(const RestNetworkException('timeout'));
    await expectLater(
      client.send('GET', '/api/me'),
      throwsA(isA<RestNetworkException>()),
    );
    expect(api.calls, isEmpty);
  });

  test(
    '401 com refresh recusado → aviso de sessão perdida, sem repetir a chamada',
    () async {
      rest.script.add(const RestResponse(401, null));
      api.script.add(
        const AuthException(AuthFailure.invalidRefresh, status: 401),
      );
      await expectLater(
        client.send('GET', '/api/me'),
        throwsA(
          isA<AuthException>().having(
            (e) => e.failure,
            'failure',
            AuthFailure.invalidRefresh,
          ),
        ),
      );
      expect(session.status, AuthStatus.sessionLost);
      expect(rest.requests, hasLength(1));
    },
  );
}

/// 401 para o token antigo (`access-100`), 200 para qualquer outro.
class _TokenAwareRest implements RestClient {
  @override
  Future<RestResponse> send(RestRequest request) async {
    await Future<void>.delayed(const Duration(milliseconds: 1));
    return request.bearer == 'access-100'
        ? const RestResponse(401, null)
        : const RestResponse(200, <String, Object>{});
  }
}
