/// Implementação do [RewardedAdGateway] sobre `google_mobile_ads` (M4-T8). Junto de
/// `consent_gateway.dart` (UMP, M4-T28), é um dos **dois** únicos arquivos do app que importam o
/// SDK, e só usa [RewardedAd]: nenhum banner, intersticial, rewarded interstitial,
/// app open ou nativo (escopo fechado da v1.0, `AGENTS.md` §4 regra 10; `tools/check_ads_formats.sh`
/// e `test/core/ads/ad_formats_test.dart` guardam isso).
library;

import 'dart:async';

import 'package:google_mobile_ads/google_mobile_ads.dart';

import 'rewarded_service.dart';

/// Teto de classificação dos anúncios (P-530, D-201; rótulos do AdMob:
/// https://support.google.com/admob/answer/10478094). Segue a regra da D-176: as categorias adultas
/// só ficam de fora onde o jogo sai abaixo de 18.
///
/// - iOS: `MA`, porque a Apple classifica o jogo como 18+ (D-176, D1).
/// - Android: `T` até o questionário IARC do Play confirmar 18 anos; confirmado, passa a `MA`.
///
/// O valor do app **prevalece** sobre o do console do AdMob (https://support.google.com/admob/answer/10477886).
/// O bloqueio de categorias (aposta, cassino social) continua no console.
String maxAdContentRatingFor({required bool isIos}) =>
    isIos ? MaxAdContentRating.ma : MaxAdContentRating.t;

class AdMobRewardedGateway implements RewardedAdGateway {
  AdMobRewardedGateway({
    required this.maxAdContentRating,
    this.testDeviceIds = const <String>[],
    Future<void> Function(RequestConfiguration)? applyConfiguration,
    bool Function()? isOpen,
  })  : _applyConfiguration = applyConfiguration ?? _updateConfiguration,
        _isOpen = isOpen ?? _alwaysOpen;

  static bool _alwaysOpen() => true;

  /// Trava da idade (`docs/05` §4.9.1): conferida antes de carregar e antes de mostrar.
  final bool Function() _isOpen;

  /// Ver [maxAdContentRatingFor].
  final String maxAdContentRating;

  /// Aparelhos de teste do experimento da P-173 (`05` §4.6); vazio em todo o resto.
  final List<String> testDeviceIds;
  final Future<void> Function(RequestConfiguration) _applyConfiguration;

  static Future<void> _updateConfiguration(RequestConfiguration configuration) =>
      MobileAds.instance.updateRequestConfiguration(configuration);

  Future<void>? _init;

  /// Inicializa o SDK uma vez, na primeira necessidade (não na partida do app: quem nunca abre a
  /// tela de Recompensas não paga o custo nem fala com o Google).
  Future<void> _ensureInitialized() => _init ??= MobileAds.instance
          .initialize()
          .then<void>((_) {})
          .catchError((Object _) {
        _init = null; // tenta de novo no próximo vídeo
      });

  @override
  Future<AdRunResult> loadAndShow({
    required String adUnitId,
    required String userId,
    required String customData,
    required bool personalized,
  }) async {
    if (!_isOpen()) return const AdRunFailed(null);
    // O consentimento (UMP) já liberou `canRequestAds` antes de chegar aqui (`RewardedService`).
    // Antes do `initialize` e de todo pedido, como o Google manda
    // (https://developers.google.com/admob/flutter/targeting). Falha fechada: sem o teto aplicado
    // (nem o modo de teste, no experimento), nenhum anúncio é pedido.
    try {
      await _applyConfiguration(
        RequestConfiguration(
          maxAdContentRating: maxAdContentRating,
          testDeviceIds: testDeviceIds.isEmpty ? null : testDeviceIds,
        ),
      );
    } on Object {
      return const AdRunFailed(null);
    }
    if (!_isOpen()) return const AdRunFailed(null);
    await _ensureInitialized();
    if (!_isOpen()) return const AdRunFailed(null);
    final loaded = Completer<({RewardedAd? ad, int? code})>();
    unawaited(
      RewardedAd.load(
        adUnitId: adUnitId,
        // Sem consentimento dado, o pedido é não personalizado (`05` §4.6, M4-T28).
        request: AdRequest(nonPersonalizedAds: !personalized),
        rewardedAdLoadCallback: RewardedAdLoadCallback(
          onAdLoaded: (ad) => loaded.complete((ad: ad, code: null)),
          onAdFailedToLoad: (error) {
            if (!loaded.isCompleted) {
              loaded.complete((ad: null, code: error.code));
            }
          },
        ),
      ).catchError((Object _) {
        if (!loaded.isCompleted) loaded.complete((ad: null, code: null));
      }),
    );
    final result = await loaded.future;
    final ad = result.ad;
    if (ad == null) return AdRunFailed(result.code);

    final done = Completer<AdRunResult>();
    var earned = false;
    ad.fullScreenContentCallback = FullScreenContentCallback<RewardedAd>(
      onAdDismissedFullScreenContent: (ad) {
        unawaited(ad.dispose());
        if (!done.isCompleted) {
          done.complete(
            earned ? const AdRunEarned() : const AdRunClosedEarly(),
          );
        }
      },
      onAdFailedToShowFullScreenContent: (ad, error) {
        unawaited(ad.dispose());
        if (!done.isCompleted) done.complete(AdRunFailed(error.code));
      },
    );
    try {
      // SSV: `user_id` = a conta (uuid interno) e `custom_data` = o nonce da sessão do servidor.
      await ad.setServerSideOptions(
        ServerSideVerificationOptions(userId: userId, customData: customData),
      );
      if (!_isOpen()) {
        unawaited(ad.dispose());
        return const AdRunFailed(null);
      }
      await ad.show(
        onUserEarnedReward: (AdWithoutView shown, RewardItem reward) {
          earned = true;
        },
      );
    } on Object {
      unawaited(ad.dispose());
      if (!done.isCompleted) done.complete(const AdRunFailed(null));
    }
    return done.future;
  }
}
