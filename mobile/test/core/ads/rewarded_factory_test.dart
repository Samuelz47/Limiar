import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/flavor.dart';
import 'package:limiar/core/ads/ad_units.dart';
import 'package:limiar/core/ads/rewarded_factory.dart';
import 'package:limiar/core/ads/rewarded_service.dart';
import 'package:limiar/core/auth/auth_session.dart';
import 'package:limiar/core/auth/authed_rest_client.dart';
import 'package:limiar/core/auth/rest_client.dart';

import '../../support/ads_fakes.dart';
import '../../support/auth_fakes.dart';

final DateTime _t0 = DateTime.utc(2026, 12, 19, 12);

void main() {
  test(
      'monta o serviço com o userId da sessão e o bloco de teste do flavor staging',
      () async {
    final rest = FakeRestClient()
      ..script.add(
        const RestResponse(200, <String, Object?>{
          'nonce': 'n_real',
          'slot': 1,
          'expiresAt': 1,
        }),
      );
    final session = AuthSession(
      api: FakeAuthApi(),
      store: MemoryTokenStore(
        tokens: fakeTokens(
          1,
          expiresAt: _t0.millisecondsSinceEpoch + 10 * 60 * 1000,
          userId: 'b6f3c1d2-0000-4000-8000-000000000001',
        ),
      ),
      platform: 'ios',
      appVersion: '1',
      now: () => _t0,
    );
    final gateway = FakeAdGateway();
    final service = createRewardedService(
      client: AuthedRestClient(rest: rest, session: session),
      session: session,
      flavor: Flavor.staging,
      isIos: true,
      gateway: gateway,
      consent: FakeConsentGateway(),
    );

    expect(await service.watch(), isA<RewardedCompleted>());
    expect(rest.requests.single.path, '/api/ads/session');
    expect(gateway.calls.single.adUnitId, kAdMobTestRewardedIos);
    expect(gateway.calls.single.userId, 'b6f3c1d2-0000-4000-8000-000000000001');
    expect(gateway.calls.single.customData, 'n_real');
  });
}
