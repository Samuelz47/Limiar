import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/features/rewards/rewards_api.dart';

import '../../support/auth_fakes.dart';

final DateTime _t0 = DateTime.utc(2026, 12, 18, 12);

const Map<String, Object?> kStatusJson = <String, Object?>{
  'dailyLogin': <String, Object?>{
    'claimedToday': false,
    'streakDay': 3,
    'nextAmount': 300,
  },
  'ads': <String, Object?>{
    'usedToday': 1,
    'max': 3,
    'amount': 300,
    'nextAvailableAt': null,
  },
  'nextResetUtc': '2026-12-19T00:00:00Z',
  'balance': 3150,
};

void main() {
  late FakeRestClient rest;
  late RewardsApi api;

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
    api = RewardsApi(AuthedRestClient(rest: rest, session: session));
  });

  test('status: lê o contrato de 03 §3.7 pelo cliente autenticado', () async {
    rest.script.add(const RestResponse(200, kStatusJson));
    final s = await api.status();
    expect(rest.requests.single.method, 'GET');
    expect(rest.requests.single.path, '/api/rewards/status');
    expect(rest.requests.single.bearer, 'access-1');
    expect(s.dailyLogin.claimedToday, isFalse);
    expect(s.dailyLogin.streakDay, 3);
    expect(s.dailyLogin.nextAmount, 300);
    expect(s.ads.usedToday, 1);
    expect(s.ads.max, 3);
    expect(s.ads.nextAvailableAt, isNull);
    expect(
      s.nextResetEpochMs,
      DateTime.utc(2026, 12, 19).millisecondsSinceEpoch,
    );
    expect(s.balance, 3150);
  });

  test('status: corpo fora do contrato vira RewardsFormatException', () async {
    rest.script.add(const RestResponse(200, <String, Object?>{'balance': 1}));
    expect(api.status(), throwsA(isA<RewardsFormatException>()));
  });

  test('status: erro HTTP vira RewardsFormatException', () async {
    rest.script.add(const RestResponse(500, null));
    expect(api.status(), throwsA(isA<RewardsFormatException>()));
  });

  test('claim ok devolve o saldo do servidor', () async {
    rest.script.add(
      const RestResponse(200, <String, Object?>{
        'amount': 300,
        'streakDay': 3,
        'balance': 3450,
      }),
    );
    final out = await api.claim();
    expect(rest.requests.single.method, 'POST');
    expect(rest.requests.single.path, '/api/rewards/daily-login/claim');
    expect(out, isA<ClaimOk>());
    final r = (out as ClaimOk).result;
    expect((r.amount, r.streakDay, r.balance), (300, 3, 3450));
  });

  test('claim 409 ALREADY_CLAIMED', () async {
    rest.script.add(
      const RestResponse(409, <String, Object?>{
        'error': <String, Object?>{'code': 'ALREADY_CLAIMED', 'message': 'x'},
      }),
    );
    expect(await api.claim(), isA<ClaimAlready>());
  });

  test('claim sem rede e claim com erro do servidor', () async {
    rest.script.add(const RestNetworkException('timeout'));
    final a = await api.claim();
    expect(a, isA<ClaimFailed>());
    expect((a as ClaimFailed).networkError, isTrue);

    rest.script.add(const RestResponse(500, null));
    final b = await api.claim();
    expect((b as ClaimFailed).networkError, isFalse);

    rest.script.add(const RestResponse(200, <String, Object?>{'amount': 1}));
    expect(await api.claim(), isA<ClaimFailed>());
  });
}
