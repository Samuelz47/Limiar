import 'dart:async';

import 'package:limiar/core/ads/ads_api.dart';
import 'package:limiar/core/ads/rewarded_service.dart';

/// [AdsApi] falso: responde pelo roteiro e conta os pedidos.
class FakeAdsApi implements AdsApi {
  final List<AdSessionResult> sessions = <AdSessionResult>[];
  int openCalls = 0;

  @override
  Future<AdSessionResult> openSession() async {
    openCalls++;
    return sessions.isEmpty
        ? const AdSessionOpen(nonce: 'n_test', slot: 1, expiresAt: 1)
        : sessions.removeAt(0);
  }
}

/// [RewardedAdGateway] falso: guarda o que o SDK receberia e responde pelo roteiro.
class FakeAdGateway implements RewardedAdGateway {
  final List<AdRunResult> results = <AdRunResult>[];

  /// Se definido, `loadAndShow` só termina quando for completado (anúncio "na tela").
  Completer<void>? hold;

  final List<({String adUnitId, String userId, String customData})> calls =
      <({String adUnitId, String userId, String customData})>[];

  /// Chamado no meio do anúncio, no momento do `onUserEarnedReward` do SDK.
  void Function()? onEarned;

  @override
  Future<AdRunResult> loadAndShow({
    required String adUnitId,
    required String userId,
    required String customData,
  }) async {
    calls.add((adUnitId: adUnitId, userId: userId, customData: customData));
    final result = results.isEmpty ? const AdRunEarned() : results.removeAt(0);
    if (result is AdRunEarned) onEarned?.call();
    final gate = hold;
    if (gate != null) await gate.future;
    return result;
  }
}

/// Serviço pronto para teste: usuário `user-1` e bloco de teste.
RewardedService fakeRewarded(
  FakeAdsApi api,
  FakeAdGateway gateway, {
  String? userId = 'user-1',
  String? adUnit = 'ca-app-pub-3940256099942544/5224354917',
}) =>
    RewardedService(
      api: api,
      gateway: gateway,
      userId: () async => userId,
      adUnitId: () => adUnit,
    );
