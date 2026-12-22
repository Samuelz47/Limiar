import 'dart:async';

import 'package:limiar/core/ads/ads_api.dart';
import 'package:limiar/core/ads/consent.dart';
import 'package:limiar/core/ads/rewarded_service.dart';

/// [AdsApi] falso: responde pelo roteiro e conta os pedidos.
class FakeAdsApi implements AdsApi {
  final List<AdSessionResult> sessions = <AdSessionResult>[];
  int openCalls = 0;

  /// Se definido, `openSession` lança.
  Object? openError;

  @override
  Future<AdSessionResult> openSession() async {
    openCalls++;
    final e = openError;
    if (e != null) throw e;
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

  final List<
      ({
        String adUnitId,
        String userId,
        String customData,
        bool personalized
      })> calls = <({
    String adUnitId,
    String userId,
    String customData,
    bool personalized
  })>[];

  /// Chamado no meio do anúncio, no momento do `onUserEarnedReward` do SDK.
  void Function()? onEarned;

  @override
  Future<AdRunResult> loadAndShow({
    required String adUnitId,
    required String userId,
    required String customData,
    required bool personalized,
  }) async {
    calls.add(
      (
        adUnitId: adUnitId,
        userId: userId,
        customData: customData,
        personalized: personalized,
      ),
    );
    final result = results.isEmpty ? const AdRunEarned() : results.removeAt(0);
    if (result is AdRunEarned) onEarned?.call();
    final gate = hold;
    if (gate != null) await gate.future;
    return result;
  }
}

/// [AdConsentGateway] falso (M4-T28): devolve o estado do roteiro e guarda a ordem das chamadas.
class FakeConsentGateway implements AdConsentGateway {
  FakeConsentGateway({
    this.state = const AdConsentState(
      canRequestAds: true,
      status: AdConsentStatus.obtained,
    ),
  });

  /// O que `gather()` devolve (a menos que [throwOnGather]).
  AdConsentState state;
  bool throwOnGather = false;
  bool optionsRequired = false;
  int gatherCalls = 0;
  int optionsShown = 0;

  /// Compartilhada com outros falsos para provar a ordem (consentimento antes de sessão e `load`).
  List<String>? log;

  @override
  Future<AdConsentState> gather() async {
    gatherCalls++;
    log?.add('consent');
    if (throwOnGather) throw StateError('UMP indisponível');
    return state;
  }

  @override
  Future<bool> privacyOptionsRequired() async => optionsRequired;

  @override
  Future<void> showPrivacyOptions() async => optionsShown++;
}

/// Serviço pronto para teste: usuário `user-1`, bloco de teste e consentimento **dado**.
RewardedService fakeRewarded(
  FakeAdsApi api,
  FakeAdGateway gateway, {
  String? userId = 'user-1',
  String? adUnit = 'ca-app-pub-3940256099942544/5224354917',
  AdConsentGateway? consent,
}) =>
    RewardedService(
      api: api,
      gateway: gateway,
      consent: consent ?? FakeConsentGateway(),
      userId: () async => userId,
      adUnitId: () => adUnit,
    );
