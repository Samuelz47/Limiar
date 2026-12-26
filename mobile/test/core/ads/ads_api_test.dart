import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/ads/ads_api.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';

import '../../support/auth_fakes.dart';

final DateTime _t0 = DateTime.utc(2026, 12, 19, 12);

RestResponse _error(int status, String code, {int? next}) =>
    RestResponse(status, <String, Object?>{
      'error': <String, Object?>{'code': code, 'message': 'x'},
      if (next != null) 'nextAvailableAt': next,
    });

void main() {
  late FakeRestClient rest;
  late AdsApi api;

  setUp(() {
    rest = FakeRestClient();
    final session = AuthSession(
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
    );
    api = AdsApi(AuthedRestClient(rest: rest, session: session));
  });

  test('openSession: POST /api/ads/session pelo cliente autenticado', () async {
    rest.script.add(
      const RestResponse(200, <String, Object?>{
        'nonce': 'n_abc',
        'slot': 2,
        'expiresAt': 1796320830000,
      }),
    );
    final r = await api.openSession();
    expect(rest.requests.single.method, 'POST');
    expect(rest.requests.single.path, '/api/ads/session');
    expect(rest.requests.single.bearer, 'access-1');
    expect(rest.requests.single.body, isNull);
    final open = r as AdSessionOpen;
    expect(open.nonce, 'n_abc');
    expect(open.slot, 2);
    expect(open.expiresAt, 1796320830000);
  });

  test('o nonce não aparece no toString (nunca vai para log)', () {
    const open = AdSessionOpen(nonce: 'n_segredo', slot: 1, expiresAt: 1);
    expect(open.toString(), isNot(contains('n_segredo')));
  });

  test('as recusas de 03 §3.7 viram AdRefusal, com nextAvailableAt', () async {
    final cases = <(RestResponse, AdRefusal, int?)>[
      (_error(409, 'SEATED'), AdRefusal.seated, null),
      (
        _error(409, 'DAILY_LIMIT', next: 1796342400000),
        AdRefusal.dailyLimit,
        1796342400000,
      ),
      (
        _error(429, 'COOLDOWN', next: 1796320830000),
        AdRefusal.cooldown,
        1796320830000,
      ),
      (_error(429, 'RATE_LIMITED'), AdRefusal.rateLimited, null),
    ];
    for (final (response, reason, next) in cases) {
      rest.script.add(response);
      final r = await api.openSession();
      expect(r, isA<AdSessionRefused>(), reason: '$reason');
      expect((r as AdSessionRefused).reason, reason);
      expect(r.nextAvailableAt, next);
    }
  });

  test('sem rede: AdSessionFailed(networkError)', () async {
    rest.script.add(const RestNetworkException('timeout'));
    final r = await api.openSession();
    expect((r as AdSessionFailed).networkError, isTrue);
  });

  test('erro desconhecido e corpo fora do contrato: AdSessionFailed', () async {
    rest.script.addAll(<Object>[
      _error(500, 'INTERNAL'),
      _error(409, 'OTHER'),
      const RestResponse(200, <String, Object?>{'slot': 1}),
      const RestResponse(200, <String, Object?>{
        'nonce': '',
        'slot': 1,
        'expiresAt': 1,
      }),
      const RestResponse(200, null),
    ]);
    for (var i = 0; i < 5; i++) {
      final r = await api.openSession();
      expect(r, isA<AdSessionFailed>(), reason: 'caso $i');
      expect((r as AdSessionFailed).networkError, isFalse);
    }
  });
}
