import 'dart:async';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/ads/ads_api.dart';
import 'package:limiar/core/ads/rewarded_service.dart';

import '../../support/ads_fakes.dart';

void main() {
  late FakeAdsApi api;
  late FakeAdGateway gateway;

  setUp(() {
    api = FakeAdsApi();
    gateway = FakeAdGateway();
  });

  test('abre a sessão e carrega o anúncio com SSV: userId da conta e customData = nonce', () async {
    api.sessions.add(
      const AdSessionOpen(nonce: 'n_9fK', slot: 2, expiresAt: 1),
    );
    final outcome = await fakeRewarded(api, gateway).watch();
    expect(outcome, isA<RewardedCompleted>());
    expect(api.openCalls, 1);
    expect(gateway.calls.single.userId, 'user-1');
    expect(gateway.calls.single.customData, 'n_9fK');
    expect(
      gateway.calls.single.adUnitId,
      'ca-app-pub-3940256099942544/5224354917',
    );
  });

  test('a recusa do servidor vem antes do anúncio: nada é carregado', () async {
    api.sessions.add(const AdSessionRefused(AdRefusal.seated));
    final outcome = await fakeRewarded(api, gateway).watch();
    expect(outcome, isA<RewardedRefused>());
    expect((outcome as RewardedRefused).reason, AdRefusal.seated);
    expect(gateway.calls, isEmpty);
  });

  test('cooldown devolve o nextAvailableAt do servidor', () async {
    api.sessions.add(
      const AdSessionRefused(AdRefusal.cooldown, nextAvailableAt: 42),
    );
    final outcome = await fakeRewarded(api, gateway).watch() as RewardedRefused;
    expect(outcome.reason, AdRefusal.cooldown);
    expect(outcome.nextAvailableAt, 42);
  });

  test('falha do pedido ao servidor: RewardedFailed, sem anúncio', () async {
    api.sessions.add(const AdSessionFailed(networkError: true));
    final outcome = await fakeRewarded(api, gateway).watch();
    expect((outcome as RewardedFailed).networkError, isTrue);
    expect(gateway.calls, isEmpty);
  });

  test('anúncio fechado antes da recompensa: Abandoned (nada a esperar do servidor)', () async {
    gateway.results.add(const AdRunClosedEarly());
    expect(await fakeRewarded(api, gateway).watch(), isA<RewardedAbandoned>());
  });

  test('sem preenchimento ou falha ao exibir: Unavailable(noAd)', () async {
    gateway.results.add(const AdRunFailed(3));
    final outcome = await fakeRewarded(api, gateway).watch();
    expect((outcome as RewardedUnavailable).block, RewardedBlock.noAd);
  });

  test('sem conta: nem abre sessão', () async {
    final outcome = await fakeRewarded(api, gateway, userId: null).watch();
    expect((outcome as RewardedUnavailable).block, RewardedBlock.notSignedIn);
    final empty = await fakeRewarded(api, gateway, userId: '').watch();
    expect((empty as RewardedUnavailable).block, RewardedBlock.notSignedIn);
    expect(api.openCalls, 0);
  });

  test('sem ID de bloco (prod sem ID real): nem abre sessão', () async {
    final outcome = await fakeRewarded(api, gateway, adUnit: null).watch();
    expect((outcome as RewardedUnavailable).block, RewardedBlock.noAdUnit);
    expect(api.openCalls, 0);
    expect(gateway.calls, isEmpty);
  });

  test(
    'um vídeo por vez: o segundo pedido recebe Busy e não abre sessão',
    () async {
      gateway.hold = Completer<void>();
      final service = fakeRewarded(api, gateway);
      final first = service.watch();
      await Future<void>.delayed(Duration.zero);
      expect(service.isRunning, isTrue);
      expect(await service.watch(), isA<RewardedBusy>());
      expect(api.openCalls, 1);
      gateway.hold!.complete();
      expect(await first, isA<RewardedCompleted>());
      expect(service.isRunning, isFalse);
    },
  );

  test(
    'depois de uma falha o serviço libera para a próxima tentativa',
    () async {
      gateway.results.add(const AdRunFailed(null));
      final service = fakeRewarded(api, gateway);
      await service.watch();
      expect(service.isRunning, isFalse);
      expect(await service.watch(), isA<RewardedCompleted>());
    },
  );
}
