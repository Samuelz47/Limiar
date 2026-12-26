/// P-214: uma `AuthException` da sessão não prende a tela de Recompensas (`loading`, `claiming` ou
/// o vídeo em andamento) nem escapa sem dono.
library;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/ads/ads_api.dart';
import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/rewards/rewards_api.dart';
import 'package:limiar/features/rewards/rewards_controller.dart';

import '../../support/ads_fakes.dart';
import '../../support/rewards_fakes.dart';

const AuthException _noNetwork = AuthException(AuthFailure.network);
const AuthException _sessionLost = AuthException(AuthFailure.invalidRefresh);

class _ClaimThrows extends FakeRewardsApi {
  _ClaimThrows(this.error);
  final AuthException error;

  @override
  Future<ClaimOutcome> claim() async => throw error;
}

class _AdsThrows extends FakeAdsApi {
  @override
  Future<AdSessionResult> openSession() async => throw _noNetwork;
}

RewardsController _controller(FakeRewardsApi api, {FakeAdsApi? ads}) =>
    RewardsController(
      api: api,
      clock: ServerClock(),
      rewarded: ads == null ? null : fakeRewarded(ads, FakeAdGateway()),
      delay: (_) async {},
      pollAttempts: 2,
    );

void main() {
  for (final (error, message) in <(AuthException, String)>[
    (_noNetwork, kRewardsNetworkError),
    (_sessionLost, kRewardsLoadError),
  ]) {
    test('load com ${error.failure.name}: sai do loading', () async {
      final c = _controller(FakeRewardsApi()..statuses.add(error));
      await c.load();
      expect(c.phase, RewardsPhase.failed);
      expect(c.error, message);
      c.dispose();
    });
  }

  for (final (error, message) in <(AuthException, String?)>[
    (_noNetwork, kRewardsNetworkError),
    (_sessionLost, null),
  ]) {
    test('resgate com ${error.failure.name}: o botão volta', () async {
      final c = _controller(_ClaimThrows(error)..statuses.add(status()));
      await c.load();
      await c.claim();
      expect(c.phase, RewardsPhase.ready);
      expect(c.error, message);
      c.dispose();
    });
  }

  test(
    'vídeo com refresh sem rede ao abrir a sessão: aviso e slot liberado',
    () async {
      final c = _controller(
        FakeRewardsApi()..statuses.add(status()),
        ads: _AdsThrows(),
      );
      await c.load();
      await c.watchVideo();
      expect(c.video, VideoPhase.idle);
      expect(c.error, kRewardsNetworkError);
      c.dispose();
    },
  );

  test(
    'refresh sem rede na confirmação do vídeo: fica o aviso de pendente',
    () async {
      final api = FakeRewardsApi()
        ..statuses.addAll(<Object>[status(), _noNetwork]);
      final c = _controller(api, ads: FakeAdsApi());
      await c.load();
      await c.watchVideo();
      expect(c.video, VideoPhase.idle);
      expect(c.notice, kVideoPending);
      expect(c.error, isNull);
      c.dispose();
    },
  );
}
